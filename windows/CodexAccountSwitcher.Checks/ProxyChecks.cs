using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CodexAccountSwitcher.Core;

namespace CodexAccountSwitcher.Checks;

internal static class ProxyChecks
{
    public static async Task<int> RunAsync(string? host, bool live)
    {
        var root = Path.Combine(Path.GetTempPath(), "switcher-proxy-check-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        var originalCLI = Environment.GetEnvironmentVariable("CODEX_CLI_PATH");
        try
        {
            foreach (var invalid in new[] { "file:///tmp/proxy", "socks5://localhost:7890", "http://localhost:0", "http://user:password@localhost:7890", "http://localhost:7890/path", "http://localhost:7890/?x=1" })
                CheckSupport.RequireThrows<ArgumentException>(() => { _ = new NetworkProxy(Address: invalid).Endpoint; }, "Invalid proxy must be rejected: " + invalid);

            var policy = new NetworkProxy();
            policy.Save(root);
            NetworkProxy.Load(root);
            CheckSupport.Require(NetworkProxy.Current == policy, "Proxy settings must persist across startup.");
            var start = DesktopController.CreateProxyStartInfo(new DesktopInstallation(@"C:\Program Files\WindowsApps\Codex\app\ChatGPT.exe", "OpenAI.Codex!App"));
            CheckSupport.Require(!start.UseShellExecute && start.FileName.EndsWith("ChatGPT.exe"), "Store apps must launch directly to preserve proxy arguments.");
            CheckSupport.Require(start.ArgumentList.Contains("--proxy-server=http://127.0.0.1:7890") && start.ArgumentList.Contains("--disable-quic"), "Desktop must receive proxy and QUIC flags.");
            CheckSupport.Require(start.Environment["HTTPS_PROXY"] == policy.Address && start.Environment["NO_PROXY"] == NetworkProxy.LoopbackBypass, "Desktop and CLI children must inherit the proxy without external bypasses.");
            foreach (var installation in new[] {
                new DesktopInstallation(@"C:\Codex\Codex.exe"),
                new DesktopInstallation(@"C:\Store\ChatGPT.exe", "OpenAI.Codex!App")
            }) {
                var normal = DesktopController.CreateNormalStartInfo(installation);
                CheckSupport.Require(!normal.ArgumentList.Any(arg => arg.StartsWith("--proxy") || arg == "--no-proxy-server"),
                    "Normal launch must leave system proxy policy alone.");
                foreach (var key in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY", "NODE_USE_ENV_PROXY" })
                    CheckSupport.Require((normal.Environment.TryGetValue(key, out var value) ? value : null) == Environment.GetEnvironmentVariable(key),
                        "Normal launch must not inject proxy environment: " + key);
                CheckSupport.Require(installation.AppUserModelId == null
                    ? normal.UseShellExecute && normal.FileName == installation.Executable
                    : !normal.UseShellExecute && normal.ArgumentList.Single() == "shell:AppsFolder\\" + installation.AppUserModelId,
                    "Normal launch must use the system Shell or Store app activation.");
            }
            var disabled = new ProcessStartInfo("fixture.exe");
            new NetworkProxy(Enabled: false).ApplyChromiumArguments(disabled);
            CheckSupport.Require(disabled.ArgumentList.Count == 0, "Disabled proxy must not add Chromium proxy flags.");

            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var localProxy = new NetworkProxy(Address: $"http://127.0.0.1:{port}");
            var observed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var server = Task.Run(async () => {
                try {
                    while (!cancellation.IsCancellationRequested) {
                        using var connection = await listener.AcceptTcpClientAsync(cancellation.Token);
                        using var stream = connection.GetStream();
                        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                        var line = await reader.ReadLineAsync(cancellation.Token);
                        while (!string.IsNullOrEmpty(await reader.ReadLineAsync(cancellation.Token))) { }
                        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), cancellation.Token);
                        if (line != null) observed.TrySetResult(line);
                    }
                } catch (OperationCanceledException) { }
            });
            try {
                try { await localProxy.TestAsync(cancellation.Token); throw new Exception("Failed proxy must not report success."); }
                catch (HttpRequestException) { }
                CheckSupport.Require((await observed.Task.WaitAsync(cancellation.Token)).StartsWith("CONNECT chatgpt.com:443 "), "HTTPS requests must reach the configured HTTP proxy.");

                if (host != null)
                {
                    observed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    localProxy.Save(root);
                    NetworkProxy.Load(root);
                    var id = Guid.NewGuid();
                    var account = Path.Combine(root, "accounts", id.ToString().ToUpperInvariant());
                    Directory.CreateDirectory(account);
                    Directory.CreateDirectory(Path.Combine(root, "active"));
                    var claims = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> {
                        ["email"] = "proxy-fixture@example.test",
                        ["https://api.openai.com/auth"] = new { chatgpt_account_id = "proxy-fixture", chatgpt_plan_type = "plus" }
                    })).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    File.WriteAllText(Path.Combine(account, "auth.json"), JsonSerializer.Serialize(new {
                        tokens = new { account_id = "proxy-fixture", access_token = "dummy-test-token", id_token = "header." + claims + ".signature" }
                    }));
                    File.WriteAllText(Path.Combine(account, "fixture-mode"), "normal");
                    File.WriteAllText(Path.Combine(root, "accounts.json"), JsonSerializer.Serialize(new {
                        accounts = new[] { new { id, displayName = "Proxy fixture", email = "proxy-fixture@example.test", accountID = "proxy-fixture", createdAt = "2026-12-01T00:00:00Z" } }
                    }));
                    // Prevent actual Codex CLI/network/credentials from entering this isolated test.
                    Environment.SetEnvironmentVariable("CODEX_CLI_PATH", Environment.ProcessPath);
                    await using var core = new CoreClient(Path.GetFullPath(host), root, Path.Combine(root, "active"));
                    await core.InitializeAsync().WaitAsync(cancellation.Token);
                    CheckSupport.Require((await observed.Task.WaitAsync(cancellation.Token)).StartsWith("CONNECT chatgpt.com:443 "), "Swift subscription URLSession must inherit and use the configured proxy.");
                    var inheritedEnvironment = Path.Combine(account, "proxy-environment.json");
                    await CheckSupport.UntilAsync(() => File.Exists(inheritedEnvironment));
                    using var childEnvironment = JsonDocument.Parse(await File.ReadAllTextAsync(inheritedEnvironment));
                    CheckSupport.Require(childEnvironment.RootElement.GetProperty("proxy").GetString() == localProxy.Address &&
                        childEnvironment.RootElement.GetProperty("bypass").GetString() == NetworkProxy.LoopbackBypass &&
                        childEnvironment.RootElement.GetProperty("node").GetString() == "1", "Swift must propagate the proxy to the actual app-server child process.");
                    Console.WriteLine("PASS: Swift subscription request reached the test proxy using synthetic credentials and an isolated CLI fixture.");
                }
            }
            finally { cancellation.Cancel(); await server; }

            if (live) Console.WriteLine(await policy.TestAsync());
            Console.WriteLine("PASS: proxy validation, persistence, Store launch arguments, inherited environment, HTTPS routing and no direct fallback after proxy failure.");
            return 0;
        }
        finally
        {
            Environment.SetEnvironmentVariable("CODEX_CLI_PATH", originalCLI);
            SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root);
            NetworkProxy.Load(root); // Missing settings restore the default for subsequent checks.
        }
    }
}
