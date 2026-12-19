using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace CodexAccountSwitcher.Core;

public sealed record DesktopInstallation(string Executable, string? AppUserModelId = null);

public sealed class DesktopController(Func<CancellationToken, Task<DesktopInstallation>> discover, bool allowMissingInstallation = false)
{
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorSuccess = 0;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, StringBuilder? appUserModelId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder filename, ref uint size);

    public static async Task<DesktopInstallation> DiscoverAsync(CancellationToken ct = default)
    {
        // The Store package executable may be named ChatGPT.exe. Discover from the manifest;
        // process-name matching alone can close unrelated apps or a codex.exe CLI.
        const string script = "[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false); $p = Get-AppxPackage -Name OpenAI.Codex | Select-Object -First 1; if ($p) { [xml]$m = Get-Content -LiteralPath (Join-Path $p.InstallLocation 'AppxManifest.xml'); $a = @($m.Package.Applications.Application)[0]; @{ executable = (Join-Path $p.InstallLocation $a.Executable); appId = ($p.PackageFamilyName + '!' + $a.Id) } | ConvertTo-Json -Compress }";
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var info = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        info.ArgumentList.Add("-NoProfile"); info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command"); info.ArgumentList.Add(script);
        using var process = Process.Start(info) ?? throw new IOException("无法读取 Codex 客户端安装信息。");
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var errors = process.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
        var json = await output; await errors;
        if (process.ExitCode != 0) throw new IOException("无法读取 Codex 客户端安装信息。");
        if (!string.IsNullOrWhiteSpace(json))
        {
            using var document = JsonDocument.Parse(json);
            var path = document.RootElement.GetProperty("executable").GetString();
            if (path != null && File.Exists(path)) return new(path, document.RootElement.GetProperty("appId").GetString());
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var relative in new[] { @"Programs\Codex\Codex.exe", @"OpenAI\Codex\Codex.exe" })
        {
            var path = Path.Combine(local, relative);
            if (File.Exists(path)) return new(path);
        }
        throw new FileNotFoundException("未找到 Codex 客户端，请先安装后再切换账号。");
    }

    private static List<Process> FindDesktopProcesses(DesktopInstallation installation)
    {
        var result = new List<Process>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(installation.Executable)))
        {
            try
            {
                if (!process.HasExited && MatchesInstallation(process, installation))
                { result.Add(process); continue; }
            }
            catch (System.ComponentModel.Win32Exception) when (HasExited(process)) { }
            catch (System.ComponentModel.Win32Exception)
            {
                process.Dispose();
                foreach (var match in result) match.Dispose();
                throw new IOException("无法检查匹配的 Codex 客户端进程，请先手动退出客户端再切换账号。");
            }
            catch (InvalidOperationException) { }
            process.Dispose();
        }
        return result;
    }

    internal static bool MatchesInstallation(Process process, DesktopInstallation installation)
    {
        using var handle = OpenProcess(ProcessQueryLimitedInformation, false, process.Id);
        if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        // AUMIDs stay stable across Store package versions; a running app can retain its old install path after an update.
        if (installation.AppUserModelId is { } expectedAppUserModelId &&
            ReadApplicationUserModelId(handle) is { } actualAppUserModelId)
            return string.Equals(actualAppUserModelId, expectedAppUserModelId, StringComparison.OrdinalIgnoreCase);

        var filename = new StringBuilder(512);
        uint length = (uint)filename.Capacity;
        if (!QueryFullProcessImageNameW(handle, 0, filename, ref length))
        {
            var err = Marshal.GetLastWin32Error();
            if (err != ErrorInsufficientBuffer)
                throw new System.ComponentModel.Win32Exception(err);
            filename.EnsureCapacity(32768);
            length = (uint)filename.Capacity;
            if (!QueryFullProcessImageNameW(handle, 0, filename, ref length))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        return string.Equals(filename.ToString(), installation.Executable, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadApplicationUserModelId(SafeProcessHandle handle)
    {
        uint length = 0;
        var result = GetApplicationUserModelId(handle, ref length, null);
        if (result != ErrorInsufficientBuffer || length == 0) return null;

        var value = new StringBuilder((int)length);
        result = GetApplicationUserModelId(handle, ref length, value);
        return result == ErrorSuccess ? value.ToString() : null;
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    public Task CloseAsync(CancellationToken cancellationToken) => CloseAsync(cancellationToken, TimeSpan.FromSeconds(30));

    internal Action<Process> TerminateProcess { get; init; } = process => process.Kill(entireProcessTree: true);
    internal Func<DesktopInstallation, List<Process>> FindCloseProcesses { get; init; } = FindDesktopProcesses;

    public Task CloseForSwitchAsync(CancellationToken cancellationToken, Action manualExitRequired)
        => CloseCoreAsync(cancellationToken, TimeSpan.FromSeconds(30), manualExitRequired);

    internal Task CloseAsync(CancellationToken cancellationToken, TimeSpan exitTimeout)
        => CloseCoreAsync(cancellationToken, exitTimeout, null);

    private async Task CloseCoreAsync(CancellationToken cancellationToken, TimeSpan exitTimeout, Action? manualExitRequired)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Store package paths are versioned, so resolve the executable for every handoff.
        DesktopInstallation installation;
        try { installation = await discover(cancellationToken); }
        catch (FileNotFoundException) when (allowMissingInstallation) { return; }
        // Retain every captured process across retries and manual waiting. A child can
        // outlive its root and no longer be discoverable from the current Desktop tree.
        var processes = new List<Process>();
        bool AllExited()
        {
            var current = FindCloseProcesses(installation);
            try {
                foreach (var process in current.ToArray()) {
                    if (processes.Any(known => known.Id == process.Id && !HasExited(known))) continue;
                    processes.Add(process);
                    current.Remove(process);
                }
            }
            finally { foreach (var process in current) process.Dispose(); }
            DesktopProcessTree.IncludeDescendants(processes);
            return processes.All(HasExited);
        }

        static bool CanWaitForManualExit(Exception ex) => ex is not DesktopProcessSafetyException
            && ex is IOException or System.ComponentModel.Win32Exception or AggregateException or TimeoutException;

        try
        {
            var attempts = manualExitRequired == null ? 1 : 2;
            var attemptTimeout = exitTimeout / attempts;
            for (var attempt = 0; attempt < attempts; attempt++) {
                cancellationToken.ThrowIfCancellationRequested();
                try {
                    if (AllExited()) { cancellationToken.ThrowIfCancellationRequested(); return; }
                    foreach (var process in processes) {
                        cancellationToken.ThrowIfCancellationRequested();
                        try { if (!process.HasExited) TerminateProcess(process); }
                        catch (InvalidOperationException) when (HasExited(process)) { }
                        catch (System.ComponentModel.Win32Exception) when (HasExited(process)) { }
                    }
                    var stopwatch = Stopwatch.StartNew();
                    while (true) {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (AllExited()) { cancellationToken.ThrowIfCancellationRequested(); return; }
                        if (stopwatch.Elapsed >= attemptTimeout) break;
                        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
                    }
                    throw new TimeoutException($"Codex 客户端或其子进程未在 {exitTimeout.TotalSeconds:g} 秒内退出。请手动关闭后再切换，账号未更改。");
                }
                catch (Exception ex) when (manualExitRequired != null && CanWaitForManualExit(ex)) { }
            }

            manualExitRequired!();
            while (true) {
                cancellationToken.ThrowIfCancellationRequested();
                try {
                    if (AllExited()) { cancellationToken.ThrowIfCancellationRequested(); return; }
                }
                catch (Exception ex) when (CanWaitForManualExit(ex)) {
                    // Access denied or an unreadable tree is not evidence of exit.
                }
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or AggregateException)
        {
            throw new IOException("无法结束 Codex 客户端及其子进程。请手动关闭后再切换，账号未更改。", ex);
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public Task OpenAsync(CancellationToken cancellationToken) => OpenAsync(cancellationToken, normalLaunch: false);

    public async Task<bool> IsRunningAsync(CancellationToken ct)
    {
        try { return CountRunningProcesses(await discover(ct)) > 0; }
        catch (FileNotFoundException) { return false; }
    }

    public Task OpenNormallyAsync(CancellationToken cancellationToken) => OpenAsync(cancellationToken, normalLaunch: true);

    public async Task WaitForReadyAsync(CancellationToken ct, Action<string>? progress = null,
        bool requireLoadedInterface = false)
    {
        var installation = await discover(ct);
        var timer = Stopwatch.StartNew();
        IntPtr stableWindow = IntPtr.Zero;
        TimeSpan stableSince = default;
        Task<bool>? interfaceProbe = null;
        IntPtr probeWindow = IntPtr.Zero;
        while (true) {
            ct.ThrowIfCancellationRequested();
            var window = IntPtr.Zero;
            string? failure = null;
            try { window = FindReadyWindow(installation); }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { failure = ex.Message; }
            if (requireLoadedInterface && window != IntPtr.Zero) {
                if (interfaceProbe == null || interfaceProbe.IsCompleted && probeWindow != window) {
                    probeWindow = window;
                    var target = window;
                    interfaceProbe = Task.Run(() => DesktopInterfaceReadiness.IsLoaded(target));
                }
                var loaded = interfaceProbe.IsCompletedSuccessfully && interfaceProbe.Result && probeWindow == window;
                if (interfaceProbe.IsCompleted) {
                    var target = window;
                    probeWindow = window;
                    interfaceProbe = Task.Run(() => DesktopInterfaceReadiness.IsLoaded(target));
                }
                if (!loaded) window = IntPtr.Zero;
            }
            if (window == IntPtr.Zero || window != stableWindow) {
                stableWindow = window;
                stableSince = timer.Elapsed;
            }
            if (window != IntPtr.Zero && timer.Elapsed - stableSince >= TimeSpan.FromSeconds(1)) return;
            progress?.Invoke(failure ?? (requireLoadedInterface
                ? "等待 Codex 页面加载，确认输入区域和操作按钮已可用。"
                : timer.Elapsed >= TimeSpan.FromSeconds(15)
                ? "仍在等待客户端主界面显示并响应；可结束等待。"
                : "等待客户端主窗口显示并稳定响应。"));
            await Task.Delay(250, ct);
        }
    }

    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int processID);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out WindowRect rect);
    [StructLayout(LayoutKind.Sequential)] private struct WindowRect { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeout, out IntPtr result);

    private static IntPtr FindReadyWindow(DesktopInstallation installation)
    {
        var processes = FindDesktopProcesses(installation);
        try {
            var ids = processes.Select(process => process.Id).ToHashSet();
            var found = IntPtr.Zero;
            EnumWindows((window, _) => {
                GetWindowThreadProcessId(window, out var pid);
                if (!ids.Contains(pid) || !IsWindowVisible(window) || IsIconic(window)
                    || GetWindow(window, 4) != IntPtr.Zero
                    || !GetClientRect(window, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return true;
                if (DwmGetWindowAttribute(window, 14, out var cloaked, sizeof(int)) != 0 || cloaked != 0) return true;
                if (SendMessageTimeout(window, 0, IntPtr.Zero, IntPtr.Zero, 2, 200, out _) == IntPtr.Zero) return true;
                found = window;
                return false;
            }, IntPtr.Zero);
            return found;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private async Task OpenAsync(CancellationToken cancellationToken, bool normalLaunch)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DesktopInstallation installation;
        try { installation = await discover(cancellationToken); }
        catch (FileNotFoundException) when (allowMissingInstallation) { return; }
        var useProxy = !normalLaunch && NetworkProxy.Current.Enabled;
        if (useProxy && CountRunningProcesses(installation) > 0)
            throw new IOException("Codex 已在运行。请先退出客户端，再通过代理启动，以便代理参数生效。");
        if (useProxy) await NetworkProxy.Current.CheckListenerAsync(cancellationToken);
        var info = useProxy
            ? CreateProxyStartInfo(installation)
            : CreateNormalStartInfo(installation);
        using var launched = Process.Start(info) ?? throw new IOException("无法打开 Codex 客户端，所选账号仍然生效。");
        var stopwatch = Stopwatch.StartNew();
        var pollMs = 25;
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CountRunningProcesses(installation) > 0) return;
            await Task.Delay(pollMs, cancellationToken);
            if (pollMs < 250) pollMs = Math.Min(250, pollMs * 2);
        }
        throw new IOException("Codex 客户端未在 15 秒内启动。请手动打开，所选账号仍然生效。");
    }

    internal static ProcessStartInfo CreateNormalStartInfo(DesktopInstallation installation)
    {
        var info = installation.AppUserModelId == null
            ? new ProcessStartInfo(installation.Executable) { UseShellExecute = true }
            : new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                { UseShellExecute = false, CreateNoWindow = true };
        if (installation.AppUserModelId != null) info.ArgumentList.Add("shell:AppsFolder\\" + installation.AppUserModelId);
        return info;
    }

    internal static ProcessStartInfo CreateProxyStartInfo(DesktopInstallation installation)
    {
        // Launch the manifest executable directly: Explorer activation drops arguments/environment.
        var start = new ProcessStartInfo(installation.Executable) {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(installation.Executable)!
        };
        NetworkProxy.Current.ApplyEnvironment(start);
        NetworkProxy.Current.ApplyChromiumArguments(start);
        return start;
    }

    private static int CountRunningProcesses(DesktopInstallation installation)
    {
        var running = FindDesktopProcesses(installation);
        var count = running.Count;
        foreach (var process in running) process.Dispose();
        return count;
    }
}
