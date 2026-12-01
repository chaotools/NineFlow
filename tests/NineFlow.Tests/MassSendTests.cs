using NineFlow.Core;

namespace NineFlow.Tests;

internal static class MassSendTests
{
    public static void Run()
    {
        RunPlanner();
        RunStore();
        RunTemplate();
    }

    // ------------------------------------------------------------- 步骤规划器

    private static void RunPlanner()
    {
        var options = new MassSendOptions { CycleCount = 3, IntervalMs = 2500 };

        // 1) 图 + 文：完整 7 步
        Program.Check(
            "图+文模板生成计划",
            MassSendPlanner.TryCreatePlan(true, "你好", options, out var full, out string fullError),
            fullError);
        Program.Equal("图+文步骤数", 7, full!.CycleSteps.Count);
        Program.Equal("图+文循环次数", 3, full.CycleCount);
        Program.Equal("图+文间隔保留", 2500, full.IntervalMs);

        var steps = full.CycleSteps;
        Program.Check("第 1 步跳列表底部", Describe(steps[0]).Contains("Alt+End"), Describe(steps[0]));
        Program.Equal("第 1 步延时", MassSendPlanner.ListJumpDelayMs, steps[0].DelayAfterMs);
        Program.Check("第 2 步装图片", steps[1].ClipboardImage, Describe(steps[1]));
        Program.Check("第 3 步粘贴图片", Describe(steps[2]).Contains("Ctrl+V"), Describe(steps[2]));
        Program.Equal("粘贴后延时", MassSendPlanner.PasteDelayMs, steps[2].DelayAfterMs);
        Program.Equal("第 4 步发送图片", "Enter", Describe(steps[3]));
        Program.Check("第 5 步装文字", steps[4].ClipboardText == "你好", Describe(steps[4]));
        Program.Check("第 6 步粘贴文字", Describe(steps[5]).Contains("Ctrl+V"), Describe(steps[5]));
        Program.Equal("第 7 步发送文字", "Enter", Describe(steps[6]));
        Program.Equal("发送后延时", MassSendPlanner.SendDelayMs, steps[6].DelayAfterMs);

        // 2) 纯文字：没有图片步骤
        Program.Check("纯文字模板生成计划",
            MassSendPlanner.TryCreatePlan(false, "内容", options, out var textOnly, out string _), "");
        Program.Equal("纯文字步骤数", 4, textOnly!.CycleSteps.Count);
        Program.Check("纯文字不装图片", textOnly.CycleSteps.All(step => !step.ClipboardImage), "");
        Program.Equal("纯文字剪贴板内容", "内容", textOnly.CycleSteps[1].ClipboardText);

        // 3) 仅图片：没有文字步骤
        Program.Check("仅图片模板生成计划",
            MassSendPlanner.TryCreatePlan(true, "", options, out var imageOnly, out string _), "");
        Program.Equal("仅图片步骤数", 4, imageOnly!.CycleSteps.Count);
        Program.Check("仅图片第 2 步装图", imageOnly.CycleSteps[1].ClipboardImage, "");
        Program.Check("仅图片无文字步骤", imageOnly.CycleSteps.All(step => step.ClipboardText == null), "");

        // 4) Ctrl+Enter 发送键
        var ctrlOptions = new MassSendOptions { CycleCount = 2, IntervalMs = 2500, SendWithCtrlEnter = true };
        Program.Check("Ctrl+Enter 模板生成计划",
            MassSendPlanner.TryCreatePlan(false, "内容", ctrlOptions, out var ctrlPlan, out string _), "");
        Program.Equal("发送键改为 Ctrl+Enter", "Ctrl+Enter", Describe(ctrlPlan!.CycleSteps[3]));

        // 5) 参数校验
        Program.Check("空模板被拒绝",
            !MassSendPlanner.TryCreatePlan(false, "   ", options, out _, out string emptyError), "");
        Program.Check("空模板错误可读", emptyError.Contains("内容"), emptyError);
        Program.Check("次数 0 被拒绝",
            !MassSendPlanner.TryCreatePlan(false, "内容", new MassSendOptions { CycleCount = 0 }, out _, out string zeroError), "");
        Program.Check("负次数被拒绝",
            !MassSendPlanner.TryCreatePlan(false, "内容", new MassSendOptions { CycleCount = -3 }, out _, out string negativeError), "");

        // 6) 间隔低于下限自动拉到下限
        Program.Check("过小间隔生成计划",
            MassSendPlanner.TryCreatePlan(false, "内容", new MassSendOptions { CycleCount = 2, IntervalMs = 50 }, out var clamped, out string _), "");
        Program.Equal("间隔拉到下限", MassSendOptions.MinIntervalMs, clamped!.IntervalMs);

        // 7) 文字进剪贴板不走按键解析，逗号花括号原样保留
        string tricky = "a,b,{Enter},^v";
        Program.Check("特殊字符模板生成计划",
            MassSendPlanner.TryCreatePlan(false, tricky, options, out var trickyPlan, out string _), "");
        Program.Equal("剪贴板文字原样保留", tricky, trickyPlan!.CycleSteps[1].ClipboardText);
    }

    // ------------------------------------------------------------- 模板存储

    private static void RunStore()
    {
        string dir = Path.Combine(Path.GetTempPath(), "nineflow-masssend-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = MassSendStore.At(dir);

            // 1) 空目录：空列表 + 默认设置
            var initial = store.Load();
            Program.Equal("空目录模板数", 0, initial.Count);
            Program.Equal("默认会话数", MassSendOptions.DefaultCycleCount, store.Settings.CycleCount);

            // 2) 保存 + 往返
            var withImage = new MassSendTemplate { Name = "年检通知", Text = "尊敬的客户…" };
            byte[] png = [1, 2, 3, 4, 5];
            store.SaveImage(withImage, png);
            var textOnly = new MassSendTemplate { Name = "收到", Text = "您好，资料已收到。" };
            store.Settings = new MassSendOptions { CycleCount = 7, IntervalMs = 2000, SendWithCtrlEnter = true };
            store.SaveAll(new List<MassSendTemplate> { withImage, textOnly });

            Program.Check("图片文件已写入", File.Exists(Path.Combine(dir, withImage.ImageFile)), withImage.ImageFile);
            Program.Equal("图片文件按 Id 命名", withImage.Id + ".png", withImage.ImageFile);

            var reloaded = store.Load();
            Program.Equal("往返模板数", 2, reloaded.Count);
            Program.Equal("往返模板 1 名称", "年检通知", reloaded[0].Name);
            Program.Equal("往返模板 1 文字", "尊敬的客户…", reloaded[0].Text);
            Program.Equal("往返模板 1 图片名", withImage.ImageFile, reloaded[0].ImageFile);
            Program.Equal("往返模板 2 文字", "您好，资料已收到。", reloaded[1].Text);
            Program.Equal("往返设置会话数", 7, store.Settings.CycleCount);
            Program.Equal("往返设置间隔", 2000, store.Settings.IntervalMs);
            Program.Check("往返设置发送键", store.Settings.SendWithCtrlEnter, "");

            byte[]? readBack = store.ReadImage(reloaded[0]);
            Program.Check("图片字节往返", readBack != null && readBack.SequenceEqual(png), "");

            // 3) 保存时清理孤儿图片
            File.WriteAllBytes(Path.Combine(dir, "orphan.png"), [9, 9]);
            store.SaveAll(reloaded);
            Program.Check("孤儿图片被清理", !File.Exists(Path.Combine(dir, "orphan.png")), "");
            Program.Check("引用中的图片保留", File.Exists(Path.Combine(dir, reloaded[0].ImageFile)), "");

            // 4) 图片文件丢失：模板还在，读取返回 null
            File.Delete(Path.Combine(dir, reloaded[0].ImageFile));
            var afterLoss = store.Load();
            Program.Equal("丢图后模板仍在", 2, afterLoss.Count);
            Program.Check("丢图后读取返回 null", store.ReadImage(afterLoss[0]) == null, "");

            // 5) 删除图片与模板文件
            var fresh = new MassSendTemplate { Name = "临时", Text = "x" };
            store.SaveImage(fresh, [7, 8]);
            store.DeleteImage(fresh);
            Program.Check("删除图片清空标记", !fresh.HasImage, "");
            Program.Check("删除图片移除文件", !File.Exists(Path.Combine(dir, fresh.Id + ".png")), "");

            // 6) 损坏的 JSON：返回空并隔离留档
            string corrupt = Path.Combine(dir, "templates.json");
            File.WriteAllText(corrupt, "{ not valid json !!");
            var broken = MassSendStore.At(dir).Load();
            Program.Equal("损坏文件返回空列表", 0, broken.Count);
            Program.Check("损坏文件被隔离留档", Directory.GetFiles(dir, "templates.json.corrupt-*").Length > 0, "");
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception)
            {
                // 临时目录清理失败不影响测试结论
            }
        }
    }

    // ------------------------------------------------------------- 模板模型

    private static void RunTemplate()
    {
        var both = new MassSendTemplate { Text = "内容", ImageFile = "a.png" };
        Program.Equal("图文徽标", UiText.T("masssend.badge.imageText"), both.TypeBadge);
        Program.Check("图文不视为空", !both.IsEmpty, "");

        var textOnly = new MassSendTemplate { Text = "内容" };
        Program.Equal("纯文字徽标", UiText.T("masssend.badge.textOnly"), textOnly.TypeBadge);

        var imageOnly = new MassSendTemplate { ImageFile = "a.png" };
        Program.Equal("仅图片徽标", UiText.T("masssend.badge.imageOnly"), imageOnly.TypeBadge);

        var empty = new MassSendTemplate();
        Program.Equal("空模板徽标", UiText.T("masssend.badge.empty"), empty.TypeBadge);
        Program.Check("空模板视为空", empty.IsEmpty, "");

        var named = new MassSendTemplate { Name = "活动通知", Text = "详情见附件", ImageFile = "a.png" };
        Program.Equal("摘要优先用名称", "活动通知", named.Summary());

        var longText = new MassSendTemplate { Text = new string('字', 30) };
        Program.Check("无名称摘要截断加省略号", longText.Summary().EndsWith("…"), longText.Summary());

        var imageNamed = new MassSendTemplate { ImageFile = "poster.png" };
        Program.Equal("无名称无文字用图片名", "poster.png", imageNamed.Summary());
    }

    private static string Describe(MassSendStep step) =>
        step.Keys == null ? string.Empty : SendSpec.Describe(step.Keys);
}
