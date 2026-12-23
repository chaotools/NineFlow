using NineFlow.Core;

namespace NineFlow.Tests;

internal static class RegressionTests
{
    public static void Run()
    {
        var settings = new AppSettings { Slots = AppDefaults.CreateSlots(3) };
        foreach (var s in settings.Slots)
        {
            s.Enabled = true;
            s.Key = "F" + s.Index;
            s.Done = s.Index;
            s.MaxCount = 1;
        }
        settings.Slots.RemoveAt(0);
        settings.ReindexSlots();
        var session = new ClickSession(settings.Slots);
        session.RecordSent(0);
        session.RecordSent(1);
        var snapshot = session.Snapshot();
        Program.Check("删除首行后可以按新行号合并", settings.MergeProgress(snapshot));
        Program.Equal("F2 进度", 3, settings.Slots[0].Done);
        Program.Equal("F3 进度", 4, settings.Slots[1].Done);
        Program.Check("拒绝重复行", !settings.MergeProgress([snapshot[0], snapshot[0]]));
        Program.Check("拒绝过期配置快照", !settings.MergeProgress([snapshot[0].WithIndex(2)]));
        Program.Equal("合并失败不影响原进度", 4, settings.Slots[1].Done);
        var request = new StartRequest(settings.Slots, SkipCount: "5");
        Program.Check("正跳过缺键不能启动", StartPlanner.TryCreate(request, out _) == null);
        Program.Equal("删行后下一轮读取结算值", 9,
            StartPlanner.TryCreate(request with { SkipKey = "Down" }, out _)?.SkipCount);

        var slot = settings.Slots[0];
        slot.Done = int.MaxValue;
        var max = new ClickSession([slot]);
        max.RecordSent(0);
        Program.Equal("累计达上限不回绕", int.MaxValue, max.Snapshot()[0].Done);
        var issues = new List<UiProblem>();
        SlotInputParser.Parse(new(1, true, "Down", "NaN", "-1"), true, issues);
        Program.Equal("严格模式拒绝负次数及非有限间隔", 2, issues.Count);
        Program.Check("过长输入不能启动", !SendSpec.TryParse(new string('a', 4097), out _, out _));

        foreach (ushort vk in new ushort[] { 0x60, 0x66, 0x6A, 0x6B, 0x6D, 0x6E, 0x6F, 0xAF })
        foreach (uint mods in new uint[] { 0, SendSpec.ModControl })
        {
            Program.Check($"录键往返 {vk:X2} + {mods}",
                KeyCapture.TryFormat(vk, false, mods, out var text, out _) &&
                SendSpec.TryParse(text, out var actions, out _) && actions.Count == 1 &&
                actions[0].VirtualKey == vk && actions[0].Modifiers == mods);
        }
        Program.Check("逗号可录入并解析为单个动作",
            KeyCapture.TryFormat(0xBC, false, 0, out var comma, out _) &&
            SendSpec.TryParse(comma, out var tokens, out _) && tokens.Count == 1);

        var sender = new RecordingSender();
        using var engine = new ClickEngine(sender, 0, 0) { MouseTargetValid = () => false };
        slot.Done = 0;
        slot.Key = "LButton";
        Program.Check("开始鼠标目标校验", engine.Start([slot], "", 0, out _));
        Program.Check("鼠标不在目标时终止", SpinWait.SpinUntil(() => !engine.IsRunning, 2000)
            && engine.TerminalResult?.Reason == StopReason.Error);
        Program.Equal("目标不匹配没有发出点击", 0, sender.CallCount);
        slot.Key = "Down";
        slot.Done = 2;
        Program.Check("零前缀仍执行累计跳过", engine.Start([slot], "Down", 0, out _));
        Program.Check("续点完成", SpinWait.SpinUntil(() => !engine.IsRunning, 2000));
        Program.Equal("两次跳过一次正式发送", 3, sender.CallCount);

        var dir = Directory.CreateTempSubdirectory("nineflow-read-");
        try
        {
            var store = new SettingsStore(Path.Combine(dir.FullName, "NineFlow.ini"));
            Program.Check("保存新行结构", store.SaveConfig(settings, out _));
            var bytes = File.ReadAllBytes(store.Path);
            using (File.Open(store.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                store.Load();
                Program.Check("临时占用禁止覆盖", !store.CanSave);
            }
            Program.Check("释放锁不自动恢复默认写入", !store.SaveConfig(new AppSettings(), out _));
            Program.Check("原始文件未变", bytes.SequenceEqual(File.ReadAllBytes(store.Path)));
            Program.Equal("显式重读恢复正确进度", 4, store.Load().Slots[1].Done);
            Program.Check("重读恢复保存功能", store.CanSave);
            File.WriteAllText(store.Path, "[Slot1]\nEnabled=1\nMaxCount=-1\n[Slot2]\nEnabled=1\nInterval=NaN");
            var invalid = store.Load();
            Program.Check("文件中的无效数值停用对应行并提示",
                invalid.Slots.All(s => !s.Enabled) && invalid.Notes.Count == 2);
            using var registry = new HotkeyRegistry(IntPtr.Zero);
            HotkeyDef.TryParse("^F7", out var first, out _);
            HotkeyDef.TryParse("Ctrl+F7", out var second, out _);
            Program.Check("注册前拒绝等价组合键", !registry.TryReplaceGroup(
                [(1, first!, () => { }), (2, second!, () => { })], out var message) && message.Contains("重复"));
        }
        finally { dir.Delete(true); }
    }
}
