using System.Text;
using System.Text.Json;
using CodexAccountSwitcher.Core;
using static CodexAccountSwitcher.Checks.CheckSupport;

namespace CodexAccountSwitcher.Checks;

internal static class DesktopResumeChecks
{
    internal static async Task RunAsync()
    {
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

            var archive = Path.Combine(root, "app.asar");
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

    internal static async Task RunLiveAsync(string path)
    {
        var ct = CancellationToken.None;
        var before = await DesktopSessionRecovery.ReadTranscriptAsync(path, ct)
            ?? throw new InvalidOperationException("Pass a desktop test transcript path.");
        var home = Environment.GetEnvironmentVariable("CODEX_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var transport = new DesktopResumeTransport(home, "Only reply with SWITCHER_DESKTOP_TRANSPORT_OK. Do not use any tools.");
        await transport.PrepareAsync(ct);
        var loaded = await transport.LoadedThreadIDsAsync(ct);
        Require(loaded.Contains(before.ThreadID), "Windows must identify the test session's writer as belonging to the real desktop process tree.");
        await transport.EnqueueAsync(new(before.ThreadID, path, before.TurnID, Guid.NewGuid().ToString()), ct);
        transport.Wake(before.ThreadID);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        while (!timeout.IsCancellationRequested)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            var text = await reader.ReadToEndAsync(timeout.Token);
            var after = await DesktopSessionRecovery.ReadTranscriptAsync(path, timeout.Token);
            if (after != null && after.TurnID != before.TurnID && text.Contains("\"last_agent_message\":\"SWITCHER_DESKTOP_TRANSPORT_OK\""))
            {
                Console.WriteLine($"PASS: real desktop executed queued marker on original thread {before.ThreadID}, using production queue RPC and wake link.");
                return;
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
