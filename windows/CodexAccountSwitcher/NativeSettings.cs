using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CodexAccountSwitcher.Core;
using Microsoft.Win32;

namespace CodexAccountSwitcher;

public sealed record UpdateRestartHooks(Func<bool> TryBegin, Action Cancel, Func<Task> Complete);

public enum UpdateCheckFrequency { Hourly, Daily, Weekly, Never }
public enum SoftwareUpdateStrategy { Silent, Notify }
internal enum UpdateInstallPhase { Downloading, Verifying, Restarting }

public sealed class NativeSettings
{
    private const string Key = @"Software\CodexAccountSwitcher";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string PendingUpdateVersion = "PendingUpdateVersion";
    private readonly Func<TimeSpan, HttpClient> createHttpClient;
    private readonly Func<string, bool> canWriteToDirectory;
    private readonly Func<ProcessStartInfo, Process?> startProcess;
    private readonly Action<Uri> openUri;
    private readonly Func<string?> currentProcessPath;
    private readonly string publicKeySpkiBase64;
    private readonly string settingsKey;
    private readonly string runKey;
    private readonly Func<DateTimeOffset> utcNow;
    private CancellationTokenSource? downloadCancellation;
    private bool recheckPendingUpdate;
    private CancellationTokenSource? silentCancellation;
    private Task? silentPreparation;
    private (AvailableWindowsUpdate Update, StagedWindowsUpdate Staged, string Target)? preparedUpdate;
    private bool stoppingUpdates;

    public NativeSettings()
        : this(null, null, null, null, null, WindowsUpdater.PublicKeySpkiBase64)
    {
    }

    internal NativeSettings(
        Func<TimeSpan, HttpClient>? createHttpClient,
        Func<string, bool>? canWriteToDirectory,
        Func<ProcessStartInfo, Process?>? startProcess,
        Action<Uri>? openUri,
        Func<string?>? currentProcessPath,
        string publicKeySpkiBase64,
        string settingsKey = Key,
        string runKey = Run,
        Func<DateTimeOffset>? utcNow = null)
    {
        this.createHttpClient = createHttpClient ?? (timeout => NetworkProxy.Current.CreateHttpClient(timeout));
        this.canWriteToDirectory = canWriteToDirectory ?? WindowsUpdater.CanWriteToDirectory;
        this.startProcess = startProcess ?? Process.Start;
        this.openUri = openUri ?? (uri => NetworkProxy.OpenBrowser(uri,
            Environment.GetEnvironmentVariable("CODEX_SWITCHER_DATA_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Codex Account Switcher")));
        this.currentProcessPath = currentProcessPath ?? (() => Environment.ProcessPath);
        this.publicKeySpkiBase64 = publicKeySpkiBase64;
        this.settingsKey = settingsKey;
        this.runKey = runKey;
        this.utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        using var settings = Registry.CurrentUser.OpenSubKey(settingsKey);
        recheckPendingUpdate = settings?.GetValue(PendingUpdateVersion) is string pending
            && System.Version.TryParse(pending, out var pendingVersion) && pendingVersion > new Version(Version);
    }

    public string Version => typeof(NativeSettings).Assembly.GetName().Version!.ToString(3);
    public bool LaunchAtLogin
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(runKey); return key?.GetValue("CodexAccountSwitcher") is string; }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(runKey);
            if (value) key.SetValue("CodexAccountSwitcher", "\"" + (currentProcessPath() ?? throw new IOException("无法定位切换器程序。")) + "\" --background");
            else key.DeleteValue("CodexAccountSwitcher", false);
            using var settings = Registry.CurrentUser.CreateSubKey(settingsKey);
            settings.SetValue("LaunchAtLogin", value ? 1 : 0);
        }
    }
    public void InitializeLaunchAtLogin()
    {
        using var settings = Registry.CurrentUser.OpenSubKey(settingsKey);
        // Persist an explicit opt-out, and refresh an enabled registration to the current EXE path.
        LaunchAtLogin = settings?.GetValue("LaunchAtLogin") is not int enabled || enabled != 0;
    }
    public UpdateCheckFrequency UpdateFrequency
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(settingsKey);
            if (key?.GetValue("UpdateCheckFrequency") is string saved
                && Enum.TryParse<UpdateCheckFrequency>(saved, out var frequency) && Enum.IsDefined(frequency))
                return frequency;
            return key?.GetValue("AutomaticallyCheckUpdates") is int enabled && enabled == 0
                ? UpdateCheckFrequency.Never : UpdateCheckFrequency.Hourly;
        }
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            using (var key = Registry.CurrentUser.CreateSubKey(settingsKey))
            {
                key.SetValue("UpdateCheckFrequency", value.ToString());
                key.SetValue("AutomaticallyCheckUpdates", value == UpdateCheckFrequency.Never ? 0 : 1);
            }
            UpdateScheduleChanged?.Invoke();
            Changed?.Invoke();
        }
    }

    public SoftwareUpdateStrategy UpdateStrategy
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(settingsKey);
            return key?.GetValue("UpdateStrategy") is string saved
                && Enum.TryParse<SoftwareUpdateStrategy>(saved, out var strategy) && Enum.IsDefined(strategy)
                ? strategy : SoftwareUpdateStrategy.Silent;
        }
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            using (var key = Registry.CurrentUser.CreateSubKey(settingsKey))
                key.SetValue("UpdateStrategy", value.ToString());
            if (value != SoftwareUpdateStrategy.Silent) silentCancellation?.Cancel();
            UpdateStrategyChanged?.Invoke();
            Changed?.Invoke();
        }
    }

    internal TimeSpan? NextAutomaticUpdateDelay()
    {
        var interval = UpdateFrequency switch
        {
            UpdateCheckFrequency.Hourly => TimeSpan.FromHours(1),
            UpdateCheckFrequency.Daily => TimeSpan.FromDays(1),
            UpdateCheckFrequency.Weekly => TimeSpan.FromDays(7),
            _ => (TimeSpan?)null,
        };
        if (interval == null) return null;
        if (recheckPendingUpdate) return TimeSpan.Zero;
        using var key = Registry.CurrentUser.OpenSubKey(settingsKey);
        var now = utcNow().UtcTicks;
        if (key?.GetValue("LastUpdateCheckUtc") is not long last || last <= 0 || last > now)
            return TimeSpan.Zero;
        var remaining = interval.Value - TimeSpan.FromTicks(now - last);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    internal Task CheckUpdatesIfDueAsync() => NextAutomaticUpdateDelay() == TimeSpan.Zero
        ? CheckUpdatesAsync() : Task.CompletedTask;
    public bool DarkAppearance
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(settingsKey); return key?.GetValue("DarkAppearance") is not int value || value != 0; }
        set { using var key = Registry.CurrentUser.CreateSubKey(settingsKey); key.SetValue("DarkAppearance", value ? 1 : 0); }
    }
    public bool CompactAccountView
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(settingsKey); return key?.GetValue("CompactAccountView") is int number && number != 0; }
        set { using var key = Registry.CurrentUser.CreateSubKey(settingsKey); key.SetValue("CompactAccountView", value ? 1 : 0); }
    }
    public bool AlwaysOnTop
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(settingsKey); return key?.GetValue("AlwaysOnTop") is int number && number != 0; }
        set { using var key = Registry.CurrentUser.CreateSubKey(settingsKey); key.SetValue("AlwaysOnTop", value ? 1 : 0); }
    }
    public bool AutoContinueDesktopSessions
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(settingsKey); return key?.GetValue("AutoContinueDesktopSessions") is int number && number != 0; }
        set { using var key = Registry.CurrentUser.CreateSubKey(settingsKey); key.SetValue("AutoContinueDesktopSessions", value ? 1 : 0); }
    }
    public AvailableWindowsUpdate? AvailableUpdate { get; private set; }
    public bool IsChecking { get; private set; }
    internal UpdateInstallPhase? InstallPhase { get; private set; }
    public bool IsInstalling => InstallPhase != null;
    public bool IsPreparingSilentUpdate => silentPreparation is { IsCompleted: false };
    public string? PreparedUpdateVersion => preparedUpdate?.Update.Version.ToString(3);
    public int? DownloadPercent { get; private set; }
    public bool CanCancelInstall => InstallPhase == UpdateInstallPhase.Downloading
        && downloadCancellation is { IsCancellationRequested: false };
    public string? UpdateError { get; private set; }
    public event Action? Changed;
    internal event Action? UpdateScheduleChanged;
    internal event Action? UpdateStrategyChanged;

    internal async Task CheckAutomaticUpdatesAsync(string updatesRoot)
    {
        await CheckUpdatesIfDueAsync();
        await PrepareSilentUpdateAsync(updatesRoot);
    }

    internal Task PrepareSilentUpdateAsync(string updatesRoot)
    {
        if (IsPreparingSilentUpdate) return silentPreparation!;
        if (stoppingUpdates || UpdateStrategy != SoftwareUpdateStrategy.Silent || IsChecking || IsInstalling
            || UpdateError != null || AvailableUpdate is not { } update
            || preparedUpdate?.Update.Version == update.Version) return Task.CompletedTask;
        silentPreparation = PrepareSilentUpdateCoreAsync(update, updatesRoot);
        return silentPreparation;
    }

    private async Task PrepareSilentUpdateCoreAsync(AvailableWindowsUpdate update, string updatesRoot)
    {
        // Publish the task before notifying the UI or allowing shutdown to cancel it.
        await Task.Yield();
        using var cts = new CancellationTokenSource();
        silentCancellation = cts;
        StagedWindowsUpdate? staged = null;
        try
        {
            if (stoppingUpdates || UpdateStrategy != SoftwareUpdateStrategy.Silent) return;
            var target = currentProcessPath();
            if (string.IsNullOrEmpty(target) || !canWriteToDirectory(target))
            {
                UpdateError = "更新目录不可写，请将软件移至可写目录后重试。";
                return;
            }
            Changed?.Invoke();
            using var http = createHttpClient(TimeSpan.FromMinutes(10));
            http.DefaultRequestHeaders.UserAgent.ParseAdd("CodexAccountHub/" + Version);
            staged = await WindowsUpdater.DownloadAndVerifyAsync(update, updatesRoot, http, null, cts.Token, publicKeySpkiBase64);
            cts.Token.ThrowIfCancellationRequested();
            if (preparedUpdate is { } previous)
                WindowsUpdater.TryDeleteOwnedDirectory(updatesRoot, previous.Staged.StagingDirectory);
            preparedUpdate = (update, staged, target);
            staged = null;
        }
        catch (OperationCanceledException) { }
        catch (CryptographicException) { UpdateError = "update_verify_failed"; }
        catch (Exception) { UpdateError = "update_download_failed"; }
        finally
        {
            if (staged != null) WindowsUpdater.TryDeleteOwnedDirectory(updatesRoot, staged.StagingDirectory);
            silentCancellation = null;
            // IsPreparingSilentUpdate must be false when observers render the completed state.
            silentPreparation = null;
            Changed?.Invoke();
        }
    }

    internal async Task StopSilentUpdateAsync()
    {
        stoppingUpdates = true;
        silentCancellation?.Cancel();
        if (silentPreparation is { } pending) await pending;
    }

    internal void ApplyPreparedUpdateOnExit()
    {
        if (UpdateStrategy != SoftwareUpdateStrategy.Silent || preparedUpdate is not { } prepared) return;
        try
        {
            var start = CreateUpdateHelperStart(prepared.Staged, prepared.Target, relaunchInBackground: false);
            start.ArgumentList.Add("--no-relaunch");
            start.ArgumentList.Add("--silent");
            using var helper = startProcess(start) ?? throw new IOException("无法启动更新安装程序。");
            preparedUpdate = null;
        }
        catch (Exception) { UpdateError = "update_install_on_exit_failed"; }
    }

    public async Task CheckUpdatesAsync()
    {
        if (stoppingUpdates || IsChecking || IsInstalling || IsPreparingSilentUpdate) return;
        IsChecking = true;
        UpdateError = null;
        recheckPendingUpdate = false;
        try
        {
            // Count failed attempts too, so an unavailable feed respects the selected interval.
            using (var key = Registry.CurrentUser.CreateSubKey(settingsKey))
                key.SetValue("LastUpdateCheckUtc", utcNow().UtcTicks, RegistryValueKind.QWord);
            UpdateScheduleChanged?.Invoke();
            Changed?.Invoke();
            using var http = createHttpClient(TimeSpan.FromSeconds(15));
            http.DefaultRequestHeaders.UserAgent.ParseAdd("CodexAccountHub/" + Version);
            var json = await http.GetStringAsync(WindowsUpdater.FeedUrl);
            var available = WindowsUpdater.ParseAndVerifyManifest(json, new Version(Version), publicKeySpkiBase64);
            using var settings = Registry.CurrentUser.CreateSubKey(settingsKey);
            if (available != null) settings.SetValue(PendingUpdateVersion, available.Version.ToString(3));
            else settings.DeleteValue(PendingUpdateVersion, false);
            AvailableUpdate = available;
        }
        catch (CryptographicException) { UpdateError = "update_verify_failed"; }
        catch (Exception) { UpdateError = "update_check_failed"; }
        finally { IsChecking = false; Changed?.Invoke(); }
    }

    public void CancelUpdate()
    {
        if (!CanCancelInstall) return;
        downloadCancellation!.Cancel();
        Changed?.Invoke();
    }

    private async Task SetInstallPhaseAsync(UpdateInstallPhase phase)
    {
        InstallPhase = phase;
        DownloadPercent = null;
        Changed?.Invoke();
        if (Application.Current?.Dispatcher.CheckAccess() == true)
            await Dispatcher.Yield(DispatcherPriority.Background);
    }

    public async Task InstallUpdateAsync(UpdateRestartHooks restartHooks, bool relaunchInBackground, string updatesRoot)
    {
        if (stoppingUpdates || AvailableUpdate is not { } update || IsChecking || IsInstalling || IsPreparingSilentUpdate) return;
        string? currentExe;
        try
        {
            currentExe = currentProcessPath();
            if (string.IsNullOrEmpty(currentExe) || !canWriteToDirectory(currentExe))
            {
                UpdateError = "update_readonly_fallback";
                OpenUpdate();
                Changed?.Invoke();
                return;
            }
        }
        catch (Exception ex)
        {
            UpdateError = ex.Message;
            Changed?.Invoke();
            return;
        }

        InstallPhase = UpdateInstallPhase.Downloading;
        DownloadPercent = 0;
        UpdateError = null;
        var cts = new CancellationTokenSource();
        downloadCancellation = cts;
        Changed?.Invoke();

        StagedWindowsUpdate? staged = null;
        var restartReserved = false;
        var completedRestart = false;
        try
        {
            using var http = createHttpClient(TimeSpan.FromMinutes(10));
            http.DefaultRequestHeaders.UserAgent.ParseAdd("CodexAccountHub/" + Version);
            var progress = new Progress<int>(percent =>
            {
                if (InstallPhase == UpdateInstallPhase.Downloading && downloadCancellation == cts
                    && DownloadPercent != percent)
                {
                    DownloadPercent = percent;
                    Changed?.Invoke();
                }
            });
            if (preparedUpdate is { } prepared && prepared.Update.Version == update.Version)
            {
                staged = prepared.Staged;
                preparedUpdate = null;
                await SetInstallPhaseAsync(UpdateInstallPhase.Verifying);
            }
            else
            {
                staged = await WindowsUpdater.DownloadAndVerifyAsync(
                    update, updatesRoot, http, progress, cts.Token, publicKeySpkiBase64,
                    () => SetInstallPhaseAsync(UpdateInstallPhase.Verifying));
            }
            downloadCancellation = null;

            if (!restartHooks.TryBegin())
            {
                WindowsUpdater.TryDeleteOwnedDirectory(updatesRoot, staged.StagingDirectory);
                staged = null;
                UpdateError = "切换器正在执行其他操作，请稍后重试更新。";
                return;
            }
            restartReserved = true;
            await SetInstallPhaseAsync(UpdateInstallPhase.Restarting);

            var start = CreateUpdateHelperStart(staged, currentExe, relaunchInBackground);

            try
            {
                using var helper = startProcess(start) ?? throw new IOException("无法启动更新安装程序。");
            }
            catch (Exception ex)
            {
                restartHooks.Cancel();
                restartReserved = false;
                WindowsUpdater.TryDeleteOwnedDirectory(updatesRoot, staged.StagingDirectory);
                staged = null;
                UpdateError = ex.Message;
                return;
            }

            // Ownership of the staging directory transfers to the launched helper process.
            staged = null;
            restartReserved = false;
            completedRestart = true;
            await restartHooks.Complete();
        }
        catch (Exception ex)
        {
            if (restartReserved) restartHooks.Cancel();
            if (staged != null) WindowsUpdater.TryDeleteOwnedDirectory(updatesRoot, staged.StagingDirectory);
            UpdateError = ex switch
            {
                OperationCanceledException => null,
                CryptographicException => "update_verify_failed",
                _ => "update_download_failed",
            };
        }
        finally
        {
            InstallPhase = null;
            DownloadPercent = null;
            downloadCancellation = null;
            cts.Dispose();
            if (!completedRestart) Changed?.Invoke();
        }
    }

    private static ProcessStartInfo CreateUpdateHelperStart(StagedWindowsUpdate staged, string target, bool relaunchInBackground)
    {
        var start = new ProcessStartInfo(staged.ExecutablePath)
        {
            UseShellExecute = false,
            WorkingDirectory = staged.StagingDirectory,
        };
        start.ArgumentList.Add("--apply-update");
        start.ArgumentList.Add("--target");
        start.ArgumentList.Add(target);
        start.ArgumentList.Add("--parent-pid");
        start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add("--staging");
        start.ArgumentList.Add(staged.StagingDirectory);
        if (relaunchInBackground) start.ArgumentList.Add("--background");
        return start;
    }

    private void OpenUpdate()
    {
        if (AvailableUpdate?.ReleaseNotesUri is { } uri) openUri(uri);
    }
}
