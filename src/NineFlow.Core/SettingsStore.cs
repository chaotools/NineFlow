using System.Globalization;

namespace NineFlow.Core;

/// <summary>应用设置（界面 + 累计进度）。</summary>
public sealed class AppSettings
{
    public List<SlotState> Slots { get; set; } = AppDefaults.CreateSlots();

    public void ReindexSlots() =>
        Slots = Slots.Select((slot, i) => slot.WithIndex(i + 1)).ToList();

    public bool MergeProgress(IReadOnlyList<SlotState> runtime)
    {
        var indices = new HashSet<int>();
        foreach (var row in runtime)
        {
            if (!indices.Add(row.Index) || row.Index < 1 || row.Index > Slots.Count ||
                Slots[row.Index - 1].Index != row.Index || Slots[row.Index - 1].Key != row.Key)
                return false;
        }
        foreach (var row in runtime)
        {
            var slot = Slots[row.Index - 1];
            slot.Done = row.Done;
            slot.RunCount = row.RunCount;
        }
        return true;
    }

    public string HotkeyOn { get; set; } = AppDefaults.HotkeyOn;

    public string HotkeyOff { get; set; } = AppDefaults.HotkeyOff;

    /// <summary>重置进度的全局快捷键。</summary>
    public string HotkeyReset { get; set; } = AppDefaults.HotkeyReset;

    public string SkipKey { get; set; } = AppDefaults.SkipKey;

    /// <summary>固定前缀跳过数，空 = 0；实际跳过数会再加上累计进度。</summary>
    public string SkipCount { get; set; } = string.Empty;

    /// <summary>点关闭按钮时隐藏到托盘而不是退出。</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>开始 / 停止时播放提示音。</summary>
    public bool Beep { get; set; } = true;

    /// <summary>主窗口置顶。</summary>
    public bool TopMost { get; set; }

    /// <summary>启动后自动检查 GitHub 上的新版本。</summary>
    public bool AutoCheckUpdate { get; set; } = true;

    /// <summary>更新包下载镜像的 HTTPS URL 模板；空 = 直连 GitHub。</summary>
    public string UpdateMirror { get; set; } = UpdateService.CnbMirrorTemplate;

    /// <summary>诊断日志：把关键动作记录到本地文件，便于排查问题。默认关闭。</summary>
    public bool Diagnostics { get; set; }

    /// <summary>桌面快捷方式已创建过（首次运行创建一次，之后不再重复）。</summary>
    public bool ShortcutCreated { get; set; }

    /// <summary>读取配置过程中的提示信息（键名，由界面翻译）。</summary>
    public List<string> Notes { get; } = new();

    /// <summary>生成默认配置副本，保留当前行数、累计进度和快捷方式标记。</summary>
    public AppSettings CreateDefaultCopy()
    {
        int count = Math.Min(AppDefaults.MaxSlots, Math.Max(AppDefaults.MinSlots, Slots.Count));
        var defaults = new AppSettings
        {
            Slots = AppDefaults.CreateSlots(count),
            ShortcutCreated = ShortcutCreated,
        };

        for (int i = 0; i < defaults.Slots.Count; i++)
        {
            if (i < Slots.Count) defaults.Slots[i].Done = Slots[i].Done;
        }

        return defaults;
    }
}

/// <summary>配置文件的读写：NineFlow.ini。</summary>
public sealed class SettingsStore
{
    public const string FileName = "NineFlow.ini";

    public SettingsStore(string path)
    {
        Path = path;
    }

    public string Path { get; }

    private string? _readFailure;
    public bool CanSave => _readFailure == null;

    public bool Exists => File.Exists(Path);

    public static string DefaultIniPath(string baseDirectory) =>
        System.IO.Path.Combine(baseDirectory, FileName);

    /// <summary>读取设置；文件不存在时返回出厂默认值。</summary>
    public AppSettings Load()
    {
        var settings = new AppSettings();

        _readFailure = null;
        if (!File.Exists(Path)) return settings;

        IniDocument document;
        try
        {
            document = IniDocument.Load(Path);
        }
        catch (Exception ex)
        {
            settings.Notes.Add("read|" + ex.Message);
            _readFailure = ex.Message;
            return settings;
        }

        if (document.Errors.Count > 0)
        {
            settings.Notes.Add("syntax|" + document.Errors[0]);
            if (!TryQuarantineFile()) _readFailure = "无法备份损坏配置，已停止保存。";
        }

        // 行数由文件里实际存在的 SlotN 决定：旧配置有 10 行就读出 10 行，
        // 新配置只有 2 行就只读 2 行；至少保留 MinSlots 行。
        int maxSlot = 0;
        foreach (IniSection section in document.Sections)
        {
            if (!section.Name.StartsWith("Slot", StringComparison.OrdinalIgnoreCase)) continue;
            if (!int.TryParse(section.Name.AsSpan(4), out int number) || number <= 0) continue;
            if (number > AppDefaults.MaxSlots)
            {
                settings.Notes.Add($"slotlimit|槽位编号超出 {AppDefaults.MaxSlots} 行上限，已忽略：{section.Name}");
                continue;
            }

            if (number > maxSlot) maxSlot = number;
        }

        settings.Slots = AppDefaults.CreateSlots(Math.Max(AppDefaults.MinSlots, maxSlot));

        for (int index = 1; index <= settings.Slots.Count; index++)
        {
            SlotState slot = settings.Slots[index - 1];
            string section = "Slot" + index.ToString(CultureInfo.InvariantCulture);

            bool? enabled = document.GetBoolOrNull(section, "Enabled");
            if (enabled.HasValue) slot.Enabled = enabled.Value;

            string? key = document.Get(section, "Key");
            if (key != null) slot.Key = key.Trim();

            string? intervalText = document.Get(section, "Interval");
            if (!string.IsNullOrWhiteSpace(intervalText))
            {
                if (TryParseDouble(intervalText, out double interval) && double.IsFinite(interval))
                    slot.Interval = SlotState.ClampInterval(interval);
                else
                {
                    slot.Enabled = false;
                    settings.Notes.Add($"interval|第 {index} 行间隔无效，该行已停用。");
                }
            }

            string? maxCountText = document.Get(section, "MaxCount");
            if (maxCountText != null)
            {
                if (string.IsNullOrWhiteSpace(maxCountText)) slot.MaxCount = 0;
                else if (int.TryParse(maxCountText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) && count >= 0)
                    slot.MaxCount = count;
                else
                {
                    slot.Enabled = false;
                    slot.MaxCount = 1;
                    settings.Notes.Add($"count|第 {index} 行次数无效，该行已停用。");
                }
            }

            string? doneText = document.Get(section, "Done");
            if (!string.IsNullOrWhiteSpace(doneText) &&
                int.TryParse(doneText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int done))
            {
                slot.Done = SlotState.ClampCount(done);
            }
        }

        settings.HotkeyOn = NonEmpty(document.Get("Hotkey", "On")) ?? AppDefaults.HotkeyOn;
        settings.HotkeyOff = NonEmpty(document.Get("Hotkey", "Off")) ?? AppDefaults.HotkeyOff;
        settings.HotkeyReset = NonEmpty(document.Get("Hotkey", "Reset")) ?? AppDefaults.HotkeyReset;
        settings.SkipKey = document.Get("Skip", "Key") ?? AppDefaults.SkipKey;
        settings.SkipCount = document.Get("Skip", "Count") ?? string.Empty;

        settings.CloseToTray = document.GetBoolOrNull("General", "CloseToTray") ?? true;
        settings.Beep = document.GetBoolOrNull("General", "Beep") ?? true;
        settings.TopMost = document.GetBoolOrNull("General", "TopMost") ?? false;
        settings.AutoCheckUpdate = document.GetBoolOrNull("General", "AutoCheckUpdate") ?? true;
        settings.UpdateMirror = document.Get("General", "UpdateMirror")?.Trim() ?? UpdateService.CnbMirrorTemplate;
        settings.Diagnostics = document.GetBoolOrNull("General", "Diagnostics") ?? false;
        settings.ShortcutCreated = document.GetBoolOrNull("App", "ShortcutCreated") ?? false;

        return settings;
    }

    /// <summary>保存完整配置。</summary>
    public bool SaveConfig(AppSettings settings, out string error)
    {
        try
        {
            IniDocument document = LoadForUpdate();

            int count = Math.Min(AppDefaults.MaxSlots, Math.Max(AppDefaults.MinSlots, settings.Slots.Count));
            var all = new List<SlotState>(settings.Slots);
            while (all.Count < count) all.Add(AppDefaults.CreateBlankSlot(all.Count + 1));

            for (int index = 1; index <= count; index++)
            {
                SlotState slot = all[index - 1];
                string section = "Slot" + index.ToString(CultureInfo.InvariantCulture);
                document.Set(section, "Enabled", slot.Enabled ? "1" : "0");
                document.Set(section, "Key", slot.Key ?? string.Empty);
                document.Set(section, "Interval", FormatDouble(slot.Interval));
                document.Set(section, "MaxCount", slot.MaxCount.ToString(CultureInfo.InvariantCulture));
                document.Set(section, "Done", slot.Done.ToString(CultureInfo.InvariantCulture));
            }

            // 删行后清掉多余的 SlotN；逐个扫描避免异常大编号导致清理循环失控。
            foreach (IniSection section in document.Sections.ToList())
            {
                if (!section.Name.StartsWith("Slot", StringComparison.OrdinalIgnoreCase)) continue;
                if (!int.TryParse(section.Name.AsSpan(4), out int number) || number <= 0) continue;
                if (number > count) document.RemoveSection(section.Name);
            }

            document.Set("Hotkey", "On", settings.HotkeyOn ?? string.Empty);
            document.Set("Hotkey", "Off", settings.HotkeyOff ?? string.Empty);
            document.Set("Hotkey", "Reset", settings.HotkeyReset ?? string.Empty);
            document.Set("App", "ShortcutCreated", settings.ShortcutCreated ? "1" : "0");
            document.Set("Skip", "Key", settings.SkipKey ?? string.Empty);
            document.Set("Skip", "Count", settings.SkipCount ?? string.Empty);

            WriteGeneral(document, settings);

            document.Save(Path);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>只保存界面选项（语言 / 关闭到托盘 / 提示音 / 置顶），不碰其它配置与进度。</summary>
    public bool SaveOptions(AppSettings settings, out string error)
    {
        try
        {
            IniDocument document = LoadForUpdate();
            WriteGeneral(document, settings);
            document.Save(Path);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void WriteGeneral(IniDocument document, AppSettings settings)
    {
        document.Set("General", "CloseToTray", settings.CloseToTray ? "1" : "0");
        document.Set("General", "Beep", settings.Beep ? "1" : "0");
        document.Set("General", "TopMost", settings.TopMost ? "1" : "0");
        document.Set("General", "AutoCheckUpdate", settings.AutoCheckUpdate ? "1" : "0");
        document.Set("General", "UpdateMirror", settings.UpdateMirror?.Trim() ?? string.Empty);
        document.Set("General", "Diagnostics", settings.Diagnostics ? "1" : "0");
    }

    /// <summary>保存累计进度（只写各行的 Done，不碰其它配置）。</summary>
    public bool SaveProgress(IReadOnlyList<SlotState> slots, out string error)
    {
        try
        {
            IniDocument document = LoadForUpdate();

            // 按列表位置写，而不是 slot.Index：删行后行号会整体上移，
            // 用旧 Index 会把进度写回已经不存在的节。
            for (int i = 0; i < slots.Count; i++)
            {
                string section = "Slot" + (i + 1).ToString(CultureInfo.InvariantCulture);
                document.Set(section, "Done", Math.Max(0, slots[i].Done).ToString(CultureInfo.InvariantCulture));
            }

            document.Save(Path);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private IniDocument LoadForUpdate()
    {
        if (_readFailure != null) throw new IOException("请重新读取配置后再保存。" + _readFailure);
        if (!File.Exists(Path)) return new IniDocument();
        var document = IniDocument.Load(Path);
        if (document.Errors.Count != 0)
            throw new InvalidDataException("磁盘配置存在错误，请先重新读取并备份。");
        return document;
    }

    private bool TryQuarantineFile()
    {
        try
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
            File.Move(Path, Path + ".corrupt-" + stamp);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? NonEmpty(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string FormatDouble(double value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);

    private static bool TryParseDouble(string text, out double value)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return true;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }
}

internal static class IniDocumentExtensions
{
    /// <summary>读取可空布尔值（键不存在时返回 null）。</summary>
    public static bool? GetBoolOrNull(this IniDocument document, string section, string key)
    {
        string? text = document.Get(section, key);
        if (text == null) return null;

        text = text.Trim();
        return text.Equals("1", StringComparison.OrdinalIgnoreCase)
            || text.Equals("true", StringComparison.OrdinalIgnoreCase)
            || text.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || text.Equals("on", StringComparison.OrdinalIgnoreCase);
    }
}
