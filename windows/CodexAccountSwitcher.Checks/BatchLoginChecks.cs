using System.IO.Compression;
using System.Text.Json;
using CodexAccountSwitcher.Core;
using Microsoft.Playwright;

namespace CodexAccountSwitcher.Checks;

internal static class BatchLoginChecks
{
    private const string Secret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
    private static void Require(bool value, string message) => CheckSupport.Require(value, message);

    public static async Task RunAsync(bool browser)
    {
        var parsed = LoginImport.Parse("\r\n one@example.test---- p\\*-%----tail ----" + Secret + "\\\r\nONE@example.test----x----" + Secret + "\nexisting@example.test----x----" + Secret + "\nprivate-password-line\ninvalid----x----BAD!\na@example.test--------" + Secret + "\nb@example.test----x----BAD!\n", ["existing@example.test"]);
        Require(parsed.Count == 7 && parsed[0].Line == 2, "Original line numbers and all newline styles must survive parsing.");
        Require(parsed[0].Credential?.Password == " p\\*-%----tail " && parsed[0].Credential?.Secret == Secret, "First/last delimiters preserve literal password characters and strip the trailing line marker.");
        Require(parsed.Skip(1).All(row => row.Credential == null), "Duplicates, malformed rows, empty passwords and invalid Base32 must not run.");
        var extended = LoginImport.Parse("extended@example.test----fixture-password----" + Secret + "----https://mail.example.test/get/123----ignored-code", []);
        Require(extended.Count == 1 && extended[0].Credential?.Password == "fixture-password" && extended[0].Credential?.Secret == Secret,
            "Extended account/password/2FA/retrieval URL input must keep the first three credentials.");
        foreach (var suffix in new[] { "----https://mail.example.test/get", "----https://mail.example.test/get----ignored-code" }) {
            var row = LoginImport.Parse("url@example.test---- p----tail ----" + Secret + suffix, []).Single();
            Require(row.Credential?.Password == " p----tail " && row.Credential.Secret == Secret,
                "Retrieval URL input must preserve delimiters in literal passwords, with or without a retrieval code.");
        }
        Require(LoginImport.Parse("bad@example.test----password----BAD!----https://mail.example.test/get----" + Secret, []).Single().Credential == null,
            "A retrieval code must never replace an invalid 2FA secret.");
        Require(!JsonSerializer.Serialize(parsed.Select(row => new { row.Line, row.Email, row.Status })).Contains("private-password-line"), "A malformed line must never be displayed as an email.");
        foreach (var value in new[] { "account_deactivated", "Your account has been disabled", "账号已封禁" }) Require(LoginPageErrors.Classify(value) == "accountDisabled", "Only explicit disabled messages classify as a suspension.");
        foreach (var value in new[] { "HTTP 403", "Forbidden", "verify you are human", "Network timeout", "invalid_grant" }) Require(LoginPageErrors.Classify(value) == null, "403, network errors and generic OAuth errors must never classify as a ban or TOTP error.");
        Require(LoginPageErrors.Classify("incorrect password") == "invalidCredentials" && LoginPageErrors.Classify("invalid_otp") == "invalidTotp" && LoginPageErrors.Classify("too many requests") == "rateLimited", "Known failures must remain distinct.");
        Require(AutomatedLoginBrowser.IsCredentialOrigin("https://auth.openai.com/login") && !AutomatedLoginBrowser.IsCredentialOrigin("https://auth.openai.com.evil.test/login") && !AutomatedLoginBrowser.IsCredentialOrigin("http://auth.openai.com/login") && !AutomatedLoginBrowser.IsCredentialOrigin("https://auth.openai.com:444/login"), "Credential origin checks must reject lookalikes, plain HTTP and nonstandard ports.");

        var root = Path.Combine(Path.GetTempPath(), "switcher-batch-check-" + Guid.NewGuid());
        SecureFiles.CreatePrivateDirectory(root);
        try {
            var id = Guid.NewGuid();
            var home = Path.Combine(root, "accounts", id.ToString().ToUpperInvariant());
            SecureFiles.CreatePrivateDirectory(home);
            SecureFiles.AtomicWrite(Path.Combine(home, "auth.json"), "{}"u8.ToArray());
            LoginSecretStore.Save(root, id, new("one@example.test", "fixture-password", Secret));
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(home, "login.json")));
            Require(json.RootElement.GetProperty("password").GetString() == "fixture-password" && json.RootElement.GetProperty("secret").GetString() == Secret, "Successful account secrets must be plaintext JSON in the account directory.");
            try { LoginSecretStore.Save(root, Guid.NewGuid(), new("one@example.test", "x", Secret)); throw new Exception("Missing account must fail."); }
            catch (IOException) { }
            SecureFiles.DeleteOwnedDirectory(Path.Combine(root, "accounts"), home);
            Require(!File.Exists(Path.Combine(home, "login.json")), "Removing the account directory must remove saved login material.");
            using var payload = new MemoryStream();
            using (var archive = new ZipArchive(payload, ZipArchiveMode.Create, true)) {
                foreach (var name in new[] { "node/win32_x64/node.exe", "package/cli.js" }) {
                    using var writer = new StreamWriter(archive.CreateEntry(name).Open()); writer.Write("fixture");
                }
            }
            payload.Position = 0;
            PlaywrightRuntime.Extract(payload, Path.Combine(root, "driver"));
            Require(File.Exists(Path.Combine(root, "driver", ".playwright", "package", "cli.js")), "Packaged driver tree must extract intact.");
            using var malicious = new MemoryStream();
            using (var archive = new ZipArchive(malicious, ZipArchiveMode.Create, true)) archive.CreateEntry("../../escaped.txt");
            malicious.Position = 0;
            try { PlaywrightRuntime.Extract(malicious, Path.Combine(root, "bad-driver")); throw new Exception("Zip traversal must fail."); }
            catch (IOException) { }
        } finally { SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root); }
        Console.WriteLine("PASS: batch parser, error classification, credential origin, plaintext storage and driver extraction.");
        await CompletionRacesAsync();
        if (browser) await BrowserAsync();
    }

    private static async Task CompletionRacesAsync()
    {
        using var result = JsonDocument.Parse("{\"accountID\":\"11111111-1111-1111-1111-111111111111\"}");
        foreach (var code in new[] { "browserClosed", "automation" }) {
            var done = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            var wait = CoreClient.WaitForAutomatedCompletionAsync(Task.FromException(new LoginFailure(code)), done.Task,
                CancellationToken.None, TimeSpan.FromSeconds(2));
            Require(!wait.IsCompleted, "A browser interruption must give the host time to commit the account.");
            done.SetResult(result.RootElement.Clone());
            Require((await wait).GetProperty("accountID").GetString() != null, "A verified host completion must win a late browser interruption.");
        }
        var pending = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        try {
            await CoreClient.WaitForAutomatedCompletionAsync(Task.FromException(new LoginFailure("browserClosed")), pending.Task,
                CancellationToken.None, TimeSpan.FromMilliseconds(30));
            throw new Exception("A closed browser must not be treated as a successful login without host confirmation.");
        } catch (LoginFailure ex) { Require(ex.Code == "browserClosed", "The original interruption must remain visible if the host never confirms."); }
        using var cancellation = new CancellationTokenSource();
        var cancelled = CoreClient.WaitForAutomatedCompletionAsync(Task.FromException(new LoginFailure("browserClosed")), pending.Task, cancellation.Token);
        cancellation.Cancel();
        try { await cancelled; throw new Exception("Cancellation must interrupt the completion grace period."); }
        catch (OperationCanceledException) { }
        try {
            await CoreClient.WaitForAutomatedCompletionAsync(Task.FromException(new LoginFailure("network")), pending.Task, CancellationToken.None);
            throw new Exception("A genuine startup proxy failure must still fail.");
        } catch (LoginFailure ex) { Require(ex.Code == "network", "Genuine startup failures must not be hidden."); }
        Console.WriteLine("PASS: verified host completion wins late browser interruptions; missing confirmation, startup failures and cancellation remain failures.");
    }

    private static async Task BrowserAsync()
    {
        using var playwright = await Playwright.CreateAsync();
        await GuestBrowserAsync(playwright);
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "msedge", Headless = true });
        await using var context = await browser.NewContextAsync();
        await context.RouteAsync("**/*", route => route.FulfillAsync(new() { ContentType = "text/html", Body = "<html><body>fixture</body></html>" }));
        var page = await context.NewPageAsync();
        await page.GotoAsync("http://127.0.0.1/fixture");
        var credential = new LoginCredential("one@example.test", "fixture-password", Secret);
        // Reproduce an initial navigation failure, then a working page. It must not cancel OAuth.
        await page.RouteAsync("**/navigation-abort", route => route.AbortAsync("connectionreset"));
        using (var ct = new CancellationTokenSource(TimeSpan.FromSeconds(10))) {
            var recovering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var drive = AutomatedLoginBrowser.OpenAndDriveFixtureAsync(page, new Uri("http://127.0.0.1/navigation-abort"), credential,
                message => { if (message.Contains("跳转或加载异常")) recovering.TrySetResult(); }, ct.Token);
            await recovering.Task.WaitAsync(ct.Token);
            await page.GotoAsync("http://127.0.0.1/fixture");
            await page.SetContentAsync("<body><form><input type=password><button>Continue</button></form><script>document.querySelector('form').onsubmit=e=>{e.preventDefault();window.recovered=true;document.body.textContent='Login successful';}</script></body>");
            await page.WaitForFunctionAsync("window.recovered === true", null, new() { Timeout = 5_000 });
            Require(!drive.IsCompleted, "Page success and navigation errors must leave the host in charge of confirming login.");
            ct.Cancel(); try { await drive; } catch (OperationCanceledException) { }
        }
        using (var ct = new CancellationTokenSource(TimeSpan.FromSeconds(15))) {
            await page.SetContentAsync("""
                <body><main></main><script>
                window.values=[]; window.dwells=[]; window.finished=false; window.insertions=[]; window.pastes=0; window.keys=0;
                document.addEventListener('paste',()=>window.pastes++);
                document.addEventListener('keydown',e=>{if(e.target.tagName==='INPUT')window.keys++;});
                document.addEventListener('input',e=>{if(e.inputType==='insertText')window.insertions.push({value:e.target.value,at:performance.now(),trusted:e.isTrusted});});
                function show(stage) {
                  const shownAt = performance.now();
                  let content = stage===0 ? '<input type=email value=old@example.test>' : stage===1 ? '<input type=password value=old-password>' : stage===2 ? 'Authenticator app <input autocomplete=one-time-code>' : 'Authorize access your Codex account';
                  document.querySelector('main').innerHTML = '<form>'+content+'<button>Continue</button></form>';
                  document.querySelector('form').onsubmit = e => { e.preventDefault(); dwells.push(performance.now()-shownAt); let input=document.querySelector('input'); if(input) values.push(input.value); if(stage<3)show(stage+1);else {finished=true;document.querySelector('main').innerHTML='Done';} };
                } show(0);
                </script></body>
                """);
            var drive = AutomatedLoginBrowser.DriveFixtureAsync(page, credential, _ => { }, ct.Token, () => DateTimeOffset.FromUnixTimeSeconds(60));
            await page.WaitForFunctionAsync("window.finished === true", null, new() { Timeout = 12_000 });
            var values = await page.EvaluateAsync<string[]>("window.values");
            TotpGenerator.TryGenerate(Secret, DateTimeOffset.FromUnixTimeSeconds(60), out var expected);
            Require(values.SequenceEqual(new[] { credential.Email, credential.Password, expected.Code }), "Browser must enter email, literal password and authenticator code in sequence, then consent.");
            var insertions = await page.EvaluateAsync<JsonElement>("window.insertions");
            var inserted = insertions.EnumerateArray().ToArray();
            var expectedInputs = new[] { credential.Email, credential.Password, expected.Code };
            var offset = 0;
            foreach (var expectedInput in expectedInputs) {
                for (var index = 0; index < expectedInput.Length; index++) {
                    var insertion = inserted[offset + index];
                    Require(insertion.GetProperty("value").GetString() == expectedInput[..(index + 1)] && insertion.GetProperty("trusted").GetBoolean(),
                        "Each login field must receive trusted character-by-character input after clearing its old value.");
                    if (index > 0) Require(insertion.GetProperty("at").GetDouble() - inserted[offset + index - 1].GetProperty("at").GetDouble() >= 30,
                        "Consecutive characters must have an observable typing delay.");
                }
                offset += expectedInput.Length;
            }
            Require(inserted.Length == offset && await page.EvaluateAsync<int>("window.pastes") == 0 && await page.EvaluateAsync<int>("window.keys") >= offset,
                "Login inputs must use keyboard events without paste or a single bulk input event.");
            var dwells = await page.EvaluateAsync<double[]>("window.dwells");
            Require(dwells.Length == 4 && dwells.All(ms => ms >= 500), "Every email/password/TOTP/consent page must pause for at least half a second before submission.");
            Console.WriteLine("Page dwell times (email/password/TOTP/consent, ms): " + string.Join(", ", dwells.Select(ms => Math.Round(ms))));
            ct.Cancel(); try { await drive; } catch (OperationCanceledException) { }
        }
        using (var ct = new CancellationTokenSource(TimeSpan.FromMilliseconds(150))) {
            await page.SetContentAsync("<body><form><input type=password><button>Continue</button></form></body>");
            try { await AutomatedLoginBrowser.DriveFixtureAsync(page, credential, _ => { }, ct.Token); throw new Exception("Cancellation must interrupt page pacing."); }
            catch (OperationCanceledException) { }
            Require(await page.Locator("input").InputValueAsync() == "", "Cancelling during the page pause must stop before filling a password.");
        }
        using (var ct = new CancellationTokenSource(TimeSpan.FromSeconds(8))) {
            await page.SetContentAsync("<body><form><input type=password><button>Continue</button></form><script>window.submitted=false;document.querySelector('form').onsubmit=e=>{e.preventDefault();window.submitted=true;};</script></body>");
            var drive = AutomatedLoginBrowser.DriveFixtureAsync(page, credential, _ => { }, ct.Token);
            await page.WaitForFunctionAsync("document.querySelector('input').value.length > 0", null, new() { Timeout = 4_000 });
            ct.Cancel();
            try { await drive; throw new Exception("Cancellation during typing must interrupt the login."); }
            catch (OperationCanceledException) { }
            var partial = await page.Locator("input").InputValueAsync();
            await Task.Delay(200);
            Require(partial.Length > 0 && partial.Length < credential.Password.Length && await page.Locator("input").InputValueAsync() == partial
                && !await page.EvaluateAsync<bool>("window.submitted"), "Cancellation must stop subsequent keystrokes and prevent form submission.");
        }
        foreach (var (text, code) in new[] { ("Your account has been deactivated", "accountDisabled"), ("<div role=alert>Incorrect password</div>", "invalidCredentials"), ("Too many requests", "rateLimited") }) {
            await page.SetContentAsync("<body>" + text + "</body>");
            using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try { await AutomatedLoginBrowser.DriveFixtureAsync(page, credential, _ => { }, ct.Token); throw new Exception("Expected classified login failure."); }
            catch (LoginFailure ex) { Require(ex.Code == code, "Visible page failures must map to sanitized categories."); }
        }
        using (var ct = new CancellationTokenSource(TimeSpan.FromSeconds(8))) {
            await page.SetContentAsync("<body>Check your email for a code <input autocomplete=one-time-code><button>Verify</button></body>");
            var manual = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var drive = AutomatedLoginBrowser.DriveFixtureAsync(page, credential, message => { if (message.Contains("人工")) manual.TrySetResult(); }, ct.Token);
            await manual.Task.WaitAsync(ct.Token);
            Require(await page.Locator("input").InputValueAsync() == "", "Email challenge must not receive a TOTP code.");
            await page.SetContentAsync("<body><form><input type=password><button>Continue</button></form><script>document.querySelector('form').onsubmit=e=>{e.preventDefault();window.resumed=true;}</script></body>");
            await page.WaitForFunctionAsync("window.resumed === true", null, new() { Timeout = 4_000 });
            ct.Cancel(); try { await drive; } catch (OperationCanceledException) { }
        }
        // Retry exactly once, and only after the next 30-second period.
        using (var ct = new CancellationTokenSource(TimeSpan.FromSeconds(10))) {
            await page.SetContentAsync("""
                <body>Authenticator app <div role=alert></div><form><input name=otp><button>Verify</button></form>
                <script>window.attempts=0;document.querySelector('form').onsubmit=e=>{e.preventDefault();window.attempts++; document.querySelector('[role=alert]').textContent='Incorrect code';}</script></body>
                """);
            long seconds = 60;
            var retry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var drive = AutomatedLoginBrowser.DriveFixtureAsync(page, credential, message => { if (message.Contains("下一周期")) retry.TrySetResult(); }, ct.Token, () => DateTimeOffset.FromUnixTimeSeconds(Interlocked.Read(ref seconds)));
            await retry.Task.WaitAsync(ct.Token);
            Require(await page.EvaluateAsync<int>("window.attempts") == 1, "TOTP must wait for a new period before retrying.");
            Interlocked.Exchange(ref seconds, 90);
            try { await drive; throw new Exception("Second rejected TOTP must terminate."); }
            catch (LoginFailure ex) { Require(ex.Code == "invalidTotp", "Two rejected TOTP attempts must produce a TOTP failure."); }
            Require(await page.EvaluateAsync<int>("window.attempts") == 2, "TOTP must be submitted at most twice.");
        }
        page.SetDefaultTimeout(150);
        using (var ct = new CancellationTokenSource(TimeSpan.FromSeconds(6))) {
            await page.SetContentAsync("""
                <body>Authenticator app <form><input name=otp></form>
                <script>document.querySelector('input').oninput=e=>{if(e.target.value.length===6){window.autoSubmitted=true;document.body.textContent='Login successful';}};</script></body>
                """);
            var drive = AutomatedLoginBrowser.DriveFixtureAsync(page, credential, _ => { }, ct.Token, () => DateTimeOffset.FromUnixTimeSeconds(60));
            try {
                await page.WaitForFunctionAsync("window.autoSubmitted === true", null, new() { Timeout = 3_000 });
                await Task.Delay(400, ct.Token);
                Require(!drive.IsCompleted, "A TOTP page that submits itself must keep waiting for host confirmation after stale-field timeout.");
            } finally {
                ct.Cancel(); try { await drive; } catch (OperationCanceledException) { }
                page.SetDefaultTimeout(8_000);
            }
        }
        Console.WriteLine("PASS: real Edge with local fixtures: keyboard input for email/password/TOTP, per-character pacing, cancellation during typing, auto-submitted TOTP recovery, manual email challenge recovery, explicit failures and bounded TOTP retry.");
    }

    private static async Task GuestBrowserAsync(IPlaywright playwright)
    {
        var root = Path.Combine(Path.GetTempPath(), "switcher-guest-check-" + Guid.NewGuid());
        SecureFiles.CreatePrivateDirectory(root);
        try {
            for (var attempt = 0; attempt < 2; attempt++) {
                await using var context = await playwright.Chromium.LaunchPersistentContextAsync(root,
                    AutomatedLoginBrowser.GuestLaunchOptions(new NetworkProxy(false)));
                var page = context.Pages.FirstOrDefault() ?? await context.NewPageAsync();
                await page.GotoAsync("chrome://version");
                Require((await page.Locator("#command_line").InnerTextAsync()).Contains("--guest")
                    && (await page.Locator("#profile_path").InnerTextAsync()).Contains("Guest Profile"),
                    "Production browser launch must use the browser's guest identity.");
                await context.RouteAsync("**/*", route => route.FulfillAsync(new() { ContentType = "text/html", Body = "<body>guest fixture</body>" }));
                await page.GotoAsync("http://guest.example.test/fixture");
                Require(await page.EvaluateAsync<string>("document.cookie") == "" && await page.EvaluateAsync<string?>("localStorage.getItem('fixture')") == null,
                    "Each guest launch must start without cookies or local storage from a previous attempt.");
                await page.EvaluateAsync("document.cookie = 'fixture=fixture-only; max-age=86400; path=/'");
                await page.EvaluateAsync("localStorage.setItem('fixture', 'fixture-only')");
                Require(await page.EvaluateAsync<string>("document.cookie") == "fixture=fixture-only", "Guest browser must accept session cookies needed by login.");
            }
        } finally { SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root); }
        Console.WriteLine("PASS: production guest browser launch, automation and cookie/local-storage isolation across attempts.");
    }
}
