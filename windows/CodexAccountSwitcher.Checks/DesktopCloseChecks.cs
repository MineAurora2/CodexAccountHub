using System.Diagnostics;
using System.Runtime.InteropServices;
using CodexAccountSwitcher.Checks;
using CodexAccountSwitcher.Core;
using static CodexAccountSwitcher.Checks.CheckSupport;

internal static class DesktopCloseChecks
{
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, IntPtr appId);

    public static async Task<int> RunAsync(string fixtureExecutable, bool verifyInstalledPackage = true)
    {
        var root = Path.Combine(Path.GetTempPath(), "codex-desktop-close-check-" + Guid.NewGuid().ToString("N"));
        var oldExecutable = Path.Combine(root, "OpenAI.Codex_1.0.0.0_x64__fixture", "app", "ChatGPT.exe");
        var newExecutable = Path.Combine(root, "OpenAI.Codex_2.0.0.0_x64__fixture", "app", "ChatGPT.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(oldExecutable)!);
        Directory.CreateDirectory(Path.GetDirectoryName(newExecutable)!);
        using var proxyListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        proxyListener.Start();
        var proxyPort = ((System.Net.IPEndPoint)proxyListener.LocalEndpoint).Port;
        var proxy = new NetworkProxy(Address: $"http://127.0.0.1:{proxyPort}");
        proxy.Save(root);
        NetworkProxy.Load(root);
        try
        {
            if (verifyInstalledPackage) await VerifyRunningPackageIdentityAsync();
            CopyFixture(fixtureExecutable, Path.GetDirectoryName(oldExecutable)!);
            CopyFixture(fixtureExecutable, Path.GetDirectoryName(newExecutable)!);
            var installedVersion = 1;
            var discoveryCount = 0;
            var controller = new DesktopController(cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                discoveryCount++;
                return Task.FromResult(new DesktopInstallation(installedVersion == 1 ? oldExecutable : newExecutable));
            });

            Prepare(oldExecutable);
            await controller.OpenAsync(CancellationToken.None);
            await WaitUntilReadyAsync(oldExecutable);
            using (var launch = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(oldExecutable)!, "launch.json")))) {
                Require(launch.RootElement.GetProperty("proxy").GetString() == proxy.Address, "The launched Desktop process must inherit the selected proxy.");
                Require(launch.RootElement.GetProperty("args").EnumerateArray().Any(value => value.GetString() == "--proxy-server=" + proxy.Address), "The launched Desktop process must receive the Chromium proxy argument.");
            }
            Console.WriteLine("PASS: Desktop launch delivered proxy arguments and environment to an isolated executable.");
            await controller.CloseAsync(CancellationToken.None);
            Require(!IsRunning(oldExecutable), "The version 1 fixture should be terminated.");
            Require(ReadEvents(oldExecutable).SequenceEqual(["ready"]), "Termination must bypass window-close-to-tray behavior.");

            installedVersion = 2;
            Prepare(newExecutable);
            await controller.OpenAsync(CancellationToken.None);
            await WaitUntilReadyAsync(newExecutable);
            var staleController = new DesktopController(_ => Task.FromResult(new DesktopInstallation(oldExecutable)));
            await staleController.CloseAsync(CancellationToken.None);
            Require(IsRunning(newExecutable), "An old package path must not terminate a process at the updated path.");
            await controller.CloseAsync(CancellationToken.None);
            Require(!IsRunning(newExecutable), "The refreshed package path should close the updated fixture.");
            Require(discoveryCount == 4, "Each open and close operation should discover the current package path.");
            Console.WriteLine("PASS: visible Desktop exits; each open and close rediscovers the Store path.");

            await VerifyTrayCloseAsync(controller, newExecutable);
            foreach (var mode in new[] { "minimized", "headless", "unresponsive" })
                await VerifyBackgroundCloseAsync(controller, newExecutable, mode);
            await VerifyIsolationAsync(controller, newExecutable, oldExecutable);
            await VerifyProcessTreeAsync(controller, newExecutable);
            await VerifyManualExitAsync(controller, newExecutable);
            await VerifyCancellationAsync(controller, newExecutable);
            await VerifyMultipleProcessesAsync(controller, newExecutable);
            await VerifyReadyGateAsync(controller, newExecutable);
            Prepare(newExecutable, "loaded-interface");
            await DesktopHandoffChecks.VerifyLoadedInterfaceAsync(Path.Combine(root, "handoff-loaded"), controller);
            await controller.CloseAsync(CancellationToken.None);
            foreach (var cancel in new[] { false, true }) {
                Prepare(newExecutable);
                await DesktopHandoffChecks.VerifyUnloadedInterfaceAsync(Path.Combine(root, cancel ? "handoff-interface-cancel" : "handoff-interface-timeout"), controller, cancel);
                await controller.CloseAsync(CancellationToken.None);
            }
            await VerifySelfProtectionAsync();
            await controller.CloseAsync(CancellationToken.None);
            Console.WriteLine("PASS: closing an already stopped Desktop is harmless.");
            proxyListener.Stop();
            Prepare(newExecutable);
            await controller.OpenNormallyAsync(CancellationToken.None);
            await WaitUntilReadyAsync(newExecutable);
            using (var launch = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(newExecutable)!, "launch.json")))) {
                Require(launch.RootElement.GetProperty("proxy").GetString() == Environment.GetEnvironmentVariable("HTTPS_PROXY"),
                    "Normal launch must preserve the system environment without injecting the tool proxy.");
                Require(launch.RootElement.GetProperty("args").GetArrayLength() == 0, "Normal launch must not add proxy arguments.");
            }
            using (var running = FindFixture(newExecutable)) {
                Require(running != null, "Normal launch must open the fixture despite the unavailable proxy listener.");
                await controller.OpenNormallyAsync(CancellationToken.None);
                Require(!running!.HasExited, "Normal launch while already running must not terminate the existing client.");
            }
            Require(NetworkProxy.Current == proxy, "Normal launch must not modify global proxy settings.");
            await controller.CloseAsync(CancellationToken.None);
            Console.WriteLine("PASS: normal launch bypasses tool proxy checks and preserves existing processes and proxy settings.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            StopFixture(oldExecutable);
            StopFixture(newExecutable);
            StopFixture(Path.Combine(Path.GetDirectoryName(newExecutable)!, "codex.exe"));
            SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root);
            NetworkProxy.Load(root);
        }
    }

    private static async Task VerifyTrayCloseAsync(DesktopController controller, string executable)
    {
        Prepare(executable);
        await controller.OpenAsync(CancellationToken.None);
        await WaitUntilReadyAsync(executable);
        using (var fixture = FindFixture(executable))
            Require(fixture!.CloseMainWindow(), "The fixture must accept window close.");
        await UntilAsync(() => ReadEvents(executable).Contains("hidden"));
        using (var hidden = FindFixture(executable))
            Require(hidden is not null && hidden.MainWindowHandle == IntPtr.Zero,
                "Window close should leave a hidden running process, reproducing #29.");
        await controller.CloseAsync(CancellationToken.None);
        Require(!IsRunning(executable), "Termination must reach an already hidden tray process.");
        Require(ReadEvents(executable).SequenceEqual(["ready", "hidden"]), "Closing must not send another window message.");
        Console.WriteLine("PASS: an already hidden tray process exits.");
    }

    private static async Task VerifyBackgroundCloseAsync(DesktopController controller, string executable, string mode)
    {
        Prepare(executable, mode);
        await controller.OpenAsync(CancellationToken.None);
        await WaitUntilReadyAsync(executable);
        using (var fixture = FindFixture(executable))
        {
            if (mode == "minimized") Require(IsIconic(fixture!.MainWindowHandle), "The fixture must start minimized.");
            if (mode == "headless") Require(fixture!.MainWindowHandle == IntPtr.Zero, "The headless fixture must have no window.");
        }
        await controller.CloseAsync(CancellationToken.None, TimeSpan.FromSeconds(5));
        Require(!IsRunning(executable), $"The {mode} process should exit without window interaction.");
        Require(ReadEvents(executable).SequenceEqual(["ready"]), "Closing must not send window messages.");
        Console.WriteLine($"PASS: {mode} Desktop exits without keyboard input or window activation.");
    }

    private static async Task VerifyIsolationAsync(DesktopController controller, string executable, string unrelatedExecutable)
    {
        Prepare(unrelatedExecutable);
        var unrelated = new DesktopController(_ => Task.FromResult(new DesktopInstallation(unrelatedExecutable)));
        Prepare(executable);
        await unrelated.OpenAsync(CancellationToken.None);
        await WaitUntilReadyAsync(unrelatedExecutable);
        await controller.OpenAsync(CancellationToken.None);
        await WaitUntilReadyAsync(executable);
        using (var fixture = FindFixture(executable))
            Require(GetForegroundWindow() != fixture!.MainWindowHandle, "The target fixture must be in the background.");
        await controller.CloseAsync(CancellationToken.None);
        Require(!IsRunning(executable), "The selected Desktop should exit.");
        Require(IsRunning(unrelatedExecutable) && ReadEvents(unrelatedExecutable).SequenceEqual(["ready"]),
            "The same-named process at a different path must remain untouched.");
        await unrelated.CloseAsync(CancellationToken.None);
        Console.WriteLine("PASS: background Desktop exits; a same-named process at another path survives.");
    }

    private static async Task VerifyProcessTreeAsync(DesktopController controller, string executable)
    {
        var directory = Path.GetDirectoryName(executable)!;
        var workerExecutable = Path.Combine(directory, "codex.exe");
        File.Copy(executable, workerExecutable, overwrite: true);
        // The independent CLI uses the very same binary as Desktop's children.
        using var independent = Process.Start(new ProcessStartInfo(workerExecutable, "--worker")
            { UseShellExecute = false, CreateNoWindow = true })!;
        var children = new List<Process>();
        try
        {
            await UntilAsync(() => File.Exists(Path.Combine(directory, $"child-{independent.Id}.ready")));
            Prepare(executable, "tree");
            await controller.OpenAsync(CancellationToken.None);
            await WaitUntilReadyAsync(executable);
            await UntilAsync(() => Directory.GetFiles(directory, "child-*.ready").Length == 3);
            foreach (var path in Directory.GetFiles(directory, "child-*.ready"))
            {
                var id = int.Parse(Path.GetFileNameWithoutExtension(path)[6..]);
                if (id == independent.Id) continue;
                var child = Process.GetProcessById(id);
                _ = child.Handle;
                children.Add(child);
            }
            Require(children.Count == 2, "The fixture must create both a child and a grandchild.");
            await controller.CloseAsync(CancellationToken.None);
            Require(!IsRunning(executable) && children.All(child => child.HasExited),
                "Close must wait for Desktop, its app-server child and grandchild to exit.");
            Require(!independent.HasExited, "The independently launched CLI using the same binary must survive.");
            Console.WriteLine("PASS: Desktop child and grandchild exit before return; an independent CLI using the same binary survives.");
        }
        finally
        {
            foreach (var child in children)
            {
                if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(5000); }
                child.Dispose();
            }
            if (!independent.HasExited) { independent.Kill(entireProcessTree: true); independent.WaitForExit(5000); }
        }
    }

    private static async Task VerifyManualExitAsync(DesktopController controller, string executable)
    {
        var attempts = 0;
        var notices = 0;
        var retry = new DesktopController(_ => Task.FromResult(new DesktopInstallation(executable))) {
            TerminateProcess = process => {
                if (++attempts == 1) throw new System.ComponentModel.Win32Exception(5);
                process.Kill(entireProcessTree: true);
            }
        };
        Prepare(executable, "headless");
        await controller.OpenAsync(CancellationToken.None);
        await WaitUntilReadyAsync(executable);
        await retry.CloseForSwitchAsync(CancellationToken.None, () => notices++).WaitAsync(TimeSpan.FromSeconds(5));
        Require(attempts == 2 && notices == 0 && !IsRunning(executable),
            "A successful second attempt must continue without a manual-exit prompt.");

        Prepare(executable, "tree");
        var directory = Path.GetDirectoryName(executable)!;
        var oldMarkers = Directory.GetFiles(directory, "child-*.ready").ToHashSet();
        await controller.OpenAsync(CancellationToken.None);
        await WaitUntilReadyAsync(executable);
        await UntilAsync(() => Directory.GetFiles(directory, "child-*.ready").Count(path => !oldMarkers.Contains(path)) == 2);
        var children = Directory.GetFiles(directory, "child-*.ready").Where(path => !oldMarkers.Contains(path))
            .Select(path => Process.GetProcessById(int.Parse(Path.GetFileNameWithoutExtension(path)[6..]))).ToArray();
        attempts = 0; notices = 0;
        var denied = new DesktopController(_ => Task.FromResult(new DesktopInstallation(executable))) {
            TerminateProcess = _ => { Interlocked.Increment(ref attempts); throw new System.ComponentModel.Win32Exception(5); }
        };
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var close = denied.CloseForSwitchAsync(cancel.Token, () => Interlocked.Increment(ref notices));
        try {
            await UntilAsync(() => Volatile.Read(ref notices) == 1);
            Require(attempts == 2 && !close.IsCompleted, "Access denied must promptly enter manual waiting after exactly two attempts.");
            using (var main = FindFixture(executable)) { main!.Kill(); await main.WaitForExitAsync(); }
            await Task.Delay(1100);
            Require(!close.IsCompleted && children.All(child => !child.HasExited) && attempts == 2 && notices == 1,
                "Manual waiting must retain orphaned child identities and must not retry killing or repeat the prompt.");
            foreach (var child in children) {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
            }
            await close.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally {
            cancel.Cancel();
            try { await close; } catch (OperationCanceledException) { }
            foreach (var child in children) {
                if (!child.HasExited) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); }
                child.Dispose();
            }
        }

        Prepare(executable, "headless");
        await controller.OpenAsync(CancellationToken.None);
        await WaitUntilReadyAsync(executable);
        notices = 0; attempts = 0;
        using var cancelled = new CancellationTokenSource();
        var pending = denied.CloseForSwitchAsync(cancelled.Token, () => Interlocked.Increment(ref notices));
        await UntilAsync(() => Volatile.Read(ref notices) == 1);
        cancelled.Cancel();
        try { await pending; throw new Exception("Cancelled manual waiting must not succeed."); }
        catch (OperationCanceledException) { }
        Require(IsRunning(executable) && attempts == 2, "Cancelling observation must leave the client running.");
        await controller.CloseAsync(CancellationToken.None);

        var self = new DesktopController(_ => Task.FromResult(new DesktopInstallation(Environment.ProcessPath!)));
        try {
            await self.CloseForSwitchAsync(CancellationToken.None, () => throw new Exception("Self-protection must not enter waiting."));
            throw new Exception("A tree containing the switcher must never close successfully.");
        }
        catch (IOException ex) when (ex.Message.Contains("切换器自身")) { }
        Console.WriteLine("PASS: second-attempt success, access-denied manual exit, retained orphan children, single prompt, bounded kills, cancellation and self-protection.");
    }

    private static async Task VerifyCancellationAsync(DesktopController controller, string executable)
    {
        Prepare(executable, "headless");
        await controller.OpenAsync(CancellationToken.None);
        await WaitUntilReadyAsync(executable);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            await controller.CloseAsync(cancelled.Token);
            throw new InvalidOperationException("A cancelled handoff must stop before terminating Desktop.");
        }
        catch (OperationCanceledException) { }
        Require(IsRunning(executable), "Pre-cancellation must preserve the process.");
        await controller.CloseAsync(CancellationToken.None);
        Console.WriteLine("PASS: pre-cancellation preserves the running Desktop.");
    }

    private static async Task VerifyMultipleProcessesAsync(DesktopController controller, string executable)
    {
        Prepare(executable, "headless");
        await controller.OpenAsync(CancellationToken.None);
        await WaitUntilReadyAsync(executable);
        try {
            await controller.OpenAsync(CancellationToken.None);
            throw new InvalidOperationException("An existing Desktop must not be silently reused without applying proxy arguments.");
        } catch (IOException ex) when (ex.Message.Contains("Codex 已在运行")) { }
        using var additional = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = false });
        await UntilAsync(() => ReadEvents(executable).Length == 2);
        await controller.CloseAsync(CancellationToken.None);
        Require(!IsRunning(executable), "All processes matching the installation must exit.");
        Console.WriteLine("PASS: multiple matching processes all exit.");
    }

    private static async Task VerifySelfProtectionAsync()
    {
        var controller = new DesktopController(_ => Task.FromResult(new DesktopInstallation(Environment.ProcessPath!)));
        try
        {
            await controller.CloseAsync(CancellationToken.None);
            throw new InvalidOperationException("A tree containing the caller must be rejected.");
        }
        catch (IOException ex) when (ex.Message.Contains("切换器自身")) { }
        Console.WriteLine("PASS: a tree containing the switcher fails before terminating processes.");
    }

    private static async Task VerifyReadyGateAsync(DesktopController controller, string executable)
    {
        Prepare(executable, "delayed");
        var timer = Stopwatch.StartNew();
        await controller.OpenAsync(CancellationToken.None);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
            await controller.WaitForReadyAsync(timeout.Token);
        Require(timer.Elapsed >= TimeSpan.FromMilliseconds(2400), "Process existence must not bypass delayed display and stable-window verification.");
        await controller.CloseAsync(CancellationToken.None);
        foreach (var mode in new[] { "minimized", "headless", "unresponsive", "transient" }) {
            Prepare(executable, mode);
            await controller.OpenAsync(CancellationToken.None);
            await WaitUntilReadyAsync(executable);
            using var cancelled = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try {
                await controller.WaitForReadyAsync(cancelled.Token);
                throw new InvalidOperationException($"{mode} must never count as a ready desktop.");
            }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
            Require(IsRunning(executable), "Ending readiness observation must not terminate the client.");
            await controller.CloseAsync(CancellationToken.None);
        }
        Console.WriteLine("PASS: delayed main-window readiness, stability interval, minimized/headless/unresponsive/transient rejection and cancellable observation.");
    }

    private static void Prepare(string executable, string mode = "window")
    {
        var directory = Path.GetDirectoryName(executable)!;
        File.WriteAllText(Path.Combine(directory, "mode.txt"), mode);
        File.WriteAllText(Path.Combine(directory, "events.txt"), "");
    }

    private static string[] ReadEvents(string executable)
    {
        var path = Path.Combine(Path.GetDirectoryName(executable)!, "events.txt");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static Task WaitUntilReadyAsync(string executable) => UntilAsync(() => ReadEvents(executable).Contains("ready"));

    private static bool IsRunning(string executable)
    {
        using var fixture = FindFixture(executable);
        return fixture is not null;
    }

    private static void CopyFixture(string executable, string destination)
    {
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(executable))!))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
    }

    private static async Task VerifyRunningPackageIdentityAsync()
    {
        DesktopInstallation installation;
        try { installation = await DesktopController.DiscoverAsync(); }
        catch (FileNotFoundException) { return; }
        if (installation.AppUserModelId is null) return;
        var sawDirectLaunch = false;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(installation.Executable)))
        {
            try
            {
                if (!string.Equals(process.MainModule?.FileName, installation.Executable, StringComparison.OrdinalIgnoreCase)) continue;
                uint identityLength = 0;
                if (GetApplicationUserModelId(process.Handle, ref identityLength, IntPtr.Zero) == 15703) {
                    // Proxy launch runs the manifest EXE directly; Windows may assign no AUMID.
                    Require(DesktopController.MatchesInstallation(process, installation),
                        "A directly launched Store executable must match by its exact path.");
                    sawDirectLaunch = true;
                    continue;
                }
                var oldPackagePath = Path.Combine(Path.GetTempPath(), "old-store-version", Path.GetFileName(installation.Executable));
                Require(DesktopController.MatchesInstallation(process, new DesktopInstallation(oldPackagePath, installation.AppUserModelId)),
                    "A running packaged Codex process should still match after its package path changes.");
                Console.WriteLine("PASS: running Store app matched by stable identity after a simulated path change (read-only check).");
                return;
            }
            finally { process.Dispose(); }
        }
        if (sawDirectLaunch) Console.WriteLine("PASS: directly launched Store EXE has no package application identity and matches by exact path (read-only check).");
    }

    private static Process? FindFixture(string executable)
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
        {
            try
            {
                if (!process.HasExited && string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase)) return process;
            }
            catch (InvalidOperationException) { }
            process.Dispose();
        }
        return null;
    }

    private static void StopFixture(string executable)
    {
        using var process = FindFixture(executable);
        if (process is not null && !process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
    }
}
