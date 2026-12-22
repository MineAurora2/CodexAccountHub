using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;

internal static partial class Program
{
    private static void VerifyCompactLayouts(string output)
    {
        var client = new FixtureClient();
        client.State = client.State with {
            Settings = client.State.Settings with { ShowsFiveHourUsage = true },
            Tags = [new(Guid.NewGuid(), "主力账号", true)],
            Groups = [new(Guid.NewGuid(), "日常工作分组")]
        };
        var settings = FixtureSettings("CompactLayouts");
        var window = new MainWindow(client, settings);
        try {
            foreach (var dark in new[] { true, false }) {
                if (settings.DarkAppearance != dark)
                    All<Button>(window).First(b => AutomationName(b) == (dark ? "夜间模式" : "日间模式")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var theme = dark ? "night" : "day";
                foreach (var height in new[] { 560, 440 }) {
                    window.Height = height;
                    foreach (var page in new[] { "accounts", "manage", "add", "twofactor", "settings", "categories" }) {
                        window.Navigate(page);
                        Check(theme + "-" + height + "-" + page);
                        if (page == "manage") {
                            All<Button>(window).First(b => AutomationName(b) == "筛选与排序").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(theme + "-" + height + "-filters");
                            All<Button>(window).First(b => AutomationName(b) == "批量操作").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(theme + "-" + height + "-batch");
                            All<Button>(window).First(b => AutomationName(b) == "退出批量").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            All<Button>(window).First(b => AutomationName(b) == "筛选与排序").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        if (page == "settings") {
                            for (var tab = 0; tab < 5; tab++) {
                                SelectSettingsTab(window, tab);
                                Check(theme + "-" + height + "-settings-" + tab);
                            }
                        }
                    }
                    window.Navigate("manage"); window.UpdateLayout();
                    All<Button>(window).First(b => AutomationName(b) == "编辑账号资料").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(theme + "-" + height + "-edit");
                    window.Navigate("accounts"); window.UpdateLayout();
                    All<Button>(window).Single(b => AutomationName(b) == "studio@example.test").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(theme + "-" + height + "-confirmation");
                }
            }
        } finally { window.CloseForExit(); }
        Console.WriteLine("PASS: compact layout bounds across both themes, 420x560/420x440, all main pages, five settings tabs, editing and confirmation.");

        void Check(string name) {
            Render(window, Path.Combine(output, "layout-" + name + ".png"));
            if (window.CurrentPage == "settings") {
                var pageViewer = All<ScrollViewer>(window).First(viewer => viewer.Content is StackPanel);
                Assert(pageViewer.ScrollableHeight < 1, name + ": settings must keep only the inner content scrollable.");
            }
            foreach (var control in All<Control>(window).Where(c => c.IsVisible && c.ActualWidth > 0 && c is Button or TextBox or ComboBox)) {
                var left = control.TranslatePoint(new Point(), window).X;
                Assert(left >= -1 && left + control.ActualWidth <= window.ActualWidth + 1,
                    $"{name}: {control.GetType().Name} '{AutomationName(control)}' exceeds horizontal bounds ({left}, {control.ActualWidth}).");
            }
        }
    }
}
