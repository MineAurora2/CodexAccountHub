namespace CodexAccountSwitcher.Core;

public enum DesktopHandoffPhase { Switching, Starting, Recovering, Finishing, Completed }

public sealed record DesktopHandoffState(Guid ID, DateTimeOffset StartedAt, string Stage,
    string Detail, bool CanEndWaiting = false, DesktopHandoffPhase Phase = DesktopHandoffPhase.Switching);

public sealed partial class CoreClient
{
    private readonly object handoffLock = new();
    private DesktopHandoffState? desktopHandoff;
    private CancellationTokenSource? handoffWait;
    private bool manualHandoff;
    private bool handoffFinished;
    public DesktopHandoffState? DesktopHandoff => Volatile.Read(ref desktopHandoff);

    private void BeginHandoff(bool manual = false)
    {
        lock (handoffLock) {
            if (desktopHandoff != null) {
                if (manual) throw new InvalidOperationException("账号正在切换，请等待当前操作完成。");
                return;
            }
            manualHandoff = manual;
            handoffFinished = false;
            desktopHandoff = new(Guid.NewGuid(), DateTimeOffset.UtcNow, "正在准备账号切换", "请等待客户端启动和会话恢复完成。");
        }
        NotifyHandoff();
    }

    private void NotifyHandoff() => context.Post(_ => Changed?.Invoke(), null);

    private void UpdateHandoff(Guid id, string stage, string detail, bool canEnd = false,
        DesktopHandoffPhase? phase = null)
    {
        lock (handoffLock) {
            if (desktopHandoff?.ID != id) return;
            if (handoffWait?.IsCancellationRequested == true) return;
            desktopHandoff = desktopHandoff with { Stage = stage, Detail = detail, CanEndWaiting = canEnd,
                Phase = phase ?? desktopHandoff.Phase };
        }
        NotifyHandoff();
    }

    private void FinishHandoff(Guid? id = null)
    {
        lock (handoffLock) {
            if (id != null && desktopHandoff?.ID != id) return;
            desktopHandoff = null;
            manualHandoff = false;
            handoffFinished = false;
        }
        NotifyHandoff();
    }

    public void EndDesktopWaiting()
    {
        lock (handoffLock) {
            if (desktopHandoff?.CanEndWaiting != true || handoffWait == null) return;
            desktopHandoff = desktopHandoff with { CanEndWaiting = false, Stage = "正在结束等待",
                Detail = "正在完成收尾。已发送的继续消息仍可能在客户端执行。" };
            handoffWait.Cancel();
        }
        NotifyHandoff();
    }

    private async Task ReopenAndRecoverAsync()
    {
        BeginHandoff();
        var id = DesktopHandoff!.ID;
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        lock (handoffLock) handoffWait = wait;
        try {
            UpdateHandoff(id, "正在等待客户端界面", "账号已生效，等待 Codex 主窗口显示并响应。", true, DesktopHandoffPhase.Starting);
            try {
                string? launchFailure = null;
                try { await desktop.OpenAsync(wait.Token); }
                catch (Exception ex) when (ex is not OperationCanceledException) { launchFailure = ex.Message; }
                await desktop.WaitForReadyAsync(wait.Token, detail => UpdateHandoff(id, "正在等待客户端界面",
                    launchFailure == null ? detail : launchFailure + "\n" + detail, true));
                UpdateHandoff(id, "正在恢复客户端会话", "正在确认所有待恢复会话重新开始执行。", true, DesktopHandoffPhase.Recovering);
                await sessionRecovery.ResumeAsync(wait.Token, waitUntilConfirmed: true,
                    progress: detail => UpdateHandoff(id, "正在恢复客户端会话", detail, true));
                UpdateHandoff(id, "正在完成账号切换", "等待 Codex 客户端界面完整加载。", true, DesktopHandoffPhase.Finishing);
                await desktop.WaitForReadyAsync(wait.Token,
                    detail => UpdateHandoff(id, "正在完成账号切换", detail, true),
                    requireLoadedInterface: true);
                UpdateHandoff(id, "切换完成", sessionRecovery.Status ?? "客户端界面已就绪。", phase: DesktopHandoffPhase.Completed);
                // Allow the completed state to be presented before the host reply releases the operation lock.
                var presented = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                context.Post(_ => presented.TrySetResult(), null);
                await presented.Task.WaitAsync(wait.Token);
                await Task.Delay(TimeSpan.FromMilliseconds(250), wait.Token);
            }
            catch (OperationCanceledException) when (wait.IsCancellationRequested) { throw; }
            catch (Exception ex) {
                UpdateHandoff(id, "启动或恢复遇到异常", ex.Message + "\n继续等待；可点击“结束等待”完成收尾。", true);
                await Task.Delay(Timeout.InfiniteTimeSpan, wait.Token);
            }
        }
        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested) {
            sessionRecovery.DiscardPending();
            MessageLog.Add("账号切换", "已结束等待，客户端启动或会话恢复未全部确认。账号仍生效，已发送的继续消息仍可能执行。");
            throw new IOException("已结束等待，客户端启动或会话恢复未全部确认。所选账号仍然生效。");
        }
        finally {
            lock (handoffLock) { if (ReferenceEquals(handoffWait, wait)) handoffWait = null; }
            MessageLog.RecordState("desktopResume", "会话恢复", sessionRecovery.Status);
        }
    }
}
