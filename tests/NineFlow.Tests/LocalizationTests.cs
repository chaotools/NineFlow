using NineFlow.Core;

namespace NineFlow.Tests;

internal static class UiTextTests
{
    public static void Run()
    {
        Program.Equal("软件中文名是九序", "九序", UiText.T("app.name"));
        Program.Equal("带参数的文案", "状态：配置已保存到 C:\\demo", UiText.T("status.saved", "C:\\demo"));
        Program.Check("未知键回退为键名", UiText.T("no.such.key") == "no.such.key");
        Program.Check("文案表非空", UiText.AllKeys.Any());

        // 关键界面文案必须都存在
        string[] required =
        {
            "app.name", "app.subtitle", "card.slots.title", "card.hotkeys.title",
            "button.save", "button.load", "button.start", "button.stop", "button.reset",
            "status.stopped", "status.running", "status.targetChanged", "status.targetLost",
            "label.targetLocked", "summary.targetLocked", "summary.prefix", "summary.none",
            "tray.show", "tray.exit", "switch.beep", "switch.closeToTray", "switch.topMost",
            "menu.updateMirror", "dialog.updateMirror.title", "dialog.updateMirror.text",
            "status.downloadingMirror", "status.mirrorSaved", "tooltip.updateMirror",
            "dialog.restoreDefaults.title", "dialog.restoreDefaults.text", "status.defaultsRestored",
            "status.defaultsRestoredHotkeyProblem", "tooltip.restoreDefaults",
            "masssend.menu", "masssend.title", "masssend.status.ready", "masssend.status.running",
            "masssend.status.done", "masssend.status.stopped", "masssend.error.emptyTemplate",
            "masssend.badge.imageText", "tooltip.masssend",
            "hint.resume", "note.read",
        };

        foreach (string key in required)
        {
            Program.Check("文案存在：" + key, UiText.HasKey(key));
        }
    }
}

internal static class AppSettingsOptionsTests
{
    public static void Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "nineflow-options-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string path = Path.Combine(directory, SettingsStore.FileName);
            var store = new SettingsStore(path);

            var settings = new AppSettings();
            settings.Slots[0].Done = 40;
            settings.HotkeyOn = "Ctrl+F7";
            Program.Check("准备：保存完整配置", store.SaveConfig(settings, out string saveError), saveError);

            settings.Beep = false;
            settings.CloseToTray = false;
            settings.TopMost = true;
            settings.UpdateMirror = "https://cnb.cool/chaotools/NineFlow/-/releases/download/{tag}/{file}";
            Program.Check("保存界面选项成功", store.SaveOptions(settings, out string optionError), optionError);

            AppSettings loaded = store.Load();
            Program.Check("提示音开关已持久化", !loaded.Beep);
            Program.Check("关闭到托盘开关已持久化", !loaded.CloseToTray);
            Program.Check("窗口置顶开关已持久化", loaded.TopMost);
            Program.Equal("更新镜像已持久化", "https://cnb.cool/chaotools/NineFlow/-/releases/download/{tag}/{file}", loaded.UpdateMirror);
            Program.Equal("界面选项不覆盖累计进度", 40, loaded.Slots[0].Done);
            Program.Equal("界面选项不覆盖热键", "Ctrl+F7", loaded.HotkeyOn);

            var defaults = new AppSettings();
            Program.Check("默认关闭到托盘", defaults.CloseToTray);
            Program.Check("默认开启提示音", defaults.Beep);
            Program.Check("默认不置顶", !defaults.TopMost);
            Program.Check("默认使用 CNB 更新镜像", defaults.UpdateMirror == UpdateService.CnbMirrorTemplate);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
