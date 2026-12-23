using System.Net.Mail;
using System.Text.Json;

namespace CodexAccountSwitcher.Core;

// Deliberately a class without a generated ToString: never stringify credentials.
public sealed class LoginCredential(string email, string password, string secret)
{
    public string Email { get; } = email;
    public string Password { get; } = password;
    public string Secret { get; } = secret;
}

public sealed record LoginImportRow(int Line, string Email, string Status, LoginCredential? Credential);

public static class LoginImport
{
    private const string Separator = "----";

    public static IReadOnlyList<LoginImportRow> Parse(string input, IEnumerable<string> existingEmails)
    {
        var existing = existingEmails.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<LoginImportRow>();
        var lines = input.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++) {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (line.EndsWith('\\')) line = line[..^1].TrimEnd();
            var first = line.IndexOf(Separator, StringComparison.Ordinal);
            // Do not display malformed raw lines: they may contain passwords.
            if (first <= 0 || first + Separator.Length >= line.Length) {
                rows.Add(new(i + 1, "（格式错误）", "需要三个字段，以 ---- 分隔", null)); continue;
            }
            var email = line[..first].Trim();
            if (!MailAddress.TryCreate(email, out var address) || address.Address != email || !email.Contains('@')) {
                rows.Add(new(i + 1, "（账号格式错误）", "邮箱格式无效", null)); continue;
            }
            var fields = line[(first + Separator.Length)..].Split(Separator, StringSplitOptions.None);
            if (fields.Length < 2) {
                rows.Add(new(i + 1, email, "需要三个字段，以 ---- 分隔", null)); continue;
            }

            // Extended input is account----password----2FA----retrieval URL----retrieval code.
            // The URL and every field after it are intentionally ignored for now. Preserve the
            // legacy behavior that allows ---- inside the password in the three-field format.
            var urlIndex = Array.FindIndex(fields, 2, LooksLikeRetrievalURL);
            var secretIndex = urlIndex >= 0 ? urlIndex - 1 : fields.Length - 1;
            var password = string.Join(Separator, fields[..secretIndex]);
            var secret = fields[secretIndex].Trim();
            string? error = password.Length == 0 ? "密码不能为空" :
                !TotpGenerator.TryGenerate(secret, DateTimeOffset.UtcNow, out _) ? "2FA 密钥格式无效" :
                !seen.Add(email) ? "同批重复，已跳过" : existing.Contains(email) ? "账号已存在，已跳过" : null;
            rows.Add(new(i + 1, email, error ?? "等待登录", error == null ? new(email, password, secret) : null));
        }
        return rows.ToArray();
    }

    private static bool LooksLikeRetrievalURL(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));
}

public sealed class LoginFailure(string code) : Exception(MessageFor(code))
{
    public string Code { get; } = code;
    public static string MessageFor(string code) => code switch {
        "invalidCredentials" => "账号或密码错误", "invalidTotp" => "2FA 验证失败",
        "accountDisabled" => "账号已停用、封禁或删除", "manual" => "需要人工验证，请在浏览器完成后继续",
        "rateLimited" => "请求过于频繁，队列已暂停", "network" => "网络或代理连接失败",
        "timeout" => "登录超时", "identityMismatch" => "登录身份与导入邮箱不匹配",
        "duplicate" => "账号已存在，已跳过", "cancelled" => "已取消",
        "browserMissing" => "未找到 Edge 或 Chrome，请安装后重试",
        "browserClosed" => "登录浏览器已关闭", "cleanup" => "浏览器资料清理失败，请关闭浏览器后重试",
        "browserStart" => "自动登录浏览器启动失败，请检查浏览器及运行时后重试",
        "automation" => "浏览器自动化中断，未能确认登录结果",
        "invalidCredential" => "登录凭据缺失、无效或与返回身份不一致",
        "identityUnavailable" => "登录后未能核验账号身份",
        "invalidResponse" => "Codex 后台返回了无效的登录数据",
        "backendClosed" => "Codex 登录后台连接中断",
        "backendRejected" => "Codex 后台拒绝了登录请求",
        "loginRejected" => "Codex 后台报告登录未成功",
        _ => "OAuth 登录未完成"
    };
}

public sealed record AutomatedAccountResult(Guid AccountID, bool LoginSaved, bool CleanupFailed);

public interface IAutomatedAccountClient
{
    Task BeginBatchAsync();
    Task EndBatchAsync();
    Task<AutomatedAccountResult> AddAutomatedAsync(LoginCredential credential, Action<string> progress, CancellationToken ct);
    void ContinueAutomated();
}

public sealed partial class CoreClient : IAutomatedAccountClient
{
    private sealed record ActiveLogin(int ID, TaskCompletionSource<Uri> URL);
    private ActiveLogin? activeLogin;
    private AutomatedLoginBrowser? loginBrowser;

    public Task BeginBatchAsync() => SendAsync(id => new HostCommand(id, "beginBatch"));
    public Task EndBatchAsync() => SendAsync(id => new HostCommand(id, "endBatch"));
    public void ContinueAutomated() => loginBrowser?.Continue();

    public async Task<AutomatedAccountResult> AddAutomatedAsync(LoginCredential credential, Action<string> progress, CancellationToken ct)
    {
        if (activeLogin != null) throw new InvalidOperationException("已有自动登录任务。");
        var id = Interlocked.Increment(ref nextID);
        var done = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = new ActiveLogin(id, new(TaskCreationOptions.RunContinuationsAsynchronously));
        activeLogin = active;
        pending[id] = done;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        Task? browserTask = null;
        var submittedToHost = false;
        Guid? committed = null;
        Exception? failure = null;
        var cleanupFailed = false;
        try {
            ct.ThrowIfCancellationRequested();
            await WriteAsync(new HostCommand(id, "addAutomated", ExpectedEmail: credential.Email));
            submittedToHost = true;
            var first = await Task.WhenAny(active.URL.Task, done.Task).WaitAsync(timeout.Token);
            if (first != done.Task) {
                var url = await active.URL.Task;
                loginBrowser = new AutomatedLoginBrowser(dataPath, NetworkProxy.Current);
                browserTask = loginBrowser.RunAsync(url, credential, progress, timeout.Token);
                committed = ReadAccountID(await WaitForAutomatedCompletionAsync(browserTask, done.Task, timeout.Token));
            }
            else committed = ReadAccountID(await done.Task);
        } catch (OperationCanceledException) {
            failure = ct.IsCancellationRequested || lifetime.IsCancellationRequested
                ? new OperationCanceledException(ct) : new LoginFailure("timeout");
        } catch (Exception ex) { failure = ex is LoginFailure ? ex : new LoginFailure("oauthFailed"); }
        finally {
            timeout.Cancel();
            try {
                if (submittedToHost && !done.Task.IsCompleted && !lifetime.IsCancellationRequested) {
                    await SendAsync(n => new HostCommand(n, "cancelAutomated", OperationID: id));
                    try { await done.Task.WaitAsync(lifetime.Token); } catch (LoginFailure) { }
                }
                // A committed, verified account wins a race with a late cancel or browser error.
                if (done.Task.IsCompletedSuccessfully) committed = ReadAccountID(done.Task.Result);
            } finally {
                if (browserTask != null) {
                    try { await browserTask; }
                    catch (LoginFailure ex) when (ex.Code == "cleanup") { cleanupFailed = true; }
                    catch (Exception) { }
                }
                activeLogin = null;
                pending.TryRemove(id, out _);
                if (loginBrowser != null) {
                    try { await loginBrowser.DisposeAsync(); }
                    catch (Exception) { cleanupFailed = true; }
                    loginBrowser = null;
                }
            }
        }
        if (committed is not { } accountID) {
            if (cleanupFailed) throw new LoginFailure("cleanup");
            throw failure ?? new LoginFailure("oauthFailed");
        }
        var saved = true;
        try { LoginSecretStore.Save(dataPath, accountID, credential); }
        catch (Exception) { saved = false; }
        return new(accountID, saved, cleanupFailed);
    }

    internal static async Task<JsonElement> WaitForAutomatedCompletionAsync(Task browser, Task<JsonElement> completion,
        CancellationToken ct, TimeSpan? grace = null)
    {
        var first = await Task.WhenAny(browser, completion).WaitAsync(ct);
        if (first == completion || completion.IsCompleted) return await completion;
        LoginFailure? browserFailure = null;
        try { await browser; }
        catch (LoginFailure ex) when (ex.Code is "browserClosed" or "automation") { browserFailure = ex; }
        // Closing a success page can precede credential validation/storage in the host.
        // Give that operation a bounded chance to finish before asking the host to cancel it.
        try { return await completion.WaitAsync(grace ?? TimeSpan.FromSeconds(10), ct); }
        catch (TimeoutException) { throw browserFailure ?? new LoginFailure("oauthFailed"); }
    }

    private static Guid ReadAccountID(JsonElement result) => result.TryGetProperty("accountID", out var id)
        && Guid.TryParse(id.GetString(), out var value) ? value : throw new LoginFailure("oauthFailed");
}

public static class LoginSecretStore
{
    public static void Save(string dataPath, Guid accountID, LoginCredential credential)
    {
        var directory = Path.Combine(dataPath, "accounts", accountID.ToString().ToUpperInvariant());
        // Swift UUID directory names use uppercase UUID.uuidString.
        SecureFiles.RejectLinks(directory);
        if (!File.Exists(Path.Combine(directory, "auth.json"))) throw new IOException("账号凭据尚未保存。");
        SecureFiles.CreatePrivateDirectory(directory);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { email = credential.Email, password = credential.Password, secret = credential.Secret });
        try { SecureFiles.AtomicWrite(Path.Combine(directory, "login.json"), bytes); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
    }
}
