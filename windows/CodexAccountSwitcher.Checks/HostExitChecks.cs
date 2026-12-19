using System.Text.Json;
using CodexAccountSwitcher.Core;

namespace CodexAccountSwitcher.Checks;

internal static class HostExitChecks
{
    private const string FixtureFile = "host-exit-fixture";

    internal static async Task RunAsync()
    {
        foreach (var mode in new[] { "exit", "malformed" }) {
            var root = Path.Combine(Path.GetTempPath(), "switcher-host-exit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                await File.WriteAllTextAsync(Path.Combine(root, FixtureFile), mode);
                await using var client = new CoreClient(Environment.ProcessPath!, root, Path.Combine(root, "active"));
                try {
                    await client.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    throw new InvalidOperationException($"A host in {mode} mode must fail the pending request.");
                }
                catch (IOException ex) when (mode == "exit" && ex.Message == "账号后台已停止。") { }
                catch (IOException ex) when (mode == "malformed" && ex.Message == "账号后台通信失败。"
                    && ex.InnerException is JsonException) { }
            }
            finally { SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root); }
        }
        Console.WriteLine("PASS: silent host exit fails the pending request; malformed output reports a communication failure.");
    }

    internal static async Task<int> RunFixtureAsync(string root)
    {
        var mode = await File.ReadAllTextAsync(Path.Combine(root, FixtureFile));
        // Accept a request before failing so the test exercises a pending command.
        await Console.In.ReadLineAsync();
        if (mode == "malformed") {
            await Console.Out.WriteLineAsync("不是 JSON");
            await Console.Out.FlushAsync();
            // Keep the pipe open until the client reports the protocol failure and disposes.
            await Console.In.ReadLineAsync();
        }
        return 0;
    }
}
