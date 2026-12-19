using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodexAccountSwitcher.Core;

/// Thin stdio transport to the Windows Swift backend.
public sealed partial class CoreClient : IAccountClient, IAsyncDisposable
{
    private static readonly JsonSerializerOptions CommandJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private sealed record HostCommand(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("command")] string Command,
        [property: JsonPropertyName("accountID")] Guid? AccountID = null,
        [property: JsonPropertyName("targetAccountID")] Guid? TargetAccountID = null,
        [property: JsonPropertyName("note")] string? Note = null,
        [property: JsonPropertyName("lowUsageThreshold")] int? LowUsageThreshold = null,
        [property: JsonPropertyName("value")] bool? Value = null,
        [property: JsonPropertyName("language")] string? Language = null,
        [property: JsonPropertyName("error")] string? Error = null,
        [property: JsonPropertyName("organization")] OrganizationChange? Organization = null,
        int? OperationID = null, string? ExpectedEmail = null, AutoSwitchPreferences? AutoSwitch = null);
    private readonly Process process;
    private readonly SynchronizationContext context;
    private readonly SemaphoreSlim writeLock = new(1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> pending = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task reader;
    private readonly Task stderr;
    private readonly DesktopController desktop;
    private readonly string dataPath;
    private readonly Func<bool> autoContinueDesktopSessions;
    private readonly Func<bool> autoSwitchAllowed;
    private readonly DesktopSessionRecovery sessionRecovery;
    private readonly Func<DateTimeOffset> now;
    private int nextID;
    private int disposing;
    public AccountSnapshot State { get; private set; } = AccountSnapshot.Empty;
    public string? DesktopResumeStatus => sessionRecovery.Status;
    public ApplicationLog MessageLog { get; }
    public event Action? Changed;
    public event Action<string, string>? LowUsage;
    public event Action<string, string>? Notification;

    public CoreClient(string hostPath, string dataPath, string? activeHome = null, Func<bool>? autoContinueDesktopSessions = null,
        Func<bool>? autoSwitchAllowed = null, ApplicationLog? messageLog = null, DesktopController? desktopController = null,
        Func<DateTimeOffset>? now = null)
    {
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        desktop = desktopController ?? new(ct => DesktopController.DiscoverAsync(ct), allowMissingInstallation: true);
        this.dataPath = dataPath;
        MessageLog = messageLog ?? new ApplicationLog(dataPath);
        this.autoContinueDesktopSessions = autoContinueDesktopSessions ?? (() => false);
        this.autoSwitchAllowed = autoSwitchAllowed ?? (() => false);
        var codexHome = Path.GetFullPath(activeHome ?? Environment.GetEnvironmentVariable("CODEX_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"));
        sessionRecovery = new DesktopSessionRecovery(codexHome, new DesktopResumeTransport(codexHome));
        context = SynchronizationContext.Current ?? new SynchronizationContext();
        var start = new ProcessStartInfo(hostPath) {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(hostPath)!
        };
        start.Environment["CODEX_SWITCHER_DATA_HOME"] = dataPath;
        if (activeHome != null) start.Environment["CODEX_HOME"] = activeHome;
        start.Environment["PATH"] = Path.GetDirectoryName(hostPath) + ";" + Environment.GetEnvironmentVariable("PATH");
        NetworkProxy.Current.ApplyEnvironment(start);
        process = Process.Start(start) ?? throw new IOException("账号后台无法启动。");
        stderr = Task.Run(async () => {
            var buffer = new char[2048];
            while (await process.StandardError.ReadAsync(buffer.AsMemory(), lifetime.Token) > 0) { }
        });
        reader = ReadAsync();
    }

    public Task InitializeAsync() => SendAsync(id => new HostCommand(id, "initialize"));
    public async Task CommandAsync(string command, Guid? accountID = null, bool? value = null, string? language = null,
        Guid? targetAccountID = null)
    {
        if (command == "switch") { BeginHandoff(manual: true); sessionRecovery.Reset(); }
        var handoffID = command == "switch" ? DesktopHandoff?.ID : null;
        try { await SendAsync(id => new HostCommand(id, command, AccountID: accountID, TargetAccountID: targetAccountID, Value: value, Language: language), allowDuringHandoff: command == "switch"); }
        finally {
            if (command == "switch") {
                sessionRecovery.DiscardPending();
                FinishHandoff(handoffID);
                context.Post(_ => Changed?.Invoke(), null);
            }
        }
    }

    public Task OrganizeAsync(OrganizationChange change)
        => SendAsync(id => new HostCommand(id, "organize", Organization: change));

    public Task SetAccountNoteAsync(Guid accountID, string note)
        => SendAsync(id => new HostCommand(id, "setAccountNote", AccountID: accountID, Note: note));

    public Task SetLowUsageThresholdAsync(int? threshold)
        => SendAsync(id => new HostCommand(id, "lowUsageThreshold", LowUsageThreshold: threshold));

    public Task SetAutoSwitchSettingsAsync(AutoSwitchPreferences settings)
        => SendAsync(id => new HostCommand(id, "autoSwitch", AutoSwitch: settings));

    private async Task<JsonElement> SendAsync(Func<int, HostCommand> buildCommand, bool allowDuringHandoff = false)
    {
        if (!allowDuringHandoff && DesktopHandoff != null)
            throw new InvalidOperationException("账号正在切换，请等待客户端启动和会话恢复完成。");
        var id = Interlocked.Increment(ref nextID);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = completion;
        try {
            await WriteAsync(buildCommand(id));
            return await completion.Task.WaitAsync(lifetime.Token);
        } catch (OperationCanceledException) when (completion.Task.IsCompleted) {
            // The reader completes pending requests before cancelling the connection.
            // If cancellation wins the wait, preserve the response or error it already received.
            return await completion.Task;
        } finally { pending.TryRemove(id, out _); }
    }

    private async Task WriteAsync(HostCommand message)
    {
        await writeLock.WaitAsync(lifetime.Token);
        try {
            if (Volatile.Read(ref disposing) != 0 || process.HasExited)
                throw new IOException("账号后台已停止。");
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message, CommandJsonOptions).AsMemory(), lifetime.Token);
            await process.StandardInput.FlushAsync(lifetime.Token);
        } finally { writeLock.Release(); }
    }

    private async Task ReadAsync()
    {
        Exception failure = new IOException("账号后台已停止。");
        try {
            while (await process.StandardOutput.ReadLineAsync(lifetime.Token) is { } line) {
                using var document = JsonDocument.Parse(line);
                var message = document.RootElement;
                switch (message.GetProperty("kind").GetString()) {
                    case "snapshot":
                        var state = message.GetProperty("state").Deserialize<AccountSnapshot>(AccountSnapshot.JsonOptions)
                            ?? throw new IOException("账号状态无效。");
                        var snapshotHandoffID = DesktopHandoff?.ID;
                        context.Post(_ => {
                            if (state.Strings == null || state.Strings.Count == 0)
                                state = state with { Strings = State.Strings };
                            var previousAccountID = State.ActiveAccountID;
                            State = state;
                            if (!state.IsMutating && handoffFinished && !manualHandoff
                                && snapshotHandoffID != null && DesktopHandoff?.ID == snapshotHandoffID)
                                FinishHandoff(snapshotHandoffID);
                            if (previousAccountID != state.ActiveAccountID && state.ActiveAccountID is { } activeID)
                                MessageLog.Add("账号", "当前账号：" + (state.Accounts.FirstOrDefault(row => row.Profile.Id == activeID)?.DisplayTitle ?? activeID.ToString()));
                            MessageLog.RecordState("automaticSwitch", "自动切换", state.AutomaticSwitchStatus);
                            MessageLog.RecordState("backendError", "后台", state.Error);
                            foreach (var row in state.Accounts) {
                                MessageLog.RecordState("usage-" + row.Profile.Id, "额度查询", row.UsageError == null ? null : row.DisplayTitle + "：" + row.UsageError);
                                MessageLog.RecordState("subscription-" + row.Profile.Id, "订阅查询", row.SubscriptionView?.RefreshError == null ? null : row.DisplayTitle + "：" + row.SubscriptionView.RefreshError);
                            }
                            Changed?.Invoke();
                        }, null);
                        break;
                    case "lowUsage":
                        var title = message.GetProperty("title").GetString() ?? throw new IOException("缺少通知标题。");
                        var text = message.GetProperty("message").GetString() ?? throw new IOException("缺少通知内容。");
                        MessageLog.Add("额度提醒", title + "：" + text);
                        context.Post(_ => LowUsage?.Invoke(title, text), null);
                        break;
                    case "notification":
                        var notificationTitle = message.GetProperty("title").GetString() ?? "账号自动切换";
                        var notificationMessage = message.GetProperty("message").GetString() ?? "";
                        MessageLog.Add("系统通知", notificationTitle + "：" + notificationMessage);
                        context.Post(_ => Notification?.Invoke(notificationTitle, notificationMessage), null);
                        break;
                    case "switchStarted":
                        BeginHandoff();
                        break;
                    case "switchFinished":
                        var finishedHandoffID = DesktopHandoff?.ID;
                        context.Post(_ => {
                            if (finishedHandoffID == null || DesktopHandoff?.ID != finishedHandoffID) return;
                            handoffFinished = true;
                            if (!State.IsMutating && !manualHandoff) FinishHandoff(finishedHandoffID);
                        }, null);
                        sessionRecovery.DiscardPending();
                        MessageLog.RecordState("desktopResume", "会话恢复", sessionRecovery.Status);
                        context.Post(_ => Changed?.Invoke(), null);
                        break;
                    case "completed":
                        if (pending.TryRemove(message.GetProperty("id").GetInt32(), out var completion)) {
                            if (message.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String) completion.TrySetException(message.TryGetProperty("errorCode", out var code) && code.ValueKind == JsonValueKind.String
                                ? new LoginFailure(code.GetString()!) : new IOException(error.GetString()));
                            else completion.TrySetResult(message.Clone());
                        }
                        break;
                    case "platform":
                        _ = HandlePlatformAsync(message.Clone());
                        break;
                    case "protocolError": throw new IOException("账号后台通信失败。");
                }
            }
        } catch (JsonException ex) {
            failure = new IOException("账号后台通信失败。", ex);
        } catch (Exception ex) { failure = ex; }
        finally {
            foreach (var completion in pending.Values) completion.TrySetException(failure);
            FinishHandoff();
            if (!lifetime.IsCancellationRequested)
                context.Post(_ => { State = State with { Error = failure.Message }; MessageLog.RecordState("backendError", "后台", failure.Message); Changed?.Invoke(); }, null);
            lifetime.Cancel();
        }
    }

    private async Task HandlePlatformAsync(JsonElement message)
    {
        string? error = null;
        bool? value = null;
        try {
            switch (message.GetProperty("method").GetString()) {
                case "openBrowser":
                    var url = new Uri(message.GetProperty("url").GetString()!);
                    if (!IsSafeSignInURL(url)) throw new IOException("登录地址无效。");
                    if (message.TryGetProperty("operationID", out var operation) && operation.ValueKind == JsonValueKind.Number) {
                        if (activeLogin is not { } active || active.ID != operation.GetInt32())
                            throw new IOException("登录任务已失效。");
                        active.URL.TrySetResult(url);
                    } else NetworkProxy.OpenBrowser(url, dataPath);
                    break;
                case "closeDesktop":
                    BeginHandoff();
                    var handoffID = DesktopHandoff!.ID;
                    UpdateHandoff(handoffID, "正在关闭客户端并切换账号", "正在检查代理、记录会话并关闭客户端。");
                    // Reject an unavailable proxy before stopping Desktop or changing credentials.
                    await NetworkProxy.Current.CheckListenerAsync(lifetime.Token);
                    sessionRecovery.Reset();
                    if (autoContinueDesktopSessions()) await sessionRecovery.CaptureAsync(lifetime.Token);
                    if (sessionRecovery.PreparationFailed) throw new IOException(sessionRecovery.Status);
                    MessageLog.RecordState("desktopResume", "会话恢复", sessionRecovery.Status);
                    await CloseDesktopForHandoffAsync(handoffID);
                    break;
                case "canAutoSwitch":
                    var eligibility = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    context.Post(_ => {
                        try { eligibility.TrySetResult(autoSwitchAllowed()); }
                        catch (Exception ex) { eligibility.TrySetException(ex); }
                    }, null);
                    value = await eligibility.Task.WaitAsync(lifetime.Token) && await desktop.IsRunningAsync(lifetime.Token);
                    break;
                case "reopenDesktop":
                    await ReopenAndRecoverAsync();
                    context.Post(_ => Changed?.Invoke(), null);
                    break;
                default: throw new IOException("未知的系统操作。");
            }
        } catch (Exception ex) { error = ex.Message; }
        try { await WriteAsync(new HostCommand(message.GetProperty("id").GetInt32(), "platformReply", Error: error, Value: value)); }
        catch (Exception) when (lifetime.IsCancellationRequested || process.HasExited) { }
    }

    internal static bool IsSafeSignInURL(Uri url) =>
        url.IsAbsoluteUri && !string.IsNullOrEmpty(url.Host) &&
        (url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback));

    public async ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref disposing, 1);
        lifetime.Cancel();
        await writeLock.WaitAsync();
        try { process.StandardInput.Close(); }
        finally { writeLock.Release(); }
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        try { await Task.WhenAll(reader, stderr); } catch (OperationCanceledException) { }
        process.Dispose(); lifetime.Dispose(); writeLock.Dispose();
    }
}
