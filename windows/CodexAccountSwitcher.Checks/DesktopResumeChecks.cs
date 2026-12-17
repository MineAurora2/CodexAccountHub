using System.Text;
using System.Text.Json;
using CodexAccountSwitcher.Core;
using static CodexAccountSwitcher.Checks.CheckSupport;

namespace CodexAccountSwitcher.Checks;

internal static partial class DesktopResumeChecks
{
    internal static async Task RunAsync()
    {
        await VerifyQuotaPausedAsync();
        var root = Path.Combine(Path.GetTempPath(), "switcher-desktop-resume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "sessions"));
        await File.WriteAllTextAsync(Path.Combine(root, "auth.json"), "{\"tokens\":{\"account_id\":\"account-a\"}}");
        var ct = CancellationToken.None;
        try
        {
            var active = Write(root, "active", "task_started");
            var complete = Write(root, "complete", "task_complete");
            var stopped = Write(root, "stopped", "turn_aborted");
            Write(root, "cli", "task_started", source: "cli");
            Write(root, "vscode", "task_started", origin: "codex_vscode");
            Write(root, "subagent", "task_started", source: "subAgent");
            Write(root, "other-account", "task_started", account: "account-b");
            var old = Write(root, "old", "task_started");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-8));
            var io = new FakeTransport();
            foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "sessions"), "*.jsonl"))
                if (path != old && !Path.GetFileName(path).Contains("other-account"))
                    io.Loaded.Add(Guid.Parse(Path.GetFileNameWithoutExtension(path)[^36..]));
            var recovery = new DesktopSessionRecovery(root, io);
            await recovery.CaptureAsync(ct);
            Require(recovery.PendingCount == 1, "Capture only running desktop threads; ignore unloaded historical and CLI/subagent chats.");
            Require(io.Prepared == 1 && io.Queued.Count == 0 && io.Woken.Count == 0,
                "Preparing before a switch must not send messages or wake a thread.");
            // Desktop rolls a thread into a new file when it is reopened under
            // another account. The final UUID is the rollout ID, not the thread ID.
            var migrated = Path.Combine(root, "sessions", Path.GetFileNameWithoutExtension(active) + "_" + Guid.NewGuid() + ".jsonl");
            File.Move(active, migrated);
            active = migrated;
            await recovery.CaptureAsync(ct);
            Require(recovery.PendingCount == 1,
                "A migrated filename ending in a different rollout UUID must still capture its loaded desktop thread.");
            io.OnWake = target => Append(target.Path, "task_complete", "new-turn");
            await recovery.ResumeAsync(ct, TimeSpan.FromSeconds(1));
            Require(io.Queued.Count == 1 && io.Queued[0].Path == active && io.Woken.Count == 1,
                "Resume the captured UUID in Desktop, including a fast turn that completes between polls.");
            Require(recovery.Status!.Contains("已继续 1 个"), "Report success only after a new execution record.");
            await recovery.ResumeAsync(ct, TimeSpan.Zero);
            Require(io.Queued.Count == 1, "Repeated completion callbacks must not enqueue twice.");
            var history = Path.Combine(root, "sessions", "history");
            Directory.CreateDirectory(history);
            var duplicate = Path.Combine(history, Path.GetFileName(active));
            File.Copy(active, duplicate);
            Append(duplicate, "task_started", "stale-duplicate");
            File.SetLastWriteTimeUtc(duplicate, DateTime.UtcNow.AddDays(-1));
            await recovery.CaptureAsync(ct);
            Require(recovery.PendingCount == 0, "An older duplicate rollout must not resurrect a completed live thread.");

            // Creator identity never changes on resume. A thread continued under another account
            // must still be captured on the next switch if the desktop is actively running it.
            var continued = Write(root, "continued-other-account", "task_started", account: "account-b");
            io.Loaded.Add(Guid.Parse(Path.GetFileNameWithoutExtension(continued)[^36..]));
            await recovery.CaptureAsync(ct);
            Require(recovery.PendingCount == 1, "A running thread survives repeated account switches regardless of its original creator.");
            Append(continued, "task_complete", "continued-other-account");
            recovery.Clear();

            Append(active, "task_started", "finishes-during-close");
            await recovery.CaptureAsync(ct);
            Append(active, "task_complete", "finishes-during-close");
            await recovery.ResumeAsync(ct, TimeSpan.Zero);
            Require(io.Queued.Count == 1 && recovery.Status!.Contains("跳过 1 个"),
                "Do not restart a task that finished during handoff.");

            Append(active, "task_started", "changed-before-resume");
            await recovery.CaptureAsync(ct);
            Append(active, "task_started", "user-started-another-turn");
            await recovery.ResumeAsync(ct, TimeSpan.Zero);
            Require(io.Queued.Count == 1, "Do not inject a continuation into a newer user turn.");

            await recovery.CaptureAsync(ct);
            recovery.Clear();
            await recovery.ResumeAsync(ct, TimeSpan.Zero);
            Require(io.Queued.Count == 1, "A failed/cancelled switch must discard its recovery plan.");

            io.OnWake = null;
            await recovery.CaptureAsync(ct);
            await recovery.ResumeAsync(ct, TimeSpan.Zero);
            Require(recovery.Status!.Contains("尚未确认开始") && recovery.Status.Contains("已继续 0 个"),
                "An accepted queue/wake request without execution evidence must not count as resumed.");
            var sent = io.Queued.Count;
            await recovery.ResumeAsync(ct, TimeSpan.Zero);
            Require(io.Queued.Count == sent, "An unconfirmed request must not be blindly retried.");

            io.FailPrepare = true;
            await recovery.CaptureAsync(ct);
            Require(recovery.PendingCount == 0 && recovery.Status!.Contains("不支持自动唤醒"),
                "Incompatible desktops keep account switching available but never enqueue.");
            io.FailPrepare = false;
            io.FailQueue = true;
            await recovery.CaptureAsync(ct);
            var wakes = io.Woken.Count;
            await recovery.ResumeAsync(ct, TimeSpan.Zero);
            Require(io.Woken.Count == wakes && recovery.Status!.Contains("未确认 1 个"),
                "A rejected queue request must not wake the thread or report switch failure.");

            // The final lifecycle event can sit far before a large tool output, or across a read boundary.
            Append(active, "task_started", "long-turn");
            await File.AppendAllTextAsync(active, JsonSerializer.Serialize(new { type = "response_item", payload = new {
                type = "function_call_output", output = new string('x', 2 * 1024 * 1024 + 127)
            } }) + "\n");
            var state = await DesktopSessionRecovery.ReadTranscriptAsync(active, ct);
            Require(state is { NeedsResume: true, TurnID: "long-turn" }, "Long tool output must not hide the active turn.");
            await File.AppendAllTextAsync(active, "{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\"");
            state = await DesktopSessionRecovery.ReadTranscriptAsync(active, ct);
            Require(state is { NeedsResume: true }, "An incomplete trailing write must not destroy the earlier state.");
            Require(await DesktopSessionRecovery.ReadTranscriptAsync(complete, ct) is { NeedsResume: false }
                && await DesktopSessionRecovery.ReadTranscriptAsync(stopped, ct) is { NeedsResume: false },
                "Completed and explicitly stopped tasks stay stopped.");

            // Resuming can migrate the rollout again; confirmation must follow
            // its metadata identity rather than keep polling the old file.
            await File.WriteAllTextAsync(Path.Combine(root, "sessions", "partial.jsonl"), "{");
            await File.WriteAllTextAsync(Path.Combine(root, "sessions", "unrelated.jsonl"), "[]\n");
            io.FailQueue = false;
            var rollover = Write(root, "rollover", "task_started");
            var rolloverID = (await DesktopSessionRecovery.ReadTranscriptAsync(rollover, ct))!.ThreadID;
            io.Loaded.Clear(); io.Loaded.Add(rolloverID);
            await File.AppendAllTextAsync(rollover, JsonSerializer.Serialize(new { type = "response_item", payload = new {
                type = "function_call_output", output = new string('x', 8192)
            } }) + "\n");
            await recovery.CaptureAsync(ct);
            Require(recovery.PendingCount == 1, "A partial unrelated header must not prevent recovery of valid loaded threads.");
            var rolloverHeader = File.ReadLines(rollover).First();
            var newRollout = Path.Combine(root, "sessions", "new-desktop-rollout.jsonl");
            io.OnWake = target => {
                File.WriteAllText(newRollout, rolloverHeader + "\n");
                Append(newRollout, "task_complete", "fresh-rollout-turn");
                File.SetLastWriteTimeUtc(newRollout, DateTime.UtcNow.AddSeconds(1));
            };
            await recovery.ResumeAsync(ct, TimeSpan.FromSeconds(1));
            Require(recovery.Status!.Contains("已继续 1 个") && new FileInfo(newRollout).Length < new FileInfo(rollover).Length,
                "Confirm a new execution in a shorter replacement rollout, even with a nonstandard filename.");
            await recovery.CaptureAsync(ct);
            Require(recovery.PendingCount == 0, "A completed newer rollout must override the old running rollout with the same thread ID.");

            var archive = Path.Combine(root, "app.asar");
            await VerifyPersistentWaitingAsync(Path.Combine(root, "waiting"));
            await File.WriteAllTextAsync(archive, new string('x', 65530) + "wakeQueuedThread", Encoding.ASCII);
            Require(await DesktopResumeTransport.SupportsWakeAsync(archive, ct), "Detect the wake capability across buffer boundaries.");
            var locks = Path.Combine(root, "thread-writer-locks");
            Directory.CreateDirectory(locks);
            var liveID = Guid.NewGuid();
            var staleID = Guid.NewGuid();
            var liveLock = Path.Combine(locks, liveID + ".lock");
            await File.WriteAllTextAsync(Path.Combine(locks, staleID + ".lock"), "");
            var installation = new DesktopInstallation(Environment.ProcessPath!);
            using (var held = new FileStream(liveLock, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                var owned = DesktopSessionActivity.LoadedThreads(root, installation, ct);
                Require(owned.SetEquals(new[] { liveID }), "Windows file-owner discovery must exclude leftover lock files.");
                var other = DesktopSessionActivity.LoadedThreads(root,
                    new DesktopInstallation(Path.Combine(root, "unrelated.exe")), ct);
                Require(other.Count == 0, "Writers outside the selected desktop installation must not be captured.");
            }
            Require(DesktopSessionActivity.LoadedThreads(root, installation, ct).Count == 0,
                "A closed writer must not remain in the running-session inventory.");
            Console.WriteLine("PASS: running desktop selection, historical/CLI isolation, repeated account switches, single dispatch, handoff races, failure reporting, long transcripts and wake capability.");
        }
        finally { SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root); }
    }

    internal static async Task InspectAsync()
    {
        var home = Environment.GetEnvironmentVariable("CODEX_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var transport = new DesktopResumeTransport(home);
        await transport.PrepareAsync(CancellationToken.None);
        var loaded = await transport.LoadedThreadIDsAsync(CancellationToken.None);
        var paths = await DesktopSessionRecovery.FindTranscriptPathsAsync(Path.Combine(home, "sessions"), loaded, CancellationToken.None);
        foreach (var (id, path) in paths) {
            var state = await DesktopSessionRecovery.ReadTranscriptAsync(path, CancellationToken.None);
            Console.WriteLine($"Loaded desktop {id}: resumable={state?.NeedsResume}, quotaPaused={state?.QuotaPaused}, rollout={Path.GetFileName(path)}");
        }
        var recovery = new DesktopSessionRecovery(home, transport);
        await recovery.CaptureAsync(CancellationToken.None);
        Console.WriteLine($"Read-only inspection: loaded={loaded.Count}, matched={paths.Count}, pending={recovery.PendingCount}. {recovery.Status}");
    }

    internal static async Task RunLiveAsync(string path, bool allowUnloaded = false)
    {
        var ct = CancellationToken.None;
        var before = await DesktopSessionRecovery.ReadTranscriptAsync(path, ct)
            ?? throw new InvalidOperationException("Pass a desktop test transcript path.");
        var home = Environment.GetEnvironmentVariable("CODEX_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var transport = new DesktopResumeTransport(home, "Only reply with SWITCHER_DESKTOP_TRANSPORT_OK. Do not use any tools.");
        await transport.PrepareAsync(ct);
        var loaded = await transport.LoadedThreadIDsAsync(ct);
        if (!allowUnloaded)
            Require(loaded.Contains(before.ThreadID), "Windows must identify the test session's writer as belonging to the real desktop process tree.");
        await transport.EnqueueAsync(new(before.ThreadID, path, before.TurnID, Guid.NewGuid().ToString()), ct);
        transport.Wake(before.ThreadID);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        while (!timeout.IsCancellationRequested)
        {
            var paths = await DesktopSessionRecovery.FindTranscriptPathsAsync(Path.Combine(home, "sessions"),
                new HashSet<Guid> { before.ThreadID }, timeout.Token);
            if (paths.TryGetValue(before.ThreadID, out var current)) {
                var after = await DesktopSessionRecovery.ReadTranscriptAsync(current, timeout.Token);
                if (after != null && after.TurnID != before.TurnID) {
                    using var file = new FileStream(current, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(file);
                    while (await reader.ReadLineAsync(timeout.Token) is { } line) {
                        try {
                            using var json = JsonDocument.Parse(line);
                            var root = json.RootElement;
                            if (root.GetProperty("type").GetString() != "event_msg") continue;
                            var value = root.GetProperty("payload");
                            if (value.GetProperty("type").GetString() == "task_complete"
                                && value.TryGetProperty("turn_id", out var turn) && turn.GetString() == after.TurnID
                                && value.TryGetProperty("last_agent_message", out var answer)
                                && answer.GetString() == "SWITCHER_DESKTOP_TRANSPORT_OK") {
                                Console.WriteLine($"PASS: real desktop executed queued marker on original thread {before.ThreadID}, using production queue RPC and wake link; rollout={Path.GetFileName(current)}.");
                                return;
                            }
                        } catch (JsonException) { }
                    }
                }
            }
            await Task.Delay(500, timeout.Token);
        }
        throw new TimeoutException("Desktop did not complete the queued marker.");
    }

    private static string Write(string root, string name, string terminal, string source = "vscode",
        string origin = "Codex Desktop", string account = "account-a")
    {
        var id = Guid.NewGuid().ToString();
        var path = Path.Combine(root, "sessions", name + "-" + id + ".jsonl");
        File.WriteAllText(path, JsonSerializer.Serialize(new { type = "session_meta", payload = new {
            id, originator = origin, source, account_scoped = true, creator_account_id = account
        } }) + "\n");
        Append(path, "task_started", name);
        if (terminal != "task_started") Append(path, terminal, name);
        return path;
    }

    private static void Append(string path, string type, string turnID) =>
        File.AppendAllText(path, JsonSerializer.Serialize(new { type = "event_msg", payload = new { type, turn_id = turnID } }) + "\n");

    private static async Task VerifyPersistentWaitingAsync(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "sessions"));
        var first = Write(root, "first", "task_started");
        var second = Write(root, "second", "task_started");
        var io = new FakeTransport();
        foreach (var path in new[] { first, second })
            io.Loaded.Add((await DesktopSessionRecovery.ReadTranscriptAsync(path, CancellationToken.None))!.ThreadID);
        var recovery = new DesktopSessionRecovery(root, io);
        using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await recovery.CaptureAsync(safety.Token);
        var waiting = recovery.ResumeAsync(safety.Token, TimeSpan.FromMilliseconds(20), waitUntilConfirmed: true);
        await Task.Delay(150, safety.Token);
        Require(io.Queued.Count == 2 && !waiting.IsCompleted, "Queue every target before observing; the verification deadline must not unlock.");
        Append(first, "task_complete", "first-resumed-fast");
        await Task.Delay(500, safety.Token);
        Require(!waiting.IsCompleted && io.Queued.Count == 2, "One confirmed target must not unlock the remaining target or trigger another enqueue.");
        Append(second, "task_started", "second-resumed-running");
        await waiting.WaitAsync(TimeSpan.FromSeconds(3));
        Require(recovery.Status!.Contains("已继续 2 个"), "Both fast completion and a running new turn confirm recovery without waiting for task completion.");
        await recovery.CaptureAsync(safety.Token);
        io.FailQueue = true;
        using var cancelled = new CancellationTokenSource();
        var failed = recovery.ResumeAsync(cancelled.Token, TimeSpan.Zero, waitUntilConfirmed: true);
        await Task.Delay(100, safety.Token);
        Require(!failed.IsCompleted, "A failed queue request must keep the handoff locked until explicitly ended.");
        cancelled.Cancel();
        try { await failed; throw new InvalidOperationException("Ending recovery observation must cancel waiting."); }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
        await recovery.ResumeAsync(safety.Token, TimeSpan.Zero);
        Require(io.Queued.Count == 2 && recovery.PendingCount == 0, "Ending waiting must discard remaining targets and never resend existing messages.");
        Console.WriteLine("PASS: all-target recovery gate, continued observation past timeout, running-turn completion criterion and explicit cancellation without resend.");
    }

    private sealed class FakeTransport : IDesktopResumeTransport
    {
        internal int Prepared;
        internal bool FailPrepare, FailQueue;
        internal readonly List<DesktopResumeTarget> Queued = [];
        internal readonly List<Guid> Woken = [];
        internal readonly HashSet<Guid> Loaded = [];
        internal Action<DesktopResumeTarget>? OnWake;
        public Task PrepareAsync(CancellationToken ct)
        {
            Prepared++;
            if (FailPrepare) throw new NotSupportedException();
            return Task.CompletedTask;
        }
        public Task<IReadOnlySet<Guid>> LoadedThreadIDsAsync(CancellationToken ct) => Task.FromResult<IReadOnlySet<Guid>>(Loaded);
        public Task EnqueueAsync(DesktopResumeTarget target, CancellationToken ct)
        {
            if (FailQueue) throw new IOException();
            Queued.Add(target);
            return Task.CompletedTask;
        }
        public void Wake(Guid id) { Woken.Add(id); OnWake?.Invoke(Queued.Last(t => t.ThreadID == id)); }
    }
}
