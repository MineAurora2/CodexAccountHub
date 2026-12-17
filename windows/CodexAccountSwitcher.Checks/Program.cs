using System.Security.AccessControl;
using CodexAccountSwitcher.Checks;
using CodexAccountSwitcher.Core;

var handoffFixtureHome = Environment.GetEnvironmentVariable("CODEX_SWITCHER_DATA_HOME");
if (handoffFixtureHome != null && File.Exists(Path.Combine(handoffFixtureHome, "handoff-host-fixture")))
    return await DesktopHandoffChecks.RunHostFixtureAsync(handoffFixtureHome);
if (args.FirstOrDefault() == "desktop-handoff") {
    await DesktopHandoffChecks.RunAsync();
    return 0;
}

if (args.FirstOrDefault() == "message-log") {
    ApplicationLogChecks.Run();
    return 0;
}

if (args.FirstOrDefault() == "desktop-resume") {
    await DesktopResumeChecks.RunAsync();
    return 0;
}

if (args.FirstOrDefault() == "desktop-resume-inspect") {
    await DesktopResumeChecks.InspectAsync();
    return 0;
}
if (args.FirstOrDefault() == "desktop-resume-live" && args.Length is 2 or 3) {
    await DesktopResumeChecks.RunLiveAsync(args[1], allowUnloaded: args.Contains("--cold"));
    return 0;
}

if (args.FirstOrDefault() == "batch-live" && args.Length == 2) {
    return await LiveBatchLoginCheck.RunAsync(args[1]);
}

if (args.FirstOrDefault() == "batch-login") {
    await BatchLoginChecks.RunAsync(args.Contains("--browser"));
    return 0;
}

if (args.FirstOrDefault() == "totp") {
    TotpChecks.Run();
    return 0;
}

if (args.FirstOrDefault() == "release-manifest") {
    var manifest = await File.ReadAllTextAsync(args[1]);
    var update = WindowsUpdater.ParseAndVerifyManifest(manifest, new Version(0, 0, 0));
    CheckSupport.Require(update != null, "Production release manifest must pass the pinned CodexAccountHub public key and repository checks.");
    Console.WriteLine($"PASS: production release {update!.Tag}, pinned signature and repository {WindowsUpdater.Repository}.");
    return 0;
}

if (args.FirstOrDefault() == "app-server") {
    return await RpcFixture.RunAsync(args);
}
if (args.FirstOrDefault() == "proxy") {
    return await ProxyChecks.RunAsync(args.Skip(1).FirstOrDefault(value => value != "--live"), args.Contains("--live"));
}

OrganizationChecks.Run();

CheckSupport.Require(CoreClient.IsSafeSignInURL(new Uri("https://auth.openai.com/login")), "HTTPS sign-in must be accepted.");
CheckSupport.Require(CoreClient.IsSafeSignInURL(new Uri("http://localhost:1455/callback")), "Loopback localhost HTTP callback must be accepted.");
CheckSupport.Require(CoreClient.IsSafeSignInURL(new Uri("http://127.0.0.1:1455/callback")), "Loopback IPv4 HTTP callback must be accepted.");
CheckSupport.Require(CoreClient.IsSafeSignInURL(new Uri("http://[::1]:1455/callback")), "Loopback IPv6 HTTP callback must be accepted.");
CheckSupport.Require(!CoreClient.IsSafeSignInURL(new Uri("http://example.com/login")), "Remote plain-HTTP sign-in must be rejected.");
CheckSupport.Require(!CoreClient.IsSafeSignInURL(new Uri("file:///C:/Windows/System32/cmd.exe")), "File URI sign-in must be rejected.");

if (args.FirstOrDefault() == "desktop-close") {
    var fixture = args.ElementAtOrDefault(1);
    if (string.IsNullOrWhiteSpace(fixture) || !File.Exists(fixture)) {
        Console.Error.WriteLine("Pass the built ChatGPT.exe desktop fixture path to run the isolated close and update check.");
        return 1;
    }
    return await DesktopCloseChecks.RunAsync(fixture, verifyInstalledPackage: !args.Contains("--isolated"));
}

if (args.FirstOrDefault() == "host-exit") {
    var exitedHost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "where.exe");
    await using var client = new CoreClient(exitedHost, Path.GetTempPath());
    try {
        await client.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(5));
        throw new Exception("An exited host must fail a pending command.");
    }
    catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
    Console.WriteLine("PASS: an exited host completes pending commands with a failure.");
    return 0;
}

if (args.FirstOrDefault() == "runtime-cache") {
    var runtimeRoot = Path.Combine(Path.GetTempPath(), "switcher-runtime-check-" + Guid.NewGuid());
    using var payload = new MemoryStream();
    using (var zip = new System.IO.Compression.ZipArchive(payload, System.IO.Compression.ZipArchiveMode.Create, true)) {
        foreach (var name in new[] { "SwitcherHost.exe", "runtime.dll" }) {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write("trusted " + name);
        }
    }
    var archive = payload.ToArray();
    try {
        var runtimeHost = HostRuntime.EnsureExtracted(new MemoryStream(archive), runtimeRoot);
        var timestamp = File.GetLastWriteTimeUtc(runtimeHost);
        CheckSupport.Require(HostRuntime.EnsureExtracted(new MemoryStream(archive), runtimeRoot) == runtimeHost, "Warm extraction must reuse the content directory.");
        CheckSupport.Require(File.GetLastWriteTimeUtc(runtimeHost) == timestamp, "A valid runtime must not be rewritten.");
        File.WriteAllText(runtimeHost, "tampered host");
        var library = Path.Combine(Path.GetDirectoryName(runtimeHost)!, "runtime.dll");
        File.Delete(library);
        HostRuntime.EnsureExtracted(new MemoryStream(archive), runtimeRoot);
        CheckSupport.Require(File.ReadAllText(runtimeHost) == "trusted SwitcherHost.exe", "A modified host must be repaired.");
        CheckSupport.Require(File.ReadAllText(library) == "trusted runtime.dll", "A missing runtime library must be restored.");
        Console.WriteLine("PASS: warm runtime reuse, tamper repair, and missing library recovery.");
        return 0;
    }
    finally { SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), runtimeRoot); }
}

if (args.FirstOrDefault() == "windows-update") {
    return await UpdateChecks.RunAsync();
}

var host = args.FirstOrDefault() ?? Environment.GetEnvironmentVariable("CODEX_SWITCHER_HOST_PATH");
if (string.IsNullOrEmpty(host) || !File.Exists(host)) {
    Console.Error.WriteLine("Pass the built SwitcherHost.exe path to run native/shared-core integration checks.");
    return 1;
}
var root = Path.Combine(Path.GetTempPath(), "switcher-host-check-" + Guid.NewGuid());
var data = Path.Combine(root, "data");
var active = Path.Combine(root, "active");
Directory.CreateDirectory(active);
try {
    SecureFiles.CreatePrivateDirectory(data);
    await File.WriteAllTextAsync(Path.Combine(data, "settings.json"), """{"language":"english","showsFiveHourUsage":false,"statusBarUsageWindow":"fiveHour"}""");
    await using (var client = new CoreClient(Path.GetFullPath(host), data, active)) {
        await client.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(30));
        await client.BeginBatchAsync();
        try {
            try { await client.CommandAsync("register"); throw new Exception("Batch lock must reject registration."); }
            catch (IOException) { }
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            try {
                await client.AddAutomatedAsync(new LoginCredential("fixture@example.test", "fixture-only", "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"), _ => { }, cancelled.Token).WaitAsync(TimeSpan.FromSeconds(3));
                throw new Exception("Pre-cancelled login must stop before contacting the CLI.");
            } catch (OperationCanceledException) { }
        } finally { await client.EndBatchAsync(); }
        await CheckSupport.UntilAsync(() => client.State.Strings?.ContainsKey("manage") == true, timeoutSeconds: 5);
        CheckSupport.Require(client.State.Tags?.Length == 4, "Host must provide four built-in tags.");
        CheckSupport.Require(client.State.Tags!.Select(tag => tag.Name).SequenceEqual(new[] { "降智", "满血", "日抛", "试用" }),
            "Host must provide only the retained built-in tags.");
        await client.OrganizeAsync(new("create", "group", Name: " Work "));
        await CheckSupport.UntilAsync(() => client.State.Groups?.Length == 1, timeoutSeconds: 5);
        var group = client.State.Groups![0];
        CheckSupport.Require(group.Name == "Work", "Category names must be trimmed.");
        await client.OrganizeAsync(new("rename", "group", group.Id, "Studio"));
        await client.OrganizeAsync(new("create", "tag", Name: "Custom"));
        await CheckSupport.UntilAsync(() => client.State.Tags?.Length == 5 && client.State.Groups?[0].Name == "Studio", timeoutSeconds: 5);
        try { await client.OrganizeAsync(new("delete", "tag", client.State.Tags![0].Id)); throw new InvalidOperationException("Built-in deletion must fail."); }
        catch (IOException) { }
        CheckSupport.Require(client.State.Accounts.Length == 0, "Isolated startup should have no accounts.");
        CheckSupport.Require(client.State.Settings.StatusBarUsageWindow == "fiveHour", "Five-hour usage should be the default tray window.");
        CheckSupport.Require(client.State.Settings.EffectiveAutoSwitch == new AutoSwitchPreferences(), "Old settings must default automatic switching off.");
        await client.SetAutoSwitchSettingsAsync(new(true, "weekly", 7, "resetPriority"));
        await CheckSupport.UntilAsync(() => client.State.Settings.EffectiveAutoSwitch == new AutoSwitchPreferences(true, "weekly", 7, "resetPriority"));
        try { await client.SetAutoSwitchSettingsAsync(new(true, "fiveHour", 100)); throw new InvalidOperationException("Invalid threshold must be rejected."); }
        catch (IOException) { }
        CheckSupport.Require(client.State.Settings.EffectiveAutoSwitch.Threshold == 7, "Invalid updates must preserve the last valid settings.");
        CheckSupport.Require(client.State.Text("manage") == "管理账号" && !client.State.Settings.ShowsFiveHourUsage,
            "Legacy English preferences must use Chinese and retain the saved usage choice.");
        await client.CommandAsync("fiveHour", value: true);
        await client.CommandAsync("percentage", value: false);
        await client.CommandAsync("statusBarUsageWindow", language: "weekly");
        await CheckSupport.UntilAsync(() => client.State.Settings.ShowsFiveHourUsage && !client.State.Settings.ShowsMenuBarPercentage
            && client.State.Settings.StatusBarUsageWindow == "weekly", timeoutSeconds: 5);
        CheckSupport.Require(client.State.Text("manage") == "管理账号", "The native UI must receive shared localization.");
        CheckSupport.Require(File.Exists(Path.Combine(data, "settings.json")), "Settings should be saved by Swift.");
        using var savedSettings = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(data, "settings.json")));
        CheckSupport.Require(!savedSettings.RootElement.TryGetProperty("language", out _), "Saving migrated settings must remove the obsolete language field.");
        CheckSupport.Require(!File.Exists(Path.Combine(active, "auth.json")), "Settings must not create active credentials.");
        var acl = new FileInfo(Path.Combine(data, "settings.json")).GetAccessControl();
        CheckSupport.Require(acl.AreAccessRulesProtected, "Shared-core settings must have a private Windows ACL.");
        CheckSupport.Require(acl.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Count == 1,
            "Shared-core files must grant only the current user access.");
    }
    await using (var second = new CoreClient(Path.GetFullPath(host), data, active)) {
        await second.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(30));
        CheckSupport.Require(second.State.Text("manage") == "管理账号", "Restart must keep Chinese copy.");
        await CheckSupport.UntilAsync(() => second.State.Groups?.FirstOrDefault()?.Name == "Studio", timeoutSeconds: 5);
        CheckSupport.Require(second.State.Tags?.Length == 5, "Categories must survive a host restart.");
        CheckSupport.Require(second.State.Settings.ShowsFiveHourUsage, "Settings must survive a host restart.");
        CheckSupport.Require(second.State.Settings.StatusBarUsageWindow == "weekly", "Tray usage selection must survive a host restart.");
        CheckSupport.Require(second.State.Settings.EffectiveAutoSwitch == new AutoSwitchPreferences(true, "weekly", 7, "resetPriority"),
            "Automatic switching strategy, window, threshold and enablement must survive host restart.");
    }
    Console.WriteLine("PASS: native transport, shared snapshots/localization, immediate settings, private ACL and restart persistence.");
    return 0;
} catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
finally { SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root); }
