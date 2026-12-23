using NineFlow.Core;

namespace NineFlow.Tests;

/// <summary>启动校验与计划生成：这些以前只能靠 UI 自动化验证，现在直接在控制台里测。</summary>
internal static class StartPlannerTests
{
    public static void Run()
    {
        PlansValidRequest();
        RejectsNoActiveRow();
        RejectsInvalidSendKey();
        RejectsConflictWithHotkeys();
        RejectsSkipKeyConflicts();
        RejectsBadSkipCount();
        ResolvesSkipCount();
        WarnsMissingTarget();
        ClonesSlots();
    }

    private static SlotState Slot(int index, string key, bool enabled = true, int done = 0) => new()
    {
        Index = index,
        Enabled = enabled,
        Key = key,
        Interval = 0.02,
        MaxCount = 9,
        Done = done,
    };

    private static void CheckProblem(string name, StartPlan? plan, UiProblem? problem, string expectedKey)
    {
        Program.Check(name, plan == null);
        Program.Equal(name + "：文案键", expectedKey, problem?.Key);
    }

    private static void PlansValidRequest()
    {
        SlotState[] slots =
        {
            Slot(1, "Down"),
            Slot(2, "Enter"),
            Slot(3, "Space", enabled: false),
        };

        StartPlan? plan = StartPlanner.TryCreate(
            new StartRequest(slots, StartHotkey: "F7", StopHotkey: "F8"),
            out UiProblem? problem);

        Program.Check("合法输入生成执行计划", plan != null, problem?.Text);
        Program.Check("合法输入没有问题", problem == null);
        if (plan == null) return;

        Program.Equal("只放行启用且填了按键的行", 2, plan.ActiveCount);
        Program.Check("每个启用行都有已解析的按键", plan.Tokens.Length == 2 && plan.Tokens.All(tokens => tokens.Count > 0));
        Program.Check("不填跳过键时没有跳过动作", plan.SkipTokens == null);
    }

    private static void RejectsNoActiveRow()
    {
        SlotState[] slots = { Slot(1, "Down", enabled: false) };

        StartPlan? plan = StartPlanner.TryCreate(new StartRequest(slots), out UiProblem? problem);

        CheckProblem("没有启用行时拒绝启动", plan, problem, "status.noActive");
        Program.Check("没有启用行属于提示级", problem?.Severity == UiProblemSeverity.Warning);
    }

    private static void RejectsInvalidSendKey()
    {
        SlotState[] slots = { Slot(2, "{Qqq}") };

        StartPlan? plan = StartPlanner.TryCreate(new StartRequest(slots), out UiProblem? problem);

        CheckProblem("无效按键拒绝启动", plan, problem, "status.keyInvalid");
        Program.Check("错误里带行号与原文", problem != null && problem.Text.Contains("第 2 行") && problem.Text.Contains("{Qqq}"));
    }

    private static void RejectsConflictWithHotkeys()
    {
        SlotState[] startConflict = { Slot(1, "F7") };
        StartPlan? plan = StartPlanner.TryCreate(
            new StartRequest(startConflict, StartHotkey: "F7", StopHotkey: "F8"),
            out UiProblem? problem);
        CheckProblem("发送键等于启动热键时拒绝", plan, problem, "status.blocked");
        Program.Check("提示说明撞的是启动热键", problem != null && problem.Text.Contains("启动热键"));

        SlotState[] stopConflict = { Slot(1, "F8") };
        plan = StartPlanner.TryCreate(
            new StartRequest(stopConflict, StartHotkey: "F7", StopHotkey: "F8"),
            out problem);
        CheckProblem("发送键等于停止热键时拒绝", plan, problem, "status.blocked");
        Program.Check("提示说明撞的是停止热键", problem != null && problem.Text.Contains("停止热键"));

        SlotState[] resetConflict = { Slot(1, "F9") };
        plan = StartPlanner.TryCreate(
            new StartRequest(resetConflict, StartHotkey: "F7", StopHotkey: "F8", ResetHotkey: "F9"),
            out problem);
        CheckProblem("发送键等于重置热键时拒绝", plan, problem, "status.blocked");
        Program.Check("提示说明撞的是重置热键", problem != null && problem.Text.Contains("重置进度热键"));
    }

    private static void RejectsSkipKeyConflicts()
    {
        SlotState[] slots = { Slot(1, "Down") };

        StartPlan? plan = StartPlanner.TryCreate(
            new StartRequest(slots, StartHotkey: "F7", SkipKey: "F7", SkipCount: "3"),
            out UiProblem? problem);

        CheckProblem("跳过键等于启动热键时拒绝", plan, problem, "status.blocked");
        Program.Check("提示说明问题出在跳过键", problem != null && problem.Text.Contains("跳过键"));

        plan = StartPlanner.TryCreate(
            new StartRequest(slots, ResetHotkey: "F9", SkipKey: "F9", SkipCount: "3"),
            out problem);
        CheckProblem("跳过键等于重置热键时拒绝", plan, problem, "status.blocked");
    }

    private static void RejectsBadSkipCount()
    {
        SlotState[] slots = { Slot(1, "Down") };

        StartPlan? plan = StartPlanner.TryCreate(
            new StartRequest(slots, SkipKey: "Down", SkipCount: "abc"),
            out UiProblem? problem);

        CheckProblem("固定前缀不是整数时拒绝", plan, problem, "status.badSkipCount");
        Program.Check("固定前缀问题属于提示级", problem?.Severity == UiProblemSeverity.Warning);
        Program.Check("固定前缀错误提示可读", problem != null && problem.Text.Contains("固定前缀"));
    }

    private static void ResolvesSkipCount()
    {
        SlotState[] slots =
        {
            Slot(1, "Down", done: 40),
            Slot(2, "Enter", done: 7),
            Slot(3, "Space", enabled: false, done: 99),
        };

        StartPlan? plan = StartPlanner.TryCreate(
            new StartRequest(slots, SkipKey: "Down"),
            out UiProblem? problem);

        Program.Check("固定前缀留空时生成计划", plan != null, problem?.Text);
        if (plan == null) return;

        Program.Equal("前缀为空时只跳过累计进度", 40, plan.SkipCount);
        Program.Check("需要跳过时带上跳过键动作", plan.SkipTokens is { Count: > 0 });

        StartPlan? prefixed = StartPlanner.TryCreate(new StartRequest(slots, SkipKey: "Down", SkipCount: "5"), out _);
        Program.Check("固定前缀会加上累计进度", prefixed?.SkipCount == 45);

        StartPlan? negative = StartPlanner.TryCreate(new StartRequest(slots, SkipKey: "Down", SkipCount: "-5"), out _);
        Program.Check("负数前缀当 0 处理", negative?.SkipCount == 40);

        StartPlan? first = StartPlanner.TryCreate(
            new StartRequest(new[] { Slot(1, "Down") }, SkipKey: "Down", SkipCount: "5"), out _);
        StartPlan? second = StartPlanner.TryCreate(
            new StartRequest(new[] { Slot(1, "Down", done: 9) }, SkipKey: "Down", SkipCount: "5"), out _);
        StartPlan? third = StartPlanner.TryCreate(
            new StartRequest(new[] { Slot(1, "Down", done: 18) }, SkipKey: "Down", SkipCount: "5"), out _);
        Program.Equal("第一轮固定前缀跳过 5 项", 5, first?.SkipCount);
        Program.Equal("第二轮跳过 9 + 5 项", 14, second?.SkipCount);
        Program.Equal("第三轮跳过 18 + 5 项", 23, third?.SkipCount);

        StartPlan? overflow = StartPlanner.TryCreate(
            new StartRequest(new[] { Slot(1, "Down", done: int.MaxValue) }, SkipKey: "Down", SkipCount: "5"), out _);
        Program.Equal("前缀加累计进度不溢出", int.MaxValue, overflow?.SkipCount);
    }

    private static void WarnsMissingTarget()
    {
        SlotState[] slots = { Slot(1, "Down") };

        StartPlan? plan = StartPlanner.TryCreate(
            new StartRequest(slots, StartHotkey: "Ctrl+F7", TargetUsable: false),
            out UiProblem? problem);

        CheckProblem("没有目标窗口时拒绝启动", plan, problem, "status.noTarget");
        Program.Check("提示里带上启动热键", problem != null && problem.Text.Contains("Ctrl+F7"));
    }

    private static void ClonesSlots()
    {
        var slot = new SlotState { Index = 1, Enabled = true, Key = "Down", Interval = 0.02, MaxCount = 9 };

        StartPlan? plan = StartPlanner.TryCreate(new StartRequest(new[] { slot }), out _);

        Program.Check("计划里的槽位是副本", plan != null && !ReferenceEquals(plan.Slots[0], slot));
        if (plan == null) return;

        slot.Key = "Enter";
        Program.Equal("改界面数据不影响已生成的计划", "Down", plan.Slots[0].Key);
    }
}
