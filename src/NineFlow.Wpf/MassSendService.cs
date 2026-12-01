using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using NineFlow.Core;

namespace NineFlow.Wpf;

public enum MassSendFinishKind
{
    Done,
    Stopped,
    Error,
}

public sealed record MassSendFinish(MassSendFinishKind Kind, int Sent, int Total, string? ErrorMessage);

/// <summary>
/// 群发执行器：在专用 STA 线程上按计划走「装剪贴板 → 发按键」的步骤循环。
/// 剪贴板操作要求 STA 线程，所以整个循环跑在独立线程里，不占 UI 线程、也不依赖窗口存活。
/// </summary>
public sealed class MassSendService : IDisposable
{
    private readonly object _gate = new();
    private readonly KeySender _sender = new();
    private CancellationTokenSource? _cts;

    public bool IsRunning { get; private set; }

    /// <summary>每完成一个会话回调（已完成数, 总数）。在群发线程上触发，UI 侧自行调度。</summary>
    public event Action<int, int>? Progress;

    /// <summary>结束回调（完成 / 手动停止 / 出错）。</summary>
    public event Action<MassSendFinish>? Finished;

    /// <summary>开始群发。已在运行时静默忽略。</summary>
    public void Start(MassSendPlan plan, byte[]? imagePng)
    {
        lock (_gate)
        {
            if (IsRunning) return;
            IsRunning = true;
            _cts = new CancellationTokenSource();
        }

        var thread = new Thread(() => RunLoop(plan, imagePng, _cts!.Token))
        {
            IsBackground = true,
            Name = "NineFlow-MassSend",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>请求停止。当前会话的剩余步骤会被跳过，已完成的计数保留。</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _cts?.Cancel();
        }
    }

    private void RunLoop(MassSendPlan plan, byte[]? imagePng, CancellationToken token)
    {
        int completed = 0;
        try
        {
            for (int cycle = 1; cycle <= plan.CycleCount; cycle++)
            {
                RunCycle(plan, imagePng, token);
                completed = cycle;
                Progress?.Invoke(cycle, plan.CycleCount);

                if (cycle < plan.CycleCount)
                {
                    Delay(plan.IntervalMs, token).Wait(token);
                }
            }

            lock (_gate)
            {
                IsRunning = false;
                DisposeCts();
            }

            Finished?.Invoke(new MassSendFinish(MassSendFinishKind.Done, completed, plan.CycleCount, null));
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                IsRunning = false;
                DisposeCts();
            }

            Finished?.Invoke(new MassSendFinish(MassSendFinishKind.Stopped, completed, plan.CycleCount, null));
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                IsRunning = false;
                DisposeCts();
            }

            Finished?.Invoke(new MassSendFinish(MassSendFinishKind.Error, completed, plan.CycleCount, ex.Message));
        }
    }

    private void RunCycle(MassSendPlan plan, byte[]? imagePng, CancellationToken token)
    {
        foreach (var step in plan.CycleSteps)
        {
            token.ThrowIfCancellationRequested();

            if (step.ClipboardImage)
            {
                // 图片文件丢失时按无图处理，跳过这一步而不是中断整轮
                if (imagePng != null) SetClipboardImage(imagePng);
            }
            else if (step.ClipboardText != null)
            {
                System.Windows.Clipboard.SetText(step.ClipboardText);
            }

            if (step.Keys is { Count: > 0 })
            {
                if (!_sender.Send(step.Keys, out string error))
                {
                    throw new InvalidOperationException(error);
                }
            }

            if (step.DelayAfterMs > 0)
            {
                Delay(step.DelayAfterMs, token).Wait(token);
            }
        }
    }

    private static void SetClipboardImage(byte[] png)
    {
        var image = new BitmapImage();
        using var stream = new MemoryStream(png);
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        System.Windows.Clipboard.SetImage(image);
    }

    private static Task Delay(int milliseconds, CancellationToken token)
    {
        return milliseconds <= 0 ? Task.CompletedTask : Task.Delay(milliseconds, token);
    }

    private void DisposeCts()
    {
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();
}
