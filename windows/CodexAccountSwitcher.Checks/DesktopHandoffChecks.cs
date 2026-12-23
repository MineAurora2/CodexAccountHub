using System.Diagnostics;
using System.Text.Json;
using CodexAccountSwitcher.Core;
using static CodexAccountSwitcher.Checks.CheckSupport;

namespace CodexAccountSwitcher.Checks;

internal static class DesktopHandoffChecks
{
    private sealed class InlineContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }

    internal static async Task RunAsync()
    {
        var startedAt = DateTimeOffset.UtcNow;
        var state = new DesktopHandoffState(Guid.NewGuid(), startedAt, "waiting", "", true);
        Require(!state.HasEndWaitingDelayElapsed(startedAt.AddSeconds(15).AddTicks(-1))
            && state.HasEndWaitingDelayElapsed(startedAt.AddSeconds(15)),
            "The end-waiting delay must expire at exactly 15 seconds, never before.");
        foreach (var mode in new[] { "manual", "automatic", "waiting" }) {
            var root = Path.Combine(Path.GetTempPath(), "switcher-handoff-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(Path.Combine(root, "handoff-host-fixture"), mode);
            CoreClient client;
            var clockTicks = startedAt.UtcTicks;
            var previous = SynchronizationContext.Current;
            try {
                SynchronizationContext.SetSynchronizationContext(new InlineContext());
                client = new CoreClient(Environment.ProcessPath!, root, Path.Combine(root, "active"),
                    desktopController: new DesktopController(_ => throw new IOException("模拟客户端无法启动")),
                    now: () => new DateTimeOffset(Interlocked.Read(ref clockTicks), TimeSpan.Zero));
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
            try {
                await using (client) {
                    var operation = mode == "automatic" ? client.InitializeAsync() : client.CommandAsync("switch", Guid.NewGuid());
                    await UntilAsync(() => client.DesktopHandoff != null);
                    var id = client.DesktopHandoff!.ID;
                    foreach (var action in new Func<Task>[] {
                        () => client.CommandAsync("refresh"),
                        () => client.CommandAsync("switch", Guid.NewGuid()),
                        () => client.SetAccountNoteAsync(Guid.NewGuid(), "blocked"),
                        () => client.SetAutoSwitchSettingsAsync(new())
                    }) {
                        try { await action(); throw new Exception("A command bypassed the handoff gate."); }
                        catch (InvalidOperationException) { }
                    }
                    Require(client.DesktopHandoff!.ID == id, "Rejected reentry must not replace or reset the current handoff.");
                    if (mode == "waiting") {
                        await UntilAsync(() => client.DesktopHandoff?.CanEndWaiting == true);
                        Require(client.DesktopHandoff!.Phase == DesktopHandoffPhase.Starting,
                            "Startup exceptions must retain the actual startup phase for presentation.");
                        Interlocked.Exchange(ref clockTicks, startedAt.AddSeconds(15).AddTicks(-1).UtcTicks);
                        client.EndDesktopWaiting();
                        Require(client.DesktopHandoff?.CanEndWaiting == true && !operation.IsCompleted
                            && !File.Exists(Path.Combine(root, "reply")),
                            "Direct end-waiting calls before 15 seconds must leave the handoff running.");
                        Interlocked.Exchange(ref clockTicks, startedAt.AddSeconds(15).UtcTicks);
                        client.EndDesktopWaiting();
                        Require(client.DesktopHandoff?.Phase == DesktopHandoffPhase.Starting
                            && client.DesktopHandoff?.CanEndWaiting == false,
                            "Ending waiting must preserve the unfinished phase instead of reporting subsequent stages as completed.");
                    }
                    else await File.WriteAllTextAsync(Path.Combine(root, "release"), "yes");
                    await UntilAsync(() => File.Exists(Path.Combine(root, "finishing")));
                    Require(client.DesktopHandoff != null && (mode == "automatic" || !operation.IsCompleted),
                        "Switch-finished events must not release the gate before the final busy snapshot/command cleanup.");
                    await File.WriteAllTextAsync(Path.Combine(root, "finish"), "yes");
                    await operation.WaitAsync(TimeSpan.FromSeconds(5));
                    await UntilAsync(() => client.DesktopHandoff == null);
                    if (mode == "waiting") {
                        Require(File.ReadAllText(Path.Combine(root, "reply")).Contains("已结束等待"), "End waiting must return a platform failure rather than success.");
                        Require(client.MessageLog.Read().Any(entry => entry.Message.Contains("已结束等待")), "Explicit ending must record an incomplete outcome.");
                    }
                    Require(File.ReadAllLines(Path.Combine(root, "commands")).All(command => command is "switch" or "initialize" or "platformReply"),
                        "Blocked commands must never reach the host.");
                }
            }
            finally { SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root); }
        }
        await VerifyCloseWaitingAsync();
        Console.WriteLine("PASS: manual and automatic handoff protocol locks, command rejection, explicit ending, backend cleanup and independent operation IDs.");
    }

    private static async Task VerifyCloseWaitingAsync()
    {
        foreach (var mode in new[] { "close-manual", "close-automatic", "close-cancel", "close-dispose" }) {
            var root = Path.Combine(Path.GetTempPath(), "switcher-close-handoff-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(Path.Combine(root, "handoff-host-fixture"), mode);
            await File.WriteAllTextAsync(Path.Combine(root, "finish"), "yes");
            var running = 1;
            var queries = 0;
            var started = DateTimeOffset.UtcNow;
            var clockTicks = started.UtcTicks;
            var notices = 0;
            var desktop = new DesktopController(_ => Task.FromResult(new DesktopInstallation(Path.Combine(root, "Codex.exe")))) {
                FindCloseProcesses = _ => {
                    Interlocked.Increment(ref queries);
                    if (Volatile.Read(ref running) != 0) throw new System.ComponentModel.Win32Exception(5);
                    return [];
                }
            };
            CoreClient client;
            var previous = SynchronizationContext.Current;
            try {
                SynchronizationContext.SetSynchronizationContext(new InlineContext());
                client = new CoreClient(Environment.ProcessPath!, root, Path.Combine(root, "active"),
                    desktopController: desktop, now: () => new DateTimeOffset(Interlocked.Read(ref clockTicks), TimeSpan.Zero));
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
            client.Notification += (_, _) => Interlocked.Increment(ref notices);
            try {
                var operation = mode == "close-automatic" ? client.InitializeAsync() : client.CommandAsync("switch", Guid.NewGuid());
                await UntilAsync(() => client.DesktopHandoff?.Phase == DesktopHandoffPhase.WaitingForExit && Volatile.Read(ref notices) == 1);
                Require(client.DesktopHandoff is { CanEndWaiting: true } && !File.Exists(Path.Combine(root, "reply")),
                    "Waiting for manual exit must keep the platform call and credential switch pending.");
                client.EndDesktopWaiting();
                Require(client.DesktopHandoff?.CanEndWaiting == true,
                    "Close cancellation must preserve the existing 15-second button delay.");
                await Task.Delay(1100);
                Require(!operation.IsCompleted && !File.Exists(Path.Combine(root, "reply")) && notices == 1 && queries >= 4,
                    "Unreadable processes must remain pending with continued polling and one notification.");
                if (mode == "close-dispose") {
                    await client.DisposeAsync();
                    try { await operation; throw new Exception("Disposed waiting must not succeed."); }
                    catch (OperationCanceledException) { }
                    Require(client.DesktopHandoff == null && !File.Exists(Path.Combine(root, "activated")),
                        "Application exit must clear waiting without activating credentials.");
                    continue;
                }
                if (mode == "close-cancel") {
                    Interlocked.Exchange(ref clockTicks, started.AddSeconds(15).UtcTicks);
                    client.EndDesktopWaiting();
                    try { await operation.WaitAsync(TimeSpan.FromSeconds(5)); throw new Exception("Cancelled close must not succeed."); }
                    catch (IOException ex) when (ex.Message.Contains("原账号未更改")) { }
                    Volatile.Write(ref running, 0);
                    Require(File.ReadAllText(Path.Combine(root, "reply")).Contains("原账号未更改")
                        && !File.Exists(Path.Combine(root, "activated")),
                        "Cancelling before credential activation must reply with failure and preserve the original account.");
                }
                else {
                    Volatile.Write(ref running, 0);
                    await operation.WaitAsync(TimeSpan.FromSeconds(5));
                    Require(File.ReadAllText(Path.Combine(root, "reply")) == "success" && File.Exists(Path.Combine(root, "activated")),
                        "Confirmed process exit must continue the existing switch automatically.");
                }
                await UntilAsync(() => client.DesktopHandoff == null);
                Require(notices == 1, "A handoff must notify about manual exit only once.");
            }
            finally {
                if (mode != "close-dispose") await client.DisposeAsync();
                SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root);
            }
        }
        Console.WriteLine("PASS: close-stage manual/automatic waiting, query errors, one notification, automatic continuation, cancellation and application exit.");
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }

    internal static async Task VerifyLoadedInterfaceAsync(string root, DesktopController desktop)
    {
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "handoff-host-fixture"), "finishing-delay");
        await File.WriteAllTextAsync(Path.Combine(root, "finish"), "yes");
        await using var client = new CoreClient(Environment.ProcessPath!, root, Path.Combine(root, "active"),
            desktopController: desktop);
        Require(client.LoadedInterfaceWaitTimeout == TimeSpan.FromSeconds(90),
            "The final interface check must have a 90-second default budget.");
        var finishing = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completionWasLocked = false;
        client.Changed += () => {
            if (client.DesktopHandoff?.Phase == DesktopHandoffPhase.Finishing)
                finishing.TrySetResult(Stopwatch.GetTimestamp());
            if (client.DesktopHandoff is { Phase: DesktopHandoffPhase.Completed, CanEndWaiting: false }) {
                completionWasLocked = !File.Exists(Path.Combine(root, "reply"));
                completed.TrySetResult(Stopwatch.GetTimestamp());
            }
        };

        var operation = client.CommandAsync("switch", Guid.NewGuid());
        var started = await finishing.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await Task.Delay(3100);
        Require(client.DesktopHandoff is { Phase: DesktopHandoffPhase.Finishing, CanEndWaiting: true }
            && !operation.IsCompleted && !File.Exists(Path.Combine(root, "reply")),
            "A responsive window with unfinished content must keep the handoff locked beyond the old three-second delay.");
        var completedAt = await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Require(Stopwatch.GetElapsedTime(started, completedAt) >= TimeSpan.FromSeconds(3)
            && completionWasLocked,
            "Completion must wait for usable client content while the operation remains locked.");
        await operation.WaitAsync(TimeSpan.FromSeconds(5));
        Require(Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(3)
            && client.DesktopHandoff == null
            && File.ReadAllText(Path.Combine(root, "reply")) == "success",
            "A successful handoff must wait for the loaded interface before completion and unlocking.");
        Console.WriteLine("PASS: delayed client content keeps final stage locked until interface readiness, then completion and unlock.");
    }

    internal static async Task VerifyUnloadedInterfaceAsync(string root, DesktopController desktop, bool cancel)
    {
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "handoff-host-fixture"), "finishing-delay");
        await File.WriteAllTextAsync(Path.Combine(root, "finish"), "yes");
        var startedAt = DateTimeOffset.UtcNow;
        var clockTicks = startedAt.UtcTicks;
        await using var client = new CoreClient(Environment.ProcessPath!, root, Path.Combine(root, "active"),
            desktopController: desktop,
            now: () => new DateTimeOffset(Interlocked.Read(ref clockTicks), TimeSpan.Zero)) {
            // Shorten only the test budget; startup and recovery still follow their normal paths.
            LoadedInterfaceWaitTimeout = TimeSpan.FromMilliseconds(1500)
        };
        await VerifyAsync();

        async Task VerifyAsync()
        {
            var finishing = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completed = false;
            var completionDetail = "";
            client.Changed += () => {
                if (client.DesktopHandoff?.Phase == DesktopHandoffPhase.Finishing)
                    finishing.TrySetResult(Stopwatch.GetTimestamp());
                if (client.DesktopHandoff?.Phase == DesktopHandoffPhase.Completed) {
                    completionDetail = client.DesktopHandoff.Detail;
                    completed = true;
                }
            };
            var operation = client.CommandAsync("switch", Guid.NewGuid());
            var started = await finishing.Task.WaitAsync(TimeSpan.FromSeconds(8));
            if (cancel) {
                Interlocked.Exchange(ref clockTicks, startedAt.AddSeconds(15).UtcTicks);
                client.EndDesktopWaiting();
            }
            await operation.WaitAsync(TimeSpan.FromSeconds(5));
            Require(client.DesktopHandoff == null, "Final-stage timeout or cancellation must release the handoff lock after cleanup.");
            if (cancel) {
                Require(!completed && File.ReadAllText(Path.Combine(root, "reply")).Contains("已结束等待")
                    && !client.MessageLog.Read().Any(entry => entry.Message.Contains("已跳过界面检测")),
                    "Manual cancellation must remain incomplete and must not be mistaken for an automatic timeout skip.");
            }
            else {
                Require(Stopwatch.GetElapsedTime(started) >= client.LoadedInterfaceWaitTimeout
                    && completed && completionDetail.Contains("已跳过界面检测")
                    && File.ReadAllText(Path.Combine(root, "reply")) == "success"
                    && client.MessageLog.Read().Any(entry => entry.Message.Contains("已跳过界面检测")),
                    "An unloaded interface must be skipped only after its budget, then logged and completed successfully.");
            }
        }
        Console.WriteLine(cancel
            ? "PASS: manual cancellation during final interface detection remains incomplete and unlocks after cleanup."
            : "PASS: final interface timeout skips detection, logs the outcome and completes the handoff successfully.");
    }

    internal static async Task<int> RunHostFixtureAsync(string root)
    {
        var mode = File.ReadAllText(Path.Combine(root, "handoff-host-fixture"));
        async Task Send(object message) {
            await Console.Out.WriteLineAsync(JsonSerializer.Serialize(message));
            await Console.Out.FlushAsync();
        }
        async Task Start() {
            await Send(new { kind = "switchStarted" });
            await Send(new { kind = "snapshot", state = AccountSnapshot.Empty with { IsMutating = true } });
        }
        async Task Finish() {
            await Send(new { kind = "switchFinished" });
            await File.WriteAllTextAsync(Path.Combine(root, "finishing"), "yes");
            await UntilAsync(() => File.Exists(Path.Combine(root, "finish")));
            await Send(new { kind = "snapshot", state = AccountSnapshot.Empty });
        }
        int switchID = 0;
        while (await Console.In.ReadLineAsync() is { } line) {
            using var doc = JsonDocument.Parse(line);
            var message = doc.RootElement;
            var command = message.GetProperty("command").GetString()!;
            var id = message.GetProperty("id").GetInt32();
            await File.AppendAllTextAsync(Path.Combine(root, "commands"), command + "\n");
            if (mode == "close-automatic" && command == "initialize") {
                switchID = id;
                await Start();
                await Send(new { kind = "platform", id = 999, method = "closeDesktop" });
            }
            else if (mode == "automatic") {
                await Start();
                await Send(new { kind = "completed", id });
                await UntilAsync(() => File.Exists(Path.Combine(root, "release")));
                await Finish();
            }
            else if (command == "switch") {
                switchID = id;
                await Start();
                if (mode.StartsWith("close-", StringComparison.Ordinal))
                    await Send(new { kind = "platform", id = 999, method = "closeDesktop" });
                else if (mode is "waiting" or "finishing-delay")
                    await Send(new { kind = "platform", id = 999, method = "reopenDesktop" });
                else {
                    await UntilAsync(() => File.Exists(Path.Combine(root, "release")));
                    await Finish();
                    await Send(new { kind = "completed", id });
                }
            }
            else if (command == "platformReply") {
                var result = message.TryGetProperty("error", out var error) ? error.GetString() : "success";
                await File.WriteAllTextAsync(Path.Combine(root, "reply"), result);
                if (mode.StartsWith("close-", StringComparison.Ordinal) && result == "success")
                    await File.WriteAllTextAsync(Path.Combine(root, "activated"), "target");
                await Finish();
                if (mode.StartsWith("close-", StringComparison.Ordinal) && result != "success")
                    await Send(new { kind = "completed", id = switchID, error = result });
                else await Send(new { kind = "completed", id = switchID });
            }
        }
        return 0;
    }
}
