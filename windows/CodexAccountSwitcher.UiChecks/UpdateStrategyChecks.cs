using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;
using Microsoft.Win32;

internal static partial class Program
{
    private static void VerifySilentUpdateStrategy(string output)
    {
        var root = Path.Combine(Path.GetTempPath(), "switcher-update-strategy-" + Guid.NewGuid().ToString("N"));
        var updatesRoot = Path.Combine(root, "updates");
        var payload = new byte[4096];
        Random.Shared.NextBytes(payload);
        var (manifest, publicKey) = MakeSignedUpdate(payload);
        var downloadReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var downloadCount = 0;
        var helperCount = 0;
        var browserCount = 0;
        string[]? helperArguments = null;
        var registryPath = UiRegistryRoot + @"\UpdateStrategy";
        NativeSettings Settings(string name = "Default", bool writable = true, bool corrupt = false) => new(
            _ => new HttpClient(new StubUpdateHandler(manifest, () => {
                downloadCount++;
                var bytes = payload.ToArray();
                if (corrupt) bytes[0] ^= 1;
                var content = new StreamContent(new PausedUpdateStream(bytes, downloadReady.Task));
                content.Headers.ContentLength = bytes.Length;
                return content;
            })), _ => writable,
            start => { helperCount++; helperArguments = [.. start.ArgumentList]; return new Process(); },
            _ => browserCount++, () => Path.Combine(root, "Switcher.exe"), publicKey, registryPath + @"\" + name);

        var frame = new DispatcherFrame();
        Exception? failure = null;
        MainWindow? window = null;
        NativeSettings? active = null;
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async () => {
            try
            {
                var native = active = Settings();
                Assert(native.UpdateStrategy == SoftwareUpdateStrategy.Silent, "Existing and new installs must default to silent updates.");
                using (var key = Registry.CurrentUser.CreateSubKey(registryPath + @"\Default"))
                    key.SetValue("UpdateStrategy", "invalid");
                Assert(Settings().UpdateStrategy == SoftwareUpdateStrategy.Silent, "Invalid saved strategies must fall back to silent.");

                window = new MainWindow(new FixtureClient(), native, dataPath: root);
                var automaticCheck = native.CheckAutomaticUpdatesAsync(updatesRoot);
                await WaitFor(() => downloadCount == 1, "the silent download");
                Assert(native.IsPreparingSilentUpdate && !native.IsInstalling && !window.IsBusy
                    && !window.IsVisible && helperCount == 0,
                    "Background checks must download silently without opening the window, locking operations or starting the helper.");
                window.OpenWindow();
                window.Navigate("settings"); SelectSettingsTab(window, 3);
                await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                Assert(!window.OwnedWindows.OfType<Window>().Any(dialog => dialog.IsVisible)
                    && !All<Border>(window).Any(border => border.Name == "UpdateOverlay" && border.IsVisible),
                    "Showing the main window during a silent download must not open a prompt or blocking overlay.");
                Assert(All<TextBlock>(window).Any(text => text.Text.Contains("正在后台下载并校验")),
                    "Settings must explain silent download progress.");
                Render(window, Path.Combine(output, "update-silent-downloading-zh.png"));

                downloadReady.SetResult();
                await automaticCheck;
                await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                Assert(native.PreparedUpdateVersion != null && !native.IsPreparingSilentUpdate && !native.IsInstalling
                    && helperCount == 0 && browserCount == 0, "Verified updates must remain staged until exit without restarting or opening a browser.");
                Assert(All<TextBlock>(window).Any(text => text.Text.Contains("已就绪") && text.Text.Contains("下次启动生效")),
                    "Settings must show that the verified update takes effect after exit.");
                Render(window, Path.Combine(output, "update-silent-ready-zh.png"));
                await native.CheckAutomaticUpdatesAsync(updatesRoot);
                Assert(downloadCount == 1, "An already prepared version must not download again.");
                window.Hide();
                Assert(helperCount == 0, "Hiding the window to the tray must not install or restart.");

                native.UpdateStrategy = SoftwareUpdateStrategy.Notify;
                Assert(Settings().UpdateStrategy == SoftwareUpdateStrategy.Notify, "Reminder strategy must persist across reloads.");
                native.ApplyPreparedUpdateOnExit();
                Assert(helperCount == 0, "Reminder strategy must not install a previously staged update on exit.");
                native.UpdateStrategy = SoftwareUpdateStrategy.Silent;
                Assert(Settings().UpdateStrategy == SoftwareUpdateStrategy.Silent, "Silent strategy must persist across reloads.");
                await native.StopSilentUpdateAsync();
                native.ApplyPreparedUpdateOnExit();
                native.ApplyPreparedUpdateOnExit();
                Assert(helperCount == 1 && helperArguments != null
                    && helperArguments.Contains("--apply-update") && helperArguments.Contains("--no-relaunch")
                    && helperArguments.Contains("--silent") && !helperArguments.Contains("--background")
                    && helperArguments.Contains(Path.Combine(root, "Switcher.exe")),
                    "Exit must transfer the verified update to exactly one silent helper without relaunching the application.");
                window.CloseForExit(); window = null;

                var before = downloadCount;
                native = active = Settings("Notify");
                native.UpdateStrategy = SoftwareUpdateStrategy.Notify;
                await native.CheckAutomaticUpdatesAsync(updatesRoot);
                Assert(downloadCount == before && native.AvailableUpdate != null,
                    "Reminder strategy must discover updates without downloading before confirmation.");
                native.UpdateStrategy = SoftwareUpdateStrategy.Silent;
                await native.PrepareSilentUpdateAsync(updatesRoot);
                Assert(downloadCount == before + 1 && native.PreparedUpdateVersion != null,
                    "Switching to silent must prepare an already discovered update.");
                var completed = false;
                await native.InstallUpdateAsync(new UpdateRestartHooks(() => true, () => { }, () => {
                    completed = true; return Task.CompletedTask;
                }), false, updatesRoot);
                Assert(completed && downloadCount == before + 1 && helperArguments != null
                    && !helperArguments.Contains("--no-relaunch") && !helperArguments.Contains("--silent"),
                    "An explicit immediate update must reuse the verified download and retain normal restart behavior.");

                native = active = Settings("ReadOnly", writable: false);
                await native.CheckAutomaticUpdatesAsync(updatesRoot);
                Assert(native.PreparedUpdateVersion == null && native.UpdateError != null && browserCount == 0,
                    "An unwritable install directory must leave the current app usable without opening a browser in silent mode.");
                native = active = Settings("Corrupt", corrupt: true);
                await native.CheckAutomaticUpdatesAsync(updatesRoot);
                Assert(native.PreparedUpdateVersion == null && native.UpdateError == "update_verify_failed",
                    "Silent downloads must retain the existing signature, size and checksum verification.");

                // Shutdown cancels a partial download instead of waiting for the network.
                downloadReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                native = active = Settings("Cancel");
                before = downloadCount;
                var pending = native.CheckAutomaticUpdatesAsync(updatesRoot);
                await WaitFor(() => downloadCount > before, "the cancellable silent download");
                var beforeHelpers = helperCount;
                await native.StopSilentUpdateAsync().WaitAsync(TimeSpan.FromSeconds(5));
                await pending;
                native.ApplyPreparedUpdateOnExit();
                Assert(!native.IsPreparingSilentUpdate && native.PreparedUpdateVersion == null
                    && native.UpdateError == null && helperCount == beforeHelpers,
                    "Exiting during a partial download must cancel cleanly and never execute incomplete updates.");
                Assert(Directory.EnumerateFiles(updatesRoot, "*", SearchOption.AllDirectories).Count() == 2,
                    "Only the two stages transferred to helper processes may remain; rejected and cancelled payloads must be deleted.");
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                if (active != null) await active.StopSilentUpdateAsync();
                window?.CloseForExit();
                frame.Continue = false;
            }
        }));
        try
        {
            Dispatcher.PushFrame(frame);
            if (failure != null) throw new InvalidOperationException("Silent update strategy check failed.", failure);
        }
        finally
        {
            if (Directory.Exists(root)) SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root);
        }
        Console.WriteLine("PASS: silent default, strategy persistence, unblocked background download, verified staging, no popup, exit-only handoff, no relaunch, manual restart, read-only and corrupt payload handling, cancellation and cleanup.");
    }
}
