using CodexAccountSwitcher.Core;

namespace CodexAccountSwitcher.Checks;

/// Explicit live acceptance entry point. Credentials arrive only over stdin, never command-line arguments.
internal static class LiveBatchLoginCheck
{
    public static async Task<int> RunAsync(string host)
    {
        var rows = LoginImport.Parse(await Console.In.ReadToEndAsync(), []);
        if (rows.Count == 0 || rows.Any(row => row.Credential == null)) {
            Console.WriteLine("FAIL: invalid input (credentials omitted)."); return 1;
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = Path.Combine(local, "Codex Account Switcher Acceptance", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        SecureFiles.CreatePrivateDirectory(root);
        NetworkProxy.Load(Environment.GetEnvironmentVariable("CODEX_SWITCHER_DATA_HOME") ?? Path.Combine(local, "Codex Account Switcher"));
        Console.WriteLine("Isolated acceptance data: " + root);
        await using var client = new CoreClient(host, root, Path.Combine(root, "active"));
        await client.InitializeAsync();
        await client.BeginBatchAsync();
        var failed = false;
        try {
            foreach (var row in rows) {
                try {
                    var result = await client.AddAutomatedAsync(row.Credential!, message => Console.WriteLine($"Row {row.Line}: {message}"), CancellationToken.None);
                    Console.WriteLine($"Row {row.Line}: SUCCESS; saved={result.LoginSaved}; cleanupFailed={result.CleanupFailed}");
                    var home = Path.Combine(root, "accounts", result.AccountID.ToString().ToUpperInvariant());
                    var hasAuth = File.Exists(Path.Combine(home, "auth.json"));
                    Console.WriteLine($"Row {row.Line}: hostVerified=True; authSaved={hasAuth}; registrySaved={File.Exists(Path.Combine(root, "accounts.json"))}");
                    if (result.CleanupFailed || !result.LoginSaved || !hasAuth) return 1;
                } catch (LoginFailure ex) {
                    failed = true;
                    Console.WriteLine($"Row {row.Line}: {ex.Code}: {ex.Message}");
                    if (ex.Code is "cleanup" or "network" or "rateLimited" or "browserMissing" or "browserStart") return 1;
                }
            }
        } finally { await client.EndBatchAsync(); }
        return failed ? 1 : 0;
    }
}
