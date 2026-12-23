using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace CodexAccountSwitcher.Core;

public static class LoginPageErrors
{
    public static string? Classify(string text)
    {
        var value = text.ToLowerInvariant();
        if (Contains(value, "account_deactivated", "account_disabled", "account has been deactivated", "account has been disabled", "account is deactivated", "account has been deleted", "账号已停用", "帐户已停用", "账号已封禁", "账户已停用", "账户已被停用", "账号已删除")) return "accountDisabled";
        if (Contains(value, "invalid_username_or_password", "invalid_password", "wrong password", "incorrect password", "invalid email or password", "密码错误", "密码不正确")) return "invalidCredentials";
        if (Contains(value, "invalid_otp", "invalid_totp", "invalid verification code", "incorrect code", "invalid code", "验证码错误", "验证码无效", "验证码不正确")) return "invalidTotp";
        if (Contains(value, "rate_limit_exceeded", "too_many_requests", "too many requests", "too many attempts", "请求过于频繁", "尝试次数过多")) return "rateLimited";
        return null;
    }

    private static bool Contains(string value, params string[] candidates) => candidates.Any(value.Contains);
}

/// Browser is isolated per account; no tracing, raw response logging or screenshots.
public sealed class AutomatedLoginBrowser(string dataPath, NetworkProxy proxy) : IAsyncDisposable
{
    private IPlaywright? playwright;
    private IBrowserContext? context;
    private string? profile;
    private int continueVersion;
    private static readonly Regex ContinueButton = new("^(Continue|Next|Sign in|Log in|Verify|Submit|Allow|Authorize|Accept|继续|下一步|登录|验证|提交|允许|授权|接受)$", RegexOptions.IgnoreCase);

    public void Continue() => Interlocked.Increment(ref continueVersion);

    internal static bool IsCredentialOrigin(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && uri.Host is "auth.openai.com" or "auth0.openai.com";

    public async Task RunAsync(Uri url, LoginCredential credential, Action<string> progress, CancellationToken ct)
    {
        var browserStarted = false;
        try {
            try { await proxy.CheckListenerAsync(ct); }
            catch (IOException) { throw new LoginFailure("network"); }
            PlaywrightRuntime.Initialize(System.Reflection.Assembly.GetEntryAssembly()!);
            playwright = await Playwright.CreateAsync();
            var root = Path.Combine(dataPath, "automated-browser");
            SecureFiles.CreatePrivateDirectory(root);
            profile = Path.Combine(root, Guid.NewGuid().ToString("N"));
            SecureFiles.CreatePrivateDirectory(profile);
            var options = GuestLaunchOptions(proxy);
            progress("正在新建来宾浏览器窗口");
            context = await playwright.Chromium.LaunchPersistentContextAsync(profile, options);
            browserStarted = true;
            context.SetDefaultTimeout(8_000);
            var page = context.Pages.FirstOrDefault() ?? await context.NewPageAsync();
            await OpenAndDriveAsync(page, url, credential, progress, ct, () => Volatile.Read(ref continueVersion), allowFixture: false);
        } catch (OperationCanceledException) { throw; }
        catch (LoginFailure) { throw; }
        catch (Exception) { throw new LoginFailure(browserStarted ? "automation" : "browserStart"); }
        finally { await DisposeAsync(); }
    }

    internal static BrowserTypeLaunchPersistentContextOptions GuestLaunchOptions(NetworkProxy proxy)
    {
        var options = new BrowserTypeLaunchPersistentContextOptions {
            ExecutablePath = FindBrowser(), Headless = false, Timeout = 30_000,
            Args = ["--guest", "--no-first-run", "--disable-quic", "--disable-save-password-bubble"],
            AcceptDownloads = false,
        };
        if (proxy.Enabled) options.Proxy = new Proxy { Server = proxy.Endpoint.GetLeftPart(UriPartial.Authority), Bypass = "localhost,127.0.0.1,[::1]" };
        return options;
    }

    // Test-only entry point uses local fixtures; production always enforces the official origin list.
    internal static Task DriveFixtureAsync(IPage page, LoginCredential credential, Action<string> progress, CancellationToken ct, Func<DateTimeOffset>? clock = null) =>
        DrivePageAsync(page, credential, progress, ct, () => 0, allowFixture: true, clock);

    internal static Task OpenAndDriveFixtureAsync(IPage page, Uri url, LoginCredential credential,
        Action<string> progress, CancellationToken ct) =>
        OpenAndDriveAsync(page, url, credential, progress, ct, () => 0, allowFixture: true);

    private static async Task OpenAndDriveAsync(IPage page, Uri url, LoginCredential credential,
        Action<string> progress, CancellationToken ct, Func<int> version, bool allowFixture)
    {
        progress("正在打开登录页面");
        // A redirect can abort or time out this navigation after the user has already signed in.
        // Keep the browser and the host's OAuth operation alive; only the host can confirm success.
        try {
            await page.GotoAsync(url.AbsoluteUri, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30_000 }).WaitAsync(ct);
        } catch (Exception ex) when (ex is PlaywrightException or TimeoutException) {
            ct.ThrowIfCancellationRequested();
            if (page.IsClosed) throw new LoginFailure("browserClosed");
            progress("登录页面跳转或加载异常，正在继续检查登录结果；可在浏览器处理后继续");
        }
        await DrivePageAsync(page, credential, progress, ct, version, allowFixture);
    }

    private static async Task DrivePageAsync(IPage page, LoginCredential credential, Action<string> progress,
        CancellationToken ct, Func<int> version, bool allowFixture, Func<DateTimeOffset>? clock = null)
    {
        clock ??= () => DateTimeOffset.UtcNow;
        var submitted = new HashSet<string>();
        var pacedAction = "";
        var otpAttempts = 0;
        long otpStep = -1;
        var lastStage = "";
        var lastVersion = version();
        var unknownSince = DateTimeOffset.UtcNow;
        string? serviceError = null;
        // Only retain a recognized code, never an error body or message containing credentials.
        async void ObserveResponse(object? sender, IResponse response) {
            try {
                if ((!allowFixture && !IsCredentialOrigin(response.Url)) || response.Ok) return;
                if (response.Status == 429) { Interlocked.Exchange(ref serviceError, "rateLimited"); return; }
                var length = await response.HeaderValueAsync("content-length");
                if (long.TryParse(length, out var size) && size > 65536) return;
                var contentType = await response.HeaderValueAsync("content-type");
                if (contentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) != true) return;
                var json = await response.JsonAsync();
                if (json is not { } root) return;
                if (root.TryGetProperty("error", out var nested) && nested.ValueKind == JsonValueKind.Object) root = nested;
                foreach (var property in new[] { "code", "type", "error" }) {
                    if (root.TryGetProperty(property, out var code) && code.ValueKind == JsonValueKind.String
                        && LoginPageErrors.Classify(code.GetString() ?? "") is { } recognized) {
                        Interlocked.Exchange(ref serviceError, recognized); return;
                    }
                }
            } catch (Exception) { /* Navigation/close or a non-JSON error: inspect the visible page. */ }
        }
        page.Response += ObserveResponse;
        void Stage(string value) { if (lastStage != value) { lastStage = value; progress(value); } }
        try {
        while (true) {
            ct.ThrowIfCancellationRequested();
            if (page.IsClosed) throw new LoginFailure("browserClosed");
            try {
                var currentVersion = version();
                if (currentVersion != lastVersion) { lastVersion = currentVersion; unknownSince = DateTimeOffset.UtcNow; }
                if (!allowFixture && !IsCredentialOrigin(page.Url)) {
                    if (Uri.TryCreate(page.Url, UriKind.Absolute, out var callback) && callback.IsLoopback)
                        Stage("等待 Codex 确认登录结果");
                    else Stage("需要人工验证，请在浏览器完成后继续");
                    await Task.Delay(500, ct); continue;
                }
                var body = await page.Locator("body").InnerTextAsync(new() { Timeout = 3_000 }).WaitAsync(ct);
                var alerts = await page.Locator("[role=alert], [aria-live=assertive], .error, [data-error-code]").AllTextContentsAsync().WaitAsync(ct);
                var error = Interlocked.Exchange(ref serviceError, null) ?? LoginPageErrors.Classify(string.Join("\n", alerts));
                // Account suspension often has a standalone page instead of an alert.
                error ??= LoginPageErrors.Classify(body) is "accountDisabled" or "rateLimited" ? LoginPageErrors.Classify(body) : null;
                if (error == "invalidTotp" && otpAttempts > 0 && otpAttempts < 2) {
                    if (clock().ToUnixTimeSeconds() / 30 == otpStep) {
                        Stage("验证码未通过，等待下一周期重试"); await Task.Delay(500, ct); continue;
                    }
                    submitted.RemoveWhere(key => key.EndsWith("|otp", StringComparison.Ordinal));
                } else if (error != null) throw new LoginFailure(error);

                // Email OTP must never receive an authenticator code.
                var mailChallenge = Regex.IsMatch(body, "(check your (email|inbox)|code.{0,30}(email|inbox)|email.{0,30}code|邮箱验证码|邮件验证码|查看.{0,8}邮箱|发送.{0,15}邮箱)", RegexOptions.IgnoreCase);
                var challenge = mailChallenge || Regex.IsMatch(body, "(verify you are human|complete the captcha|security check|确认您是真人|人机验证|安全检查)", RegexOptions.IgnoreCase)
                    || await page.Locator("iframe[src*='challenges.cloudflare.com'], iframe[src*='recaptcha'], iframe[src*='hcaptcha']").CountAsync() > 0;
                if (challenge) { Stage("需要人工验证，请在浏览器完成后继续"); await Task.Delay(750, ct); continue; }

                var password = page.Locator("input[type=password]:visible").First;
                var email = page.Locator("input[type=email]:visible, input[name=username]:visible, input[autocomplete=username]:visible").First;
                var otp = page.Locator("input[autocomplete=one-time-code]:visible, input[name=code]:visible, input[name=otp]:visible, input[name=totp]:visible").First;
                var stage = await password.CountAsync() > 0 ? "password" : await email.CountAsync() > 0 ? "email" :
                    await otp.CountAsync() > 0 && Regex.IsMatch(body, "(authenticator|authentication app|two.factor|2fa|验证器|身份验证应用|双重验证|两步验证)", RegexOptions.IgnoreCase) ? "otp" : "";
                var key = page.Url + "|" + stage;
                var consent = stage.Length == 0 && Regex.IsMatch(body, "(authorize|access your|sign in to codex|授权|允许.{0,30}访问|登录.{0,10}codex)", RegexOptions.IgnoreCase);
                var action = stage.Length > 0 && !submitted.Contains(key) ? key :
                    consent && !submitted.Contains(key + "consent") ? key + "consent" : "";
                if (action != pacedAction) {
                    pacedAction = action;
                    if (action.Length > 0) {
                        await Task.Delay(Random.Shared.Next(500, 1001), ct);
                        // Recheck origin, challenges and fields after the pause before entering secrets.
                        continue;
                    }
                }
                if (stage.Length > 0 && !submitted.Contains(key)) {
                    // Refuse a form explicitly targeting another host before placing secrets into it.
                    var field = stage == "password" ? password : stage == "email" ? email : otp;
                    var safeForm = await field.EvaluateAsync<bool>("el => !el.form || !el.form.action || new URL(el.form.action, location.href).origin === location.origin").WaitAsync(ct);
                    if (!safeForm) { Stage("需要人工验证，请在浏览器完成后继续"); await Task.Delay(750, ct); continue; }
                    if (stage == "otp") {
                        var now = clock();
                        if (!TotpGenerator.TryGenerate(credential.Secret, now, out var code)) throw new LoginFailure("invalidTotp");
                        if (code.RemainingSeconds < 5) { Stage("等待新的 2FA 验证码"); await Task.Delay(500, ct); continue; }
                        if (otpAttempts >= 2) { Stage("需要人工验证，请在浏览器完成后继续"); await Task.Delay(750, ct); continue; }
                        otpStep = now.ToUnixTimeSeconds() / 30; otpAttempts++;
                        Stage("正在键入 2FA 验证码");
                        if (!await TypeLikeUserAsync(page, otp, code.Code, allowFixture, ct)) continue;
                    } else {
                        Stage(stage == "email" ? "正在键入邮箱" : "正在键入密码");
                        if (!await TypeLikeUserAsync(page, field, stage == "email" ? credential.Email : credential.Password, allowFixture, ct)) continue;
                    }
                    submitted.Add(key);
                    await SubmitAsync(page, field, ct);
                    unknownSince = DateTimeOffset.UtcNow;
                    continue;
                } else if (consent && submitted.Add(key + "consent")) {
                    Stage("正在确认授权"); await SubmitAsync(page, null, ct);
                    unknownSince = DateTimeOffset.UtcNow;
                    continue;
                } else if (DateTimeOffset.UtcNow - unknownSince > TimeSpan.FromSeconds(12)) {
                    Stage("页面流程无法识别或需要人工验证，请在浏览器处理后继续");
                }
            } catch (Exception ex) when (ex is PlaywrightException or TimeoutException) {
                if (page.IsClosed) throw new LoginFailure("browserClosed");
                // Navigation can replace the DOM between reads. Observe the new page on the next pass.
                if (DateTimeOffset.UtcNow - unknownSince > TimeSpan.FromSeconds(12)) Stage("页面加载失败或需要人工验证，请在浏览器处理后继续");
            }
            await Task.Delay(500, ct);
        }
        } finally { page.Response -= ObserveResponse; }
    }

    private static async Task<bool> TypeLikeUserAsync(IPage page, ILocator field, string value, bool allowFixture, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await field.ClickAsync().WaitAsync(ct);
        await field.PressAsync("ControlOrMeta+A").WaitAsync(ct);
        await field.PressAsync("Backspace").WaitAsync(ct);
        foreach (var character in value.EnumerateRunes()) {
            ct.ThrowIfCancellationRequested();
            if (!allowFixture && !IsCredentialOrigin(page.Url)) return false;
            // Send one character at a time so cancellation stops subsequent keystrokes.
            await field.PressSequentiallyAsync(character.ToString()).WaitAsync(ct);
            await Task.Delay(Random.Shared.Next(45, 96), ct);
        }
        return true;
    }

    private static async Task SubmitAsync(IPage page, ILocator? field, CancellationToken ct)
    {
        var button = page.GetByRole(AriaRole.Button, new() { NameRegex = ContinueButton }).First;
        if (await button.CountAsync() > 0 && await button.IsVisibleAsync() && await button.IsEnabledAsync()) await button.ClickAsync().WaitAsync(ct);
        else if (field != null && await field.CountAsync() > 0 && await field.IsVisibleAsync())
            await field.PressAsync("Enter").WaitAsync(ct);
    }

    private static string FindBrowser()
    {
        foreach (var path in new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
        }) if (File.Exists(path)) return path;
        throw new LoginFailure("browserMissing");
    }

    public async ValueTask DisposeAsync()
    {
        if (context != null) { await context.CloseAsync(); context = null; }
        playwright?.Dispose(); playwright = null;
        if (profile is { } profilePath) {
            for (var attempt = 0; ; attempt++) {
                try { SecureFiles.DeleteOwnedDirectory(Path.Combine(dataPath, "automated-browser"), profilePath); profile = null; break; }
                catch (Exception) when (attempt < 4) { await Task.Delay(300); }
                catch (Exception) { throw new LoginFailure("cleanup"); }
            }
        }
    }
}
