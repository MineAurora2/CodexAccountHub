using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CodexAccountSwitcher.Core;
using Microsoft.Win32;

namespace CodexAccountSwitcher;

public sealed record UpdateRestartHooks(Func<bool> TryBegin, Action Cancel, Func<Task> Complete);

public enum UpdateCheckFrequency { Hourly, Daily, Weekly, Never }

public sealed class NativeSettings
{
    private const string Key = @"Software\CodexAccountSwitcher";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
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
        using var key = Registry.CurrentUser.OpenSubKey(settingsKey);
        var now = utcNow().UtcTicks;
        if (key?.GetValue("LastUpdateCheckUtc") is not long last || last <= 0 || last > now)
            return TimeSpan.Zero;
        var remaining = interval.Value - TimeSpan.FromTicks(now - last);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    internal Task CheckUpdatesIfDueAsync() => NextAutomaticUpdateDelay() == TimeSpan.Zero
        ? CheckUpdatesAsync() : Task.CompletedTask;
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
    public bool IsInstalling { get; private set; }
    public int? DownloadPercent { get; private set; }
    public bool CanCancelInstall => IsInstalling && downloadCancellation != null && DownloadPercent != null;
    public string? UpdateError { get; private set; }
    public event Action? Changed;
    internal event Action? UpdateScheduleChanged;

    public async Task CheckUpdatesAsync()
    {
        if (IsChecking || IsInstalling) return;
        IsChecking = true;
        UpdateError = null;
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
            AvailableUpdate = WindowsUpdater.ParseAndVerifyManifest(json, new Version(Version), publicKeySpkiBase64);
        }
        catch (CryptographicException) { UpdateError = "update_verify_failed"; }
        catch (Exception) { UpdateError = "update_check_failed"; }
        finally { IsChecking = false; Changed?.Invoke(); }
    }

    public void CancelUpdate() => downloadCancellation?.Cancel();

    public async Task InstallUpdateAsync(UpdateRestartHooks restartHooks, bool relaunchInBackground, string updatesRoot)
    {
        if (AvailableUpdate is not { } update || IsInstalling) return;
        var currentExe = currentProcessPath();
        if (string.IsNullOrEmpty(currentExe) || !canWriteToDirectory(currentExe))
        {
            UpdateError = "update_readonly_fallback";
            OpenUpdate();
            Changed?.Invoke();
            return;
        }

        IsInstalling = true;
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
                if (DownloadPercent != percent)
                {
                    DownloadPercent = percent;
                    Changed?.Invoke();
                }
            });
            staged = await WindowsUpdater.DownloadAndVerifyAsync(
                update, updatesRoot, http, progress, cts.Token, publicKeySpkiBase64);
            DownloadPercent = null;
            downloadCancellation = null;
            Changed?.Invoke();

            if (!restartHooks.TryBegin())
            {
                WindowsUpdater.TryDeleteOwnedDirectory(updatesRoot, staged.StagingDirectory);
                staged = null;
                return;
            }
            restartReserved = true;

            var start = new ProcessStartInfo(staged.ExecutablePath)
            {
                UseShellExecute = false,
                WorkingDirectory = staged.StagingDirectory,
            };
            start.ArgumentList.Add("--apply-update");
            start.ArgumentList.Add("--target");
            start.ArgumentList.Add(currentExe);
            start.ArgumentList.Add("--parent-pid");
            start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--staging");
            start.ArgumentList.Add(staged.StagingDirectory);
            if (relaunchInBackground)
                start.ArgumentList.Add("--background");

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
            IsInstalling = false;
            DownloadPercent = null;
            downloadCancellation = null;
            cts.Dispose();
            if (!completedRestart) Changed?.Invoke();
        }
    }

    private void OpenUpdate()
    {
        if (AvailableUpdate?.ReleaseNotesUri is { } uri) openUri(uri);
    }
}
