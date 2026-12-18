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
        foreach (var mode in new[] { "manual", "automatic", "waiting" }) {
            var root = Path.Combine(Path.GetTempPath(), "switcher-handoff-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(Path.Combine(root, "handoff-host-fixture"), mode);
            CoreClient client;
            var previous = SynchronizationContext.Current;
            try {
                SynchronizationContext.SetSynchronizationContext(new InlineContext());
                client = new CoreClient(Environment.ProcessPath!, root, Path.Combine(root, "active"),
                    desktopController: new DesktopController(_ => throw new IOException("模拟客户端无法启动")));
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
        Console.WriteLine("PASS: manual and automatic handoff protocol locks, command rejection, explicit ending, backend cleanup and independent operation IDs.");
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
            if (mode == "automatic") {
                await Start();
                await Send(new { kind = "completed", id });
                await UntilAsync(() => File.Exists(Path.Combine(root, "release")));
                await Finish();
            }
            else if (command == "switch") {
                switchID = id;
                await Start();
                if (mode is "waiting" or "finishing-delay")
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
                await Finish();
                await Send(new { kind = "completed", id = switchID });
            }
        }
        return 0;
    }
}
