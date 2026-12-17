using System.Text.Json;
using CodexAccountSwitcher.Core;
using static CodexAccountSwitcher.Checks.CheckSupport;

namespace CodexAccountSwitcher.Checks;

internal static partial class DesktopResumeChecks
{
    private static async Task VerifyQuotaPausedAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "switcher-quota-paused-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "sessions"));
        var ct = CancellationToken.None;
        try {
            var io = new FakeTransport();
            var recovery = new DesktopSessionRecovery(root, io);
            foreach (var code in new[] { "usage_limit_exceeded", "rate_limit_exceeded" }) {
                var paused = Write(root, code, "task_started");
                AppendFailure(paused, code, code);
                var state = await DesktopSessionRecovery.ReadTranscriptAsync(paused, ct);
                Require(state is { NeedsResume: true, QuotaPaused: true, ExecutionObserved: false },
                    "A completed turn with a structured quota error remains resumable and is not execution confirmation.");
                io.Loaded.Clear(); io.Loaded.Add(state!.ThreadID);
                await recovery.CaptureAsync(ct);
                Require(recovery.PendingCount == 1 && recovery.Status!.Contains("额度暂停 1 个"),
                    "An already quota-paused desktop thread must be recorded without a running turn.");
                var sent = io.Queued.Count;
                io.OnWake = target => Append(target.Path, "task_complete", "resumed-after-quota");
                await recovery.ResumeAsync(ct, TimeSpan.FromSeconds(1));
                Require(io.Queued.Count == sent + 1 && io.Queued.Last().ThreadID == state.ThreadID
                    && recovery.Status!.Contains("已继续 1 个"), "Resume a quota-paused task on the original desktop thread after switching.");
                await recovery.ResumeAsync(ct, TimeSpan.Zero);
                Require(io.Queued.Count == sent + 1, "Quota-paused recovery must not enqueue twice.");
                await recovery.CaptureAsync(ct);
                Require(recovery.PendingCount == 0, "A successfully resumed quota-paused task must not remain paused.");
            }

            var mixed = Write(root, "becomes-paused-during-close", "task_started");
            var mixedID = (await DesktopSessionRecovery.ReadTranscriptAsync(mixed, ct))!.ThreadID;
            io.Loaded.Clear(); io.Loaded.Add(mixedID);
            await recovery.CaptureAsync(ct);
            AppendFailure(mixed, "becomes-paused-during-close", "usage_limit_exceeded");
            var beforeSend = io.Queued.Count;
            await recovery.ResumeAsync(ct, TimeSpan.FromSeconds(1));
            Require(io.Queued.Count == beforeSend + 1, "A captured running turn that hits quota during handoff must still resume.");

            foreach (var terminal in new[] { "task_complete", "turn_aborted" }) {
                var changed = Write(root, "changed-after-pause", "task_started");
                AppendFailure(changed, "changed-after-pause", "usage_limit_exceeded");
                var state = (await DesktopSessionRecovery.ReadTranscriptAsync(changed, ct))!;
                io.Loaded.Clear(); io.Loaded.Add(state.ThreadID);
                await recovery.CaptureAsync(ct);
                Require(recovery.PendingCount == 1, "Capture the paused task before it changes.");
                Append(changed, terminal, "changed-after-pause");
                var sent = io.Queued.Count;
                await recovery.ResumeAsync(ct, TimeSpan.Zero);
                Require(io.Queued.Count == sent && recovery.Status!.Contains("跳过 1 个"),
                    "Completion or manual stopping after quota pause must prevent continuation.");
            }

            foreach (var code in new[] { "http_connection_failed", "unauthorized", "context_window_exceeded", "internal_server_error" }) {
                var unrelated = Write(root, code, "task_started");
                AppendFailure(unrelated, code, code, "Network failure; quoted usage limit text is not its error classification.");
                Require(await DesktopSessionRecovery.ReadTranscriptAsync(unrelated, ct) is { NeedsResume: false, QuotaPaused: false },
                    "Explicit non-quota errors must not be treated as exhausted quota.");
            }
            var prose = Write(root, "quota-discussion", "task_complete");
            File.AppendAllText(prose, JsonSerializer.Serialize(new { type = "event_msg", payload = new {
                type = "task_complete", turn_id = "quota-discussion", last_agent_message = "Explaining usage_limit_exceeded and usage limit recovery."
            } }) + "\n");
            Require(await DesktopSessionRecovery.ReadTranscriptAsync(prose, ct) is { NeedsResume: false },
                "Assistant prose mentioning quota must not restart a completed task.");

            var fallback = Write(root, "legacy-quota-message", "task_started");
            AppendFailure(fallback, "legacy-quota-message", null, "You've hit your usage limit. Try again later.");
            Require(await DesktopSessionRecovery.ReadTranscriptAsync(fallback, ct) is { NeedsResume: true, QuotaPaused: true },
                "A legacy structured error message without an enum still identifies quota exhaustion.");
            var historical = Write(root, "unloaded-paused-history", "task_started");
            AppendFailure(historical, "unloaded-paused-history", "usage_limit_exceeded");
            io.Loaded.Clear();
            await recovery.CaptureAsync(ct);
            Require(recovery.PendingCount == 0, "Unloaded historical quota failures must not wake unrelated past work.");

            var stillLimited = Write(root, "still-limited", "task_started");
            AppendFailure(stillLimited, "still-limited", "usage_limit_exceeded");
            var stillLimitedState = (await DesktopSessionRecovery.ReadTranscriptAsync(stillLimited, ct))!;
            io.Loaded.Add(stillLimitedState.ThreadID);
            await recovery.CaptureAsync(ct);
            io.OnWake = target => AppendFailure(target.Path, "new-turn-still-limited", "usage_limit_exceeded");
            await recovery.ResumeAsync(ct, TimeSpan.FromMilliseconds(50));
            Require(recovery.Status!.Contains("已继续 0 个") && recovery.Status.Contains("未确认 1 个"),
                "Another quota-failed turn must not count as successful continuation.");
            Console.WriteLine("PASS: already quota-paused recovery, original thread continuation, pause during handoff, duplicate suppression, manual stop/completion precedence and non-quota exclusions.");
        }
        finally { SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root); }
    }

    private static void AppendFailure(string path, string turn, string? code, string message = "You've hit your usage limit.") =>
        File.AppendAllText(path, JsonSerializer.Serialize(new { type = "event_msg", payload = new {
            type = "task_complete", turn_id = turn, last_agent_message = (string?)null,
            error = new { message, codex_error_info = code }
        } }) + "\n");
}
