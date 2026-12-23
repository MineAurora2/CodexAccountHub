using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CodexAccountSwitcher.Core;

namespace CodexAccountSwitcher;

public sealed partial class MainWindow
{
    private int selectedSettingsTab;
    private TabControl? settingsTabs;

    private void Settings(StackPanel body)
    {
        var tabs = new TabControl {
            Style = (Style)FindResource("SettingsTabs"),
            Margin = new Thickness(12, 0, 12, 0),
            Height = Math.Max(200, (ActualHeight > 0 ? ActualHeight : Height) - 160),
        };
        settingsTabs = tabs;
        AutomationProperties.SetName(tabs, "设置分类");
        AddTab(T("settings_general"), GeneralSettings());
        AddTab("网络代理", ProxySettings());
        AddTab(T("settings_automation"), AutomationSettings());
        AddTab("更新", UpdateSettings());
        var logsLoaded = selectedSettingsTab == 4;
        AddTab("日志", logsLoaded ? LogsSettings() : SettingsPanel("日志"));
        tabs.SelectedIndex = selectedSettingsTab;
        tabs.SelectionChanged += (_, e) => {
            if (IsHandoffLocked) return;
            if (ReferenceEquals(e.Source, tabs)) {
                selectedSettingsTab = tabs.SelectedIndex;
                if (selectedSettingsTab == 4 && !logsLoaded) {
                    ((Border)((TabItem)tabs.Items[4]).Content).Child = LogsSettings();
                    logsLoaded = true;
                }
            }
        };
        body.Children.Add(tabs);
        var footer = Text("常规设置即时生效；代理修改需保存并重启。", 10.5, muted: true);
        footer.TextWrapping = TextWrapping.Wrap;
        footer.Margin = new Thickness(12, 12, 12, 14);
        body.Children.Add(footer);

        void AddTab(string title, StackPanel content)
        {
            var item = new TabItem {
                Header = title, Style = (Style)FindResource("SettingsTab"),
                Content = new Border {
                    Background = B("ListSurface"), BorderBrush = B("Line"), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6), Padding = new Thickness(12), Child = content,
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
            if (IsHandoffLocked) return;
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

    private Grid SettingsChoice(string title, Control control)
    {
        var label = Text(title); label.TextWrapping = TextWrapping.Wrap;
        label.Margin = new Thickness(0, 0, 10, 0);
        return Pair(label, control);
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
        var usageWindowRow = SettingsChoice(T("status_bar_usage_window"), usageWindow);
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
        var proxyButtons = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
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
        AutoSwitchControls(settings);
        SettingsToggle(settings, "切换账号后自动继续客户端会话", native.AutoContinueDesktopSessions,
            value => native.AutoContinueDesktopSessions = value);
        var resumeHint = Text("默认关闭。切换前记录正在运行或已因额度耗尽暂停的客户端会话，切换成功并启动客户端后在原会话中继续。正常完成、手动停止和未加载的历史会话会跳过，恢复结果记录在日志页。", 10.5, muted: true);
        resumeHint.TextWrapping = TextWrapping.Wrap;
        resumeHint.Margin = new Thickness(0, 0, 0, 10);
        settings.Children.Add(resumeHint);
        SettingsToggle(settings, T("auto_reset"), State.Settings.AutoResetEnabled, value => _ = Run("autoReset", value: value));
        var experimentHint = Text(T("auto_reset_hint"), 10.5, muted: true); experimentHint.TextWrapping = TextWrapping.Wrap; settings.Children.Add(experimentHint);
        var showLogs = Button("查看日志", () => { selectedSettingsTab = 4; Render(preserveScroll: false); });
        showLogs.IsEnabled = true;
        settings.Children.Add(showLogs);
        var lowUsageItems = Enumerable.Range(0, 100).Select(percent => percent == 0 ? T("low_usage_off") : $"{percent}%").ToArray();
        var lowUsage = TrackedComboBox(lowUsageItems, State.Settings.LowUsageThreshold is int threshold and >= 1 and <= 99 ? threshold : 0);
        AutomationProperties.SetName(lowUsage, T("low_usage_reminder"));
        lowUsage.SelectionChanged += async (_, _) => {
            if (lowUsage.SelectedIndex < 0) return;
            try { await client.SetLowUsageThresholdAsync(lowUsage.SelectedIndex == 0 ? (int?)null : lowUsage.SelectedIndex); }
            catch (Exception ex) { localError = ex.Message; Render(preserveScroll: true); }
        };
        var reminderRow = SettingsChoice(T("low_usage_reminder"), lowUsage);
        lowUsage.Width = 100;
        reminderRow.Height = 44;
        settings.Children.Add(reminderRow);

        return settings;
    }

    private void AutoSwitchControls(StackPanel panel)
    {
        var value = State.Settings.EffectiveAutoSwitch;
        SettingsToggle(panel, "低额度自动切换账号", value.Enabled, enabled => Save(value with { Enabled = enabled }));
        var windowValues = new[] { "fiveHour", "weekly" };
        var window = TrackedComboBox(new[] { "5 小时", "每周" }, value.Window == "weekly" ? 1 : 0);
        AddChoice("自动切换判断额度", window);
        window.SelectionChanged += (_, _) => {
            if (window.SelectedIndex >= 0) Save(value with { Window = windowValues[window.SelectedIndex] });
        };
        var strategies = new[] { "quotaPriority", "resetPriority", "sequential" };
        var strategy = TrackedComboBox(new[] { "额度优先", "重置时间优先", "顺序模式" }, Math.Max(0, Array.IndexOf(strategies, value.Strategy)));
        AddChoice("自动切换策略", strategy);
        strategy.SelectionChanged += (_, _) => {
            if (strategy.SelectedIndex >= 0) Save(value with { Strategy = strategies[strategy.SelectedIndex] });
        };
        var threshold = TrackedComboBox(Enumerable.Range(0, 100).Select(number => number + "%").ToArray(), value.Threshold);
        AddChoice("自动切换阈值", threshold);
        threshold.SelectionChanged += (_, _) => {
            if (threshold.SelectedIndex >= 0) Save(value with { Threshold = threshold.SelectedIndex });
        };
        var hint = Text("客户端运行时每分钟检测，剩余 ≤阈值时切换，候选须 >阈值。缺少 5 小时数据时使用周额度；有 5 小时数据但周剩余 <1% 的账号会跳过。无可用账号时发送 Windows 通知。", 10.5, muted: true);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 0, 0, 12);
        panel.Children.Add(hint);
        panel.Children.Add(Rule());

        void AddChoice(string title, ComboBox box)
        {
            box.Width = 120;
            box.IsEnabled = !IsBusy;
            AutomationProperties.SetName(box, title);
            var row = SettingsChoice(title, box);
            row.MinHeight = 42;
            panel.Children.Add(row);
        }
        void Save(AutoSwitchPreferences updated)
        {
            if (IsHandoffLocked) return;
            value = updated;
            _ = SaveAsync(updated);
        }
        async System.Threading.Tasks.Task SaveAsync(AutoSwitchPreferences updated)
        {
            try { await client.SetAutoSwitchSettingsAsync(updated); }
            catch (Exception ex) { localError = ex.Message; Render(preserveScroll: true); }
        }
    }

    private StackPanel UpdateSettings()
    {
        var settings = SettingsPanel(T("settings_updates"));
        var strategies = new[] { SoftwareUpdateStrategy.Silent, SoftwareUpdateStrategy.Notify };
        var strategy = TrackedComboBox(new[] { "后台静默更新", "弹窗提醒更新" }, Array.IndexOf(strategies, native.UpdateStrategy));
        strategy.Width = 140;
        AutomationProperties.SetName(strategy, "更新策略");
        strategy.SelectionChanged += (_, _) => {
            if (IsHandoffLocked || strategy.SelectedIndex < 0) return;
            try { native.UpdateStrategy = strategies[strategy.SelectedIndex]; }
            catch (Exception ex) { localError = ex.Message; Render(preserveScroll: true); }
        };
        var strategyRow = SettingsChoice("更新策略", strategy);
        strategyRow.MinHeight = 44;
        settings.Children.Add(strategyRow);
        var strategyHint = Text(native.UpdateStrategy == SoftwareUpdateStrategy.Silent
            ? "发现新版本后在后台下载并校验，不打断使用。退出软件后自动安装，下次启动使用新版本。"
            : "发现新版本后弹窗提醒，确认后下载、安装并重启。", 10.5, muted: true);
        strategyHint.TextWrapping = TextWrapping.Wrap;
        strategyHint.Margin = new Thickness(0, 0, 0, 8);
        settings.Children.Add(strategyHint);
        var frequencies = new[] { UpdateCheckFrequency.Hourly, UpdateCheckFrequency.Daily, UpdateCheckFrequency.Weekly, UpdateCheckFrequency.Never };
        var frequency = TrackedComboBox(new[] { "一小时", "一天", "一周", "不检查" }, Array.IndexOf(frequencies, native.UpdateFrequency));
        frequency.Width = 110;
        AutomationProperties.SetName(frequency, "检查频率");
        frequency.SelectionChanged += (_, _) => {
            if (IsHandoffLocked) return;
            if (frequency.SelectedIndex < 0) return;
            try { native.UpdateFrequency = frequencies[frequency.SelectedIndex]; }
            catch (Exception ex) { localError = ex.Message; Render(preserveScroll: true); }
        };
        var frequencyRow = SettingsChoice("检查频率", frequency);
        frequencyRow.Height = 44;
        settings.Children.Add(frequencyRow);
        string hintText;
        Button check;
        if (native.IsInstalling) {
            hintText = native.DownloadPercent is { } pct
                ? T("update_downloading").Replace("%@", pct.ToString(CultureInfo.InvariantCulture))
                : T("update_installing");
            check = Button(T("cancel"), () => native.CancelUpdate());
            check.IsEnabled = native.CanCancelInstall;
        } else if (native.IsPreparingSilentUpdate) {
            hintText = "正在后台下载并校验更新，可继续使用软件。";
            check = Button("后台下载中…", () => { });
            check.IsEnabled = false;
        } else if (native.AvailableUpdate is { } available) {
            hintText = native.UpdateError != null
                ? T(native.UpdateError)
                : native.PreparedUpdateVersion is { } prepared
                    ? $"版本 {prepared} 已就绪。" + (native.UpdateStrategy == SoftwareUpdateStrategy.Silent
                        ? "退出软件后自动安装，下次启动生效。" : "点击更新可立即安装并重启。")
                    : T("update_available").Replace("%@", available.Version.ToString(3));
            check = Button(T("update_action"), async () => await ShowUpdatePromptAsync(manual: true));
            check.IsEnabled = !native.IsChecking && !IsBusy && !refreshingAccounts && !State.IsAddingAccount;
        } else {
            hintText = native.UpdateError != null ? T(native.UpdateError) : native.UpdateFrequency switch {
                UpdateCheckFrequency.Hourly => "每小时检查一次。",
                UpdateCheckFrequency.Daily => "每天检查一次。",
                UpdateCheckFrequency.Weekly => "每周检查一次。",
                _ => "已关闭自动检查，仍可手动检查更新。",
            };
            check = Button(T("check_for_updates"), async () => {
                await native.CheckUpdatesAsync();
                await native.PrepareSilentUpdateAsync(updatesRoot);
            });
            check.IsEnabled = !native.IsChecking && !IsBusy;
        }
        var hint = Text(hintText, 10.5, muted: true); hint.Margin = new Thickness(0, 0, 0, 12); hint.TextWrapping = TextWrapping.Wrap; settings.Children.Add(hint); settings.Children.Add(Rule());
        var version = Pair(Text(T("current_version").Replace("%@", native.Version), 12), check); version.Margin = new Thickness(0, 12, 0, 0); settings.Children.Add(version);
        return settings;
    }
}
