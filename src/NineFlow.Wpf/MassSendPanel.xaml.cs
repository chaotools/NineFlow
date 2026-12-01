using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NineFlow.Core;

namespace NineFlow.Wpf;

/// <summary>
/// 群发助手面板：左侧消息模板（预留几条，随 templates 目录持久化），右侧编辑当前模板，
/// 底部发送参数与进度。实际发送由 MassSendService 在独立 STA 线程执行；
/// F10 全局热键开始 / 停止（在 MainWindow 注册），避免点击面板按钮抢走企业微信焦点。
/// </summary>
public partial class MassSendPanel : Window
{
    private readonly MassSendStore _store;
    private readonly MassSendService _service;
    private readonly Func<bool> _clickEngineRunning;
    private readonly List<MassSendTemplate> _templates = new();

    // 内联初始化：构造期给输入框赋值就会触发 TextChanged → MarkDirty，计时器必须先就位
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };

    private bool _updatingUi;

    public MassSendPanel(MassSendStore store, MassSendService service, Func<bool> clickEngineRunning)
    {
        InitializeComponent();

        _store = store;
        _service = service;
        _clickEngineRunning = clickEngineRunning;

        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveNow();
        };

        Title = UiText.T("masssend.title");
        TxtTemplatesHeader.Text = UiText.T("masssend.templatesHeader");
        BtnNewTemplate.Content = UiText.T("masssend.newTemplate");
        BtnDeleteTemplate.Content = UiText.T("masssend.deleteTemplate");
        TxtTemplatesHint.Text = UiText.T("masssend.templatesHint");
        TxtImageHint.Text = UiText.T("masssend.imagePreview.hint");
        BtnPasteImage.Content = UiText.T("masssend.pasteImage");
        BtnPickImage.Content = UiText.T("masssend.pickImage");
        BtnRemoveImage.Content = UiText.T("masssend.removeImage");
        TxtOrderHint.Text = UiText.T("masssend.orderHint");
        LblCycleCount.Text = UiText.T("masssend.cycleCount");
        LblInterval.Text = UiText.T("masssend.interval");
        LblIntervalUnit.Text = UiText.T("masssend.intervalUnit");
        LblSendKey.Text = UiText.T("masssend.sendKey");
        LblStartHint.Text = UiText.T("masssend.startHint");
        BtnStop.Content = UiText.T("masssend.stopHint");
        ToolTip = UiText.T("tooltip.masssend");

        CmbSendKey.Items.Add("Enter");
        CmbSendKey.Items.Add("Ctrl+Enter");

        _templates.AddRange(_store.Load());
        RefreshList(selectId: _templates.Count > 0 ? _templates[0].Id : null);

        TxtCycleCount.Text = _store.Settings.CycleCount.ToString();
        TxtInterval.Text = (_store.Settings.IntervalMs / 1000.0).ToString("0.##");
        CmbSendKey.SelectedIndex = _store.Settings.SendWithCtrlEnter ? 1 : 0;

        _service.Progress += OnServiceProgress;
        _service.Finished += OnServiceFinished;
        Closed += (_, _) =>
        {
            _service.Stop();
            _service.Progress -= OnServiceProgress;
            _service.Finished -= OnServiceFinished;
            SaveNow();
        };

        SetStatus(UiText.T("masssend.status.ready"), "TextSecondaryBrush");
    }

    private MassSendTemplate? Selected => ListTemplates.SelectedItem as MassSendTemplate;

    // ------------------------------------------------------------- 列表与编辑

    private void RefreshList(string? selectId)
    {
        _updatingUi = true;
        ListTemplates.ItemsSource = null;
        ListTemplates.ItemsSource = _templates;
        if (selectId != null)
        {
            int index = _templates.FindIndex(t => t.Id == selectId);
            if (index >= 0) ListTemplates.SelectedIndex = index;
        }

        if (ListTemplates.SelectedItem == null && _templates.Count > 0)
        {
            ListTemplates.SelectedIndex = 0;
        }

        _updatingUi = false;
        UpdateEditor();
    }

    private void UpdateEditor()
    {
        _updatingUi = true;
        var template = Selected;
        if (template == null)
        {
            TxtEditorHeader.Text = UiText.T("masssend.editorHeader", "-", UiText.T("masssend.badge.empty"));
            ImgPreview.Source = null;
            TxtImageHint.Visibility = Visibility.Visible;
            TxtText.Clear();
            _updatingUi = false;
            return;
        }

        int index = _templates.IndexOf(template);
        TxtEditorHeader.Text = UiText.T("masssend.editorHeader", index + 1, template.TypeBadge);
        ImgPreview.Source = LoadPng(_store.ReadImage(template));
        TxtImageHint.Visibility = ImgPreview.Source == null ? Visibility.Visible : Visibility.Collapsed;
        TxtText.Text = template.Text;
        _updatingUi = false;
    }

    private void ListTemplates_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi) return;
        UpdateEditor();
    }

    private void BtnNewTemplate_Click(object sender, RoutedEventArgs e)
    {
        var template = new MassSendTemplate { Name = string.Empty };
        _templates.Add(template);
        SaveNow();
        RefreshList(selectId: template.Id);
    }

    private void BtnDeleteTemplate_Click(object sender, RoutedEventArgs e)
    {
        var template = Selected;
        if (template == null) return;

        MessageBoxResult choice = System.Windows.MessageBox.Show(
            this,
            UiText.T("masssend.deleteConfirm", template.Summary()),
            UiText.T("masssend.title"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (choice != MessageBoxResult.Yes) return;

        _store.DeleteImage(template);
        _templates.Remove(template);
        SaveNow();
        RefreshList(selectId: null);
    }

    private void BtnPasteImage_Click(object sender, RoutedEventArgs e)
    {
        var template = Selected;
        if (template == null) return;

        BitmapSource? source = System.Windows.Clipboard.GetImage();
        if (source == null)
        {
            SetStatus(UiText.T("masssend.error.clipboardNoImage"), "RedBrush");
            return;
        }

        byte[]? png = EncodePng(source);
        if (png == null) return;

        _store.SaveImage(template, png);
        SaveNow();
        UpdateEditor();
    }

    private void BtnPickImage_Click(object sender, RoutedEventArgs e)
    {
        var template = Selected;
        if (template == null) return;

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp",
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var source = new BitmapImage();
            source.BeginInit();
            source.CacheOption = BitmapCacheOption.OnLoad;
            source.UriSource = new Uri(dialog.FileName);
            source.EndInit();
            source.Freeze();

            byte[]? png = EncodePng(source);
            if (png == null) return;

            _store.SaveImage(template, png);
            SaveNow();
            UpdateEditor();
        }
        catch (Exception ex)
        {
            SetStatus(UiText.T("masssend.saveFailed", ex.Message), "RedBrush");
        }
    }

    private void BtnRemoveImage_Click(object sender, RoutedEventArgs e)
    {
        var template = Selected;
        if (template == null) return;

        _store.DeleteImage(template);
        SaveNow();
        UpdateEditor();
    }

    private void TxtText_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingUi) return;
        var template = Selected;
        if (template == null) return;

        template.Text = TxtText.Text;
        ListTemplates.Items.Refresh();
        MarkDirty();
    }

    private void SendSetting_TextChanged(object sender, SelectionChangedEventArgs e) => ApplySendSetting();

    private void SendSetting_TextChanged(object sender, TextChangedEventArgs e) => ApplySendSetting();

    private void ApplySendSetting()
    {
        if (_updatingUi) return;
        _ = int.TryParse(TxtCycleCount.Text, out int count);
        _ = double.TryParse(TxtInterval.Text, out double intervalSeconds);

        _store.Settings = new MassSendOptions
        {
            CycleCount = count,
            IntervalMs = (int)Math.Round(intervalSeconds * 1000),
            SendWithCtrlEnter = CmbSendKey.SelectedIndex == 1,
        };
        MarkDirty();
    }

    // ------------------------------------------------------------- 开始 / 停止

    /// <summary>F10 全局热键入口：校验当前模板后启动群发。</summary>
    public void TryStartFromHotkey()
    {
        if (!_service.IsRunning)
        {
            StartSend();
        }
    }

    private void StartSend()
    {
        var template = Selected;
        if (template == null || template.IsEmpty)
        {
            SetStatus(UiText.T("masssend.error.emptyTemplate"), "RedBrush");
            return;
        }

        if (_clickEngineRunning())
        {
            SetStatus(UiText.T("masssend.error.clickEngineRunning"), "RedBrush");
            return;
        }

        byte[]? imagePng = _store.ReadImage(template);
        bool includeImage = imagePng != null;

        if (!int.TryParse(TxtCycleCount.Text, out int cycleCount))
        {
            cycleCount = _store.Settings.CycleCount;
        }

        if (!double.TryParse(TxtInterval.Text, out double intervalSeconds))
        {
            intervalSeconds = _store.Settings.IntervalMs / 1000.0;
        }

        var options = new MassSendOptions
        {
            CycleCount = cycleCount,
            IntervalMs = (int)Math.Round(intervalSeconds * 1000),
            SendWithCtrlEnter = CmbSendKey.SelectedIndex == 1,
        };
        _store.Settings = options;
        SaveNow();

        if (!MassSendPlanner.TryCreatePlan(includeImage, template.Text, options, out MassSendPlan? plan, out string error))
        {
            SetStatus(error, "RedBrush");
            return;
        }

        SetRunningUi(running: true);
        BarProgress.Maximum = plan!.CycleCount;
        BarProgress.Value = 0;
        TxtProgress.Text = $"0 / {plan.CycleCount}";
        SetStatus(UiText.T("masssend.status.running", 0, plan.CycleCount), "AccentBrush");
        DiagnosticLog.Info("masssend", $"群发开始：{plan.CycleCount} 个会话，图={includeImage}，文={template.HasText}");

        _service.Start(plan, imagePng);
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e) => _service.Stop();

    private void OnServiceProgress(int sent, int total)
    {
        Dispatcher.BeginInvoke(() =>
        {
            BarProgress.Maximum = total;
            BarProgress.Value = sent;
            TxtProgress.Text = $"{sent} / {total}";
            SetStatus(UiText.T("masssend.status.running", sent, total), "AccentBrush");
        });
    }

    private void OnServiceFinished(MassSendFinish finish)
    {
        Dispatcher.BeginInvoke(() =>
        {
            SetRunningUi(running: false);
            switch (finish.Kind)
            {
                case MassSendFinishKind.Done:
                    SetStatus(UiText.T("masssend.status.done", finish.Sent), "GreenBrush");
                    break;
                case MassSendFinishKind.Stopped:
                    SetStatus(UiText.T("masssend.status.stopped", finish.Sent, finish.Total), "OrangeBrush");
                    break;
                default:
                    SetStatus(UiText.T("masssend.status.error", finish.ErrorMessage ?? string.Empty), "RedBrush");
                    break;
            }
        });
    }

    private void SetRunningUi(bool running)
    {
        ListTemplates.IsEnabled = !running;
        BtnNewTemplate.IsEnabled = !running;
        BtnDeleteTemplate.IsEnabled = !running;
        BtnPasteImage.IsEnabled = !running;
        BtnPickImage.IsEnabled = !running;
        BtnRemoveImage.IsEnabled = !running;
        TxtText.IsEnabled = !running;
        TxtCycleCount.IsEnabled = !running;
        TxtInterval.IsEnabled = !running;
        CmbSendKey.IsEnabled = !running;
        BtnStop.IsEnabled = running;
    }

    // ------------------------------------------------------------- 存储与状态

    private void MarkDirty()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveNow()
    {
        try
        {
            _store.SaveAll(_templates);
        }
        catch (Exception ex)
        {
            SetStatus(UiText.T("masssend.saveFailed", ex.Message), "RedBrush");
        }
    }

    private void SetStatus(string text, string brushKey)
    {
        TxtStatus.Text = text;
        try
        {
            TxtStatus.Foreground = (System.Windows.Media.Brush)FindResource(brushKey);
        }
        catch (Exception)
        {
            // 画刷缺失就保持默认色
        }
    }

    private static BitmapImage? LoadPng(byte[]? png)
    {
        if (png == null || png.Length == 0) return null;

        var image = new BitmapImage();
        using var stream = new MemoryStream(png);
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static byte[]? EncodePng(BitmapSource source)
    {
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
