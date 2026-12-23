using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using NineFlow.Core;

namespace NineFlow.Wpf;

/// <summary>
/// 检查更新与静默安装：
/// 检查 GitHub Release → 有新版确认 → 下载校验 → 启动更新进程 → 退出后由独立进程替换并确认重启。
/// </summary>
public partial class MainWindow
{
    private readonly CancellationTokenSource _lifetime = new();
    private bool _installing;

    private static Version CurrentVersion =>
        UpdateService.Normalize(typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 0, 0));

    private void RefreshUpdateMenu()
    {
        bool idle = !_engine.IsRunning && !_updateBusy && !_keyCapture.IsCapturing && !InputBlocked;
        MiUpdate.IsEnabled = MiUpdateMirror.IsEnabled = MiRestoreDefaults.IsEnabled = idle;
    }

    private void OnLoadedForUpdates()
    {
        if (ReportPreviousUpdateFailure()) return;
        if (_settings.AutoCheckUpdate && Environment.GetEnvironmentVariable("NINEFLOW_SMOKE") != "1") _ = AutoCheckForUpdatesAsync();
    }

    /// <summary>上次更新进程失败会留下日志：启动时提示一次并保留记录。</summary>
    private bool ReportPreviousUpdateFailure()
    {
        string logPath = Path.Combine(UpdateInstaller.WorkDirectory, "apply-update.log");
        if (!File.Exists(logPath)) return false;

        try
        {
            File.Move(logPath, logPath + ".previous", true);
        }
        catch
        {
            // 归档失败不影响提示
        }

        SetStatus("status.previousUpdateFailed", "OrangeBrush");
        return true;
    }

    private async Task AutoCheckForUpdatesAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), _lifetime.Token);
            if (!_settings.AutoCheckUpdate || InputBlocked || _updateBusy || _engine.IsRunning || _keyCapture.IsCapturing) return;
            await CheckForUpdatesAsync(manual: false);
        }
        catch
        {
            // 自动检查失败不打扰
        }
    }

    private void CheckUpdate_Click(object sender, RoutedEventArgs e) => _ = CheckForUpdatesAsync(manual: true);

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateBusy || InputBlocked || _engine.IsRunning || _keyCapture.IsCapturing) return;

        _updateBusy = true;
        RefreshUpdateMenu();
        DiagnosticLog.Info("update", (manual ? "手动" : "自动") + "检查更新开始");

        try
        {
            if (manual) SetStatus("status.checkingUpdate", "TextSecondaryBrush");

            UpdateCheckResult result = await UpdateService.CheckAsync(CurrentVersion, cancellationToken: _lifetime.Token);
            if (InputBlocked || _engine.IsRunning || _keyCapture.IsCapturing ||
                (!manual && !_settings.AutoCheckUpdate)) return;

            if (result.Status == UpdateCheckStatus.Failed)
            {
                DiagnosticLog.Warn("update", "检查更新失败：" + (result.Error ?? "未知原因"));
                if (manual) SetStatus("status.updateCheckFailed", "OrangeBrush", result.Error ?? string.Empty);
                return;
            }

            if (result.Status == UpdateCheckStatus.UpToDate || result.Release is not { } release)
            {
                DiagnosticLog.Info("update", $"已是最新版（{VersionText(result.CurrentVersion)}）");
                if (manual) SetStatus("status.upToDate", "GreenBrush", VersionText(result.CurrentVersion));
                return;
            }

            DiagnosticLog.Info("update", $"发现新版本 {VersionText(release.Version)}（当前 {VersionText(result.CurrentVersion)}）");

            string text = UiText.T(
                "dialog.update.text",
                VersionText(result.CurrentVersion),
                VersionText(release.Version),
                FormatSize(release.Size));

            _installing = true;
            ApplyInstallState(true);
            MessageBoxResult answer = System.Windows.MessageBox.Show(
                this,
                text,
                UiText.T("dialog.update.title"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Information,
                MessageBoxResult.Yes);

            if (answer != MessageBoxResult.Yes)
            {
                SetStatus("status.updateAvailable", "AccentBrush",
                    VersionText(release.Version), VersionText(result.CurrentVersion));
                return;
            }

            await DownloadAndApplyAsync(release);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Warn("update", "检查更新异常：" + ex.Message);
            if (manual) SetStatus("status.updateCheckFailed", "OrangeBrush", ex.Message);
        }
        finally
        {
            _installing = false;
            _updateBusy = false;
            if (!_closing)
            {
                ApplyInstallState(false);
                RefreshUpdateMenu();
            }
        }
    }

    private void ApplyInstallState(bool installing)
    {
        if (!installing && _engine.IsRunning) return;
        BtnStart.IsEnabled = BtnReset.IsEnabled = MiSave.IsEnabled = MiLoad.IsEnabled = !installing;
        TxtHotkeyOn.IsEnabled = TxtHotkeyOff.IsEnabled = TxtHotkeyReset.IsEnabled = !installing;
        TxtSkipKey.IsEnabled = TxtSkipCount.IsEnabled = !installing;
        RowsScroll.IsEnabled = !installing;
        BtnAddSlot.IsEnabled = !installing && Rows.Count < AppDefaults.MaxSlots;
    }

    private void UpdateMirror_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.IsRunning || _updateBusy) return;

        var dialog = new UpdateMirrorDialog(_settings.UpdateMirror) { Owner = this };
        _modal = true;
        try { if (dialog.ShowDialog() != true) return; }
        finally { _modal = false; }
        var previous = _settings.UpdateMirror;

        _settings.UpdateMirror = dialog.MirrorTemplate;
        if (!_store.SaveOptions(_settings, out string error))
        {
            _settings.UpdateMirror = previous;
            SetStatus("status.saveFailed", "RedBrush", error);
            return;
        }

        string description = string.IsNullOrEmpty(_settings.UpdateMirror)
            ? "GitHub 直连"
            : _settings.UpdateMirror;
        DiagnosticLog.Info("update", "更新下载镜像已保存");
        SetStatus("status.mirrorSaved", "GreenBrush", description);
    }

    private async Task DownloadAndApplyAsync(UpdateRelease release)
    {
        string downloadedPath = Path.Combine(UpdateInstaller.WorkDirectory, Guid.NewGuid().ToString("N"), "candidate.exe");

        var progress = new Progress<UpdateDownloadProgress>(update =>
        {
            if (_closing) return;
            string statusKey = update.Source == UpdateDownloadSource.Mirror
                ? "status.downloadingMirror"
                : "status.downloading";
            SetStatus(statusKey, "AccentBrush", VersionText(release.Version), update.Percent);
        });

        try
        {
            UpdateDownloadResult result = await UpdateService.DownloadAsync(
                release,
                downloadedPath,
                progress,
                cancellationToken: _lifetime.Token,
                mirrorTemplate: _settings.UpdateMirror);

            if (result.MirrorError != null)
            {
                DiagnosticLog.Warn("update", "镜像不可用，已回退 GitHub：" + result.MirrorError);
            }

            DiagnosticLog.Info("update", result.Source == UpdateDownloadSource.Mirror
                ? "更新包来自镜像，完整性校验通过"
                : "更新包来自 GitHub，完整性校验通过");
        }
        catch (Exception ex)
        {
            if (_closing) return;
            DiagnosticLog.Error("update", "更新包下载失败：" + ex.Message);
            ShowUpdateFailure(ex.Message);
            return;
        }

        DiagnosticLog.Info("update", $"更新包下载完成：{downloadedPath}");
        SetStatus("status.updateReady", "GreenBrush");

        string exePath = Environment.ProcessPath
                         ?? Process.GetCurrentProcess().MainModule?.FileName
                         ?? string.Empty;

        if (_closing || _engine.IsRunning || _activeRunId != 0) return;
        if (!TrySyncValidDraft()) { ShowUpdateFailure("请先修正设置并保存。"); return; }
        if (!_store.SaveConfig(_settings, out string saveError)) { ShowUpdateFailure(saveError); return; }
        if (!UpdateInstaller.TryStart(exePath, downloadedPath, release, out string error))
        {
            DiagnosticLog.Error("update", "更新进程启动失败：" + error);
            ShowUpdateFailure(error);
            return;
        }

        DiagnosticLog.Info("update", "更新进程已启动，主程序退出等待重启");
        _handoffStarted = true;
        _exiting = true;
        Close();
    }

    private void ShowUpdateFailure(string message)
    {
        SetStatus("status.updateFailed", "RedBrush", message);
        System.Windows.MessageBox.Show(
            this,
            UiText.T("dialog.updateFailed.text", message),
            UiText.T("dialog.updateFailed.title"),
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private static string VersionText(Version version) =>
        string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", version.Major, version.Minor, version.Build);

    private static string FormatSize(long bytes) =>
        bytes <= 0
            ? UiText.T("update.sizeUnknown")
            : UiText.T("update.size", (bytes / 1024.0 / 1024.0).ToString("0.0", CultureInfo.InvariantCulture));
}
