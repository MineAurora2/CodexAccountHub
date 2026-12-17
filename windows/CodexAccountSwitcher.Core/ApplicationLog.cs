using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CodexAccountSwitcher.Core;

public sealed record ApplicationLogEntry(DateTimeOffset Timestamp, string Category, string Message);

/// A bounded journal of user-facing messages. Credential files and raw RPC bodies are never read.
public sealed class ApplicationLog
{
    public const int MaximumEntries = 1000;
    private readonly object gate = new();
    private readonly List<ApplicationLogEntry> entries = [];
    private readonly Dictionary<string, string?> lastStates = [];
    private readonly string? directory;
    private readonly Func<DateTimeOffset> now;
    private int storedCount;
    public string? PersistenceError { get; private set; }
    public event Action? Changed;

    public ApplicationLog(string? directory = null, Func<DateTimeOffset>? now = null)
    {
        this.directory = directory;
        this.now = now ?? (() => DateTimeOffset.Now);
        if (directory != null) Load();
    }

    public void RecordState(string key, string category, string? message)
    {
        lock (gate)
        {
            if (lastStates.TryGetValue(key, out var previous) && previous == message) return;
            lastStates[key] = message;
            if (string.IsNullOrWhiteSpace(message)) return;
            Append(new(now(), category, message));
        }
        Changed?.Invoke();
    }

    public void Add(string category, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        lock (gate) { Append(new(now(), category, message)); }
        Changed?.Invoke();
    }

    public IReadOnlyList<ApplicationLogEntry> Read()
    {
        List<ApplicationLogEntry> result;
        lock (gate) { result = entries.ToList(); }
        if (directory != null) result.AddRange(ReadResetLog());
        return result.OrderByDescending(entry => entry.Timestamp).Take(MaximumEntries).ToArray();
    }

    private void Append(ApplicationLogEntry entry)
    {
        // Keep individual messages bounded as well as the total entry count.
        if (entry.Message.Length > 8000) entry = entry with { Message = entry.Message[..8000] + "…" };
        entries.Add(entry);
        if (entries.Count > MaximumEntries) entries.RemoveRange(0, entries.Count - MaximumEntries);
        if (directory == null) return;
        try
        {
            var path = Path.Combine(directory, "messages.jsonl");
            SecureFiles.RejectLinks(path);
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry) + "\n");
            if (!File.Exists(path)) SecureFiles.AtomicWrite(path, bytes);
            else if (storedCount >= MaximumEntries + 250 || new FileInfo(path).Length > 2 * 1024 * 1024)
                SecureFiles.AtomicWrite(path, Encoding.UTF8.GetBytes(string.Join("\n", entries.Select(value => JsonSerializer.Serialize(value))) + "\n"));
            else
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                var needsNewline = stream.Length > 0;
                if (needsNewline) { stream.Seek(-1, SeekOrigin.End); needsNewline = stream.ReadByte() != '\n'; }
                stream.Seek(0, SeekOrigin.End);
                if (needsNewline) stream.WriteByte((byte)'\n');
                stream.Write(bytes);
            }
            storedCount = storedCount >= MaximumEntries + 250 ? entries.Count : storedCount + 1;
            PersistenceError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { PersistenceError = "消息日志无法保存到本机，当前运行期间仍可查看。"; }
    }

    private void Load()
    {
        try
        {
            var path = Path.Combine(directory!, "messages.jsonl");
            if (!File.Exists(path)) return;
            SecureFiles.RejectLinks(path);
            foreach (var line in ReadLines(path))
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<ApplicationLogEntry>(line);
                    if (entry == null || string.IsNullOrWhiteSpace(entry.Message)) continue;
                    entries.Add(entry);
                    storedCount++;
                    if (entries.Count > MaximumEntries) entries.RemoveAt(0);
                }
                catch (JsonException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { PersistenceError = "无法读取之前保存的消息日志。"; }
    }

    private IEnumerable<ApplicationLogEntry> ReadResetLog()
    {
        // The reset log is also automation's checkpoint history. Read it without modifying it.
        var path = Path.Combine(directory!, "auto-reset.jsonl");
        if (!File.Exists(path)) path = Path.Combine(directory!, "reset-expiry-experiment.jsonl");
        if (!File.Exists(path)) return [];
        var result = new List<ApplicationLogEntry>();
        try
        {
            SecureFiles.RejectLinks(path);
            foreach (var line in ReadLines(path))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var value = doc.RootElement;
                    if (value.ValueKind != JsonValueKind.Object) continue;
                    if (!DateTimeOffset.TryParse(String(value, "timestamp"), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var timestamp)) continue;
                    var parts = new List<string>();
                    foreach (var (key, label) in new[] { ("event", "事件"), ("account", "账号"), ("decision", "判断"),
                        ("outcome", "结果"), ("error", "消息"), ("creditID", "额度标识"), ("expiresAt", "到期时间"),
                        ("checkpointMinutes", "提前分钟"), ("scheduledAt", "计划时间"), ("delaySeconds", "延迟秒数") })
                        if (value.TryGetProperty(key, out var item) && item.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                            parts.Add(label + "：" + (item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString()));
                    result.Add(new(timestamp, "自动 reset", string.Join("；", parts)));
                    if (result.Count > MaximumEntries) result.RemoveAt(0);
                }
                catch (JsonException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { result.Add(new(now(), "自动 reset", "无法读取自动 reset 日志。")); }
        return result;
    }

    private static IEnumerable<string> ReadLines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // Read a bounded tail, tolerating a partially written first/last record.
        if (stream.Length > 4 * 1024 * 1024) stream.Seek(-4 * 1024 * 1024, SeekOrigin.End);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        if (stream.Position > 0) reader.ReadLine();
        while (reader.ReadLine() is { } line) yield return line;
    }

    private static string? String(JsonElement value, string name) =>
        value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
}
