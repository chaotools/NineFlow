using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NineFlow.Core;
using WinForms = System.Windows.Forms;
using WpfTextBox = System.Windows.Controls.TextBox;
using MenuItem = System.Windows.Controls.MenuItem;

namespace NineFlow.Wpf;

/// <summary>
/// 主窗口：Grid 行列 + 数据绑定，业务判断全部下沉到 NineFlow.Core。
/// </summary>
public partial class MainWindow : Window
{
    private const int HotkeyStartId = 0x4E46;
    private const int HotkeyStopId = 0x4E47;
    private const int HotkeyResetId = 0x4E48;

    private readonly SettingsStore _store;
    private readonly ClickEngine _engine;
    private readonly KeyCapture _keyCapture;
    private readonly EventWaitHandle? _showEvent;
    private readonly RunCoordinator _runCoordinator;
    private readonly int _processId = Environment.ProcessId;

    private AppSettings _settings;
    private HotkeyRegistry? _hotkeys;
    private WinForms.NotifyIcon? _tray;
    private DispatcherTimer? _targetTimer;
    private IntPtr _windowHandle;
    private IntPtr _targetWindow;
    private string _targetTitle = string.Empty;
    private IntPtr _lockedTargetWindow;
    private int _lockedTargetProcessId;
    private IntPtr _lockedLayout;
    private string _lockedTargetTitle = string.Empty;

    private volatile bool _closing;
    private bool _exiting;
    private bool _exitPending;
    private bool _handoffStarted;
    private bool _endingSession;
    private bool _modal;
    private bool _structuralEdit;
    private bool InputBlocked => _closing || _exitPending || _modal || _installing;
    private bool _rebuilding;
    private bool _suppressOption;
    private bool _updateBusy;
    private bool _balloonShown;
    private bool _hotkeyProblemShown;
    private int _captureIndex = -1;
    private string _captureBackup = string.Empty;
    private WpfTextBox? _footerCaptureBox;
    private string _footerCaptureBackup = string.Empty;
    private int _statusQueued;
    private long _lastPaint;
    private int _activeRunId;

    public ObservableCollection<SlotRowVm> Rows { get; } = new();

    public MainWindow(EventWaitHandle? showEvent)
    {
        _showEvent = showEvent;
        InitializeComponent();
        DataContext = this;
        TxtHotkeyOn.ToolTip = UiText.T("tooltip.hotkeyStart");
        TxtHotkeyOff.ToolTip = UiText.T("tooltip.hotkeyStop");
        TxtHotkeyReset.ToolTip = UiText.T("tooltip.hotkeyReset");
        TxtSkipKey.TextChanged += (_, _) => { UpdateAutoSkipLabel(); RefreshSummary(); };
        TxtSkipKey.ToolTip = UiText.T("tooltip.skipKey");
        TxtSkipCount.ToolTip = UiText.T("tooltip.skipCount");
        BtnReset.ToolTip = UiText.T("tooltip.reset");
        MiRestoreDefaults.ToolTip = UiText.T("tooltip.restoreDefaults");

        // 列表出现滚动条时，列头要让出同样宽度，否则列会和行错开
        RowsScroll.ScrollChanged += (_, _) => SyncListGutter();
        SizeChanged += (_, _) => SyncListGutter();

        _store = new SettingsStore(SettingsStore.DefaultIniPath(AppContext.BaseDirectory));
        _settings = _store.Load();
        string startupError = string.Empty;

        // 诊断日志按配置开关；开启后从这里开始记录（含启动信息）
        ApplyDiagnostics(_settings.Diagnostics);
        DiagnosticLog.Info("app", _store.Exists ? "启动，配置已存在" : "启动，无现有配置");

        if (!_store.Exists) _store.SaveConfig(_settings, out startupError);

        // 首次运行静默创建桌面快捷方式；成功才写标记，失败的话下次启动会再试一次
        bool shortcutCreated = false;
        if (_store.CanSave && Environment.GetEnvironmentVariable("NINEFLOW_SMOKE") != "1" && !_settings.ShortcutCreated && Environment.ProcessPath is { Length: > 0 } exePath)
        {
            shortcutCreated = DesktopShortcut.TryCreate(exePath);
            if (shortcutCreated)
            {
                _settings.ShortcutCreated = true;
                _store.SaveConfig(_settings, out startupError);
            }
        }

        // Windows 关机 / 注销时直接退出并落盘，而不是藏进托盘被系统强杀
        // 全限定：UseWPF + UseWindowsForms 双开时，裸 Application 与 WinForms 歧义（CS0104）
        System.Windows.Application.Current.SessionEnding += (_, _) => _endingSession = _exiting = true;

        _runCoordinator = new RunCoordinator(PersistProgress);
        _engine = new ClickEngine(new KeySender()) { PrepareSendTarget = RestoreTargetFocus, ValidateBeforeSend = ValidateLockedTarget,
            ModifiersHeld = WindowsDesktop.ModifierDown,
            MouseTargetValid = () => WindowsDesktop.CursorBelongsTo(_lockedTargetProcessId) };
        _engine.ProgressChanged += HandleEngineProgressChanged;
        _engine.Stopped += HandleEngineStopped;

        _keyCapture = new KeyCapture();
        Deactivated += (_, _) => CancelKeyCapture(true);
        _keyCapture.Finished += (generation, text, reason) =>
        {
            if (text != null) HandleKeyCaptured(generation, text);
            else HandleKeyCaptureCancelled(generation, reason);
        };

        BtnStart.Click += (_, _) =>
        {
            if (_engine.IsRunning) StopClicking();
            else StartClicking();
        };
        BtnReset.Click += (_, _) => ResetProgress();

        SetupTray();
        ApplySettings(_settings);
        SetRunningState(false);
        SetupTargetTracking();
        RenderProgress(_settings.Slots);
        RefreshSummary();
        Topmost = _settings.TopMost;

        Loaded += (_, _) => OnLoadedForUpdates();

        if (_settings.Notes.Count > 0)
        {
            SetStatus("note.read", "OrangeBrush", UnwrapNote(_settings.Notes[0]));
        }
        else if (startupError.Length > 0) SetStatus("status.saveFailed", "RedBrush", startupError);
        else if (shortcutCreated)
        {
            SetStatus("status.shortcutCreated", "GreenBrush");
        }
        else
        {
            SetIdleStatus("TextPrimaryBrush");
        }
    }

    // ---------------------------------------------------------------- 窗口生命周期

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _windowHandle = new WindowInteropHelper(this).Handle;
        _hotkeys = new HotkeyRegistry(_windowHandle);

        if (HwndSource.FromHwnd(_windowHandle) is { } source)
        {
            source.AddHook(HwndHook);
        }

        ShowHotkeyProblem(RegisterHotkeys(), "status.hotkeyProblem");
        StartShowListener();
    }

    private IntPtr HwndHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_hotkeys != null && _hotkeys.TryHandleMessage(message, wParam))
        {
            handled = true;
        }

        return IntPtr.Zero;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;

        // 关闭按钮 = 收进托盘：只有托盘菜单的「退出」才真正结束
        if (!_exiting && _settings.CloseToTray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        CancelKeyCapture(restoreValue: true);
        if (_activeRunId != 0)
        {
            var result = _engine.Stop();
            if (result == null && !_endingSession)
            {
                e.Cancel = _exitPending = true;
                SetStatus("status.stopping", "OrangeBrush", HotkeyOffText);
                return;
            }
            if (result != null) CompleteRun(result, exiting: true);
            else _settings.MergeProgress(_engine.Snapshot());
        }

        if (!TrySyncValidDraft() && !_endingSession)
        {
            if (!Confirm("当前输入有误。放弃无效编辑并退出？"))
            {
                e.Cancel = true;
                SetRunningState(false);
                RenderProgress(_settings.Slots);
                _exiting = false;
                return;
            }
        }
        if (!_handoffStarted && !_store.SaveConfig(_settings, out string saveError) && !_endingSession)
        {
            SetStatus("status.saveFailed", "RedBrush", saveError);
            if (!Confirm("保存失败，仍然退出？\n" + saveError))
            {
                e.Cancel = true;
                SetRunningState(false);
                RenderProgress(_settings.Slots);
                _exiting = false;
                return;
            }
        }
        _closing = true;
        _lifetime.Cancel();
        _targetTimer?.Stop();
        ClearTargetLock();

        _hotkeys?.Dispose();
        _hotkeys = null;

        if (HwndSource.FromHwnd(_windowHandle) is { } source)
        {
            source.RemoveHook(HwndHook);
        }

        _keyCapture.Dispose();
        if (!_engine.IsRunning) _engine.Dispose();

        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
    }

    private void StartShowListener()
    {
        if (_showEvent == null) return;

        var thread = new Thread(() =>
        {
            while (!_closing)
            {
                try
                {
                    if (!_showEvent.WaitOne(300)) continue;
                }
                catch
                {
                    return;
                }

                try
                {
                    Dispatcher.BeginInvoke(new Action(ShowFromTray));
                }
                catch (InvalidOperationException)
                {
                    return;
                }
            }
        })
        {
            IsBackground = true,
            Name = "NineFlow.Wpf.ShowListener",
        };

        thread.Start();
    }

    // ---------------------------------------------------------------- 托盘

    private void SetupTray()
    {
        _tray = new WinForms.NotifyIcon
        {
            Icon = Assets.AppIcon ?? System.Drawing.SystemIcons.Application,
            Text = UiText.T("tray.tooltip"),
            Visible = true,
            ContextMenuStrip = new WinForms.ContextMenuStrip(),
        };

        _tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
        BuildTrayMenu();
    }

    private void BuildTrayMenu()
    {
        if (_tray?.ContextMenuStrip is not { } menu) return;

        menu.Items.Clear();

        WinForms.ToolStripMenuItem Add(string text, Action action)
        {
            var item = new WinForms.ToolStripMenuItem(text);
            item.Click += (_, _) => Dispatcher.BeginInvoke(action);
            menu.Items.Add(item);
            return item;
        }

        Add(UiText.T("tray.show"), ShowFromTray);
        Add(UiText.T("tray.start"), StartClicking);
        Add(UiText.T("tray.stop"), StopClicking);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        Add(UiText.T("tray.exit"), ExitApplication);
    }

    private void UpdateTrayTexts()
    {
        if (_tray == null) return;

        _tray.Text = _engine.IsRunning ? UiText.T("tray.tooltipRunning") : UiText.T("tray.tooltip");
        BuildTrayMenu();
    }

    private void HideToTray()
    {
        // 录键的钩子会吞掉全部键盘输入，窗口一藏就看不见提示，先收掉再隐藏
        CancelKeyCapture(restoreValue: true);

        Hide();

        if (!_balloonShown && _tray != null)
        {
            _balloonShown = true;
            try
            {
                _tray.ShowBalloonTip(
                    4000,
                    UiText.T("tray.balloon.title"),
                    UiText.T("tray.balloon.text", HotkeyOnText, HotkeyOffText),
                    WinForms.ToolTipIcon.Info);
            }
            catch
            {
                // 托盘气泡不可用时忽略
            }
        }
    }

    private void ShowFromTray()
    {
        if (_closing) return;

        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;

        // 从后台唤到前台：临时置顶，Activate 后再恢复——先恢复再激活会被前台锁拦下。
        // 不要动 ShowInTaskbar：WPF 切它会把 Win32 窗口句柄整个重建，
        // 全局热键和 HwndSource 消息钩子都会失效（Hide() 本身就不占任务栏）
        bool previousTopMost = Topmost;
        Topmost = true;
        Activate();
        if (!_settings.TopMost) Topmost = previousTopMost;

        RefreshSummary();
    }

    private void ExitApplication()
    {
        _exiting = true;
        Close();
    }

    // ---------------------------------------------------------------- 设置读写

    private string HotkeyOnText => NonEmptyOr(TxtHotkeyOn.Text, AppDefaults.HotkeyOn);

    private string HotkeyOffText => NonEmptyOr(TxtHotkeyOff.Text, AppDefaults.HotkeyOff);

    private string HotkeyResetText => NonEmptyOr(TxtHotkeyReset.Text, AppDefaults.HotkeyReset);

    private static string NonEmptyOr(string? text, string fallback) =>
        string.IsNullOrWhiteSpace(text) ? fallback : text.Trim();

    private void ApplySettings(AppSettings settings)
    {
        while (settings.Slots.Count < AppDefaults.MinSlots)
        {
            settings.Slots.Add(AppDefaults.CreateBlankSlot(settings.Slots.Count + 1));
        }

        RebuildRows(settings.Slots);

        TxtHotkeyOn.Text = settings.HotkeyOn;
        TxtHotkeyOff.Text = settings.HotkeyOff;
        TxtHotkeyReset.Text = settings.HotkeyReset;
        TxtSkipKey.Text = settings.SkipKey;
        TxtSkipCount.Text = settings.SkipCount ?? string.Empty;

        _suppressOption = true;
        MiBeep.IsChecked = settings.Beep;
        MiCloseToTray.IsChecked = settings.CloseToTray;
        MiTopMost.IsChecked = settings.TopMost;
        MiAutoUpdate.IsChecked = settings.AutoCheckUpdate;
        MiDiagnostics.IsChecked = settings.Diagnostics;
        _suppressOption = false;

        UpdateAutoSkipLabel();
        RefreshSummary();
    }

    private void RebuildRows(IReadOnlyList<SlotState> slots)
    {
        CancelKeyCapture(restoreValue: true);

        _rebuilding = true;

        foreach (SlotRowVm old in Rows) old.PropertyChanged -= OnRowChanged;
        Rows.Clear();

        for (int i = 0; i < slots.Count; i++)
        {
            SlotState slot = slots[i];
            var vm = new SlotRowVm
            {
                Index = i + 1,
                Enabled = slot.Enabled,
                Key = slot.Key,
                IntervalText = FormatInterval(slot.Interval),
                CountText = slot.MaxCount.ToString(CultureInfo.InvariantCulture),
                ProgressText = string.Empty,
            };
            vm.PropertyChanged += OnRowChanged;
            Rows.Add(vm);
        }

        _rebuilding = false;

        UpdateAddRemoveButtons();
        RefreshSummary();
        UpdateAutoSkipLabel();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_rebuilding || e.PropertyName is not (nameof(SlotRowVm.Enabled) or nameof(SlotRowVm.Key)
            or nameof(SlotRowVm.IntervalText) or nameof(SlotRowVm.CountText))) return;

        RenderProgress(ReadSlotsFromUi());
        RefreshSummary();
        UpdateAutoSkipLabel();
    }

    private List<SlotState> ReadSlotsFromUi(List<string> errors, bool validate)
    {
        var inputs = new List<SlotInput>(Rows.Count);

        for (int i = 0; i < Rows.Count; i++)
        {
            SlotRowVm row = Rows[i];
            SlotState previous = i < _settings.Slots.Count
                ? _settings.Slots[i]
                : new SlotState { Index = i + 1 };

            inputs.Add(new SlotInput(
                i + 1,
                row.Enabled,
                row.Key,
                row.IntervalText,
                row.CountText,
                previous.Done,
                previous.RunCount));
        }

        var problems = new List<UiProblem>();
        List<SlotState> slots = SlotInputParser.ParseAll(inputs, validate, problems);

        foreach (UiProblem problem in problems) errors.Add(problem.Text);
        return slots;
    }

    private List<SlotState> ReadSlotsFromUi() => ReadSlotsFromUi(new List<string>(), validate: false);

    private void SyncSettingsFromUi()
    {
        _settings.Slots = ReadSlotsFromUi();
        _settings.HotkeyOn = TxtHotkeyOn.Text.Trim();
        _settings.HotkeyOff = TxtHotkeyOff.Text.Trim();
        _settings.HotkeyReset = TxtHotkeyReset.Text.Trim();
        _settings.SkipKey = TxtSkipKey.Text.Trim();
        _settings.SkipCount = TxtSkipCount.Text.Trim();
        _settings.Beep = MiBeep.IsChecked;
        _settings.CloseToTray = MiCloseToTray.IsChecked;
        _settings.TopMost = MiTopMost.IsChecked;
        _settings.AutoCheckUpdate = MiAutoUpdate.IsChecked;
        _settings.Diagnostics = MiDiagnostics.IsChecked;
    }

    private bool Confirm(string message)
    {
        _modal = true;
        try
        {
            return System.Windows.MessageBox.Show(this, message, UiText.T("dialog.title"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
        finally { _modal = false; }
    }

    private bool TrySyncValidDraft()
    {
        var errors = new List<string>();
        var slots = ReadSlotsFromUi(errors, true);
        if (errors.Count != 0 || !ValidateFooter(out _) ||
            slots.Any(s => s.IsActive && !SendSpec.TryParse(s.Key, out _, out _))) return false;
        SyncSettingsFromUi();
        return true;
    }

    private bool PrepareEdit()
    {
        if (InputBlocked || _engine.IsRunning || !SettlePendingEngineRun()) return false;
        CancelKeyCapture(true);
        if (TrySyncValidDraft()) return true;
        SetStatus("status.error", "RedBrush", "请先修正按键、次数、间隔或页脚设置。");
        return false;
    }

    // ---------------------------------------------------------------- 按钮动作

    private void SaveConfig_Click(object sender, RoutedEventArgs e) => SaveConfig();

    private void SaveConfig()
    {
        CancelKeyCapture(restoreValue: true);

        var errors = new List<string>();
        if (InputBlocked || !SettlePendingEngineRun()) return;
        var draft = ReadSlotsFromUi(errors, validate: true);
        if (ReportValidationErrors(errors) || !CommitDraft(draft)) return;
        SetStatus("status.saved", "GreenBrush", _store.Path);

        RenderProgress(_settings.Slots);
        RefreshSummary();
        UpdateAutoSkipLabel();
    }

    private void LoadConfig_Click(object sender, RoutedEventArgs e) => LoadConfig();

    private void LoadConfig()
    {
        CancelKeyCapture(restoreValue: true);

        if (!_store.Exists)
        {
            SetStatus("status.noConfig", "OrangeBrush");
            Beep(beepOn: true);
            return;
        }

        if (InputBlocked || !SettlePendingEngineRun()) return;
        var loaded = _store.Load();
        if (!_store.CanSave)
        {
            SetStatus("note.read", "RedBrush", UnwrapNote(loaded.Notes[0]));
            return;
        }
        _settings = loaded;
        _structuralEdit = false;
        ApplyDiagnostics(_settings.Diagnostics);
        ApplySettings(_settings);
        List<string> hotkeyProblems = RegisterHotkeys();
        RenderProgress(_settings.Slots);
        Topmost = _settings.TopMost;

        if (hotkeyProblems.Count > 0) ShowHotkeyProblem(hotkeyProblems, "status.loadedHotkeyProblem");
        else if (_settings.Notes.Count > 0) SetStatus("note.read", "OrangeBrush", UnwrapNote(_settings.Notes[0]));
        else SetStatus("status.loaded", "GreenBrush");
    }

    private void RestoreDefaults_Click(object sender, RoutedEventArgs e)
    {
        // 先显式关掉菜单再弹模态确认框：菜单的自动关闭可能被模态消息循环吞掉，留下僵尸弹层
        ActionMenu.IsOpen = false;
        RestoreDefaults();
    }

    private void RestoreDefaults()
    {
        if (InputBlocked || _engine.IsRunning || _updateBusy || !SettlePendingEngineRun()) return;

        CancelKeyCapture(restoreValue: true);

        _modal = true;
        var answer = System.Windows.MessageBox.Show(
                this,
                UiText.T("dialog.restoreDefaults.text"),
                UiText.T("dialog.restoreDefaults.title"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
        _modal = false;
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        AppSettings defaults = _settings.CreateDefaultCopy();
        if (!_store.SaveConfig(defaults, out string error))
        {
            SetStatus("status.saveFailed", "RedBrush", error);
            return;
        }

        _settings = defaults;
        _structuralEdit = false;
        ApplySettings(_settings);
        List<string> hotkeyProblems = RegisterHotkeys();
        Topmost = _settings.TopMost;
        ApplyDiagnostics(_settings.Diagnostics);
        RenderProgress(_settings.Slots);
        RefreshSummary();
        UpdateAutoSkipLabel();
        SetRunningState(false);

        if (hotkeyProblems.Count > 0) ShowHotkeyProblem(hotkeyProblems, "status.defaultsRestoredHotkeyProblem");
        else SetStatus("status.defaultsRestored", "GreenBrush");
    }

    private void BtnMenu_Click(object sender, RoutedEventArgs e)
    {
        CancelKeyCapture(restoreValue: true);
        ActionMenu.PlacementTarget = sender as FrameworkElement ?? BtnMenu;

        // 按钮在窗口右下角：菜单向上弹出并右对齐按钮，避免溢出窗口边界
        ActionMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        ActionMenu.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        ActionMenu.HorizontalOffset = BtnMenu.ActualWidth - ActionMenu.DesiredSize.Width - 8;
        ActionMenu.VerticalOffset = -4;
        ActionMenu.IsOpen = true;
    }

    private void Option_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressOption) return;

        _settings.Beep = MiBeep.IsChecked;
        _settings.CloseToTray = MiCloseToTray.IsChecked;
        _settings.TopMost = MiTopMost.IsChecked;
        _settings.AutoCheckUpdate = MiAutoUpdate.IsChecked;
        _settings.Diagnostics = MiDiagnostics.IsChecked;
        Topmost = _settings.TopMost;
        ApplyDiagnostics(_settings.Diagnostics);
        if (!_store.SaveOptions(_settings, out string error))
        {
            SetStatus("status.saveFailed", "RedBrush", error + "。选项仅在当前会话生效。");
            return;
        }
        if (_settings.Diagnostics && !DiagnosticLog.Current.Enabled)
        {
            SetStatus("status.saveFailed", "RedBrush", "诊断日志不可写");
            return;
        }

        var item = sender as MenuItem;
        string name = item?.Header?.ToString() ?? string.Empty;
        bool on = item?.IsChecked ?? false;
        SetStatus(on ? "status.optionOn" : "status.optionOff", on ? "GreenBrush" : "TextSecondaryBrush", name);
    }

    private void ApplyDiagnostics(bool enabled)
    {
        if (!enabled)
        {
            DiagnosticLog.Current.Disable();
            return;
        }

        try
        {
            DiagnosticLog.Current.Configure(DiagnosticLog.ResolveDirectory(AppContext.BaseDirectory));
            DiagnosticLog.Current.Enable();
        }
        catch
        {
            DiagnosticLog.Current.Disable();
        }
    }

    private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
    {
        string directory;
        try { directory = DiagnosticLog.Current.Directory ?? DiagnosticLog.ResolveDirectory(AppContext.BaseDirectory); }
        catch (Exception ex) { SetStatus("status.logOpenFailed", "RedBrush", ex.Message); return; }
        if (!File.Exists(Path.Combine(directory, DiagnosticLog.FileName)))
        {
            SetStatus("status.logEmpty", "OrangeBrush");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetStatus("status.logOpenFailed", "RedBrush", ex.Message);
        }
    }

    private void AddSlot_Click(object sender, RoutedEventArgs e)
    {
        if (_closing || _engine.IsRunning || Rows.Count >= AppDefaults.MaxSlots) return;

        if (!PrepareEdit()) return;
        _settings.Slots.Add(AppDefaults.CreateBlankSlot(_settings.Slots.Count + 1));
        _settings.ReindexSlots();
        _structuralEdit = true;
        RebuildRows(_settings.Slots);
        RenderProgress(_settings.Slots);
        SetStatus("status.slotAdded", "GreenBrush", Rows.Count);
    }

    private void RemoveRow_Click(object sender, RoutedEventArgs e)
    {
        if (_closing || _engine.IsRunning || Rows.Count <= AppDefaults.MinSlots) return;

        if ((sender as FrameworkElement)?.DataContext is not SlotRowVm row) return;

        int index = Rows.IndexOf(row);
        if (index < 0) return;

        if (!PrepareEdit()) return;
        SlotState slot = _settings.Slots[index];

        if (slot.Done > 0 && !Confirm(UiText.T("dialog.removeSlot.text", slot.Done))) return;

        _settings.Slots.RemoveAt(index);
        _settings.ReindexSlots();
        _structuralEdit = true;
        RebuildRows(_settings.Slots);
        RenderProgress(_settings.Slots);
        SetStatus("status.slotRemoved", "GreenBrush", Rows.Count);
    }

    private void StartClicking()
    {
        DiagnosticLog.Info("run", "用户请求开始");
        if (InputBlocked || _engine.IsRunning || !SettlePendingEngineRun()) return;

        CancelKeyCapture(restoreValue: true);

        var errors = new List<string>();
        List<SlotState> slots = ReadSlotsFromUi(errors, validate: true);
        if (ReportValidationErrors(errors)) return;

        IntPtr sendTarget = WindowsDesktop.ResolveSendTarget(_processId, _windowHandle, _targetWindow);
        bool targetUsable = sendTarget != IntPtr.Zero && !WindowsDesktop.IsMinimized(sendTarget);

        var request = new StartRequest(
            slots,
            StartHotkey: HotkeyOnText,
            StopHotkey: HotkeyOffText,
            SkipKey: TxtSkipKey.Text,
            SkipCount: TxtSkipCount.Text,
            TargetUsable: targetUsable,
            ResetHotkey: HotkeyResetText,
            Layout: WindowsDesktop.LayoutOf(sendTarget));

        StartPlan? plan = StartPlanner.TryCreate(request, out UiProblem? problem);
        if (plan == null)
        {
            Beep(beepOn: true);
            ShowProblem(problem!);
            return;
        }

        if (_structuralEdit && !Confirm("行结构已变化，保存配置并开始？")) return;
        if (plan.SkipCount > 10000 && !Confirm($"本轮需跳过 {plan.SkipCount} 项，预计至少 {plan.SkipCount * 8L / 1000} 秒。继续？")) return;
        if (!CommitDraft(slots)) return;
        if (!WindowsDesktop.IsWindow(sendTarget) || WindowsDesktop.IsMinimized(sendTarget) ||
            WindowsDesktop.GetWindowProcessId(sendTarget) is 0 || WindowsDesktop.IsOwnProcessWindow(sendTarget, _processId))
        {
            SetStatus("status.noTarget", "OrangeBrush", HotkeyOnText);
            return;
        }
        _lockedLayout = request.Layout.GetValueOrDefault();
        LockTarget(sendTarget);

        if (!_engine.Start(plan, out string startError))
        {
            ClearTargetLock();
            Beep(beepOn: true);
            SetStatus("status.error", "RedBrush", startError);
            return;
        }

        _activeRunId = _engine.CurrentRunId;
        SetRunningState(true);
        PlayStartSound();
        RenderProgress(_engine.Snapshot());

        SetStatus("status.running", "GreenBrush", HotkeyOffText);

        RefreshSummary();
    }

    private void ShowProblem(UiProblem problem)
    {
        SetStatus(problem.Key, problem.Severity == UiProblemSeverity.Warning ? "OrangeBrush" : "RedBrush", problem.Args);
    }

    private void StopClicking()
    {
        if (_closing) return;

        if (!_engine.IsRunning) return;

        DiagnosticLog.Info("run", "用户请求停止");

        EngineStopResult? result = _engine.Stop();

        if (result == null)
        {
            SetStatus("status.stopping", "OrangeBrush", HotkeyOffText);
            UpdateTrayTexts();
            return;
        }

        CompleteRun(result);
    }

    private void ResetProgress()
    {
        if (InputBlocked) return;

        CancelKeyCapture(restoreValue: true);

        if (_engine.IsRunning)
        {
            SetStatus("status.resetWhileRunning", "OrangeBrush", HotkeyOffText);
            return;
        }

        if (!PrepareEdit()) return;
        if (_structuralEdit && !Confirm("行结构已变化，保存配置并重置进度？")) return;
        foreach (SlotState slot in _settings.Slots)
        {
            slot.Done = 0;
            slot.RunCount = 0;
        }

        int skipPrefix = ReadSkipPrefix();
        string? saveError = PersistProgress(_settings.Slots);
        RenderProgress(_settings.Slots);
        SetRunningState(false);
        SetStatus(skipPrefix > 0 ? "status.resetWithPrefix" : "status.reset", "GreenBrush", skipPrefix);
        if (saveError != null) SetStatus("status.progressSaveFailed", "RedBrush", saveError);
        RefreshSummary();
        UpdateAutoSkipLabel();
    }

    // ---------------------------------------------------------------- 热键

    private bool ValidateFooter(out string error)
    {
        if (!ParseBindings(out _, out error)) return false;
        if (TxtSkipCount.Text.Trim().Length > 0 && !int.TryParse(TxtSkipCount.Text,
            NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            error = UiText.T("status.badSkipCount", TxtSkipCount.Text);
            return false;
        }
        return string.IsNullOrWhiteSpace(TxtSkipKey.Text) || SendSpec.TryParse(TxtSkipKey.Text, out _, out error);
    }

    private bool ParseBindings(out List<(int, HotkeyDef, Action)> bindings, out string error)
    {
        bindings = new();
        error = string.Empty;
        var keys = new HashSet<(uint, uint)>();
        foreach (var item in new (int Id, string Text, Action Handler)[]
        {
            (HotkeyStartId, TxtHotkeyOn.Text, StartClicking),
            (HotkeyStopId, TxtHotkeyOff.Text, StopClicking),
            (HotkeyResetId, TxtHotkeyReset.Text, ResetProgress)
        })
        {
            if (!HotkeyDef.TryParse(item.Text, out var key, out error)) return false;
            if (!keys.Add((key!.VirtualKey, key.Modifiers)))
            {
                error = "快捷键重复：" + key.Display;
                return false;
            }
            bindings.Add((item.Id, key, item.Handler));
        }
        return true;
    }

    private List<string> RegisterHotkeys()
    {
        if (_hotkeys == null) return new();
        if (ParseBindings(out var bindings, out string error) && _hotkeys.TryReplaceGroup(bindings, out error))
            return new();
        return new() { error, "当前停止热键：" + (_hotkeys.ActiveKey(HotkeyStopId) ?? "未注册") };
    }

    private bool CommitDraft(List<SlotState> slots)
    {
        if (ClickSession.ResolveSkipCount(slots, ReadSkipPrefix()) > 0 && string.IsNullOrWhiteSpace(TxtSkipKey.Text))
        {
            SetStatus("status.skipMissing", "OrangeBrush");
            return false;
        }
        if (!ValidateFooter(out string error) || slots.Any(s => s.IsActive && !SendSpec.TryParse(s.Key, out _, out _)))
        {
            SetStatus("status.error", "RedBrush", error.Length > 0 ? error : "按键无效");
            return false;
        }
        var problems = RegisterHotkeys();
        if (problems.Count > 0)
        {
            ShowHotkeyProblem(problems, "status.hotkeyProblem");
            return false;
        }
        SyncSettingsFromUi();
        if (!_store.SaveConfig(_settings, out error))
        {
            SetStatus("status.saveFailed", "RedBrush", error + "。热键已在当前会话生效。");
            return false;
        }
        _structuralEdit = false;
        return true;
    }

    private void ShowHotkeyProblem(IReadOnlyList<string> problems, string statusKey)
    {
        if (problems.Count == 0) return;

        string summary = string.Join("；", problems);
        DiagnosticLog.Warn("hotkey", "热键问题：" + summary);
        SetStatus(statusKey, "RedBrush", summary);

        if (_hotkeyProblemShown) return;
        _hotkeyProblemShown = true;

        try
        {
            _tray?.ShowBalloonTip(6000, UiText.T("hotkey.problemTitle"), summary, WinForms.ToolTipIcon.Warning);
        }
        catch
        {
            // 状态栏已经写明原因
        }
    }

    // ---------------------------------------------------------------- 按键捕获

    private void KeyBorder_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SlotRowVm row) return;
        BeginKeyCapture(Rows.IndexOf(row));
    }

    private void FooterKeyBox_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is WpfTextBox box) BeginFooterKeyCapture(box);
    }

    private void BeginFooterKeyCapture(WpfTextBox box)
    {
        if (InputBlocked || _engine.IsRunning || !box.IsEnabled) return;

        CancelKeyCapture(restoreValue: true);

        if (!_keyCapture.Start())
        {
            SetStatus("status.captureFailed", "OrangeBrush", UiText.T("capture.failed"));
            return;
        }

        _footerCaptureBox = box;
        _footerCaptureBackup = box.Text;
        box.IsReadOnly = true;
        box.Focus();

        RefreshUpdateMenu();
        SetStatus("status.capturing", "OrangeBrush");
    }

    private void BeginKeyCapture(int index)
    {
        if (InputBlocked || _engine.IsRunning || index < 0 || index >= Rows.Count) return;

        CancelKeyCapture(restoreValue: true);

        if (!_keyCapture.Start())
        {
            SetStatus("status.captureFailed", "OrangeBrush", UiText.T("capture.failed"));
            return;
        }

        _captureIndex = index;
        _captureBackup = Rows[index].Key;

        RefreshUpdateMenu();

        Rows[index].Capturing = true;

        SetStatus("status.capturing", "OrangeBrush");
    }

    private void EndKeyCapture(bool restoreValue)
    {
        if (_captureIndex < 0) return;

        if (_captureIndex >= Rows.Count)
        {
            _captureIndex = -1;
            _captureBackup = string.Empty;
            RefreshUpdateMenu();
            return;
        }

        SlotRowVm row = Rows[_captureIndex];
        row.Capturing = false;
        if (restoreValue) row.Key = _captureBackup;

        _captureIndex = -1;
        _captureBackup = string.Empty;
        RefreshUpdateMenu();
    }

    private void EndFooterKeyCapture(bool restoreValue)
    {
        if (_footerCaptureBox == null) return;

        WpfTextBox box = _footerCaptureBox;
        box.IsReadOnly = false;
        if (restoreValue) box.Text = _footerCaptureBackup;

        _footerCaptureBox = null;
        _footerCaptureBackup = string.Empty;
        RefreshUpdateMenu();
    }

    private void CancelKeyCapture(bool restoreValue)
    {
        _keyCapture.Stop();
        EndKeyCapture(restoreValue);
        EndFooterKeyCapture(restoreValue);
    }

    private void HandleKeyCaptured(int generation, string text)
    {
        if (_closing) return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_closing || generation != _keyCapture.Generation) return;
            if (_footerCaptureBox != null)
            {
                WpfTextBox box = _footerCaptureBox;
                EndFooterKeyCapture(restoreValue: false);
                Keyboard.ClearFocus();

                if (box == TxtSkipKey)
                {
                    if (SendSpec.TryParse(text, out _, out string skipError))
                    {
                        box.Text = text;
                        SetStatus("status.keyCaptured", "GreenBrush", text);
                    }
                    else
                    {
                        SetStatus("status.skipInvalid", "RedBrush", text, skipError);
                    }
                    return;
                }

                string label = box == TxtHotkeyOn
                    ? UiText.T("label.start")
                    : box == TxtHotkeyOff
                        ? UiText.T("label.stop")
                        : UiText.T("label.reset");
                if (HotkeyDef.TryParse(text, out _, out string hotkeyError))
                {
                    box.Text = text;
                    SetStatus("status.keyCaptured", "GreenBrush", text);
                }
                else
                {
                    SetStatus("hotkey.invalid", "RedBrush", label, text, hotkeyError);
                }
                return;
            }

            int index = _captureIndex;
            EndKeyCapture(restoreValue: false);

            if (index < 0 || index >= Rows.Count) return;

            if (!SendSpec.TryParse(text, out _, out string reason)) { SetStatus("status.captureFailed", "RedBrush", reason); return; }
            Rows[index].Key = text;
            SetStatus("status.keyCaptured", "GreenBrush", text);
        }));
    }

    private void HandleKeyCaptureCancelled(int generation, string? reason)
    {
        if (_closing) return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_closing || generation != _keyCapture.Generation) return;
            EndKeyCapture(restoreValue: true);
            EndFooterKeyCapture(restoreValue: true);
            Keyboard.ClearFocus();

            if (reason != null) SetStatus("status.captureFailed", "OrangeBrush", reason);
            else SetIdleStatus("TextPrimaryBrush");
        }));
    }

    // ---------------------------------------------------------------- 引擎回调

    private void HandleEngineProgressChanged()
    {
        int runId = _engine.CurrentRunId;
        if (_closing) return;
        if (Environment.TickCount64 - Interlocked.Read(ref _lastPaint) < 33) return;
        if (Interlocked.Exchange(ref _statusQueued, 1) == 1) return;

        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref _statusQueued, 0);
                if (_closing || _activeRunId != runId) return;
                Interlocked.Exchange(ref _lastPaint, Environment.TickCount64);
                RenderProgress(_engine.Snapshot());
            }));
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _statusQueued, 0);
        }
    }

    private void HandleEngineStopped(EngineStopResult result)
    {
        if (_closing) return;

        try
        {
            Dispatcher.BeginInvoke(new Action(() => CompleteRun(result)));
        }
        catch (InvalidOperationException)
        {
            // 窗口已销毁
        }
    }

    private bool CompleteRun(EngineStopResult result, bool exiting = false)
    {
        if (_closing || _activeRunId == 0 || result.RunId != _activeRunId) return false;
        int id = _activeRunId;
        _activeRunId = 0;
        ClearTargetLock();
        _mergeOnly = exiting;
        RunOutcome? outcome;
        try { outcome = _runCoordinator.Complete(result, id, HotkeyOnText); }
        finally { _mergeOnly = false; }
        if (outcome == null) return false;
        if (!exiting)
        {
            SetRunningState(false);
            ApplyRunOutcome(outcome);
            if (_exitPending)
            {
                _exitPending = false;
                ExitApplication();
            }
        }
        return outcome.Kind != RunEndKind.Error && outcome.ProgressSaveError == null;
    }

    private bool SettlePendingEngineRun() => _activeRunId == 0 ||
        (_engine.TerminalResult is { } pending && CompleteRun(pending) && !InputBlocked && !_engine.IsRunning);

    private void ApplyRunOutcome(RunOutcome outcome)
    {
        RenderProgress(outcome.Slots);
        RefreshSummary();
        UpdateAutoSkipLabel();
        PlayStopSound();

        string brush = outcome.Severity switch
        {
            RunOutcomeSeverity.Success => "GreenBrush",
            RunOutcomeSeverity.Failure => "RedBrush",
            _ => "TextPrimaryBrush",
        };
        SetStatus(outcome.StatusKey, brush, outcome.StatusArgs);
        if (outcome.ProgressSaveError == null && !outcome.ShowErrorDialog)
        {
            if (outcome.Slots.Any(s => s.Done == int.MaxValue))
                SetStatus("status.countLimit", "OrangeBrush");
            else if (outcome.Kind == RunEndKind.UserStopped && outcome.Slots.Select(s => s.RunCount).Distinct().Count() > 1)
                SetStatus("status.partialRun", "OrangeBrush");
        }

        if (outcome.ShowErrorDialog && !_exitPending)
        {
            _modal = true;
            System.Windows.MessageBox.Show(
                this,
                outcome.ErrorMessage ?? string.Empty,
                UiText.T("dialog.title"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            _modal = false;
        }

        UpdateTrayTexts();
    }

    // ---------------------------------------------------------------- 界面状态

    private void SetRunningState(bool running)
    {
        Title = UiText.T("app.name") + " · " + UiText.T(running ? "pill.running" : "pill.stopped");

        // 一个按钮两种身份：停止时是「开始连点」，运行中变成「停止连点」
        BtnStart.IsEnabled = true;
        BtnStart.Content = UiText.T(running ? "button.stop" : "button.start");
        BtnStart.Style = (Style)FindResource(running ? "DangerButton" : "PrimaryButton");
        TxtPill.Text = UiText.T(running ? "pill.running" : "pill.stopped");
        DotState.Fill = (System.Windows.Media.Brush)FindResource(running ? "GreenBrush" : "TextTertiaryBrush");

        MiSave.IsEnabled = !running;
        MiLoad.IsEnabled = !running;
        BtnReset.IsEnabled = !running;
        RefreshUpdateMenu();

        TxtHotkeyOn.IsEnabled = !running;
        TxtHotkeyOff.IsEnabled = !running;
        TxtHotkeyReset.IsEnabled = !running;
        TxtSkipKey.IsEnabled = !running;
        TxtSkipCount.IsEnabled = !running;

        foreach (SlotRowVm row in Rows)
        {
            row.Editable = !running;
        }

        UpdateAddRemoveButtons();
        UpdateTrayTexts();
    }

    /// <summary>滚动条出现时列头让出同样的宽度，保证列头与行仍然对齐。</summary>
    private void SyncListGutter()
    {
        double gutter = RowsScroll.ComputedVerticalScrollBarVisibility == Visibility.Visible
            ? SystemParameters.VerticalScrollBarWidth
            : 0;
        HeaderRow.Margin = new Thickness(0, 0, gutter, 0);
    }

    private void UpdateAddRemoveButtons()
    {
        bool running = _engine.IsRunning;
        BtnAddSlot.IsEnabled = !running && Rows.Count < AppDefaults.MaxSlots;

        foreach (SlotRowVm row in Rows)
        {
            row.CanRemove = !running && Rows.Count > AppDefaults.MinSlots;
        }
    }

    private void SetStatus(string key, string brushKey, params object[] args)
    {
        string text;
        try
        {
            text = UiText.T(key, args);
        }
        catch (FormatException)
        {
            text = key;
        }

        TxtState.Text = text;
        TxtState.Foreground = (System.Windows.Media.Brush)FindResource(brushKey);
    }

    private void SetIdleStatus(string brushKey) =>
        SetStatus("status.stopped", brushKey, HotkeyOnText, HotkeyOffText, HotkeyResetText);

    private void RenderProgress(IReadOnlyList<SlotState> slots)
    {
        var parts = new List<string>();
        var active = new List<SlotState>();
        int skipPrefix = ReadSkipPrefix();

        foreach (SlotState slot in slots)
        {
            bool isActive = slot.Enabled && !string.IsNullOrWhiteSpace(slot.Key);
            if (isActive) active.Add(slot);

            // 引擎快照只含启用行（StartPlanner 已过滤），按 Index 对位而不是按下标，
            // 否则禁用行排在前面时进度会错行
            int rowIndex = slot.Index - 1;
            if (rowIndex >= 0 && rowIndex < Rows.Count)
            {
                Rows[rowIndex].ProgressText = !isActive
                    ? "—"
                    : slot.MaxCount > 0
                        ? slot.RunCount + "/" + slot.MaxCount
                        : (slot.RunCount > 0 ? slot.RunCount.ToString(CultureInfo.InvariantCulture) : "∞");
            }

            if (!isActive) continue;

            parts.Add(slot.MaxCount > 0
                ? UiText.T("progress.itemMax", slot.Key, slot.RunCount, slot.MaxCount, slot.Done,
                    (long)slot.Done + skipPrefix + 1)
                : UiText.T("progress.itemInf", slot.Key, slot.RunCount, slot.Done));
        }

        TxtProgress.Text = parts.Count == 0 ? UiText.T("progress.empty") : string.Join("    ", parts);

        ClickSession.ComboCounts combos = ClickSession.CountCombos(active);
        int skipCount = ClickSession.ResolveSkipCount(slots, skipPrefix);

        TxtMetricRound.Text = combos.Infinite
            ? combos.Run.ToString(CultureInfo.InvariantCulture) + " / ∞"
            : combos.Run.ToString(CultureInfo.InvariantCulture) + " / " + combos.Max.ToString(CultureInfo.InvariantCulture);
        TxtMetricTotal.Text = combos.Done.ToString(CultureInfo.InvariantCulture);
        TxtMetricNext.Text = ((long)combos.Done + skipPrefix + 1).ToString(CultureInfo.InvariantCulture);
        TxtMetricSkip.Text = skipCount.ToString(CultureInfo.InvariantCulture);
    }

    private void RefreshSummary()
    {
        if (TxtSummary == null || Rows.Count == 0) return;

        List<SlotState> slots = ReadSlotsFromUi();
        List<SlotState> active = slots.Where(slot => slot.IsActive).ToList();

        bool targetReady = _targetWindow != IntPtr.Zero && WindowsDesktop.IsWindow(_targetWindow);
        string targetText = targetReady
            ? UiText.T(_engine.IsRunning ? "summary.targetLocked" : "summary.target", ShortenTitle(_targetTitle))
            : UiText.T("summary.targetNone");

        TxtTarget.Text = UiText.T(_engine.IsRunning ? "label.targetLocked" : "label.target") + "：" +
            (targetReady ? ShortenTitle(_targetTitle) : UiText.T("target.none"));

        if (active.Count == 0)
        {
            var warnings = slots.Where(s => s.Enabled && string.IsNullOrWhiteSpace(s.Key)).Select(s => s.Index).ToList();
            string none = UiText.T("summary.none");
            if (warnings.Count > 0) none += " · " + UiText.T("summary.warnEmptyKey", string.Join(",", warnings));
            TxtSummary.Text = none;
            System.Windows.Automation.AutomationProperties.SetHelpText(BtnStart, none);
            return;
        }

        string items = string.Join("、", active.Select(slot =>
            UiText.T("summary.item", slot.Key,
                slot.MaxCount > 0 ? slot.MaxCount.ToString(CultureInfo.InvariantCulture) : "∞")));

        int skipPrefix = ReadSkipPrefix();
        int skipCount = ClickSession.ResolveSkipCount(slots, skipPrefix);
        string skipText = ValidateFooter(out var footerError)
            ? skipCount > 0 && string.IsNullOrWhiteSpace(TxtSkipKey.Text)
                ? UiText.T("status.skipMissing") : UiText.T("summary.skip", skipPrefix, skipCount)
            : footerError;

        string text = UiText.T("summary.prefix", items) + " · " +
                      UiText.T("summary.rows", active.Count) + " · " + skipText;

        List<int> emptyChecked = slots.Where(s => s.Enabled && string.IsNullOrWhiteSpace(s.Key)).Select(s => s.Index).ToList();
        if (emptyChecked.Count > 0)
        {
            text += " · " + UiText.T("summary.warnEmptyKey", string.Join(",", emptyChecked));
        }

        text += " · " + targetText;
        TxtSummary.Text = text;
        System.Windows.Automation.AutomationProperties.SetHelpText(BtnStart, text);
    }

    private void LockTarget(IntPtr window)
    {
        _lockedTargetWindow = window;
        _lockedTargetProcessId = WindowsDesktop.GetWindowProcessId(window);
        _lockedTargetTitle = WindowsDesktop.GetWindowTitle(window);
        if (_lockedTargetTitle.Length == 0) _lockedTargetTitle = "(无标题窗口)";
        _targetWindow = window;
        _targetTitle = _lockedTargetTitle;
        DiagnosticLog.Info("target", $"锁定目标进程 {_lockedTargetProcessId}");
    }

    private void ClearTargetLock()
    {
        _lockedTargetWindow = IntPtr.Zero;
        _lockedTargetProcessId = 0;
        _lockedTargetTitle = string.Empty;
    }

    private string? ValidateLockedTarget()
    {
        IntPtr locked = _lockedTargetWindow;
        if (locked == IntPtr.Zero || _lockedTargetProcessId <= 0) return "目标窗口不可用";

        if (!WindowsDesktop.IsWindow(locked) || WindowsDesktop.GetWindowProcessId(locked) != _lockedTargetProcessId)
        {
            return UiText.T("status.targetLost", _lockedTargetTitle);
        }

        IntPtr foreground = WindowsDesktop.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return UiText.T("status.targetChanged", _lockedTargetTitle, "(无前台窗口)");
        }

        if (WindowsDesktop.GetWindowProcessId(foreground) == _lockedTargetProcessId)
            return WindowsDesktop.LayoutOf(foreground) == _lockedLayout ? null : "目标键盘布局变化，请重新开始。";

        string currentTitle = WindowsDesktop.GetWindowTitle(foreground);
        if (currentTitle.Length == 0) currentTitle = "(无标题窗口)";
        DiagnosticLog.Warn("target", "前台已离开锁定目标");
        return UiText.T("status.targetChanged", _lockedTargetTitle, currentTitle);
    }

    private void RestoreTargetFocus()
    {
        IntPtr foreground = WindowsDesktop.GetForegroundWindow();
        if (!WindowsDesktop.IsOwnProcessWindow(foreground, _processId) && foreground != IntPtr.Zero)
        {
            return; // 已经是别的程序在前台，按键直接发过去
        }

        IntPtr target = _lockedTargetWindow;
        if (!WindowsDesktop.IsWindow(target) || WindowsDesktop.IsMinimized(target)) return;

        if (target == IntPtr.Zero || target == _windowHandle) return;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            IntPtr current = WindowsDesktop.GetForegroundWindow();
            if (!WindowsDesktop.IsOwnProcessWindow(current, _processId) && current != IntPtr.Zero) return;
            WindowsDesktop.ActivateWindow(target);
            Thread.Sleep(80);
        }
    }

    private void SetupTargetTracking()
    {
        IntPtr foreground = WindowsDesktop.GetForegroundWindow();
        if (foreground != IntPtr.Zero) RememberTarget(foreground);

        _targetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _targetTimer.Tick += (_, _) =>
        {
            if (_closing) return;
            IntPtr current = WindowsDesktop.GetForegroundWindow();
            if (current != IntPtr.Zero) RememberTarget(current);
        };
        _targetTimer.Start();
    }

    private void RememberTarget(IntPtr window)
    {
        if (_engine.IsRunning) return;
        if (window == IntPtr.Zero || window == _windowHandle) return;
        if (!WindowsDesktop.IsWindow(window)) return;
        if (WindowsDesktop.GetWindowProcessId(window) == _processId) return;

        string title = WindowsDesktop.GetWindowTitle(window);
        if (title.Length == 0) title = "(无标题窗口)";
        if (window == _targetWindow && title == _targetTitle) return;

        _targetWindow = window;
        _targetTitle = title;
        DiagnosticLog.Info("target", "目标窗口变化");
        RefreshSummary();
    }

    private static string ShortenTitle(string title)
    {
        const int max = 18;
        return title.Length <= max ? title : title[..max] + "…";
    }

    private static string UnwrapNote(string note)
    {
        int separator = note.IndexOf('|');
        return separator >= 0 ? note[(separator + 1)..] : note;
    }

    private bool IsFooterInputFocused =>
        TxtHotkeyOn.IsKeyboardFocusWithin ||
        TxtHotkeyOff.IsKeyboardFocusWithin ||
        TxtHotkeyReset.IsKeyboardFocusWithin ||
        TxtSkipKey.IsKeyboardFocusWithin ||
        TxtSkipCount.IsKeyboardFocusWithin;

    private bool IsMouseOverFooterInput =>
        TxtHotkeyOn.IsMouseOver ||
        TxtHotkeyOff.IsMouseOver ||
        TxtHotkeyReset.IsMouseOver ||
        TxtSkipKey.IsMouseOver ||
        TxtSkipCount.IsMouseOver;

    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsFooterInputFocused && !IsMouseOverFooterInput)
        {
            Keyboard.ClearFocus();
        }
    }

    private void FooterInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        Keyboard.ClearFocus();
        e.Handled = true;
    }

    private void SkipPrefix_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_engine == null || TxtSkipAuto == null) return;
        RenderProgress(ReadSlotsFromUi());
        UpdateAutoSkipLabel();
        RefreshSummary();
    }

    private int ReadSkipPrefix()
    {
        string text = TxtSkipCount.Text.Trim();
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? Math.Max(0, value)
            : 0;
    }

    private void UpdateAutoSkipLabel()
    {
        if (TxtSkipAuto == null) return;

        int skipCount = ClickSession.ResolveSkipCount(ReadSlotsFromUi(), ReadSkipPrefix());
        if (!string.IsNullOrWhiteSpace(TxtSkipCount.Text) &&
            !int.TryParse(TxtSkipCount.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            TxtSkipAuto.Text = "前缀无效";
            return;
        }
        TxtSkipAuto.Text = skipCount > 0 && string.IsNullOrWhiteSpace(TxtSkipKey.Text)
            ? "缺少跳过键" : UiText.T("skip.preview", skipCount);
    }

    private bool _mergeOnly;

    private string? PersistProgress(IReadOnlyList<SlotState> slots)
    {
        if (!_settings.MergeProgress(slots)) return "行已变更，未写入错位的进度。";
        if (_mergeOnly) return null;
        if (!_store.SaveConfig(_settings, out string error)) return error;
        _structuralEdit = false;
        return null;
    }

    // ---------------------------------------------------------------- 提示

    private void PlayStartSound() => Beep(beepOn: true);

    private void PlayStopSound() => Beep(beepOn: false);

    private void Beep(bool beepOn)
    {
        if (!_settings.Beep) return;

        try
        {
            if (beepOn) SystemSounds.Asterisk.Play();
            else SystemSounds.Exclamation.Play();
        }
        catch
        {
            // 无声卡时忽略
        }
    }

    private bool ReportValidationErrors(List<string> errors)
    {
        if (errors.Count == 0) return false;

        Beep(beepOn: false);
        _modal = true;
        SetStatus("status.error", "RedBrush", errors[0]);
        System.Windows.MessageBox.Show(
            this,
            string.Join(Environment.NewLine, errors),
            UiText.T("dialog.settingsIssue"),
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        _modal = false;
        return true;
    }

    // ---------------------------------------------------------------- 小工具

    private static string FormatInterval(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
