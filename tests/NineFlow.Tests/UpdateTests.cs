using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using NineFlow.Core;

namespace NineFlow.Tests;

/// <summary>更新检查与镜像回退测试：JSON 使用固定数据，HTTP 使用本地桩，不访问网络。</summary>
internal static class UpdateTests
{
    private const string NewerReleaseJson = """
    {
      "tag_name": "v1.1.6",
      "draft": false,
      "prerelease": false,
      "html_url": "https://github.com/chaotools/NineFlow/releases/tag/v1.1.6",
      "assets": [
        {
          "name": "NineFlow-UserGuide-zh.md",
          "size": 7715,
          "browser_download_url": "https://github.com/chaotools/NineFlow/releases/download/v1.1.6/NineFlow-UserGuide-zh.md"
        },
        {
          "name": "NineFlow-v1.1.6.exe",
          "size": 66283931,
          "digest": "sha256:3080d055b6deb7c9f4b8fb310edf3f53b754a1d5e8582d49c08cebcbda5451fc",
          "browser_download_url": "https://github.com/chaotools/NineFlow/releases/download/v1.1.6/NineFlow-v1.1.6.exe"
        }
      ]
    }
    """;

    private const string SameReleaseJson = """
    {
      "tag_name": "v1.1.5",
      "draft": false,
      "prerelease": false,
      "assets": [
        {
          "name": "NineFlow-v1.1.5.exe",
          "size": 66283931,
          "browser_download_url": "https://github.com/chaotools/NineFlow/releases/download/v1.1.5/NineFlow-v1.1.5.exe"
        }
      ]
    }
    """;

    public static void Run()
    {
        var current = new Version(1, 1, 5, 0);

        UpdateCheckResult newer = UpdateService.ParseReleaseJson(NewerReleaseJson, current);
        Program.Check("发现新版本", newer.Status == UpdateCheckStatus.Available, newer.Status.ToString());
        Program.Equal("新版本号", new Version(1, 1, 6), newer.Release?.Version);
        Program.Equal("挑选 exe 资源", "NineFlow-v1.1.6.exe", newer.Release?.AssetName);
        Program.Equal("资源大小", 66283931L, newer.Release?.Size);
        Program.Equal(
            "解析资源 SHA-256",
            "3080d055b6deb7c9f4b8fb310edf3f53b754a1d5e8582d49c08cebcbda5451fc",
            newer.Release?.Sha256);
        Program.Equal("发布页", "https://github.com/chaotools/NineFlow/releases/tag/v1.1.6", newer.Release?.ReleasePage?.ToString());

        UpdateCheckResult same = UpdateService.ParseReleaseJson(SameReleaseJson, current);
        Program.Check("同版本视为最新", same.Status == UpdateCheckStatus.UpToDate, same.Status.ToString());
        Program.Check("最新时不返回发布信息", same.Release == null);

        UpdateCheckResult older = UpdateService.ParseReleaseJson(SameReleaseJson, new Version(1, 1, 9));
        Program.Check("当前版本更高时不降级", older.Status == UpdateCheckStatus.UpToDate, older.Status.ToString());

        UpdateCheckResult noAsset = UpdateService.ParseReleaseJson(
            """
            {"tag_name":"v1.1.6","draft":false,"prerelease":false,"assets":[{"name":"NineFlow-UserGuide-zh.md","size":1,"browser_download_url":"https://github.com/chaotools/NineFlow/releases/download/v1.1.6/NineFlow-UserGuide-zh.md"}]}
            """,
            current);
        Program.Check("没有 exe 资源时失败", noAsset.Status == UpdateCheckStatus.Failed, noAsset.Status.ToString());

        UpdateCheckResult untrusted = UpdateService.ParseReleaseJson(
            """
            {"tag_name":"v1.1.6","draft":false,"prerelease":false,"assets":[{"name":"NineFlow-v1.1.6.exe","size":1,"browser_download_url":"http://example.com/NineFlow-v1.1.6.exe"}]}
            """,
            current);
        Program.Check("非 GitHub 下载地址被拒绝", untrusted.Status == UpdateCheckStatus.Failed, untrusted.Status.ToString());

        UpdateCheckResult badDigest = UpdateService.ParseReleaseJson(
            """
            {"tag_name":"v1.1.6","draft":false,"prerelease":false,"assets":[{"name":"NineFlow-v1.1.6.exe","size":1,"digest":"sha256:not-hex","browser_download_url":"https://github.com/chaotools/NineFlow/releases/download/v1.1.6/x.exe"}]}
            """,
            current);
        Program.Check("摘要格式异常的发布被拒绝", badDigest.Status == UpdateCheckStatus.Failed, badDigest.Status.ToString());

        UpdateCheckResult noDigest = UpdateService.ParseReleaseJson(
            """
            {"tag_name":"v1.1.6","draft":false,"prerelease":false,"assets":[{"name":"NineFlow-v1.1.6.exe","size":1,"browser_download_url":"https://github.com/chaotools/NineFlow/releases/download/v1.1.6/x.exe"}]}
            """,
            current);
        Program.Check("没有摘要的旧发布仍可更新", noDigest.Status == UpdateCheckStatus.Available, noDigest.Status.ToString());
        Program.Check("没有摘要时 Sha256 为空", noDigest.Release?.Sha256 == null);

        const string sampleDigest = "3080d055b6deb7c9f4b8fb310edf3f53b754a1d5e8582d49c08cebcbda5451fc";
        Program.Equal("摘要归一化为小写", sampleDigest, UpdateService.NormalizeSha256("SHA256:" + sampleDigest.ToUpperInvariant()) ?? "");
        Program.Check("非 sha256 前缀被忽略", UpdateService.NormalizeSha256("md5:" + sampleDigest) == null);
        Program.Check("摘要长度不对被忽略", UpdateService.NormalizeSha256("sha256:abc") == null);
        Program.Check("摘要比较忽略大小写", UpdateService.DigestMatches(sampleDigest, sampleDigest.ToUpperInvariant()));
        Program.Check("摘要不同判为不一致", !UpdateService.DigestMatches(sampleDigest, sampleDigest[..63] + "0"));

        UpdateCheckResult chineseAsset = UpdateService.ParseReleaseJson(
            """
            {"tag_name":"v1.1.7","draft":false,"prerelease":false,"assets":[{"name":"九序-1.1.7.exe","size":10,"browser_download_url":"https://github.com/chaotools/NineFlow/releases/download/v1.1.7/x.exe"}]}
            """,
            current);
        Program.Check("非 NineFlow 命名的 exe 也能更新", chineseAsset.Status == UpdateCheckStatus.Available, chineseAsset.Status.ToString());
        Program.Equal("回退选中第一个 exe", "九序-1.1.7.exe", chineseAsset.Release?.AssetName);

        UpdateCheckResult preferNineFlow = UpdateService.ParseReleaseJson(
            """
            {"tag_name":"v1.1.7","draft":false,"prerelease":false,"assets":[{"name":"九序-1.1.7.exe","size":10,"browser_download_url":"https://github.com/chaotools/NineFlow/releases/download/v1.1.7/a.exe"},{"name":"NineFlow-v1.1.7.exe","size":11,"browser_download_url":"https://github.com/chaotools/NineFlow/releases/download/v1.1.7/b.exe"}]}
            """,
            current);
        Program.Equal("优先选 NineFlow 命名", "NineFlow-v1.1.7.exe", preferNineFlow.Release?.AssetName);

        var sampleRelease = new UpdateRelease(
            new Version(1, 1, 7),
            "v1.1.7",
            "NineFlow-v1.1.7.exe",
            new Uri("https://github.com/chaotools/NineFlow/releases/download/v1.1.7/x.exe"),
            100,
            null,
            sampleDigest);

        Program.Check("下载校验：全部匹配通过", UpdateService.TryValidateDownload(sampleRelease, 100, sampleDigest, "1.1.7.0", out _));
        Program.Check(
            "下载校验：大小不符被拒",
            !UpdateService.TryValidateDownload(sampleRelease, 99, sampleDigest, "1.1.7.0", out string sizeError) && sizeError.Contains("大小"),
            sizeError);
        Program.Check(
            "下载校验：摘要不符被拒",
            !UpdateService.TryValidateDownload(sampleRelease, 100, new string('0', 64), "1.1.7.0", out string hashError) && hashError.Contains("SHA-256"),
            hashError);
        Program.Check(
            "下载校验：版本过低被拒",
            !UpdateService.TryValidateDownload(sampleRelease, 100, sampleDigest, "1.1.6.0", out string versionError) && versionError.Contains("版本"),
            versionError);
        Program.Check(
            "下载校验：没有摘要的旧发布只校验大小和版本",
            UpdateService.TryValidateDownload(sampleRelease with { Sha256 = null }, 100, "", "1.1.7.0", out _));

        UpdateCheckResult draft = UpdateService.ParseReleaseJson(
            """{"tag_name":"v1.1.6","draft":true,"prerelease":false,"assets":[]}""",
            current);
        Program.Check("草稿发布不参与更新", draft.Status == UpdateCheckStatus.Failed, draft.Status.ToString());

        UpdateCheckResult prerelease = UpdateService.ParseReleaseJson(
            """{"tag_name":"v1.1.6","draft":false,"prerelease":true,"assets":[]}""",
            current);
        Program.Check("预发行版不参与更新", prerelease.Status == UpdateCheckStatus.Failed, prerelease.Status.ToString());

        UpdateCheckResult broken = UpdateService.ParseReleaseJson("{ not json", current);
        Program.Check("坏 JSON 报失败", broken.Status == UpdateCheckStatus.Failed, broken.Status.ToString());

        Program.Equal("标签 v1.2.3", new Version(1, 2, 3), UpdateService.ParseTagVersion("v1.2.3"));
        Program.Equal("标签带预发行后缀", new Version(1, 2, 3), UpdateService.ParseTagVersion("1.2.3-beta.1"));
        Program.Equal("标签带构建号", new Version(1, 2, 3), UpdateService.ParseTagVersion("v1.2.3+abc"));
        Program.Check("无效标签返回 null", UpdateService.ParseTagVersion("release") == null);

        Program.Check(
            "1.1.5 与 1.1.5.0 相等",
            UpdateService.Normalize(new Version(1, 1, 5)) == UpdateService.Normalize(new Version(1, 1, 5, 0)));

        Program.Check(
            "GitHub 下载地址受信任",
            UpdateService.IsTrustedDownloadUrl(new Uri("https://github.com/chaotools/NineFlow/releases/download/v1.1.6/NineFlow-v1.1.6.exe")));
        Program.Check(
            "GitHub 资源域名受信任",
            UpdateService.IsTrustedDownloadUrl(new Uri("https://objects.githubusercontent.com/github-production-release-asset/x")));
        Program.Check(
            "HTTP 地址不受信任",
            !UpdateService.IsTrustedDownloadUrl(new Uri("http://github.com/x.exe")));
        Program.Check(
            "第三方域名不受信任",
            !UpdateService.IsTrustedDownloadUrl(new Uri("https://evil.example.com/x.exe")));

        const string mirrorTemplate = "https://cnb.cool/chaotools/NineFlow/-/releases/download/{tag}/{file}";
        Program.Check("空镜像模板表示直连", UpdateService.TryNormalizeMirrorTemplate("  ", out string emptyMirror, out _) && emptyMirror == "");
        Program.Check(
            "HTTPS 镜像模板可归一化",
            UpdateService.TryNormalizeMirrorTemplate(mirrorTemplate, out string normalizedMirror, out _) &&
            normalizedMirror == mirrorTemplate);
        Program.Check(
            "HTTP 镜像模板被拒绝",
            !UpdateService.TryNormalizeMirrorTemplate("http://mirror.example.com/{file}", out _, out _));
        Program.Check(
            "带账号的镜像模板被拒绝",
            !UpdateService.TryNormalizeMirrorTemplate("https://user@mirror.example.com/{file}", out _, out _));
        Program.Check(
            "带查询参数的镜像模板被拒绝",
            !UpdateService.TryNormalizeMirrorTemplate("https://mirror.example.com/{file}?token=x", out _, out _));
        Program.Check(
            "镜像模板缺少文件名占位符被拒绝",
            !UpdateService.TryNormalizeMirrorTemplate("https://mirror.example.com/{tag}", out _, out _));
        Program.Check(
            "未知镜像占位符被拒绝",
            !UpdateService.TryNormalizeMirrorTemplate("https://mirror.example.com/{unknown}/{file}", out _, out _));
        Program.Check(
            "镜像模板展开标签和文件名",
            UpdateService.TryCreateMirrorUrl(mirrorTemplate, sampleRelease, out Uri? mappedUrl, out _) &&
            mappedUrl?.AbsoluteUri == "https://cnb.cool/chaotools/NineFlow/-/releases/download/v1.1.7/NineFlow-v1.1.7.exe");

        RunDownloadTests();

        string script = UpdateInstaller.BuildCommandScript();
        Program.Check("替换脚本等待旧进程", script.Contains("tasklist", StringComparison.Ordinal));
        Program.Check("替换脚本覆盖 exe", script.Contains("copy /Y", StringComparison.Ordinal));
        Program.Check("替换脚本先备份旧版", script.Contains("move /Y \"%TARGET%\" \"%BACKUP%\"", StringComparison.Ordinal));
        Program.Check("替换脚本使用同卷暂存文件", script.Contains("set \"STAGED=%TARGET%.nineflow-new\"", StringComparison.Ordinal));
        Program.Check("替换脚本逐字节校验暂存包", script.Contains("fc /B \"%NEW%\" \"%STAGED%\"", StringComparison.Ordinal));
        Program.Check("替换脚本失败恢复旧版", script.Contains("move /Y \"%BACKUP%\" \"%TARGET%\"", StringComparison.Ordinal));
        Program.Check("替换脚本重新启动", script.Contains("start \"\" \"%TARGET%\"", StringComparison.Ordinal));
        Program.Check("替换脚本会清理自身", script.Contains("del \"%~f0\"", StringComparison.Ordinal));
        RunInstallerScriptTests();
    }

    private static void RunInstallerScriptTests()
    {
        string directory = Path.Combine(Path.GetTempPath(), "nineflow-installer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string target = Path.Combine(directory, "NineFlow-test.exe");
            string replacement = Path.Combine(directory, "NineFlow-new.exe");
            File.WriteAllText(target, "old-version");
            File.WriteAllText(replacement, "new-version");

            (int exitCode, string output) = RunInstallerScript(target, replacement);
            Program.Check("替换脚本成功退出码", exitCode == 0, output);
            Program.Equal("替换成功后目标内容更新", "new-version", File.ReadAllText(target));
            Program.Check("替换成功后删除更新包", !File.Exists(replacement));
            Program.Check("替换成功后删除旧版备份", !File.Exists(target + ".old"));

            File.WriteAllText(target, "old-version");
            File.WriteAllText(replacement, "new-version");
            Directory.CreateDirectory(target + ".nineflow-new");

            (exitCode, output) = RunInstallerScript(target, replacement);
            Program.Check("替换脚本校验失败退出码", exitCode == 1, output);
            Program.Equal("校验失败后恢复旧版内容", "old-version", File.ReadAllText(target));
            Program.Check("回滚成功后删除旧版备份", !File.Exists(target + ".old"));
            Program.Check("更新失败信息写入日志", File.Exists(Path.Combine(directory, "apply-update.log")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (int ExitCode, string Output) RunInstallerScript(string target, string replacement)
    {
        string scriptPath = Path.Combine(Path.GetDirectoryName(target)!, "apply-update.cmd");
        string script = "chcp 65001 >nul" + Environment.NewLine + UpdateInstaller.BuildCommandScript()
            .Replace("start \"\" \"%TARGET%\"", "rem start disabled in test", StringComparison.Ordinal)
            .Replace("del \"%~f0\" >nul 2>&1", "rem self-delete disabled in test", StringComparison.Ordinal);
        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));

        var startInfo = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            Arguments = $"/d /c call \"{scriptPath}\" \"{target}\" \"{replacement}\" 99999999",
        };

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动更新脚本测试。");
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private static void RunDownloadTests()
    {
        byte[] payload = File.ReadAllBytes(typeof(UpdateTests).Assembly.Location);
        var release = new UpdateRelease(
            new Version(0, 0, 0),
            "v0.0.0",
            "NineFlow-test.exe",
            new Uri("https://github.com/chaotools/NineFlow/releases/download/v0.0.0/NineFlow-test.exe"),
            payload.Length,
            null,
            Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant());
        const string mirrorTemplate = "https://mirror.example/{tag}/{file}";
        Uri mirrorUrl = new($"https://mirror.example/{release.Tag}/{release.AssetName}");

        string mirrorPath = NewDownloadPath();
        try
        {
            var handler = new StubHandler((_, _) => Task.FromResult(Ok(payload)));
            using var client = new HttpClient(handler);
            var progress = new RecordingProgress();
            UpdateDownloadResult result = UpdateService.DownloadAsync(
                release, mirrorPath, progress, CancellationToken.None, mirrorTemplate, client, TimeSpan.FromSeconds(2))
                .GetAwaiter().GetResult();

            Program.Equal("镜像成功时只请求镜像", 1, handler.Requests.Count);
            Program.Equal("镜像成功时使用镜像源", UpdateDownloadSource.Mirror, result.Source);
            Program.Check("镜像成功时无回退错误", result.MirrorError == null);
            Program.Check("镜像下载文件完整", payload.SequenceEqual(File.ReadAllBytes(mirrorPath)));
            Program.Check("镜像进度包含镜像源", progress.Items.Any(item => item.Source == UpdateDownloadSource.Mirror));
        }
        finally
        {
            CleanupDownload(mirrorPath);
        }

        string directPath = NewDownloadPath();
        try
        {
            var handler = new StubHandler((_, _) => Task.FromResult(Ok(payload)));
            using var client = new HttpClient(handler);
            UpdateDownloadResult result = UpdateService.DownloadAsync(
                release, directPath, null, CancellationToken.None, "", client, TimeSpan.FromSeconds(2))
                .GetAwaiter().GetResult();

            Program.Equal("未配置镜像时直连 GitHub", UpdateDownloadSource.GitHub, result.Source);
            Program.Equal("未配置镜像时只请求 GitHub", 1, handler.Requests.Count);
            Program.Equal("未配置镜像请求正确地址", release.DownloadUrl, handler.Requests[0]);
        }
        finally
        {
            CleanupDownload(directPath);
        }

        string httpFallbackPath = NewDownloadPath();
        try
        {
            var handler = new StubHandler((request, _) => Task.FromResult(
                request.RequestUri == mirrorUrl ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Ok(payload)));
            using var client = new HttpClient(handler);
            var progress = new RecordingProgress();
            UpdateDownloadResult result = UpdateService.DownloadAsync(
                release, httpFallbackPath, progress, CancellationToken.None, mirrorTemplate, client, TimeSpan.FromSeconds(2))
                .GetAwaiter().GetResult();

            Program.Equal("镜像 HTTP 失败时回退 GitHub", UpdateDownloadSource.GitHub, result.Source);
            Program.Equal("镜像 HTTP 失败时请求两个地址", 2, handler.Requests.Count);
            Program.Check("镜像 HTTP 失败原因被保留", result.MirrorError?.Contains("503") == true, result.MirrorError);
            Program.Check("回退进度切换到 GitHub", progress.Items.Any(item => item.Source == UpdateDownloadSource.GitHub));
            Program.Check("回退后下载文件完整", payload.SequenceEqual(File.ReadAllBytes(httpFallbackPath)));
        }
        finally
        {
            CleanupDownload(httpFallbackPath);
        }

        string hashFallbackPath = NewDownloadPath();
        try
        {
            byte[] corrupt = payload.ToArray();
            corrupt[^1] ^= 0xFF;
            var handler = new StubHandler((request, _) => Task.FromResult(
                request.RequestUri == mirrorUrl ? Ok(corrupt) : Ok(payload)));
            using var client = new HttpClient(handler);
            UpdateDownloadResult result = UpdateService.DownloadAsync(
                release, hashFallbackPath, null, CancellationToken.None, mirrorTemplate, client, TimeSpan.FromSeconds(2))
                .GetAwaiter().GetResult();

            Program.Equal("镜像校验失败时回退 GitHub", UpdateDownloadSource.GitHub, result.Source);
            Program.Check("镜像摘要不符被记录", result.MirrorError?.Contains("SHA-256") == true, result.MirrorError);
            Program.Check("镜像校验失败后仍安装可信文件", payload.SequenceEqual(File.ReadAllBytes(hashFallbackPath)));
        }
        finally
        {
            CleanupDownload(hashFallbackPath);
        }

        string sizeFallbackPath = NewDownloadPath();
        try
        {
            var handler = new StubHandler((request, _) =>
            {
                if (request.RequestUri != mirrorUrl) return Task.FromResult(Ok(payload));
                var response = Ok(payload);
                response.Content.Headers.ContentLength = payload.Length + 1;
                return Task.FromResult(response);
            });
            using var client = new HttpClient(handler);
            UpdateDownloadResult result = UpdateService.DownloadAsync(
                release, sizeFallbackPath, null, CancellationToken.None, mirrorTemplate, client, TimeSpan.FromSeconds(2))
                .GetAwaiter().GetResult();

            Program.Equal("镜像大小不符时回退 GitHub", UpdateDownloadSource.GitHub, result.Source);
            Program.Check("镜像大小不符被记录", result.MirrorError?.Contains("大小") == true, result.MirrorError);
            Program.Equal("镜像大小不符时请求两个地址", 2, handler.Requests.Count);
            Program.Check("镜像大小不符后仍安装可信文件", payload.SequenceEqual(File.ReadAllBytes(sizeFallbackPath)));
        }
        finally
        {
            CleanupDownload(sizeFallbackPath);
        }

        string timeoutPath = NewDownloadPath();
        try
        {
            var handler = new StubHandler(async (request, token) =>
            {
                if (request.RequestUri == mirrorUrl) await Task.Delay(Timeout.Infinite, token);
                return Ok(payload);
            });
            using var client = new HttpClient(handler);
            UpdateDownloadResult result = UpdateService.DownloadAsync(
                release, timeoutPath, null, CancellationToken.None, mirrorTemplate, client, TimeSpan.FromMilliseconds(50))
                .GetAwaiter().GetResult();

            Program.Equal("镜像停滞超时时回退 GitHub", UpdateDownloadSource.GitHub, result.Source);
            Program.Check("镜像超时原因被记录", result.MirrorError == "下载超时。", result.MirrorError);
            Program.Equal("镜像超时时请求两个地址", 2, handler.Requests.Count);
        }
        finally
        {
            CleanupDownload(timeoutPath);
        }

        string invalidMirrorPath = NewDownloadPath();
        try
        {
            var handler = new StubHandler((_, _) => Task.FromResult(Ok(payload)));
            using var client = new HttpClient(handler);
            UpdateDownloadResult result = UpdateService.DownloadAsync(
                release, invalidMirrorPath, null, CancellationToken.None, "http://mirror.example/", client, TimeSpan.FromSeconds(2))
                .GetAwaiter().GetResult();

            Program.Equal("无效镜像配置仍直连 GitHub", UpdateDownloadSource.GitHub, result.Source);
            Program.Equal("无效镜像配置不发镜像请求", 1, handler.Requests.Count);
            Program.Check("无效镜像配置被记录", result.MirrorError?.Contains("镜像地址无效") == true, result.MirrorError);
        }
        finally
        {
            CleanupDownload(invalidMirrorPath);
        }

        string failedPath = NewDownloadPath();
        try
        {
            var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)));
            using var client = new HttpClient(handler);
            try
            {
                UpdateService.DownloadAsync(
                    release, failedPath, null, CancellationToken.None, mirrorTemplate, client, TimeSpan.FromSeconds(2))
                    .GetAwaiter().GetResult();
                Program.Check("镜像和 GitHub 都失败时抛错", false);
            }
            catch (InvalidOperationException ex)
            {
                Program.Check("镜像和 GitHub 都失败时抛错", ex.Message.Contains("502"), ex.Message);
            }

            Program.Check("全部失败时不留下更新包", !File.Exists(failedPath));
            Program.Check("全部失败时清理临时文件", !File.Exists(failedPath + ".part"));
        }
        finally
        {
            CleanupDownload(failedPath);
        }

        string canceledPath = NewDownloadPath();
        try
        {
            var handler = new StubHandler((_, _) => Task.FromResult(Ok(payload)));
            using var client = new HttpClient(handler);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            try
            {
                UpdateService.DownloadAsync(
                    release, canceledPath, null, cancellation.Token, mirrorTemplate, client, TimeSpan.FromSeconds(2))
                    .GetAwaiter().GetResult();
                Program.Check("用户取消时中止下载", false);
            }
            catch (OperationCanceledException)
            {
                Program.Check("用户取消时中止下载", true);
            }

            Program.Equal("用户取消时不触发回退", 0, handler.Requests.Count);
        }
        finally
        {
            CleanupDownload(canceledPath);
        }
    }

    private static HttpResponseMessage Ok(byte[] payload)
    {
        var content = new ByteArrayContent(payload);
        content.Headers.ContentLength = payload.Length;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static string NewDownloadPath()
    {
        string directory = Path.Combine(Path.GetTempPath(), "nineflow-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "NineFlow-test.exe");
    }

    private static void CleanupDownload(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.Delete(directory, recursive: true);
    }

    private sealed class StubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri ?? throw new InvalidOperationException("请求缺少地址。"));
            return send(request, cancellationToken);
        }
    }

    private sealed class RecordingProgress : IProgress<UpdateDownloadProgress>
    {
        public List<UpdateDownloadProgress> Items { get; } = new();

        public void Report(UpdateDownloadProgress value) => Items.Add(value);
    }
}
