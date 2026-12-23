using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace NineFlow.Core;

/// <summary>用当前程序的独立副本等待主进程退出，验证并交接新版。</summary>
public static class UpdateInstaller
{
    public static string WorkDirectory => Path.Combine(Path.GetTempPath(), "NineFlow-update");
    public const string Apply = "--apply-nineflow";
    public const string Ready = "--nineflow-ready";

    private static Process Launch(string path, params string[] args)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("无法启动更新进程");
    }

    private static void Verify(string path, UpdateRelease release)
    {
        using var file = File.OpenRead(path);
        if (!UpdateService.TryValidateDownload(release, file.Length, Convert.ToHexString(SHA256.HashData(file)),
            FileVersionInfo.GetVersionInfo(path).FileVersion, out var error)) throw new InvalidDataException(error);
    }

    public static bool TryStart(string target, string candidate, UpdateRelease release, out string error)
    {
        try
        {
            Verify(candidate, release);
            string helper = Path.Combine(Path.GetDirectoryName(candidate)!, "apply.exe");
            File.Copy(target, helper);
            var taskId = new DirectoryInfo(Path.GetDirectoryName(candidate)!).Name;
            using var handoff = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\NineFlow.Apply." + taskId);
            using var child = Launch(helper, Apply, target, Environment.ProcessId.ToString(), JsonSerializer.Serialize(release));
            if (!handoff.WaitOne(10000)) throw new IOException("更新进程未就绪，保留当前版本。");
            error = "";
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    internal static void ReplaceAndConfirm(string target, string stage, string backup, Func<bool> startAndConfirm)
    {
        File.Replace(stage, target, backup);
        try
        {
            if (!startAndConfirm()) throw new IOException("新版未确认启动");
        }
        catch
        {
            File.Replace(backup, target, null);
            throw;
        }
        File.Delete(backup);
    }

    public static void RunHelper(string[] args)
    {
        string directory = AppContext.BaseDirectory;
        var task = new DirectoryInfo(directory);
        if (!Guid.TryParseExact(task.Name, "N", out _) ||
            !string.Equals(task.Parent?.FullName, WorkDirectory, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(Environment.ProcessPath), "apply.exe", StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(args[2], out int pid)) return;
        using var parent = FindParent(pid);
        if (parent == null || !string.Equals(parent.MainModule?.FileName, args[1], StringComparison.OrdinalIgnoreCase) ||
            !EventWaitHandle.TryOpenExisting(@"Local\NineFlow.Apply." + task.Name, out var handoff)) return;
        using (handoff) handoff.Set();
        string log = Path.GetFullPath(Path.Combine(directory, "..", "apply-update.log"));
        string target = args[1];
        string candidate = Path.Combine(directory, "candidate.exe");
        string suffix = Guid.NewGuid().ToString("N");
        string stage = target + "." + suffix + ".new";
        string backup = target + "." + suffix + ".old";
        bool canRestart = false;
        try
        {
            var release = JsonSerializer.Deserialize<UpdateRelease>(args[3])!;
            if (!parent.WaitForExit(30000)) throw new TimeoutException("原程序未退出");
            using (var original = File.OpenRead(target))
            using (var copy = File.OpenRead(Environment.ProcessPath!))
                if (!SHA256.HashData(original).SequenceEqual(SHA256.HashData(copy)))
                    throw new IOException("原程序已变化，取消替换");
            canRestart = true;
            File.Copy(candidate, stage);
            Verify(stage, release);
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\NineFlow." + suffix);
            ReplaceAndConfirm(target, stage, backup, () =>
            {
                using var child = Launch(target, Ready, suffix, task.Name);
                for (int i = 0; i < 300 && !child.HasExited; i++)
                    if (ready.WaitOne(100)) { canRestart = false; return true; }
                if (!child.HasExited)
                {
                    child.Kill();
                    if (!child.WaitForExit(5000)) { canRestart = false; throw new TimeoutException(); }
                }
                return false;
            });
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(log, $"{ex.Message} 备份路径 {backup}"); } catch (IOException) { }
            if (canRestart && !File.Exists(backup) && File.Exists(target))
                Launch(target, Ready, suffix, task.Name).Dispose();
        }
        finally
        {
            try { File.Delete(stage); File.Delete(candidate); } catch (IOException) { }
        }
    }

    public static async Task CleanupAsync(string taskId)
    {
        if (!Guid.TryParseExact(taskId, "N", out _)) return;
        string directory = Path.Combine(WorkDirectory, taskId);
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(500).ConfigureAwait(false);
            try
            {
                if (!Directory.Exists(directory) ||
                    File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) return;
                File.Delete(Path.Combine(directory, "apply.exe"));
                Directory.Delete(directory, false);
                return;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { return; }
        }
    }

    private static Process? FindParent(int pid)
    {
        try { return Process.GetProcessById(pid); }
        catch (ArgumentException) { return null; }
    }
}
