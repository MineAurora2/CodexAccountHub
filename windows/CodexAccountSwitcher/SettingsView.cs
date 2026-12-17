using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodexAccountSwitcher;

public sealed partial class MainWindow
{
    private int selectedSettingsTab;

    private void Settings(StackPanel body)
    {
        var tabs = new TabControl {
            Style = (Style)FindResource("SettingsTabs"),
            Margin = new Thickness(20, 0, 20, 0),
        };
        AutomationProperties.SetName(tabs, "设置分类");
        AddTab(T("settings_general"), GeneralSettings());
        AddTab("网络代理", ProxySettings());
        AddTab(T("settings_automation"), AutomationSettings());
        AddTab("更新", UpdateSettings());
        tabs.SelectedIndex = selectedSettingsTab;
        tabs.SelectionChanged += (_, e) => {
            if (ReferenceEquals(e.Source, tabs)) selectedSettingsTab = tabs.SelectedIndex;
        };
        body.Children.Add(tabs);
        var footer = Text("常规设置即时生效；代理修改需保存并重启。", 10.5, muted: true);
        footer.TextWrapping = TextWrapping.Wrap;
        footer.Margin = new Thickness(20, 12, 20, 18);
        body.Children.Add(footer);

        void AddTab(string title, StackPanel content)
        {
            var item = new TabItem {
                Header = title, Style = (Style)FindResource("SettingsTab"),
                Content = new Border {
                    Background = B("ListSurface"), BorderBrush = B("Line"), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6), Padding = new Thickness(16), Child = content,
                    VerticalAlignment = VerticalAlignment.Top,
                },
            };
            AutomationProperties.SetName(item, title);
            tabs.Items.Add(item);
        }
    }

    private StackPanel SettingsPanel(string title)
    {
        var panel = new StackPanel();
        var heading = Text(title, 15, bold: true);
        heading.Margin = new Thickness(0, 0, 0, 10);
        panel.Children.Add(heading);
        return panel;
    }

    private void SettingsToggle(StackPanel panel, string title, bool current, Action<bool> action)
    {
        var toggle = new CheckBox {
            Style = (Style)FindResource("SettingsSwitch"), IsChecked = current,
            IsEnabled = !IsBusy,
        };
        AutomationProperties.SetName(toggle, title);
        toggle.Click += (_, _) => {
            try { action(toggle.IsChecked == true); }
            catch (Exception ex) { localError = ex.Message; Render(preserveScroll: true); }
        };
        var label = Text(title);
        label.TextWrapping = TextWrapping.Wrap;
        label.Margin = new Thickness(0, 0, 8, 0);
        var row = Pair(label, toggle);
        row.MinHeight = 42;
        panel.Children.Add(row);
    }

    private StackPanel GeneralSettings()
    {
        var settings = SettingsPanel(T("settings_general"));
        SettingsToggle(settings, T("launch_at_login"), native.LaunchAtLogin, value => native.LaunchAtLogin = value);
        SettingsToggle(settings, "窗口置顶", native.AlwaysOnTop, value => {
            native.AlwaysOnTop = value;
            Topmost = value;
        });
        SettingsToggle(settings, T("show_tray_percentage"), State.Settings.ShowsMenuBarPercentage, value => _ = Run("percentage", value: value));
        var usageWindows = new[] { "fiveHour", "weekly" };
        var usageWindow = TrackedComboBox(new[] { T("five_hour"), T("weekly") }, State.Settings.StatusBarUsageWindow == "fiveHour" ? 0 : 1);
        usageWindow.SelectionChanged += (_, _) => { if (usageWindow.SelectedIndex >= 0) _ = Run("statusBarUsageWindow", language: usageWindows[usageWindow.SelectedIndex]); };
        var usageWindowRow = Pair(Text(T("status_bar_usage_window")), usageWindow);
        usageWindow.Width = 110;
        AutomationProperties.SetName(usageWindow, T("status_bar_usage_window"));
        usageWindowRow.Height = 44; settings.Children.Add(usageWindowRow);
        SettingsToggle(settings, T("show_five_hour_usage"), State.Settings.ShowsFiveHourUsage, value => _ = Run("fiveHour", value: value));
        var usageWindowHint = Text(T("status_bar_usage_window_hint"), 10.5, muted: true);
        usageWindowHint.TextWrapping = TextWrapping.Wrap;
        usageWindowHint.Margin = new Thickness(0, 0, 0, 6);
        settings.Children.Add(usageWindowHint);

        return settings;
    }

    private StackPanel ProxySettings()
    {
        var settings = SettingsPanel("网络代理");
        SettingsToggle(settings, "启用 HTTP 代理", proxyDraftEnabled, value => proxyDraftEnabled = value);
        var proxyAddress = new TextBox { Text = proxyDraftAddress, Margin = new Thickness(0, 4, 0, 8), Padding = new Thickness(6), IsEnabled = !IsBusy };
        AutomationProperties.SetName(proxyAddress, "代理地址");
        proxyAddress.TextChanged += (_, _) => proxyDraftAddress = proxyAddress.Text;
        settings.Children.Add(Text("代理地址", 12));
        settings.Children.Add(proxyAddress);
        var proxyHint = Text("用于本软件、登录浏览器和 Codex 客户端，仅本机回调不走代理。", 10.5, muted: true);
        proxyHint.TextWrapping = TextWrapping.Wrap; settings.Children.Add(proxyHint);
        var restartHint = Text("修改后需保存并重启软件。", 10.5, muted: true);
        restartHint.Margin = new Thickness(0, 8, 0, 0);
        settings.Children.Add(restartHint);
        var proxyButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
        var testProxy = Button("测试代理", async () => await TestProxyAsync());
        testProxy.IsEnabled &= !State.IsAddingAccount && !native.IsInstalling && !startupProxyChecking;
        proxyButtons.Children.Add(testProxy);
        var saveProxy = Button("保存并重启软件", async () => await SaveProxyAsync());
        saveProxy.SetResourceReference(Control.BackgroundProperty, "Accent");
        var accent = ((SolidColorBrush)B("Accent")).Color;
        var actionInk = accent.R * 0.299 + accent.G * 0.587 + accent.B * 0.114 > 160 ? Brushes.Black : Brushes.White;
        saveProxy.Foreground = actionInk;
        foreach (var text in ((StackPanel)saveProxy.Content).Children.OfType<TextBlock>()) text.Foreground = actionInk;
        saveProxy.Margin = new Thickness(8, 0, 0, 0);
        saveProxy.IsEnabled &= !State.IsAddingAccount && !native.IsInstalling;
        proxyButtons.Children.Add(saveProxy); settings.Children.Add(proxyButtons);
        if (proxyStatus != null) {
            var status = Text(proxyStatus, 10.5, muted: true); status.TextWrapping = TextWrapping.Wrap;
            settings.Children.Add(status);
        }

        return settings;
    }

    private StackPanel AutomationSettings()
    {
        var settings = SettingsPanel(T("settings_automation"));
        SettingsToggle(settings, T("auto_reset"), State.Settings.AutoResetEnabled, value => _ = Run("autoReset", value: value));
        var experimentHint = Text(T("auto_reset_hint"), 10.5, muted: true); experimentHint.TextWrapping = TextWrapping.Wrap; settings.Children.Add(experimentHint);
        settings.Children.Add(Button(T("open_reset_log"), () => {
            try {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dataPath) { UseShellExecute = true });
            } catch (Exception ex) { localError = ex.Message; Render(preserveScroll: true); }
        }));
        var lowUsageItems = Enumerable.Range(0, 100).Select(percent => percent == 0 ? T("low_usage_off") : $"{percent}%").ToArray();
        var lowUsage = TrackedComboBox(lowUsageItems, State.Settings.LowUsageThreshold is int threshold and >= 1 and <= 99 ? threshold : 0);
        AutomationProperties.SetName(lowUsage, T("low_usage_reminder"));
        lowUsage.SelectionChanged += async (_, _) => {
            if (lowUsage.SelectedIndex < 0) return;
            try { await client.SetLowUsageThresholdAsync(lowUsage.SelectedIndex == 0 ? (int?)null : lowUsage.SelectedIndex); }
            catch (Exception ex) { localError = ex.Message; Render(preserveScroll: true); }
        };
        var reminderRow = Pair(Text(T("low_usage_reminder")), lowUsage);
        lowUsage.Width = 100;
        reminderRow.Height = 44;
        settings.Children.Add(reminderRow);

        return settings;
    }

    private StackPanel UpdateSettings()
    {
        var settings = SettingsPanel(T("settings_updates"));
        SettingsToggle(settings, T("automatically_check_updates"), native.AutomaticallyCheckUpdates, value => native.AutomaticallyCheckUpdates = value);
        string hintText;
        Button check;
        if (native.IsInstalling) {
            hintText = native.DownloadPercent is { } pct
                ? T("update_downloading").Replace("%@", pct.ToString(CultureInfo.InvariantCulture))
                : T("update_installing");
            check = Button(T("cancel"), () => native.CancelUpdate());
            check.IsEnabled = native.CanCancelInstall;
        } else if (native.AvailableUpdate is { } available) {
            hintText = native.UpdateError != null
                ? T(native.UpdateError)
                : T("update_available").Replace("%@", available.Version.ToString(3));
            check = Button(T("update_action"), async () => await native.InstallUpdateAsync(
                restartHooks,
                launchedInBackground,
                updatesRoot));
            check.IsEnabled = !IsBusy && !State.IsAddingAccount;
        } else {
            hintText = T(native.UpdateError ?? "update_check_hint");
            check = Button(T("check_for_updates"), async () => await native.CheckUpdatesAsync());
            check.IsEnabled = !native.IsChecking && !IsBusy;
        }
        var hint = Text(hintText, 10.5, muted: true); hint.Margin = new Thickness(0, 0, 0, 12); hint.TextWrapping = TextWrapping.Wrap; settings.Children.Add(hint); settings.Children.Add(Rule());
        var version = Pair(Text(T("current_version").Replace("%@", native.Version), 12), check); version.Margin = new Thickness(0, 12, 0, 0); settings.Children.Add(version);
        return settings;
    }
}
