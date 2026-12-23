namespace CodexAccountSwitcher.Core;

public enum DesktopHandoffPhase { Switching, Starting, Recovering, Finishing, Completed, WaitingForExit }

public sealed record DesktopHandoffState(Guid ID, DateTimeOffset StartedAt, string Stage,
    string Detail, bool CanEndWaiting = false, DesktopHandoffPhase Phase = DesktopHandoffPhase.Switching)
{
    public bool HasEndWaitingDelayElapsed(DateTimeOffset now) => now - StartedAt >= TimeSpan.FromSeconds(15);
}

public sealed partial class CoreClient
{
    private readonly object handoffLock = new();
    private DesktopHandoffState? desktopHandoff;
    private CancellationTokenSource? handoffWait;
    private bool manualHandoff;
    private bool handoffFinished;
    internal TimeSpan LoadedInterfaceWaitTimeout { get; init; } = TimeSpan.FromSeconds(90);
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
            desktopHandoff = new(Guid.NewGuid(), now(), "正在准备账号切换", "请等待客户端启动和会话恢复完成。");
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
            if (desktopHandoff?.CanEndWaiting != true || !desktopHandoff.HasEndWaitingDelayElapsed(now())
                || handoffWait == null) return;
            desktopHandoff = desktopHandoff with { CanEndWaiting = false, Stage = "正在结束等待",
                Detail = desktopHandoff.Phase == DesktopHandoffPhase.WaitingForExit
                    ? "正在取消本次切换，原账号未更改。"
                    : "正在完成收尾。已发送的继续消息仍可能在客户端执行。" };
            handoffWait.Cancel();
        }
        NotifyHandoff();
    }

    private async Task CloseDesktopForHandoffAsync(Guid id)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        lock (handoffLock) handoffWait = wait;
        try {
            await desktop.CloseForSwitchAsync(wait.Token, () => {
                const string instruction = "请在右下角系统托盘（含隐藏图标）中右键 Codex 图标，选择“退出”。";
                UpdateHandoff(id, "请手动退出 Codex", instruction
                    + "\n正在检测客户端及相关子进程，退出后自动继续。账号尚未更改。", true, DesktopHandoffPhase.WaitingForExit);
                MessageLog.Add("账号切换", "等待手动退出 Codex。" + instruction);
                context.Post(_ => Notification?.Invoke("请手动退出 Codex", instruction + "退出后将自动继续切换账号。"), null);
            });
            // Commit close success under the same lock as cancellation: a stale cancel
            // click must never cancel a subsequent credential write or reopen phase.
            lock (handoffLock) {
                wait.Token.ThrowIfCancellationRequested();
                if (desktopHandoff?.ID == id)
                    desktopHandoff = desktopHandoff with { CanEndWaiting = false, Phase = DesktopHandoffPhase.Switching,
                        Stage = "正在切换账号", Detail = "客户端已退出，正在继续切换账号。" };
                if (ReferenceEquals(handoffWait, wait)) handoffWait = null;
            }
            NotifyHandoff();
        }
        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested) {
            sessionRecovery.DiscardPending();
            MessageLog.Add("账号切换", "已取消本次切换，原账号未更改。");
            throw new IOException("已取消本次切换，原账号未更改。");
        }
        finally {
            lock (handoffLock) { if (ReferenceEquals(handoffWait, wait)) handoffWait = null; }
        }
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
                var completionDetail = sessionRecovery.Status ?? "客户端界面已就绪。";
                using (var interfaceWait = CancellationTokenSource.CreateLinkedTokenSource(wait.Token)) {
                    interfaceWait.CancelAfter(LoadedInterfaceWaitTimeout);
                    try {
                        await desktop.WaitForReadyAsync(interfaceWait.Token,
                            detail => UpdateHandoff(id, "正在完成账号切换", detail, true),
                            requireLoadedInterface: true);
                    }
                    catch (OperationCanceledException) when (interfaceWait.IsCancellationRequested && !wait.IsCancellationRequested) {
                        completionDetail = "等待客户端界面就绪已达 90 秒，已跳过界面检测并完成账号切换。";
                        MessageLog.Add("账号切换", completionDetail);
                    }
                }
                wait.Token.ThrowIfCancellationRequested();
                UpdateHandoff(id, "切换完成", completionDetail, phase: DesktopHandoffPhase.Completed);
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
