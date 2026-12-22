using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;

internal static partial class Program
{
    private static readonly string UiRegistryRoot = @"Software\CodexAccountSwitcher.Tests\UI-" + Guid.NewGuid().ToString("N");
    private static NativeSettings FixtureSettings(string name = "Default") => new(null, null, null, null, null,
        WindowsUpdater.PublicKeySpkiBase64, UiRegistryRoot + @"\" + name, UiRegistryRoot + @"\Run");

    [STAThread]
    private static int Main(string[] args)
    {
        var readme = args.FirstOrDefault() == "--readme";
        var output = Path.GetFullPath((readme ? args.ElementAtOrDefault(1) : args.FirstOrDefault()) ?? Path.Combine("windows", "artifacts", "ui"));
        try {
            Directory.CreateDirectory(output);
            var app = new App(false); app.InitializeComponent();
#pragma warning disable WPF0001 // Verify the explicit WPF theme selected in App.xaml.
            Assert(app.ThemeMode == ThemeMode.Light, "The application must always use the light theme.");
#pragma warning restore WPF0001
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            if (readme) { GenerateReadmePosters(output); return 0; }
            var client = new FixtureClient();
            var simulatedNow = new DateTimeOffset(2026, 9, 15, 9, 30, 0, TimeSpan.FromHours(8));
            var window = new MainWindow(client, native: FixtureSettings(), clock: () => simulatedNow);
            Assert(window.Icon != null, "The taskbar and title bar must use the packaged application logo.");
            using (var stream = Application.GetResourceStream(App.IconUri).Stream)
            using (var trayIcon = new System.Drawing.Icon(stream, 16, 16))
            using (var pixels = trayIcon.ToBitmap())
            {
                Assert(pixels.Width == 16 && pixels.Height == 16, "The original logo must contain a usable native tray size.");
                Assert(pixels.GetPixel(0, 0).A == 0 && pixels.GetPixel(15, 0).A == 0
                    && pixels.GetPixel(0, 15).A == 0 && pixels.GetPixel(15, 15).A == 0,
                    "The application icon must have transparent outer corners around its rounded tile.");
            }
            foreach (var variant in new[] { "light", "dark" }) {
                foreach (var size in new[] { 16, 20, 24, 32, 40, 48, 64 }) {
                    var uri = new Uri($"pack://application:,,,/CodexAccountHub-windows-x64;component/tray-{variant}.ico");
                    using var stream = Application.GetResourceStream(uri).Stream;
                    using var trayIcon = new System.Drawing.Icon(stream, size, size);
                    using var pixels = trayIcon.ToBitmap();
                    Assert(pixels.Width == size && pixels.Height == size, $"Tray {variant} must include {size}px (loaded {pixels.Width} x {pixels.Height}).");
                    Assert(pixels.GetPixel(0, 0).A == 0 && pixels.GetPixel(size - 1, size - 1).A == 0,
                        "Tray logos must have transparent corners, with no application tile.");
                    var top = size; var bottom = -1;
                    for (var y = 0; y < size; y++) for (var x = 0; x < size; x++) {
                        var pixel = pixels.GetPixel(x, y);
                        if (pixel.A < 128) continue;
                        top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                        Assert(pixel.R == (variant == "light" ? 0 : 255), "Tray foreground must match the taskbar theme.");
                    }
                    Assert(bottom - top + 1 >= size * 0.95, "The visible logo must fill the tray canvas without the old app-icon inset.");
                }
            }
            Render(window, Path.Combine(output, "accounts-zh.png"));
            Assert(All<TextBlock>(window).Any(text => text.Text.StartsWith("重置于 ") && text.Text.Contains("月")),
                "Quota reset dates must stay Chinese under an English system culture.");
            Assert(All<Button>(window).Any(button => System.Windows.Automation.AutomationProperties.GetName(button) == "通过代理启动 Codex"),
                "Home must provide an independent proxy launch button.");
            Assert(All<Button>(window).Any(button => AutomationName(button) == "正常启动 Codex"),
                "Home must also provide an independent normal launch button.");
            Assert(All<Border>(window).Any(b => AutomationName(b) == "自动套餐：plus")
                && All<Border>(window).Any(b => AutomationName(b) == "自动套餐：未知"),
                "Home must show the live plan and an unknown badge after first-sync failure.");
            Assert(Math.Abs(window.ActualWidth - 420) < 2 && window.ActualHeight < 360,
                $"Home must be a compact 420 DIP window (actual {window.ActualWidth} × {window.ActualHeight}).");
            Assert(window.ShowInTaskbar && !window.Topmost && window.WindowStyle == WindowStyle.SingleBorderWindow,
                "Windows must use a normal titled window visible in the taskbar.");
            var other = new Window { Width = 100, Height = 100, ShowInTaskbar = false };
            other.Show(); other.Activate(); other.Close();
            Assert(window.IsVisible, "Losing focus must not dismiss the account window.");
            var active = All<Button>(window).Single(button => System.Windows.Automation.AutomationProperties.GetName(button) == "personal@example.test");
            active.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(window.IsVisible && client.Commands.Count == 0, "Clicking the active account keeps the window open.");
            Assert(All<TextBlock>(window).Count(text => text.Text.Contains("@example.test")) == 2, "Home must use full emails as account titles.");
            Assert(All<TextBlock>(window).Where(text => text.Text.Contains("@example.test")).All(text =>
                text.TextWrapping == TextWrapping.NoWrap && text.TextTrimming == TextTrimming.CharacterEllipsis && Equals(text.ToolTip, text.Text)),
                "Account emails must stay on one line and expose the full address in a tooltip.");
            Assert(!All<TextBlock>(window).Any(text => text.Text == "当前"), "Home uses selection color, not active labels.");
            Assert(All<TextBlock>(window).Any(text => text.Text == "重置次数: 2"), "Home shows the reported reset count beneath usage.");
            Assert(All<TextBlock>(window).Any(text => text.Text == "重置次数: 未知"), "Missing reset count must not be shown as zero.");
            var liveSubBlock = All<TextBlock>(window).SingleOrDefault(text => text.Text == "有效至 2099-10-17");
            Assert(liveSubBlock != null && liveSubBlock.ToolTip is string liveTip
                && liveTip.Contains("自动续费：已开启") && liveTip.Contains("欠费状态：否")
                && liveTip.Contains("历史登录快照（非实时）"),
                "Home shows live subscription primary line and full details in tooltip.");
            var failedSubBlock = All<TextBlock>(window).SingleOrDefault(text => text.Text == "订阅日期：待同步 · 待更新");
            Assert(failedSubBlock != null && failedSubBlock.ToolTip is string failedTip
                && failedTip.Contains("刷新失败：Network timeout") && failedTip.Contains("历史登录快照（非实时）"),
                "First-sync failure with historical snapshot keeps main line as pending needs-update and puts error + history in tooltip.");
            simulatedNow = simulatedNow.AddMinutes(10);
            window.RefreshIfVisible();
            window.UpdateLayout();
            Assert(All<TextBlock>(window).Any(text => text.Text == "有效至 2099-10-17 · 待更新"),
                "Crossing the core staleAfter deadline updates the subscription line without a new network snapshot.");
            simulatedNow = simulatedNow.AddMinutes(-10);
            window.RefreshIfVisible();
            window.UpdateLayout();
            var target = All<Button>(window).Single(button => button.Content is Grid && System.Windows.Automation.AutomationProperties.GetName(button) == "studio@example.test");
            target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(window.CurrentPage == "switch", "Selecting a row must open an in-place confirmation.");
            Assert(client.Commands.Count == 0, "Selection must not switch before confirmation.");
            Render(window, Path.Combine(output, "switch-zh.png"));
            Assert(All<TextBlock>(window).Any(text => text.Text.Contains("强制结束") && text.Text.Contains("未保存的状态可能丢失")),
                "Windows confirmation must explain forced termination before switching.");
            window.Navigate("manage"); Render(window, Path.Combine(output, "manage-zh.png"));
            Assert(All<Border>(window).Any(b => AutomationName(b) == "自动套餐：plus"), "Manage must show automatic plan badges too.");
            Assert(All<TextBlock>(window).Count(text => text.Text.Contains("@example.test")) == 2, "Manage must show account email addresses.");
            Assert(!All<TextBlock>(window).Any(text => text.Text is "Personal" or "Studio"), "Manage must not duplicate the email with a display-name row.");
            var addHint = All<TextBlock>(window).Single(text => text.Text == client.State.Text("sign_in_hint"));
            var addButton = All<Button>(window).Single(button => System.Windows.Automation.AutomationProperties.GetName(button) == client.State.Text("add_account"));
            var hintPosition = addHint.TranslatePoint(new Point(), window);
            var addPosition = addButton.TranslatePoint(new Point(), window);
            Assert(hintPosition.X >= addPosition.X + addButton.ActualWidth &&
                hintPosition.Y >= addPosition.Y && hintPosition.Y + addHint.ActualHeight <= addPosition.Y + addButton.ActualHeight + 1,
                "The sign-in hint must sit to the right of Add Account within the same row.");
            Assert(All<TextBlock>(window).Count(text => text.Text == "当前") == 1, "Manage identifies the active account.");
            var dragLabel = client.State.Text("drag_to_reorder");
            var handles = All<TextBlock>(window).Where(text => System.Windows.Automation.AutomationProperties.GetName(text) == dragLabel).ToArray();
            Assert(handles.Length == 2 && handles.All(handle => handle.ToolTip as string == dragLabel),
                "Each saved account must have a named drag handle.");
            Assert(All<Border>(window).Count(row => row.ReadLocalValue(UIElement.AllowDropProperty) is true) == 2,
                "Each account row must accept a drop, including the active account.");
            var noteAction = All<Button>(window).First(button => System.Windows.Automation.AutomationProperties.GetName(button) == "编辑账号资料");
            noteAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert(window.CurrentPage == "note", "Clicking edit note must open the note editor page.");
            All<TextBox>(window).Single().Text = "草稿";
            window.RefreshIfVisible();
            Assert(window.CurrentPage == "note" && All<TextBox>(window).Single().Text == "草稿",
                "Background refreshes must not wipe unsaved note input.");
            All<TextBox>(window).Single().Text = "工作";
            All<Button>(window).Single(button => System.Windows.Automation.AutomationProperties.GetName(button) == "保存资料")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert(window.CurrentPage == "manage", "Saving a note must return to Manage.");
            Assert(All<TextBlock>(window).Any(text => text.Text == "工作"), "Saving a note must update the Manage list.");
            Assert(All<TextBlock>(window).Any(text => text.Text == "personal@example.test"), "A note must retain the identifiable email.");
            window.Navigate("settings"); Render(window, Path.Combine(output, "settings-zh.png"));
            var settingsHeight = window.ActualHeight;
            Assert(All<TabControl>(window).Single().Items.Count == 5, "Settings must provide five category tabs including Logs.");
            Assert(!All<TextBox>(window).Any(), "General must not display proxy fields.");
            Assert(All<CheckBox>(window).Any(toggle => AutomationName(toggle) == "窗口置顶"), "General must preserve always-on-top settings.");
            SelectSettingsTab(window, 1);
            Render(window, Path.Combine(output, "settings-proxy-zh.png"));
            Assert(Math.Abs(window.ActualHeight - settingsHeight) < 2, "Switching settings categories must keep the same window height.");
            Assert(All<TextBox>(window).Any(box => box.Text == "http://127.0.0.1:7890"), "Proxy settings must show the default address.");
            Assert(All<Button>(window).Any(button => System.Windows.Automation.AutomationProperties.GetName(button) == "测试代理") &&
                All<Button>(window).Any(button => System.Windows.Automation.AutomationProperties.GetName(button) == "保存并重启软件"), "Proxy settings must expose connectivity testing and explicit restart.");
            Assert(!All<ComboBox>(window).Any(box => box.Items.Contains("Italiano") || box.Items.Contains("English") || box.Items.Contains("跟随系统"))
                && !All<TextBlock>(window).Any(text => text.Text == "语言"), "Settings must have no language controls or heading.");
            SelectSettingsTab(window, 0);
            var fiveHour = All<CheckBox>(window).Single(toggle => System.Windows.Automation.AutomationProperties.GetName(toggle) == "显示 5 小时用量");
            fiveHour.IsChecked = true; fiveHour.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Assert(client.Commands.Single() == "fiveHour:True", "Settings must save immediately.");
            Assert(All<TextBlock>(window).Any(text => text.Text == client.State.Text("status_bar_usage_window_hint")),
                "General must explain weekly fallback when five-hour quota is unavailable.");
            SelectSettingsTab(window, 2);
            var autoSwitch = All<CheckBox>(window).Single(toggle => AutomationName(toggle) == "低额度自动切换账号");
            var autoWindow = All<ComboBox>(window).Single(box => AutomationName(box) == "自动切换判断额度");
            var autoStrategy = All<ComboBox>(window).Single(box => AutomationName(box) == "自动切换策略");
            var autoThreshold = All<ComboBox>(window).Single(box => AutomationName(box) == "自动切换阈值");
            Assert(autoSwitch.IsChecked == false && autoWindow.SelectedItem as string == "5 小时"
                && autoStrategy.SelectedItem as string == "额度优先" && autoThreshold.SelectedItem as string == "5%",
                "Automatic switching must default to off, five hours, quota priority and five percent.");
            autoSwitch.IsChecked = true; autoSwitch.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            autoWindow.SelectedIndex = 1; autoStrategy.SelectedIndex = 2; autoThreshold.SelectedIndex = 0;
            Assert(client.State.Settings.EffectiveAutoSwitch == new AutoSwitchPreferences(true, "weekly", 0, "sequential"),
                "Automatic switching controls must save all preferences without overwriting one another.");
            Assert(client.State.Settings.StatusBarUsageWindow == "fiveHour" && client.State.Settings.LowUsageThreshold == null,
                "Automatic switching must be independent of tray display and reminder thresholds.");
            window.Navigate("accounts"); window.Navigate("settings"); SelectSettingsTab(window, 2);
            Assert(All<ComboBox>(window).Single(box => AutomationName(box) == "自动切换阈值").SelectedIndex == 0,
                "Recreating settings controls must restore the saved automatic switch preferences.");
            var autoContinue = All<CheckBox>(window).Single(toggle => AutomationName(toggle) == "切换账号后自动继续客户端会话");
            Assert(autoContinue.IsChecked == false, "Desktop auto-continue must default to off.");
            autoContinue.IsChecked = true;
            autoContinue.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Assert(FixtureSettings().AutoContinueDesktopSessions, "Desktop auto-continue must persist immediately and survive a settings reload.");
            autoContinue.IsChecked = false;
            autoContinue.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Assert(!FixtureSettings().AutoContinueDesktopSessions, "Desktop auto-continue must persist an explicit opt-out.");
            Render(window, Path.Combine(output, "settings-automation-zh.png"));
            var experiment = All<CheckBox>(window).Single(toggle => System.Windows.Automation.AutomationProperties.GetName(toggle) == client.State.Text("auto_reset"));
            Assert(experiment.IsChecked == false, "Auto-reset must default to off.");
            experiment.IsChecked = true; experiment.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Assert(client.Commands.SequenceEqual(new[] { "fiveHour:True", "autoReset:True" }),
                "The auto-reset toggle must send the setting to the shared host.");
            var reminder = All<ComboBox>(window).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "低额度提醒");
            Assert(reminder.SelectedItem as string == "关闭", "Low usage reminders must start off.");
            reminder.SelectedItem = "10%";
            Assert(client.Commands.Last() == "lowUsageThreshold:10", "Selecting a threshold must reach the shared host.");
            Assert(All<TextBlock>(window).Any(text => text.Text == client.State.Text("auto_reset_hint")),
                "Settings must disclose real reset consumption and runtime requirements.");
            SelectSettingsTab(window, 3);
            Render(window, Path.Combine(output, "settings-updates-zh.png"));
            var updateFrequency = All<ComboBox>(window).Single(box => AutomationName(box) == "检查频率");
            Assert(updateFrequency.Items.Cast<string>().SequenceEqual(new[] { "一小时", "一天", "一周", "不检查" })
                && updateFrequency.SelectedItem as string == "一小时", "Update settings must offer all four frequencies and default to hourly.");
            foreach (var choice in new[] { "一天", "一周", "不检查", "一小时" }) {
                updateFrequency = All<ComboBox>(window).Single(box => AutomationName(box) == "检查频率");
                updateFrequency.SelectedItem = choice;
                window.Navigate("accounts"); window.Navigate("settings"); SelectSettingsTab(window, 3);
                Assert(All<ComboBox>(window).Single(box => AutomationName(box) == "检查频率").SelectedItem as string == choice,
                    "Update frequency must persist when the settings view is recreated.");
                Assert(All<TextBlock>(window).Any(text => text.Text == (choice switch {
                    "一天" => "每天检查一次，有新版本时弹窗提醒。",
                    "一周" => "每周检查一次，有新版本时弹窗提醒。",
                    "不检查" => "已关闭自动检查，仍可手动检查更新。",
                    _ => "每小时检查一次，有新版本时弹窗提醒。",
                })), "Update hints must reflect the selected frequency.");
                Assert(All<Button>(window).Single(button => AutomationName(button) == "检查更新").IsEnabled,
                    "Manual update checks must stay available at every frequency.");
            }
            SelectSettingsTab(window, 1);
            var draft = All<TextBox>(window).Single();
            draft.Text = "http://127.0.0.1:17890";
            SelectSettingsTab(window, 0);
            SelectSettingsTab(window, 1);
            Assert(All<TextBox>(window).Single().Text == "http://127.0.0.1:17890", "Changing tabs must preserve unsaved proxy input.");
            Keyboard.ClearFocus();
            window.RefreshIfVisible(); window.UpdateLayout();
            Assert(All<TabControl>(window).Single().SelectedIndex == 1 && All<TextBox>(window).Single().Text == "http://127.0.0.1:17890",
                "Background rendering must preserve both selected category and proxy drafts.");
            SelectSettingsTab(window, 2);
            Assert(!All<TextBlock>(window).Any(text => text.Text is "保存" or "Save"), "Shared account settings must still take effect immediately.");
            client.State = client.State with { Settings = client.State.Settings with { ShowsFiveHourUsage = true, AutoResetEnabled = true } };
            window.Navigate("settings"); Render(window, Path.Combine(output, "settings-auto-reset-enabled-zh.png"));
            Assert(All<CheckBox>(window).Single(toggle => System.Windows.Automation.AutomationProperties.GetName(toggle) == client.State.Text("auto_reset")).IsChecked == true,
                "The auto-reset toggle must reflect the persisted setting.");
            window.Navigate("accounts"); Render(window, Path.Combine(output, "accounts-five-hour-zh.png"));
            Assert(All<TextBlock>(window).Count(text => text.Text == "5 小时") == 2, "Five-hour view must be per account.");
            Assert(All<TextBlock>(window).Any(text => text.Text == "工作") && All<TextBlock>(window).Any(text => text.Text == "personal@example.test"),
                "Home must render the saved note and identifiable email.");

            // Mixed weekly-only + dual-window layout and visible stale usage warning parity.
            const string staleMessage = "Quota refresh failed: temporary timeout";
            var originalAccounts = client.State.Accounts;
            var mixedAccounts = new[] {
                originalAccounts[0] with {
                    Usage = originalAccounts[0].Usage! with { FiveHourRemainingPercent = null, FiveHourResetsAt = null },
                    UsageStatus = "stale",
                    UsageError = staleMessage,
                },
                originalAccounts[1],
            };
            client.State = client.State with { Accounts = mixedAccounts };
            window.Navigate("accounts");
            window.UpdateLayout();
            Assert(All<TextBlock>(window).Count(text => text.Text == "5 小时") == 1,
                "Weekly-only accounts must omit the 5-hour row while dual-window accounts still render it.");
            Assert(All<TextBlock>(window).Count(text => text.Text == "7 天") == 2,
                "Both weekly-only and dual-window accounts must render the 7-day row.");
            Assert(All<TextBlock>(window).Any(text => text.Text == "\uE7BA"
                && System.Windows.Automation.AutomationProperties.GetName(text) == staleMessage
                && Equals(text.ToolTip, staleMessage)),
                "Expanded view must show a visible accessible warning when cached usage is stale.");
            client.State = client.State with { Settings = client.State.Settings with { ShowsFiveHourUsage = false } };
            window.Navigate("accounts");
            window.UpdateLayout();
            Assert(All<TextBlock>(window).Any(text => text.Text == "\uE7BA"
                && System.Windows.Automation.AutomationProperties.GetName(text) == staleMessage
                && Equals(text.ToolTip, staleMessage)),
                "Compact view must show a visible accessible warning when cached usage is stale.");
            client.State = client.State with {
                Accounts = originalAccounts,
                Settings = client.State.Settings with { ShowsFiveHourUsage = true },
            };
            window.Navigate("accounts");
            window.UpdateLayout();
            var closed = false; window.Closed += (_, _) => closed = true;
            var beforeClose = client.Commands.Count;
            window.Close();
            Assert(!window.IsVisible && !closed, "Title-bar close must hide the window without disposing the running app.");
            Assert(client.Commands.Count == beforeClose, "Hiding must not send account commands.");
            window.OpenWindow();
            Assert(window.IsVisible && !closed, "The tray must be able to reopen the same window.");
            client.State = client.State with { IsAddingAccount = true };
            window.Navigate("accounts");
            window.Hide();
            window.OpenWindow();
            Assert(window.CurrentPage == "manage", "Reopening a pending login must restore its cancellation page.");
            Render(window, Path.Combine(output, "pending-sign-in-reopened-zh.png"));
            Assert(All<Button>(window).Any(button => System.Windows.Automation.AutomationProperties.GetName(button) == client.State.Text("cancel_add_account") && button.IsEnabled),
                "The pending login must remain cancellable after reopening.");
            client.State = client.State with { IsAddingAccount = false };
            client.State = client.State with { IsMutating = true };
            window.Close();
            Assert(!window.IsVisible && !closed, "An active operation can continue while the window is hidden.");
            client.State = client.State with { IsMutating = false };
            window.CloseForExit();
            Assert(closed, "Explicit application exit must release the window.");
            var customData = Path.Combine(Path.GetTempPath(), "switcher-ui-path-check-" + Guid.NewGuid().ToString("N"));
            var customWindow = new MainWindow(client, native: FixtureSettings(), dataPath: customData);
            Assert(customWindow.DataPath == customData, "MainWindow must preserve the resolved custom dataPath.");
            customWindow.CloseForExit();
            VerifyHomeSearchUI(output);
            VerifyCompactAccountView(output);
            VerifyOrganizationUI(output);
            VerifyTwoFactorUI(output);
            VerifyPlanBadges(output);
            VerifyStartupSettingsUI(output);
            VerifyLogsUI(output);
            VerifyBackgroundRefresh(output);
            VerifyDesktopHandoffUI(output);
            VerifyManualRefresh(output);
            VerifyUpdateFrequencyAsync().GetAwaiter().GetResult();
            Task.Run(VerifyNativeSettingsUpdateFlowsAsync).GetAwaiter().GetResult();
            VerifyUpdatePresentation(output);
            BatchLoginUiChecks.Run(client);
            Console.WriteLine("PASS: native taskbar window, focus persistence, compact home, full-row confirmation, management, immediate settings and optional five-hour usage.");
            Console.WriteLine(output);
            return 0;
        } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(UiRegistryRoot, false); }
    }

    private static void VerifyStartupSettingsUI(string output)
    {
        var defaults = JsonSerializer.Deserialize<Preferences>("{}")!;
        Assert(defaults.ShowsFiveHourUsage && !JsonSerializer.Serialize(defaults).Contains("Language"), "Native settings must have no language option.");
        foreach (var legacyLanguage in new[] { "system", "english", "italian", "simplifiedChinese" }) {
            var legacy = JsonSerializer.Deserialize<Preferences>("{\"Language\":\"" + legacyLanguage + "\",\"ShowsFiveHourUsage\":false}")!;
            Assert(!legacy.ShowsFiveHourUsage && !JsonSerializer.Serialize(legacy).Contains("Language"), "Old native preferences must ignore only the obsolete language field.");
        }
        var registryRoot = @"Software\CodexAccountSwitcher.Tests\" + Guid.NewGuid().ToString("N");
        var executable = @"C:\Fixture\Switcher.exe";
        NativeSettings Settings() => new(null, null, null, null, () => executable, WindowsUpdater.PublicKeySpkiBase64,
            registryRoot + @"\Settings", registryRoot + @"\Run");
        try {
            var settings = Settings();
            settings.InitializeLaunchAtLogin();
            Assert(settings.LaunchAtLogin, "First startup must enable launch at login.");
            using (var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(registryRoot + @"\Run"))
                Assert((string?)run?.GetValue("CodexAccountSwitcher") == "\"" + executable + "\" --background", "Startup must launch the exact EXE in background mode.");
            settings.LaunchAtLogin = false;
            Settings().InitializeLaunchAtLogin();
            Assert(!Settings().LaunchAtLogin, "An explicit opt-out must survive restart.");
            settings.LaunchAtLogin = true;
            executable = @"C:\Updated\Switcher.exe";
            Settings().InitializeLaunchAtLogin();
            using var updated = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(registryRoot + @"\Run");
            Assert(((string?)updated?.GetValue("CodexAccountSwitcher"))?.Contains(executable) == true, "Enabled startup must follow the current executable location.");
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(registryRoot, false); }

        var root = Path.Combine(Path.GetTempPath(), "switcher-startup-proxy-check-" + Guid.NewGuid().ToString("N"));
        var originalProxy = NetworkProxy.Current;
        Directory.CreateDirectory(root);
        MainWindow? window = null;
        try {
            new NetworkProxy().Save(root); NetworkProxy.Load(root);
            window = new MainWindow(new FixtureClient(), native: FixtureSettings());
            Render(window, Path.Combine(output, "startup-proxy-home.png"));
            var frame = new DispatcherFrame();
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(new Action(async () => {
                try {
                    var attempts = 0;
                    var ready = new TaskCompletionSource<string>();
                    var pending = window.CheckStartupProxyAsync(CancellationToken.None, _ => { attempts++; return ready.Task; });
                    Assert(!pending.IsCompleted && !window.IsBusy && window.IsEnabled, "Startup proxy checks must not block account management.");
                    ready.SetResult("代理连接成功：ChatGPT HTTP 200");
                    await pending;
                    await window.CheckStartupProxyAsync(CancellationToken.None, _ => { attempts++; return Task.FromResult("unexpected"); });
                    Assert(attempts == 1, "Each application instance must test the startup proxy once.");
                    window.Navigate("settings"); SelectSettingsTab(window, 1); window.UpdateLayout();
                    Assert(All<TextBlock>(window).Any(t => t.Text.Contains("ChatGPT HTTP 200")), "Settings must display the startup test result.");
                    window.CloseForExit();

                    window = new MainWindow(new FixtureClient(), native: FixtureSettings()); window.Show();
                    await window.CheckStartupProxyAsync(CancellationToken.None, _ => Task.FromException<string>(new IOException("fixture unavailable")));
                    window.UpdateLayout();
                    Assert(!All<TextBlock>(window).Any(t => t.Text.Contains("启动代理检查失败：fixture unavailable")), "Proxy failure must not occupy the home page.");
                    window.Navigate("settings"); SelectSettingsTab(window, 4);
                    Assert(All<TextBlock>(window).Any(t => t.Text.Contains("启动代理检查失败：fixture unavailable")), "Proxy failure must be preserved in Logs.");
                    Render(window, Path.Combine(output, "startup-proxy-failure-zh.png"));
                    window.CloseForExit();

                    window = new MainWindow(new FixtureClient(), native: FixtureSettings()); window.Show();
                    using var canceled = new CancellationTokenSource();
                    canceled.Cancel();
                    await window.CheckStartupProxyAsync(canceled.Token, token => Task.FromCanceled<string>(token));
                    window.UpdateLayout();
                    Assert(!All<TextBlock>(window).Any(t => t.Text.Contains("启动代理检查失败")), "Exit cancellation must not show a proxy error.");
                    window.CloseForExit();

                    new NetworkProxy(Enabled: false).Save(root); NetworkProxy.Load(root);
                    window = new MainWindow(new FixtureClient(), native: FixtureSettings()); window.Show();
                    await window.CheckStartupProxyAsync(CancellationToken.None, _ => throw new Exception("A disabled proxy must never be tested."));
                    window.Navigate("settings"); SelectSettingsTab(window, 1); window.UpdateLayout();
                    Assert(All<TextBlock>(window).Any(t => t.Text.Contains("已跳过启动检查")), "Disabled proxies must skip startup requests.");
                }
                catch (Exception ex) { failure = ex; }
                finally { frame.Continue = false; }
            }));
            Dispatcher.PushFrame(frame);
            if (failure != null) throw failure;
        }
        finally {
            window?.CloseForExit();
            originalProxy.Save(root); NetworkProxy.Load(root);
            SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root);
        }
        Console.WriteLine("PASS: Chinese/five-hour defaults, isolated startup registration, persisted opt-out and asynchronous startup proxy checks.");
    }

    private static void SelectSettingsTab(MainWindow window, int index)
    {
        window.UpdateLayout();
        All<TabControl>(window).Single().SelectedIndex = index;
        window.UpdateLayout();
    }

    private static string AutomationName(DependencyObject value) => System.Windows.Automation.AutomationProperties.GetName(value);

    private static void VerifyPlanBadges(string output)
    {
        var client = new FixtureClient();
        var original = client.State;
        var now = new DateTimeOffset(2026, 9, 15, 9, 30, 0, TimeSpan.FromHours(8));
        var window = new MainWindow(client, native: FixtureSettings(), clock: () => now);
        try {
            foreach (var page in new[] { "accounts", "manage" }) {
                foreach (var plan in new[] { "free", " PLUS ", "pro", "business", "", "failed", "stale" }) {
                    var expected = plan switch { "" => "待同步", "failed" => "未知", "stale" => "pro", _ => plan.Trim().ToLowerInvariant() };
                    var presentation = plan switch {
                        "" => new SubscriptionPresentation("pending"),
                        "failed" => new SubscriptionPresentation("pending", RequiresUpdateImmediately: true, RefreshError: "Network timeout"),
                        "stale" => new SubscriptionPresentation("active", PlanType: "pro", FetchedAt: now.AddHours(-1), StaleAfter: now.AddMinutes(-50), RefreshError: "Network timeout"),
                        _ => new SubscriptionPresentation("active", PlanType: plan, FetchedAt: now, StaleAfter: now.AddMinutes(10))
                    };
                    foreach (var identity in new[] { "title", "note", "missing", "long" }) {
                        var profile = original.Accounts[0].Profile with {
                            Note = identity == "note" ? "工作账号" : null,
                            Email = identity == "missing" ? null : identity == "long" ? new string('a', 120) + "@example.test" : "personal@example.test"
                        };
                        client.State = original with { Accounts = [original.Accounts[0] with { Profile = profile, SubscriptionView = presentation }] };
                        window.Navigate(page);
                        Render(window, Path.Combine(output, "plan-badge-" + page + ".png"));
                        var badge = All<Border>(window).Single(b => AutomationName(b) == "自动套餐：" + expected);
                        var line = (Grid)badge.Parent;
                        var address = line.Children.OfType<TextBlock>().Single();
                        Assert(Grid.GetColumn(address) == 1 && badge.ActualWidth > 0 && address.ActualWidth > 0,
                            "Plan badge must appear immediately before the account identity in both views.");
                        Assert(address.TranslatePoint(new Point(), window).X >= badge.TranslatePoint(new Point(), window).X + badge.ActualWidth,
                            "Badge must not overlap the email, including long addresses.");
                        if (identity == "note") Assert(address.Text == profile.Email, "With a note, the badge belongs on the email line.");
                        if (plan == "stale") Assert(badge.ToolTip is string tip && tip.Contains("Network timeout") && tip.Contains("待更新"),
                            "Cached plan badges must explain their stale state and refresh failure.");
                    }
                }
            }
        }
        finally { window.CloseForExit(); }
        Console.WriteLine("PASS: automatic plan badges in home and management, subscription states, notes, missing and long emails.");
    }

    private static void VerifyTwoFactorUI(string output)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(29);
        var client = new FixtureClient();
        var main = new MainWindow(client, native: FixtureSettings(), clock: () => now);
        TwoFactorWindow Tool() => Application.Current.Windows.OfType<TwoFactorWindow>().Single();
        T Named<T>(Window window, string name) where T : FrameworkElement => All<T>(window).Single(c => c.Name == name);
        void Click(Window window, string name) => Named<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try {
            Render(main, Path.Combine(output, "accounts-2fa-zh.png"));
            var entry = All<Button>(main).Single(b => AutomationName(b) == "2FA");
            entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var tool = Tool(); tool.UpdateLayout();
            Assert(tool.IsVisible && main.IsEnabled && tool.ShowInTaskbar && !tool.Topmost && tool.Icon != null,
                "2FA must open a nonmodal taskbar window with the application icon.");
            var input = Named<TextBox>(tool, "TwoFactorSecret");
            var code = Named<TextBlock>(tool, "TwoFactorCode");
            var copy = Named<Button>(tool, "CopyTwoFactorCode");
            Assert(input.Text == "" && !copy.IsEnabled && tool.IsTimerRunning, "2FA must start empty with a running refresh timer.");
            tool.WindowState = WindowState.Minimized;
            entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(ReferenceEquals(tool, Tool()) && tool.WindowState == WindowState.Normal, "Repeated open must restore the same window.");
            input.Text = "ER5HB5I72UDKN4VTRQI4HOLHYS7HHEZ2";
            Assert(code.Text == "132976" && copy.IsEnabled && Named<ProgressBar>(tool, "TwoFactorProgress").Value == 1,
                "A valid secret must immediately display its code and remaining time.");
            now = now.AddSeconds(1);
            var frame = new DispatcherFrame();
            var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            wait.Tick += (_, _) => { wait.Stop(); frame.Continue = false; };
            wait.Start(); Dispatcher.PushFrame(frame);
            Assert(code.Text == "766595" && Named<ProgressBar>(tool, "TwoFactorProgress").Value == 30,
                "The time-step boundary must refresh the code and countdown.");
            now = DateTimeOffset.FromUnixTimeSeconds(20000000000); tool.RefreshCode();
            Assert(code.Text == "803698", "Refresh must recover directly after sleep or a large clock change.");
            now = DateTimeOffset.FromUnixTimeSeconds(29); tool.RefreshCode();
            Assert(code.Text == "132976", "Refresh must also handle a clock adjustment backwards.");
            input.Text = "invalid!";
            Assert(code.Text == "------" && !copy.IsEnabled && Named<ProgressBar>(tool, "TwoFactorProgress").Value == 0
                && Named<TextBlock>(tool, "TwoFactorStatus").Text.Contains("无效"), "Invalid input must remove all old code state.");
            input.Text = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
            Render(tool, Path.Combine(output, "two-factor-zh.png"));
            Click(tool, "ClearTwoFactorSecret");
            Assert(input.Text == "" && code.Text == "------" && !copy.IsEnabled && !input.CanUndo, "Clear must reset the input and code without retaining an undo copy.");
            input.Text = "MY======";
            main.Close();
            Assert(!main.IsVisible && tool.IsVisible && tool.IsTimerRunning, "Hiding the main window must leave the tool usable.");
            tool.Close();
            Assert(input.Text == "" && code.Text == "------" && !tool.IsTimerRunning, "Closing must clear secrets and stop the timer.");
            main.OpenTwoFactorWindow(); var reopened = Tool(); reopened.UpdateLayout();
            Assert(!ReferenceEquals(tool, reopened) && Named<TextBox>(reopened, "TwoFactorSecret").Text == "", "Reopening must create an empty tool.");
            main.CloseForExit();
            Assert(!reopened.IsVisible && !reopened.IsTimerRunning, "Application exit must close the tool and its timer.");
        }
        finally {
            foreach (var tool in Application.Current.Windows.OfType<TwoFactorWindow>().ToArray()) tool.Close();
            if (Application.Current.Windows.OfType<MainWindow>().Contains(main)) main.CloseForExit();
        }

        string? copied = null;
        var clipboardBusy = false;
        var copyTool = new TwoFactorWindow(() => now, value => {
            if (clipboardBusy) throw new System.Runtime.InteropServices.ExternalException("Clipboard busy");
            copied = value;
        });
        try {
            copyTool.Show(); copyTool.UpdateLayout();
            Named<TextBox>(copyTool, "TwoFactorSecret").Text = "ER5HB5I72UDKN4VTRQI4HOLHYS7HHEZ2";
            now = DateTimeOffset.FromUnixTimeSeconds(30);
            Click(copyTool, "CopyTwoFactorCode");
            Assert(copied == "766595" && Named<TextBlock>(copyTool, "TwoFactorStatus").Text == "验证码已复制。",
                "Copy must recompute at click time, even before the timer refreshes.");
            clipboardBusy = true;
            Click(copyTool, "CopyTwoFactorCode");
            Assert(Named<TextBlock>(copyTool, "TwoFactorStatus").Text.Contains("剪贴板暂时不可用"), "Clipboard failure must allow retry.");
            clipboardBusy = false;
            Click(copyTool, "CopyTwoFactorCode");
            now = now.AddSeconds(4); copyTool.RefreshCode();
            Assert(Named<TextBlock>(copyTool, "TwoFactorStatus").Text == "", "Copy feedback must expire.");
            Named<TextBox>(copyTool, "TwoFactorSecret").Text = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
            Render(copyTool, Path.Combine(output, "two-factor-copy-zh.png"));
        }
        finally { copyTool.Close(); }
        Console.WriteLine("PASS: 2FA window reuse, code refresh, validation, clipboard feedback, cleanup and main-window independence.");

        static string AutomationName(DependencyObject value) => System.Windows.Automation.AutomationProperties.GetName(value);
    }

    private static void VerifyHomeSearchUI(string output)
    {
        var client = new FixtureClient();
        var window = new MainWindow(client, native: FixtureSettings());
        Button SearchButton() => All<Button>(window).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "搜索账号");
        void Click(string name) {
            window.UpdateLayout();
            All<Button>(window).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
        }
        bool Highlighted() => ReferenceEquals(SearchButton().BorderBrush, window.FindResource("Accent"));
        try {
            window.Show(); window.UpdateLayout();
            Assert(!All<TextBox>(window).Any() && !All<Button>(window).Any(b => System.Windows.Automation.AutomationProperties.GetName(b) == "筛选与排序"), "Home search panel must initially be absent, without reserved space.");
            var manage = All<Button>(window).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "管理账号");
            var settings = All<Button>(window).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "设置");
            Assert(manage.TranslatePoint(new Point(), window).X < SearchButton().TranslatePoint(new Point(), window).X
                && SearchButton().TranslatePoint(new Point(), window).X < settings.TranslatePoint(new Point(), window).X, "Search icon must sit between Manage and Settings.");
            Assert(!Highlighted(), "Search icon starts without active-condition highlight.");
            var collapsedHeight = window.ActualHeight;
            Click("搜索账号");
            Assert(All<TextBox>(window).Single().IsKeyboardFocused, "Expanding search must focus the input.");
            Assert(window.ActualHeight > collapsedHeight, "Collapsed search must release its layout space.");
            All<TextBox>(window).Single().Text = "studio"; window.UpdateLayout();
            Assert(Highlighted(), "Active search must highlight the icon.");
            Click("搜索账号");
            Assert(!All<TextBox>(window).Any() && Highlighted() && SearchButton().ToolTip.ToString()!.Contains("正在生效"), "Collapsed active query must remain highlighted and explained.");
            Assert(All<TextBlock>(window).Any(t => t.Text == "studio@example.test") && !All<TextBlock>(window).Any(t => t.Text == "personal@example.test"), "Collapsing must preserve the filtered results.");
            window.RefreshIfVisible(); window.UpdateLayout();
            Assert(!All<TextBox>(window).Any(), "Background refresh must not reopen search.");
            window.Navigate("manage"); window.UpdateLayout();
            Assert(All<TextBox>(window).Single().Text == "studio", "Management always shows search and preserves the query.");
            window.Navigate("accounts"); window.UpdateLayout();
            Assert(!All<TextBox>(window).Any(), "Page navigation must preserve the collapsed home state.");
            Click("搜索账号");
            Assert(All<TextBox>(window).Single().Text == "studio", "Reopening must retain the search text.");
            Render(window, Path.Combine(output, "home-search-expanded-zh.png"));
            Click("清除条件");
            Assert(All<TextBox>(window).Any() && !Highlighted(), "Clear must restore defaults and keep the panel open.");
            Click("筛选与排序");
            var sort = All<ComboBox>(window).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "排序");
            sort.SelectedIndex = 2; window.UpdateLayout();
            Assert(Highlighted(), "Nondefault sorting must highlight the search icon.");
            Click("搜索账号");
            Assert(!All<ComboBox>(window).Any() && Highlighted(), "Collapsing must hide expanded filter controls and preserve sorting.");
            Render(window, Path.Combine(output, "home-search-collapsed-active-zh.png"));
            Click("搜索账号");
            Assert(All<ComboBox>(window).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "排序").SelectedIndex == 2, "Reopening must preserve sort selection.");
            Click("清除条件");
            window.Navigate("manage"); window.Navigate("accounts"); window.UpdateLayout();
            Assert(All<TextBox>(window).Any() && !Highlighted(), "Page navigation must also preserve the expanded state.");
        } finally { window.CloseForExit(); }
        var restarted = new MainWindow(new FixtureClient(), native: FixtureSettings());
        try {
            restarted.Show(); restarted.UpdateLayout();
            Assert(!All<TextBox>(restarted).Any(), "A new window session defaults to collapsed search.");
        } finally { restarted.CloseForExit(); }
    }

    private static void VerifyOrganizationUI(string output)
    {
        var client = new FixtureClient();
        var tag = Guid.NewGuid(); var group = Guid.NewGuid();
        client.State = client.State with { Tags = new[] { new AccountCategory(tag, "满血", true) }.Concat(new[] { "降智", "日抛", "试用" }.Select(name => new AccountCategory(Guid.NewGuid(), name, true))).ToArray(), Groups = [new(group, "工作组")],
            Accounts = client.State.Accounts.Select((r, i) => i == 0 ? r with { Profile = r.Profile with { TagIDs = [tag], GroupID = group } } : r).ToArray() };
        var window = new MainWindow(client, native: FixtureSettings());
        void Click(string name) {
            window.UpdateLayout();
            All<Button>(window).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
        }
        TextBox Search() => All<TextBox>(window).Single();
        try {
            window.Show(); window.UpdateLayout();
            Assert(All<TextBlock>(window).Any(t => t.Text == "满血"), "Account tags must render as badges.");
            Click("搜索账号");
            Search().Text = "studio"; window.UpdateLayout();
            Assert(All<TextBlock>(window).Any(t => t.Text == "studio@example.test") && !All<TextBlock>(window).Any(t => t.Text == "personal@example.test"), "Search must filter visible accounts.");
            Assert(Search().IsKeyboardFocused, "Search rerender must preserve input focus.");
            Search().Select(1, 2);
            window.RefreshIfVisible(); window.UpdateLayout();
            Assert(Search().IsKeyboardFocused && Search().SelectionStart == 1 && Search().SelectionLength == 2 && Search().Text == "studio", "Background refresh must preserve search focus, text and selection.");
            Search().Text = "nothing matches"; window.UpdateLayout();
            Assert(All<TextBlock>(window).Any(t => t.Text == "没有符合条件的账号"), "Search must distinguish empty results.");
            Click("清除条件"); window.Navigate("manage"); window.UpdateLayout();
            Click("批量操作"); window.UpdateLayout(); Click("全选当前结果"); window.UpdateLayout();
            Assert(All<CheckBox>(window).Count(c => c.IsChecked == true) == 2, "Select visible must select all displayed accounts.");
            Search().Text = "personal"; window.UpdateLayout();
            Assert(All<CheckBox>(window).All(c => c.IsChecked != true), "Changing query must clear selection.");
            Assert(!All<TextBlock>(window).Any(t => System.Windows.Automation.AutomationProperties.GetName(t) == "拖动调整顺序"), "Filtered batch view must disable reorder.");
            Click("退出批量"); Click("清除条件"); Click("筛选与排序"); window.UpdateLayout();
            All<CheckBox>(window).Single(c => c.Content as string == "满血").IsChecked = true; window.UpdateLayout();
            Assert(!All<TextBlock>(window).Any(t => t.Text == "studio@example.test"), "Tag filters must restrict account results.");
            Render(window, Path.Combine(output, "account-filters-zh.png"));
            Click("清除条件"); Click("编辑账号资料"); window.UpdateLayout();
            Assert(All<CheckBox>(window).Single(c => c.Content as string == "满血").IsChecked == true, "Editor must load saved tags.");
            All<TextBox>(window).Single().Text = "分类草稿";
            window.RefreshIfVisible();
            Assert(All<TextBox>(window).Single().Text == "分类草稿", "Refresh must preserve account draft.");
            Render(window, Path.Combine(output, "account-details-zh.png"));
            Click("保存资料"); window.UpdateLayout();
            Assert(client.State.Accounts[0].Profile.TagIDs?.Contains(tag) == true && client.State.Accounts[0].Profile.GroupID == group, "Saving details must retain tag/group IDs.");
            Click("标签与分组管理"); Render(window, Path.Combine(output, "account-categories-zh.png"));
            Assert(All<TextBlock>(window).Count(t => new[] { "降智", "满血", "日抛", "试用" }.Contains(t.Text)) == 4,
                "Category management must show all four retained built-in tags.");
            Assert(All<Button>(window).Count(b => System.Windows.Automation.AutomationProperties.GetName(b) == "删除") == 1, "Only the custom group exposes delete; four built-in tags expose none.");
            Click("返回");
            Assert(window.CurrentPage == "manage", "Category management must return to the management page.");
        } finally { window.CloseForExit(); }
    }

    private static async Task VerifyNativeSettingsUpdateFlowsAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "switcher-ui-update-checks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var updatesRoot = Path.Combine(root, "updates");

            var payload = new byte[64_000];
            Random.Shared.NextBytes(payload);
            var (manifestJson, pubSpki) = MakeSignedUpdate(payload);

            // 1. Read-only install directory opens release page fallback.
            Uri? openedFallback = null;
            var readOnlySettings = new NativeSettings(
                _ => new HttpClient(new StubUpdateHandler(manifestJson, () => new ByteArrayContent(payload))),
                _ => false,
                _ => null,
                uri => openedFallback = uri,
                () => @"C:\Program Files\Codex\Codex.exe",
                pubSpki, settingsKey: UiRegistryRoot + @"\UpdateFlows");
            await readOnlySettings.CheckUpdatesAsync();
            Assert(readOnlySettings.AvailableUpdate != null, "Signed update manifest must populate AvailableUpdate.");
            await readOnlySettings.InstallUpdateAsync(
                new UpdateRestartHooks(() => true, () => { }, () => Task.CompletedTask),
                relaunchInBackground: false,
                updatesRoot);
            Assert(readOnlySettings.UpdateError == "update_readonly_fallback", "Read-only directory must set fallback error.");
            Assert(openedFallback == readOnlySettings.AvailableUpdate!.ReleaseNotesUri, "Read-only fallback must open release notes.");

            // 2. Signature / checksum mismatch cleans staging directory and reports update_verify_failed.
            var corrupted = (byte[])payload.Clone();
            corrupted[0] ^= 0xFF;
            var tamperSettings = new NativeSettings(
                _ => new HttpClient(new StubUpdateHandler(manifestJson, () => new ByteArrayContent(corrupted))),
                _ => true,
                _ => null,
                _ => { },
                () => @"C:\Writable\Codex.exe",
                pubSpki, settingsKey: UiRegistryRoot + @"\UpdateFlows");
            await tamperSettings.CheckUpdatesAsync();
            await tamperSettings.InstallUpdateAsync(
                new UpdateRestartHooks(() => true, () => { }, () => Task.CompletedTask),
                relaunchInBackground: false,
                updatesRoot);
            Assert(tamperSettings.UpdateError == "update_verify_failed" && !tamperSettings.IsInstalling,
                "Tampered payload must surface update_verify_failed.");
            Assert(!Directory.EnumerateDirectories(updatesRoot).Any(), "Tampered update must remove staging directory.");

            // 3. Cancellation clears error and cleans staging directory.
            NativeSettings? cancelTarget = null;
            cancelTarget = new NativeSettings(
                _ => new HttpClient(new StubUpdateHandler(manifestJson, () =>
                {
                    var content = new StreamContent(new CancelTriggeringStream(payload, () => cancelTarget!.CancelUpdate()));
                    content.Headers.ContentLength = payload.Length;
                    return content;
                })),
                _ => true,
                _ => null,
                _ => { },
                () => @"C:\Writable\Codex.exe",
                pubSpki, settingsKey: UiRegistryRoot + @"\UpdateFlows");
            await cancelTarget.CheckUpdatesAsync();
            await cancelTarget.InstallUpdateAsync(
                new UpdateRestartHooks(() => true, () => { }, () => Task.CompletedTask),
                relaunchInBackground: false,
                updatesRoot);
            Assert(cancelTarget.UpdateError == null && !cancelTarget.IsInstalling && cancelTarget.DownloadPercent == null,
                "Cancelled update must clear state cleanly without error.");
            Assert(!Directory.EnumerateDirectories(updatesRoot).Any(), "Cancelled update must remove staging directory.");

            // 4. Refused restart cleans staging directory without calling Complete.
            var completed = false;
            var refusedSettings = new NativeSettings(
                _ => new HttpClient(new StubUpdateHandler(manifestJson, () => new ByteArrayContent(payload))),
                _ => true,
                _ => null,
                _ => { },
                () => @"C:\Writable\Codex.exe",
                pubSpki, settingsKey: UiRegistryRoot + @"\UpdateFlows");
            await refusedSettings.CheckUpdatesAsync();
            await refusedSettings.InstallUpdateAsync(
                new UpdateRestartHooks(() => false, () => { }, () => { completed = true; return Task.CompletedTask; }),
                relaunchInBackground: false,
                updatesRoot);
            Assert(!completed && !refusedSettings.IsInstalling && refusedSettings.UpdateError != null
                && !Directory.EnumerateDirectories(updatesRoot).Any(),
                "Refused restart must report the problem and clean the staging directory.");

            // 5. Helper launch failure cancels restart reservation, deletes staging, and surfaces original error.
            var cancelledReservation = false;
            var helperFailSettings = new NativeSettings(
                _ => new HttpClient(new StubUpdateHandler(manifestJson, () => new ByteArrayContent(payload))),
                _ => true,
                _ => throw new IOException("helper start blocked"),
                _ => { },
                () => @"C:\Writable\Codex.exe",
                pubSpki, settingsKey: UiRegistryRoot + @"\UpdateFlows");
            await helperFailSettings.CheckUpdatesAsync();
            await helperFailSettings.InstallUpdateAsync(
                new UpdateRestartHooks(() => true, () => cancelledReservation = true, () => { completed = true; return Task.CompletedTask; }),
                relaunchInBackground: false,
                updatesRoot);
            Assert(cancelledReservation && !completed && !helperFailSettings.IsInstalling,
                "Helper launch failure must release restart reservation and restore non-installing state.");
            Assert(helperFailSettings.UpdateError == "helper start blocked",
                "Helper launch failure must preserve the launch error message.");
            Assert(!Directory.EnumerateDirectories(updatesRoot).Any(),
                "Helper launch failure must clean staging directory.");

            // 6. Successful helper handoff transfers staging directory ownership and triggers Complete.
            var handoffCompleted = false;
            string[]? helperArgs = null;
            var handoffSettings = new NativeSettings(
                _ => new HttpClient(new StubUpdateHandler(manifestJson, () => new ByteArrayContent(payload))),
                _ => true,
                psi => { helperArgs = [.. psi.ArgumentList]; return new Process(); },
                _ => { },
                () => @"C:\Writable\Codex.exe",
                pubSpki, settingsKey: UiRegistryRoot + @"\UpdateFlows");
            await handoffSettings.CheckUpdatesAsync();
            await handoffSettings.InstallUpdateAsync(
                new UpdateRestartHooks(() => true, () => Assert(false, "Successful handoff must not cancel."), () => { handoffCompleted = true; return Task.CompletedTask; }),
                relaunchInBackground: true,
                updatesRoot);
            Assert(handoffCompleted && helperArgs != null && helperArgs.Contains("--apply-update") && helperArgs.Contains("--background"),
                "Successful handoff must launch helper and invoke Complete.");
            Assert(Directory.EnumerateDirectories(updatesRoot).Count() == 1,
                "Successful handoff must leave staging directory for the launched helper.");
        }
        finally
        {
            if (Directory.Exists(root)) SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root);
        }
    }

    private static (string Manifest, string PublicKey) MakeSignedUpdate(byte[] payload)
    {
        const string version = "9.9.9";
        const string tag = "v9.9.9";
        var url = $"https://github.com/{WindowsUpdater.Repository}/releases/download/{tag}/{WindowsUpdater.AssetName}";
        var sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signature = Convert.ToBase64String(key.SignData(
            WindowsUpdater.CanonicalPayload(version, tag, url, payload.Length, sha256),
            HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var manifest = JsonSerializer.Serialize(new {
            version, tag, url, size = payload.Length, sha256, signature,
            releaseNotesUrl = $"https://github.com/{WindowsUpdater.Repository}/releases/tag/{tag}"
        });
        return (manifest, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    private sealed class StubUpdateHandler(string manifestJson, Func<HttpContent> downloadContent) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsoluteUri == WindowsUpdater.FeedUrl)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(manifestJson, Encoding.UTF8, "application/json"),
                });
            }
            var content = downloadContent();
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class CancelTriggeringStream(byte[] payload, Action triggerCancel) : Stream
    {
        private bool sentFirstChunk;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => payload.Length;
        public override long Position { get => sentFirstChunk ? 1024 : 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!sentFirstChunk)
            {
                sentFirstChunk = true;
                var chunk = Math.Min(1024, buffer.Length);
                payload.AsMemory(0, chunk).CopyTo(buffer);
                return chunk;
            }
            triggerCancel();
            await Task.Delay(5000, cancellationToken);
            return 0;
        }
    }
    private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static IEnumerable<T> All<T>(DependencyObject parent) where T : DependencyObject {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) {
            var child = VisualTreeHelper.GetChild(parent, i); if (child is T match) yield return match;
            foreach (var descendant in All<T>(child)) yield return descendant;
        }
    }
    private static void Render(Window window, string path) {
        window.Show(); window.UpdateLayout();
        var frame = new DispatcherFrame(); window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame);
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * 2), (int)Math.Ceiling(window.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        var visual = new DrawingVisual(); using (var drawing = visual.RenderOpen()) drawing.DrawRectangle(new VisualBrush(window), null, new Rect(0, 0, window.ActualWidth, window.ActualHeight));
        bitmap.Render(visual); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
    private sealed class FixtureClient : IAccountClient {
        public Task OrganizeAsync(OrganizationChange change) {
            if (change.Action == "details") {
                State = State with { Accounts = State.Accounts.Select(row => (change.AccountIDs ?? []).Contains(row.Profile.Id)
                    ? row with { Profile = row.Profile with { Note = string.IsNullOrWhiteSpace(change.Note) ? null : change.Note.Trim(), TagIDs = change.TagIDs, GroupID = change.GroupID }, Title = null } : row).ToArray() };
            }
            return Task.CompletedTask;
        }
        public event Action? Changed;
        public void RaiseChanged() => Changed?.Invoke();
        public List<string> Commands { get; } = [];
        public Func<string, Task>? CommandHandler { get; set; }
        public AccountSnapshot State { get; set; }
        public ApplicationLog MessageLog { get; set; } = new();
        public string? DesktopResumeStatus { get; set; }
        public DesktopHandoffState? DesktopHandoff { get; set; }
        public int EndWaitingCalls { get; private set; }
        public void EndDesktopWaiting() {
            EndWaitingCalls++;
            if (DesktopHandoff != null) DesktopHandoff = DesktopHandoff with { Stage = "正在结束等待", CanEndWaiting = false };
            RaiseChanged();
        }
        public FixtureClient() {
            var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
            var time = new DateTimeOffset(2026, 9, 15, 9, 25, 0, TimeSpan.FromHours(8));
            var until = new DateTimeOffset(2099, 10, 17, 12, 0, 0, TimeSpan.Zero);
            var personalSub = new SubscriptionPresentation(
                "activeUntil", ActiveUntil: until, PlanType: "plus", IsActive: true,
                FetchedAt: time, StaleAfter: time.AddSeconds(600),
                RequiresUpdateImmediately: false, IsWaitingForRefresh: false, RefreshError: null,
                AutoRenew: "yes", PaymentDelinquent: "no",
                HistoricalActiveUntil: until, HistoricalLastChecked: time);
            var studioSub = new SubscriptionPresentation(
                "pending", RequiresUpdateImmediately: true, RefreshError: "Network timeout",
                HistoricalActiveUntil: until, HistoricalLastChecked: time);
            State = new([
                new(new(id, "Personal", "personal@example.test"), "P", new(83, time, 91, time.AddHours(-2), 2), null,
                    "loaded", SubscriptionView: personalSub),
                new(new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Studio", "studio@example.test"), "S", new(56, time.AddHours(1), 68, time.AddHours(-1)), null,
                    SubscriptionView: studioSub)
            ], id, new(ShowsFiveHourUsage: false), false, false, true, null, new() {
                ["usage"] = "用量", ["resets"] = "重置于", ["reset_credits"] = "重置次数", ["unknown"] = "未知", ["left"] = "% 剩余", ["manage"] = "管理账号", ["settings"] = "设置", ["quit"] = "退出应用",
                ["subscription_live_pending"] = "订阅日期：待同步", ["subscription_live_until"] = "有效至 %@",
                ["subscription_live_active"] = "订阅已生效", ["subscription_live_inactive"] = "无有效订阅",
                ["subscription_live_free"] = "免费方案", ["subscription_live_needs_update"] = "待更新",
                ["subscription_live_source"] = "数据来源：ChatGPT 订阅服务", ["subscription_live_updated"] = "更新于 %@",
                ["subscription_live_plan"] = "方案：%@", ["subscription_live_status_active"] = "订阅状态：已生效",
                ["subscription_live_status_inactive"] = "订阅状态：未生效", ["subscription_live_renew_on"] = "自动续费：已开启",
                ["subscription_live_renew_off"] = "自动续费：未开启", ["subscription_live_renew_unknown"] = "自动续费：未知",
                ["subscription_live_delinquent_yes"] = "欠费状态：是", ["subscription_live_delinquent_no"] = "欠费状态：否",
                ["subscription_live_delinquent_unknown"] = "欠费状态：未知", ["subscription_live_last_success"] = "上次成功更新时间：%@",
                ["subscription_live_never_succeeded"] = "更新时间：尚未成功同步", ["subscription_live_stale_hint"] = "待更新。当前显示的是上次成功同步的结果。",
                ["subscription_live_refresh_failed"] = "刷新失败：%@", ["subscription_live_history"] = "历史登录快照（非实时）：有效至 %@；最近核验于 %@。",
                ["subscription_refresh_pending"] = "正在等待更新订阅信息。",
                ["accounts"] = "账号", ["drag_to_reorder"] = "拖动调整顺序", ["back"] = "返回", ["active"] = "当前", ["remove"] = "移除", ["add_account"] = "添加账号",
                ["sign_in_hint"] = "将打开浏览器进行 Codex 登录。", ["register_current_account"] = "登记当前登录账号",
                ["edit_account_note"] = "编辑账号资料", ["account_note"] = "账号备注",
                ["save_account_note"] = "保存资料", ["account_note_hint"] = "留空可移除备注。",
                ["settings_general"] = "通用", ["settings_updates"] = "软件更新", ["launch_at_login"] = "登录时自动启动",
                ["low_usage_reminder"] = "低额度提醒", ["low_usage_off"] = "关闭",
                ["settings_automation"] = "自动化", ["auto_reset"] = "到期前自动使用 reset",
                ["auto_reset_hint"] = "到期前 10 分钟自动使用所有已保存账号的 reset；应用须运行且电脑保持唤醒。", ["open_reset_log"] = "打开日志文件夹",
                ["show_menu_bar_percentage"] = "在菜单栏显示百分比", ["show_tray_percentage"] = "在系统托盘显示百分比", ["status_bar_usage_window"] = "状态栏显示额度",
                ["status_bar_usage_window_hint"] = "账号没有 5 小时额度时，状态栏百分比和低额度提醒使用 7 天额度。",
                ["show_five_hour_usage"] = "显示 5 小时用量",
                ["remove_body_windows"] = "此操作只会移除这台电脑上保存的本地账号档案。",
                ["five_hour"] = "5 小时", ["weekly"] = "7 天",
                ["automatically_check_updates"] = "自动检查更新", ["update_check_hint"] = "每小时检查一次，有新版本时显示蓝点。",
                ["update_available"] = "发现新版本 %@", ["update_action"] = "更新…", ["update_installing"] = "正在安装…",
                ["update_downloading"] = "正在下载更新… %@%", ["update_download_failed"] = "更新下载失败。",
                ["update_verify_failed"] = "更新签名校验失败，已丢弃安装包。", ["update_readonly_fallback"] = "当前目录不可写，已改为打开下载页面。",
                ["current_version"] = "当前版本 %@", ["check_for_updates"] = "检查更新", ["cancel"] = "取消", ["switch"] = "切换账号",
                ["switch_title"] = "切换到 %@？", ["switch_body_windows"] = "将强制结束 Codex Desktop 及其子进程，然后重新打开 Desktop。正在运行的任务会被中断，未保存的状态可能丢失。请先完成或停止 Desktop 任务再切换。独立启动的 CLI 会话保持运行，新 CLI 会话将使用所选账号。"
            });
        }
        public Task SetLowUsageThresholdAsync(int? threshold)
        {
            Commands.Add("lowUsageThreshold:" + threshold);
            return Task.CompletedTask;
        }
        public Task SetAutoSwitchSettingsAsync(AutoSwitchPreferences settings)
        {
            State = State with { Settings = State.Settings with { AutoSwitch = settings } };
            return Task.CompletedTask;
        }
        public Task SetAccountNoteAsync(Guid accountID, string note)
        {
            var normalized = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            State = State with {
                Accounts = State.Accounts.Select(row => row.Profile.Id == accountID
                    ? row with { Profile = row.Profile with { Note = normalized }, Title = null } : row).ToArray(),
            };
            return Task.CompletedTask;
        }
        public Task CommandAsync(string command, Guid? accountID = null, bool? value = null, string? language = null,
            Guid? targetAccountID = null) {
            Commands.Add(command + ":" + (language ?? value?.ToString()));
            return CommandHandler?.Invoke(command) ?? Task.CompletedTask;
        }
    }
}
