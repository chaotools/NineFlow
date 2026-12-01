namespace NineFlow.Core;

/// <summary>
/// 群发的一步动作：设置剪贴板（文字 / 图片）或发送一组按键，步骤之间由执行方按
/// DelayAfterMs 等待。纯数据，方便单元测试断言顺序与节奏。
/// </summary>
public sealed class MassSendStep
{
    private MassSendStep(string? clipboardText, bool clipboardImage, IReadOnlyList<SendToken>? keys, int delayAfterMs)
    {
        ClipboardText = clipboardText;
        ClipboardImage = clipboardImage;
        Keys = keys;
        DelayAfterMs = delayAfterMs;
    }

    public string? ClipboardText { get; }
    public bool ClipboardImage { get; }
    public IReadOnlyList<SendToken>? Keys { get; }
    public int DelayAfterMs { get; }

    public static MassSendStep SetClipboardText(string text) => new(text, false, null, 0);

    public static MassSendStep SetClipboardImage() => new(null, true, null, 0);

    public static MassSendStep Send(IReadOnlyList<SendToken> keys, int delayAfterMs) => new(null, false, keys, delayAfterMs);
}

/// <summary>一次群发运行的完整计划：每个会话要走的步骤 + 循环次数与间隔。</summary>
public sealed class MassSendPlan
{
    public required bool IncludeImage { get; init; }
    public required string Text { get; init; }
    public required int CycleCount { get; init; }
    public required int IntervalMs { get; init; }
    public required bool SendWithCtrlEnter { get; init; }
    public required IReadOnlyList<MassSendStep> CycleSteps { get; init; }
}

/// <summary>
/// 把模板内容 + 运行参数展开成可执行的步骤序列：
/// 每轮 = Alt+End 跳到会话列表底部（下一个没发过的会话）→ 粘贴图片 → 发送 → 粘贴文字 → 发送。
/// 纯函数，便于单元测试。
/// </summary>
public static class MassSendPlanner
{
    /// <summary>Alt+End 之后等列表定位稳定。</summary>
    public const int ListJumpDelayMs = 450;

    /// <summary>粘贴之后等输入框渲染，再发发送键。</summary>
    public const int PasteDelayMs = 250;

    /// <summary>发送之后等消息出去、会话跳顶，再进入下一轮。</summary>
    public const int SendDelayMs = 450;

    /// <summary>把模板与参数展开成每轮步骤。参数非法返回 false + 可直接展示的错误。</summary>
    public static bool TryCreatePlan(
        bool includeImage,
        string text,
        MassSendOptions options,
        out MassSendPlan? plan,
        out string error)
    {
        plan = null;
        error = string.Empty;

        bool hasText = !string.IsNullOrWhiteSpace(text);
        if (!includeImage && !hasText)
        {
            error = UiText.T("masssend.error.emptyTemplate");
            return false;
        }

        if (options.CycleCount < 1)
        {
            error = UiText.T("masssend.error.countInvalid");
            return false;
        }

        MassSendOptions safe = options.Clamped();

        string sendKeySpec = safe.SendWithCtrlEnter ? "^{Enter}" : "{Enter}";
        var steps = new List<MassSendStep>
        {
            Keys("!{End}", ListJumpDelayMs),
        };

        if (includeImage)
        {
            steps.Add(MassSendStep.SetClipboardImage());
            steps.Add(Keys("^v", PasteDelayMs));
            steps.Add(Keys(sendKeySpec, SendDelayMs));
        }

        if (hasText)
        {
            steps.Add(MassSendStep.SetClipboardText(text));
            steps.Add(Keys("^v", PasteDelayMs));
            steps.Add(Keys(sendKeySpec, SendDelayMs));
        }

        plan = new MassSendPlan
        {
            IncludeImage = includeImage,
            Text = text,
            CycleCount = safe.CycleCount,
            IntervalMs = safe.IntervalMs,
            SendWithCtrlEnter = safe.SendWithCtrlEnter,
            CycleSteps = steps,
        };
        return true;
    }

    private static MassSendStep Keys(string spec, int delayAfterMs)
    {
        if (!SendSpec.TryParse(spec, out var tokens, out string parseError) || tokens.Count == 0)
        {
            // 步骤里的按键写法都是固定常量，正常不可能解析失败；走到这里说明常量写错了
            throw new InvalidOperationException($"群发步骤按键解析失败：{spec}（{parseError}）");
        }

        return MassSendStep.Send(tokens, delayAfterMs);
    }
}
