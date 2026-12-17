using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;
using Microsoft.Win32;

internal static partial class Program
{
    private static async Task VerifyUpdateFrequencyAsync()
    {
        var registryPath = UiRegistryRoot + @"\UpdateFrequency";
        var now = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
        var requests = 0;
        NativeSettings Reload() => new(_ => new HttpClient(new FrequencyUpdateHandler(() => requests++)),
            null, null, null, null, WindowsUpdater.PublicKeySpkiBase64,
            settingsKey: registryPath, utcNow: () => now);

        var settings = Reload();
        Assert(settings.UpdateFrequency == UpdateCheckFrequency.Hourly && settings.NextAutomaticUpdateDelay() == TimeSpan.Zero,
            "New installs must default to hourly with an initial check due.");
        using (var key = Registry.CurrentUser.CreateSubKey(registryPath)) key.SetValue("AutomaticallyCheckUpdates", 0);
        Assert(Reload().UpdateFrequency == UpdateCheckFrequency.Never, "Legacy automatic-check opt-out must be preserved.");
        using (var key = Registry.CurrentUser.CreateSubKey(registryPath)) {
            key.SetValue("AutomaticallyCheckUpdates", 1);
            key.SetValue("UpdateCheckFrequency", "invalid");
        }
        Assert(Reload().UpdateFrequency == UpdateCheckFrequency.Hourly, "Invalid saved frequency must use the legacy default.");

        var scheduleChanges = 0;
        settings.UpdateScheduleChanged += () => scheduleChanges++;
        foreach (var (frequency, interval) in new[] {
            (UpdateCheckFrequency.Hourly, TimeSpan.FromHours(1)),
            (UpdateCheckFrequency.Daily, TimeSpan.FromDays(1)),
            (UpdateCheckFrequency.Weekly, TimeSpan.FromDays(7)),
        }) {
            settings.UpdateFrequency = frequency;
            Assert(Reload().UpdateFrequency == frequency, "Each frequency must survive a settings reload.");
            await settings.CheckUpdatesAsync();
            Assert(settings.UpdateError == "update_check_failed", "The test feed must simulate an unavailable update server.");
            var count = requests;
            settings = Reload();
            Assert(settings.NextAutomaticUpdateDelay() == interval, "Restarting must preserve the remaining interval after a failed check.");
            now += interval - TimeSpan.FromTicks(1);
            await settings.CheckUpdatesIfDueAsync();
            Assert(requests == count && settings.NextAutomaticUpdateDelay() == TimeSpan.FromTicks(1),
                "Automatic checks must not run before the exact interval boundary.");
            now += TimeSpan.FromTicks(1);
            await settings.CheckUpdatesIfDueAsync();
            Assert(requests == count + 1 && settings.NextAutomaticUpdateDelay() == interval,
                "Automatic checks must run at the interval boundary and schedule the next attempt.");
        }
        Assert(scheduleChanges >= 2, "Frequency changes and update attempts must notify the running scheduler.");

        settings.UpdateFrequency = UpdateCheckFrequency.Never;
        now += TimeSpan.FromDays(30);
        var beforeDisabled = requests;
        await Reload().CheckUpdatesIfDueAsync();
        Assert(requests == beforeDisabled && Reload().NextAutomaticUpdateDelay() == null,
            "Never must disable startup and subsequent automatic checks after a reload.");
        await settings.CheckUpdatesAsync();
        Assert(requests == beforeDisabled + 1, "Manual checks must still send a request when automatic checks are disabled.");
        settings.UpdateFrequency = UpdateCheckFrequency.Weekly;
        Assert(settings.NextAutomaticUpdateDelay() == TimeSpan.FromDays(7), "Re-enabling must respect the last manual check.");
        now += TimeSpan.FromDays(2);
        settings.UpdateFrequency = UpdateCheckFrequency.Daily;
        Assert(settings.NextAutomaticUpdateDelay() == TimeSpan.Zero, "Changing to an overdue shorter interval must make a check due immediately.");
        using (var key = Registry.CurrentUser.CreateSubKey(registryPath))
            key.SetValue("LastUpdateCheckUtc", now.AddDays(20).UtcTicks, RegistryValueKind.QWord);
        Assert(settings.NextAutomaticUpdateDelay() == TimeSpan.Zero, "A clock moved backwards must not suppress update checks indefinitely.");
        Console.WriteLine("PASS: update frequency persistence, legacy migration, exact schedule boundaries, restart timing, failed checks and manual checks while disabled.");
    }

    private sealed class FrequencyUpdateHandler(Action requested) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            requested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }
}
