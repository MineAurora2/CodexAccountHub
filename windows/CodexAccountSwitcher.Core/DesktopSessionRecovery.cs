using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace CodexAccountSwitcher.Core;

internal sealed record DesktopResumeTarget(Guid ThreadID, string Path, string TurnID, string MessageID);
internal sealed record TranscriptState(Guid ThreadID, string TurnID, bool NeedsResume, long Length,
    bool ExecutionObserved = true, bool QuotaPaused = false);

internal interface IDesktopResumeTransport
{
    Task PrepareAsync(CancellationToken ct);
    Task<IReadOnlySet<Guid>> LoadedThreadIDsAsync(CancellationToken ct);
    Task EnqueueAsync(DesktopResumeTarget target, CancellationToken ct);
    void Wake(Guid threadID);
}

/// Recovery belongs to the Windows handoff, so the desktop keeps its own tools and permissions.
/// Never resume through an independent CLI agent or rewrite Codex's session/database files.
internal sealed class DesktopSessionRecovery(string codexHome, IDesktopResumeTransport transport)
{
    private DesktopResumeTarget[] targets = [];
    internal string? Status { get; private set; }
    internal bool PreparationFailed { get; private set; }
    internal int PendingCount => targets.Length;
    internal void Clear() => targets = [];
    internal void Reset() { Clear(); Status = null; PreparationFailed = false; }
    internal void DiscardPending()
    {
        if (targets.Length > 0) Status = "客户端会话尚未自动继续，未发送继续消息。请检查账号切换结果。";
        Clear();
    }

    internal async Task CaptureAsync(CancellationToken ct)
    {
        Reset();
        try
        {
            var sessions = Path.Combine(codexHome, "sessions");
            if (!Directory.Exists(sessions)) { Status = "没有需要自动继续的客户端会话。"; return; }
            await transport.PrepareAsync(ct);
            var loaded = await transport.LoadedThreadIDsAsync(ct);
            var paths = await FindTranscriptPathsAsync(sessions, loaded, ct);
            var found = new List<DesktopResumeTarget>();
            var quotaPaused = 0;
            foreach (var (fileID, file) in paths)
            {
                ct.ThrowIfCancellationRequested();
                var state = await ReadTranscriptAsync(file, ct);
                if (state is { NeedsResume: true } && state.ThreadID == fileID) {
                    found.Add(new(state.ThreadID, file, state.TurnID, Guid.NewGuid().ToString()));
                    if (state.QuotaPaused) quotaPaused++;
                }
            }
            targets = found.DistinctBy(t => t.ThreadID).ToArray();
            if (targets.Length == 0) {
                Status = $"没有需要自动继续的客户端会话。已识别 {loaded.Count} 个客户端加载的会话，找到 {paths.Count} 份会话记录；已完成或手动停止的会话不会继续。";
                return;
            }
            Status = $"已记录 {targets.Length} 个待继续的客户端会话（运行中 {targets.Length - quotaPaused} 个，额度暂停 {quotaPaused} 个）。";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PreparationFailed = true;
            Clear();
            Status = "自动继续未准备就绪；本次切换已停止。" + FriendlyFailure(ex);
        }
    }

    internal async Task ResumeAsync(CancellationToken ct, TimeSpan? verificationTimeout = null,
        bool waitUntilConfirmed = false, Action<string>? progress = null)
    {
        var pending = targets;
        Clear(); // Consume once, including failures. Never re-enqueue on a later account switch.
        if (pending.Length == 0) return;
        var started = 0;
        var skipped = 0;
        var failures = new List<string>();
        var observing = new List<(DesktopResumeTarget Target, TranscriptState Before, Stopwatch Timer)>();
        foreach (var target in pending)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var before = await ReadLatestTranscriptAsync(target, ct);
                if (before == null || !before.NeedsResume || before.TurnID != target.TurnID)
                { skipped++; continue; } // Completed or changed while the desktop was closing.
                await transport.EnqueueAsync(target, ct);
                ct.ThrowIfCancellationRequested();
                transport.Wake(target.ThreadID);
                if (waitUntilConfirmed) {
                    observing.Add((target, before, Stopwatch.StartNew()));
                    progress?.Invoke($"已请求恢复 {observing.Count} 个会话，正在确认执行记录。");
                    continue;
                }
                var timer = Stopwatch.StartNew();
                var timeout = verificationTimeout ?? TimeSpan.FromSeconds(25);
                var observed = false;
                while (timer.Elapsed < timeout)
                {
                    var after = await ReadLatestTranscriptAsync(target, ct);
                    // A new persisted task_started/complete is evidence of actual execution.
                    // Reopening under another account may create a shorter new
                    // rollout file. A different persisted turn is the evidence.
                    if (after is { ExecutionObserved: true } && after.TurnID != before.TurnID)
                    { observed = true; break; }
                    await Task.Delay(TimeSpan.FromMilliseconds(400), ct);
                }
                if (observed) started++;
                else failures.Add($"{target.ThreadID}: 已入队并请求客户端唤醒，尚未确认开始；请在客户端检查，不会重复发送。");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { failures.Add($"{target.ThreadID}: " + FriendlyFailure(ex)); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { failures.Add($"{target.ThreadID}: 队列请求超时，不会重复发送。"); }
        }
        if (waitUntilConfirmed) {
            while (observing.Count > 0 || failures.Count > 0) {
                ct.ThrowIfCancellationRequested();
                var readFailures = new List<string>();
                Dictionary<Guid, string> latestPaths;
                try {
                    latestPaths = await FindTranscriptPathsAsync(Path.Combine(codexHome, "sessions"),
                        observing.Select(item => item.Target.ThreadID).ToHashSet(), ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) {
                    latestPaths = [];
                    readFailures.Add("读取会话记录失败：" + FriendlyFailure(ex));
                }
                foreach (var item in observing.ToArray()) {
                    try {
                        var after = latestPaths.TryGetValue(item.Target.ThreadID, out var path)
                            ? await ReadTranscriptAsync(path, ct) : null;
                        if (after == null) readFailures.Add($"{item.Target.ThreadID}: 暂时无法读取会话执行记录，继续等待。");
                        if (after is { ExecutionObserved: true } && after.TurnID != item.Before.TurnID) {
                            started++;
                            observing.Remove(item);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) {
                        // Keep observing transient read/migration failures; never enqueue again.
                        readFailures.Add($"{item.Target.ThreadID}: {FriendlyFailure(ex)} 仍在等待确认。");
                    }
                }
                if (observing.Count == 0 && failures.Count == 0) break;
                Status = $"已确认恢复 {started}/{pending.Length} 个，跳过 {skipped} 个，等待确认 {observing.Count} 个，异常 {failures.Count} 个。"
                    + (observing.Any(item => item.Timer.Elapsed >= (verificationTimeout ?? TimeSpan.FromSeconds(25)))
                        ? "\n部分会话尚未确认开始，继续等待，不会重复发送。" : "")
                    + (failures.Count > 0 ? "\n" + string.Join("\n", failures) : "");
                if (readFailures.Count > 0) Status += "\n" + string.Join("\n", readFailures);
                progress?.Invoke(Status);
                await Task.Delay(400, ct);
            }
        }
        Status = $"账号已切换。客户端会话：已继续 {started} 个，已完成或状态变化跳过 {skipped} 个，未确认 {failures.Count} 个。"
            + (failures.Count > 0 ? "\n" + string.Join("\n", failures) : "");
    }

    private static string FriendlyFailure(Exception ex) => ex switch
    {
        NotSupportedException => "当前客户端不支持自动唤醒，请更新 Codex 客户端。",
        TimeoutException => "等待客户端超时，请在原会话中手动继续。",
        _ => "无法准备队列或读取会话，请在原会话中手动继续。"
    };

    private async Task<TranscriptState?> ReadLatestTranscriptAsync(DesktopResumeTarget target, CancellationToken ct)
    {
        var paths = await FindTranscriptPathsAsync(Path.Combine(codexHome, "sessions"), new HashSet<Guid> { target.ThreadID }, ct);
        return paths.TryGetValue(target.ThreadID, out var path) ? await ReadTranscriptAsync(path, ct) : null;
    }

    internal static async Task<Dictionary<Guid, string>> FindTranscriptPathsAsync(
        string sessions, IReadOnlySet<Guid> loaded, CancellationToken ct)
    {
        var paths = new Dictionary<Guid, string>();
        if (loaded.Count == 0 || !Directory.Exists(sessions)) return paths;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(sessions, "*.jsonl", options)) {
            ct.ThrowIfCancellationRequested();
            try {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                    4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                using var reader = new StreamReader(stream, Encoding.UTF8, true, 4096);
                var header = await reader.ReadLineAsync(ct);
                if (header == null) continue;
                using var meta = JsonDocument.Parse(header);
                // session_meta is authoritative. Filenames may end with a rollout
                // UUID after migration and need not end with the thread UUID.
                if (DesktopThreadID(meta.RootElement) is not { } id || !loaded.Contains(id)) continue;
                if (!paths.TryGetValue(id, out var previous) || File.GetLastWriteTimeUtc(file) > File.GetLastWriteTimeUtc(previous))
                    paths[id] = file;
            }
            catch (JsonException) { /* Ignore unrelated or partially written session headers. */ }
            catch (FileNotFoundException) { /* A desktop migration may replace a file while scanning. */ }
        }
        return paths;
    }

    private static Guid? DesktopThreadID(JsonElement meta)
    {
        if (meta.ValueKind != JsonValueKind.Object || Text(meta, "type") != "session_meta" || !meta.TryGetProperty("payload", out var payload)
            || payload.ValueKind != JsonValueKind.Object) return null;
        if (Text(payload, "source") != "vscode" || Text(payload, "originator") is not ("Codex Desktop" or "codex_desktop")) return null;
        return Guid.TryParse(Text(payload, "id"), out var id) ? id : null;
    }

    internal static async Task<TranscriptState?> ReadTranscriptAsync(string path, CancellationToken ct)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            65536, FileOptions.Asynchronous);
        var length = file.Length;
        using var reader = new StreamReader(file, Encoding.UTF8, true, 65536, leaveOpen: true);
        var header = await reader.ReadLineAsync(ct);
        if (header == null) return null;
        using var meta = JsonDocument.Parse(header);
        // VS Code uses the same source kind. Require the desktop's own originator as well.
        if (DesktopThreadID(meta.RootElement) is not { } id) return null;

        // Search backwards in bounded chunks. Long turns can place task_started far before the tail.
        const int chunkSize = 1024 * 1024;
        var end = length;
        while (end > 0)
        {
            ct.ThrowIfCancellationRequested();
            var start = Math.Max(0, end - chunkSize);
            file.Seek(start, SeekOrigin.Begin);
            var bytes = new byte[(int)(end - start)];
            await file.ReadExactlyAsync(bytes, ct);
            var text = Encoding.UTF8.GetString(bytes);
            var firstNewline = start == 0 ? -1 : text.IndexOf('\n');
            if (start > 0 && firstNewline < 0) { end = start; continue; }
            var lines = text[(firstNewline + 1)..].Split('\n');
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                var line = lines[i];
                if (!line.Contains("\"task_started\"") && !line.Contains("\"task_complete\"")
                    && !line.Contains("\"turn_started\"") && !line.Contains("\"turn_complete\"")
                    && !line.Contains("\"turn_aborted\"")) continue;
                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    if (Text(root, "type") != "event_msg") continue;
                    var value = root.GetProperty("payload");
                    var kind = Text(value, "type");
                    if (kind is not ("task_started" or "task_complete" or "turn_started" or "turn_complete" or "turn_aborted")) continue;
                    var turn = Text(value, "turn_id");
                    if (turn == null) return null;
                    var quotaPaused = kind is "task_complete" or "turn_complete" && IsQuotaFailure(value);
                    return new(id, turn, kind is "task_started" or "turn_started" || quotaPaused,
                        length, kind != "turn_aborted" && !quotaPaused, quotaPaused);
                }
                catch (JsonException) { /* A writer may still be appending the last line. */ }
            }
            // Re-read the split line in the preceding chunk, rather than losing a boundary event.
            var next = start == 0 ? 0 : start + Array.IndexOf(bytes, (byte)'\n') + 1;
            end = next < end ? next : start;
        }
        return null;
    }

    private static bool IsQuotaFailure(JsonElement terminal)
    {
        // A terminal event denotes the end of a turn, not necessarily successful
        // completion. Desktop persists quota failures inside task_complete.error.
        // Never inspect assistant/user prose: explaining a quota error is not a failure.
        if (!terminal.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object) return false;
        if (error.TryGetProperty("codex_error_info", out var info)) {
            var code = info.ValueKind == JsonValueKind.String ? info.GetString()
                : info.ValueKind == JsonValueKind.Object ? Text(info, "type") : null;
            if (code is "usage_limit_exceeded" or "rate_limit_exceeded") return true;
            // An explicit different failure (auth, network, context size, etc.)
            // must retain its own recovery policy instead of matching message text.
            if (code is not null and not "other") return false;
        }
        var message = Text(error, "message");
        if (message == null) return false;
        return new[] { "usage limit", "usage_limit_exceeded", "out of credits", "not enough credits",
            "quota exhausted", "quota exceeded", "额度已用完", "额度已耗尽", "达到使用上限" }
            .Any(marker => message.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    private static string? Text(JsonElement value, string name) =>
        value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
}

internal sealed class DesktopResumeTransport(string codexHome, string message = DesktopResumeTransport.ContinueMessage) : IDesktopResumeTransport
{
    internal const string ContinueMessage = "继续完成上次因账号切换或额度不足而中断的任务。先检查会话记录、工作目录和已完成的修改，再继续剩余工作；保留原有工具、权限和审批要求。";
    private string? executable;
    private DesktopInstallation? installation;

    public async Task PrepareAsync(CancellationToken ct)
    {
        installation = await DesktopController.DiscoverAsync(ct);
        var resources = Path.Combine(Path.GetDirectoryName(installation.Executable)!, "resources");
        executable = Path.Combine(resources, "codex.exe");
        var archive = Path.Combine(resources, "app.asar");
        if (!File.Exists(executable) || !File.Exists(archive) || !await SupportsWakeAsync(archive, ct))
            throw new NotSupportedException();
    }

    public Task<IReadOnlySet<Guid>> LoadedThreadIDsAsync(CancellationToken ct) => Task.Run(() =>
        DesktopSessionActivity.LoadedThreads(codexHome, installation ?? throw new InvalidOperationException(), ct), ct);

    internal static async Task<bool> SupportsWakeAsync(string archive, CancellationToken ct)
    {
        using var input = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous);
        var buffer = new byte[65536];
        var previous = "";
        int count;
        while ((count = await input.ReadAsync(buffer, ct)) > 0)
        {
            var text = previous + Encoding.ASCII.GetString(buffer, 0, count);
            if (text.Contains("wakeQueuedThread", StringComparison.Ordinal)) return true;
            previous = text[^Math.Min(32, text.Length)..];
        }
        return false;
    }

    public async Task EnqueueAsync(DesktopResumeTarget target, CancellationToken ct)
    {
        if (executable == null) throw new InvalidOperationException();
        // Use the queue RPC behind `codex queue`, but never connect to/resume a CLI daemon.
        // This short-lived server only queues text; the desktop wake link owns execution.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var start = new ProcessStartInfo(executable) {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = codexHome
        };
        start.ArgumentList.Add("app-server");
        foreach (var config in new[] { "features.plugins=false", "features.remote_plugin=false", "features.apps=false" })
        { start.ArgumentList.Add("-c"); start.ArgumentList.Add(config); }
        start.Environment["CODEX_HOME"] = codexHome;
        NetworkProxy.Current.ApplyEnvironment(start);
        using var process = Process.Start(start) ?? throw new IOException("无法启动客户端队列接口。");
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await SendAsync(process, new { id = 1, method = "initialize", @params = new {
                clientInfo = new { name = "codex_account_switcher", version = "0.2" },
                capabilities = new { experimentalApi = true }
            } }, timeout.Token);
            await ResponseAsync(process, 1, timeout.Token);
            await SendAsync(process, new { method = "initialized" }, timeout.Token);
            await SendAsync(process, new { id = 2, method = "thread/queue/add", @params = new {
                threadId = target.ThreadID.ToString(),
                input = new[] { new { type = "text", text = message, text_elements = Array.Empty<object>() } },
                clientUserMessageId = target.MessageID
            } }, timeout.Token);
            var response = await ResponseAsync(process, 2, timeout.Token);
            if (!response.TryGetProperty("queuedSubmission", out var queued)
                || !queued.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
                throw new IOException("客户端未确认消息入队。");
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            await errors;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException(); }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            try { await errors; } catch (OperationCanceledException) { }
        }
    }

    private static async Task SendAsync(Process process, object value, CancellationToken ct)
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(value).AsMemory(), ct);
        await process.StandardInput.FlushAsync(ct);
    }

    private static async Task<JsonElement> ResponseAsync(Process process, int id, CancellationToken ct)
    {
        while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
        {
            using var message = JsonDocument.Parse(line);
            var root = message.RootElement;
            if (!root.TryGetProperty("id", out var responseID) || responseID.ValueKind != JsonValueKind.Number
                || responseID.GetInt32() != id) continue;
            if (root.TryGetProperty("error", out _)) throw new IOException("客户端拒绝了队列请求。");
            return root.GetProperty("result").Clone();
        }
        throw new IOException("客户端队列接口已退出。");
    }

    public void Wake(Guid threadID)
    {
        using var process = Process.Start(new ProcessStartInfo($"codex://threads/wake/{threadID:D}") { UseShellExecute = true });
    }
}
