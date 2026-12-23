using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;

internal static partial class Program
{
    private static void VerifyUpdatePresentation(string output)
    {
        var root = Path.Combine(Path.GetTempPath(), "switcher-update-presentation-" + Guid.NewGuid().ToString("N"));
        var payload = new byte[4096];
        Random.Shared.NextBytes(payload);
        var (manifest, publicKey) = MakeSignedUpdate(payload);
        var downloadReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var phases = new List<UpdateInstallPhase>();
        var downloadCount = 0;
        var helperStarted = false;
        string[]? helperArguments = null;
        MainWindow? window = null;

        NativeSettings Settings() => new(
            _ => new HttpClient(new StubUpdateHandler(manifest, () => {
                downloadCount++;
                var content = new StreamContent(new PausedUpdateStream(payload, downloadReady.Task));
                content.Headers.ContentLength = payload.Length;
                return content;
            })),
            _ => true, info => { helperArguments = [.. info.ArgumentList]; return new Process(); }, _ => { },
            () => Path.Combine(root, "Switcher.exe"), publicKey, UiRegistryRoot + @"\UpdatePresentation");

        Window? Prompt() => window?.OwnedWindows.OfType<Window>()
            .SingleOrDefault(dialog => dialog.IsVisible && dialog.Name == "UpdateConfirmation");

        static void Click(Window owner, string name) => All<Button>(owner)
            .Single(button => AutomationName(button) == name || Equals(button.Content, name))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var frame = new DispatcherFrame();
        Exception? failure = null;
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async () => {
            try {
                var client = new FixtureClient();
                var native = Settings();
                native.UpdateStrategy = SoftwareUpdateStrategy.Notify;
                window = new MainWindow(client, native, dataPath: root);
                await native.CheckUpdatesAsync();
                await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                Assert(Prompt() == null && !window.IsVisible && downloadCount == 0,
                    "A background update check must not show a window or download an update.");

                client.State = client.State with { IsMutating = true };
                window.OpenWindow();
                await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                Assert(Prompt() == null, "An account operation must delay the update prompt.");
                client.State = client.State with { IsMutating = false };
                client.RaiseChanged();
                await WaitFor(() => Prompt() != null, "the first update prompt");
                Render(Prompt()!, Path.Combine(output, "update-confirmation-zh.png"));
                Click(Prompt()!, "稍后");
                await native.CheckUpdatesAsync();
                window.Hide();
                window.OpenWindow();
                await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                Assert(Prompt() == null && downloadCount == 0 && native.AvailableUpdate is not null,
                    "Later must suppress repeat prompts for this version while keeping the update available.");
                window.CloseForExit();

                native = Settings();
                Assert(native.NextAutomaticUpdateDelay() == TimeSpan.Zero,
                    "The next process must validate the pending version before the usual interval elapses.");
                native.Changed += () => {
                    if (native.InstallPhase is { } phase && (phases.Count == 0 || phases[^1] != phase)) phases.Add(phase);
                };
                var hooks = new UpdateRestartHooks(() => true, () => { }, () => {
                    helperStarted = true;
                    window!.CloseForExit();
                    return Task.CompletedTask;
                });
                window = new MainWindow(client, native, hooks, root, launchedInBackground: true);
                await native.CheckUpdatesIfDueAsync();
                window.OpenWindow();
                await WaitFor(() => Prompt() != null, "the update reminder in the next process");
                Click(Prompt()!, "立即更新");
                await WaitFor(() => native.DownloadPercent == 25, "the first chunk of the download");
                window.UpdateLayout();
                var progress = All<StageProgress>(window).Single(view => view.Name == "UpdateProgress");
                Assert(progress.IsVisible && AutomationName(progress).Contains("25%")
                    && All<WindowsLoadingDots>(progress).Count(dots => dots.IsActive) == 1 && window.IsBusy,
                    "The main window must show real download progress with the shared segment animation and lock account operations.");
                Render(window, Path.Combine(output, "update-progress-zh.png"));
                AssertOverlayCoverage(window, "UpdateOverlay");
                AssertProgressCentered(window, "UpdateOverlay");
                window.Height = 700; window.UpdateLayout(); AssertOverlayCoverage(window, "UpdateOverlay");
                window.Width = 900; window.UpdateLayout(); AssertProgressCentered(window, "UpdateOverlay");
                Render(window, Path.Combine(output, "update-progress-centered-zh.png"));
                window.Width = 420;
                window.Height = 440; window.UpdateLayout(); AssertOverlayCoverage(window, "UpdateOverlay");
                AssertProgressCentered(window, "UpdateOverlay");
                Render(window, Path.Combine(output, "update-progress-minimum-zh.png"));
                window.Height = 560; window.UpdateLayout();
                var activeDots = All<WindowsLoadingDots>(progress).Single(dots => dots.IsActive);
                window.WindowState = WindowState.Minimized;
                Assert(!activeDots.IsAnimating, "Minimized update progress must stop rendering animation frames.");
                window.WindowState = WindowState.Normal;
                window.Activate();
                Assert(activeDots.IsAnimating == SystemParameters.ClientAreaAnimation,
                    "Update animation must resume according to the Windows animation preference.");
                Click(window, "取消下载");
                await WaitFor(() => !native.IsInstalling, "download cancellation");
                Assert(!progress.IsVisible && !window.IsBusy && !helperStarted,
                    "Cancel must close progress and restore account operations without restarting.");

                window.Navigate("settings");
                SelectSettingsTab(window, 3);
                window.UpdateLayout();
                var manualClick = Dispatcher.CurrentDispatcher.InvokeAsync(() => Click(window, "更新…"), DispatcherPriority.SystemIdle);
                await WaitFor(() => Prompt() != null || manualClick.Task.IsCompleted, "manual update confirmation");
                if (manualClick.Task.IsFaulted) await manualClick.Task;
                Assert(Prompt() != null, "Manual update must open its own confirmation after Later or cancellation.");
                Click(Prompt()!, "立即更新");
                await manualClick.Task;
                await WaitFor(() => native.DownloadPercent == 25, "the first chunk after retry");
                downloadReady.SetResult();
                await WaitFor(() => helperStarted, "automatic update handoff");
                Assert(phases.SequenceEqual(new[] { UpdateInstallPhase.Downloading, UpdateInstallPhase.Verifying,
                        UpdateInstallPhase.Restarting }) && downloadCount == 2
                    && helperArguments?.Contains("--apply-update") == true && !helperArguments.Contains("--background"),
                    "Confirmation must proceed through download, verification and automatic foreground restart with no second prompt.");
            } catch (Exception ex) {
                failure = ex;
            } finally {
                Prompt()?.Close();
                if (window?.IsLoaded == true) window.CloseForExit();
                frame.Continue = false;
            }
        }));
        try {
            Dispatcher.PushFrame(frame);
            if (failure != null) throw new InvalidOperationException("Update presentation check failed.", failure);
        } finally {
            if (Directory.Exists(root)) SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root);
        }
        Console.WriteLine("PASS: deferred update prompts, per-version reminders, next-start checks, manual confirmation, real download progress, animation lifecycle, cancellation and automatic restart handoff.");
    }

    private static async Task WaitFor(Func<bool> condition, string description)
    {
        var timeout = Stopwatch.StartNew();
        while (!condition() && timeout.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(15);
        Assert(condition(), $"Timed out waiting for {description}.");
    }

    private sealed class PausedUpdateStream(byte[] payload, Task ready) : MemoryStream(payload, writable: false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == 0) return await base.ReadAsync(buffer[..Math.Min(1024, buffer.Length)], cancellationToken);
            await ready.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }
}
