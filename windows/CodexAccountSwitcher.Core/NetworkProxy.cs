using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace CodexAccountSwitcher.Core;

/// Windows network policy. The Swift host and its CLI children inherit this policy at startup.
public sealed record NetworkProxy(bool Enabled = true, string Address = "http://127.0.0.1:7890")
{
    public static NetworkProxy Current { get; private set; } = new();
    public const string LoopbackBypass = "localhost,127.0.0.1,::1";

    public Uri Endpoint
    {
        get
        {
            if (!Uri.TryCreate(Address.Trim(), UriKind.Absolute, out var uri) ||
                uri.Scheme != "http" || string.IsNullOrEmpty(uri.Host) || uri.Port < 1 ||
                uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
                throw new ArgumentException("请输入 HTTP 代理地址，例如 http://127.0.0.1:7890（不支持路径或用户名密码）。");
            return uri;
        }
    }

    public static void Load(string dataPath)
    {
        var file = Path.Combine(dataPath, "proxy.json");
        var policy = File.Exists(file)
            ? JsonSerializer.Deserialize<NetworkProxy>(File.ReadAllText(file)) ?? throw new IOException("Invalid proxy settings.")
            : new NetworkProxy();
        _ = policy.Endpoint;
        Current = policy;
    }

    public void Save(string dataPath)
    {
        var normalized = this with { Address = Endpoint.GetLeftPart(UriPartial.Authority) };
        SecureFiles.CreatePrivateDirectory(dataPath);
        SecureFiles.AtomicWrite(Path.Combine(dataPath, "proxy.json"), JsonSerializer.SerializeToUtf8Bytes(normalized));
        // The running host retains its launch environment until the application restarts.
    }

    public HttpClient CreateHttpClient(TimeSpan timeout)
    {
        var handler = new HttpClientHandler { UseProxy = Enabled };
        if (Enabled) handler.Proxy = new WebProxy(Endpoint) { BypassProxyOnLocal = false };
        return new HttpClient(handler) { Timeout = timeout };
    }

    public void ApplyEnvironment(ProcessStartInfo start)
    {
        if (!Enabled) return;
        var address = Endpoint.GetLeftPart(UriPartial.Authority);
        foreach (var key in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })
            start.Environment[key] = address;
        foreach (var key in new[] { "NO_PROXY", "no_proxy" }) start.Environment[key] = LoopbackBypass;
        start.Environment["NODE_USE_ENV_PROXY"] = "1";
    }

    public void ApplyChromiumArguments(ProcessStartInfo start)
    {
        if (!Enabled) return;
        start.ArgumentList.Add("--proxy-server=" + Endpoint.GetLeftPart(UriPartial.Authority));
        // Override Chromium's implicit bypass, then allow only local callbacks and IPC.
        start.ArgumentList.Add("--proxy-bypass-list=<-loopback>;localhost;127.0.0.1;[::1]");
        start.ArgumentList.Add("--disable-quic");
    }

    public async Task<string> TestAsync(CancellationToken ct = default)
    {
        if (!Enabled) throw new InvalidOperationException("请先启用代理再测试。");
        using var http = CreateHttpClient(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Head, "https://chatgpt.com/");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"代理已连接，但 ChatGPT 返回 HTTP {(int)response.StatusCode}。");
        return $"代理连接成功：ChatGPT HTTP {(int)response.StatusCode}";
    }

    public async Task CheckListenerAsync(CancellationToken ct = default)
    {
        if (!Enabled) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var connection = new System.Net.Sockets.TcpClient();
        try { await connection.ConnectAsync(Endpoint.Host, Endpoint.Port, timeout.Token); }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        { throw new IOException("无法连接配置的代理，请检查代理软件和监听端口。", ex); }
    }

    public static void OpenBrowser(Uri url, string dataPath)
    {
        if (!CoreClient.IsSafeSignInURL(url)) throw new IOException("Invalid browser address.");
        if (!Current.Enabled)
        {
            using var browser = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
            return;
        }
        var candidates = new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
        };
        var executable = candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("代理登录需要安装 Microsoft Edge 或 Google Chrome。");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Current.Endpoint.AbsoluteUri)))[..16];
        start.ArgumentList.Add("--user-data-dir=" + Path.Combine(dataPath, "proxy-browser", digest));
        Current.ApplyEnvironment(start);
        Current.ApplyChromiumArguments(start);
        start.ArgumentList.Add("--no-first-run");
        start.ArgumentList.Add(url.AbsoluteUri);
        using var launched = Process.Start(start) ?? throw new IOException("Could not start the proxy browser.");
    }
}
