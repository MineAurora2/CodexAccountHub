using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;

internal static partial class Program
{
    private static void VerifyCompactAccountView(string output)
    {
        var client = new FixtureClient();
        var tag = Guid.NewGuid();
        client.State = client.State with {
            Tags = [new(tag, "满血", true)],
            Accounts = client.State.Accounts.Select((row, index) => index == 0
                ? row with { Profile = row.Profile with { Note = "工作账号", TagIDs = [tag] } } : row).ToArray()
        };
        var original = client.State;
        var settings = FixtureSettings("Compact");
        var now = new DateTimeOffset(2026, 9, 15, 9, 30, 0, TimeSpan.FromHours(8));
        var window = new MainWindow(client, native: settings, clock: () => now);
        Button Named(string name) => All<Button>(window).Single(button => AutomationName(button) == name);
        void Click(string name) {
            Named(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
        }
        TextBlock Summary() => All<TextBlock>(window).First(text => text.Text.StartsWith("5小时 "));
        void Fits(TextBlock text) {
            var formatted = new FormattedText(text.Text, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, text.Foreground, 1);
            Assert(formatted.WidthIncludingTrailingWhitespace <= text.ActualWidth + 1,
                $"Compact quota text must fit without clipping: {formatted.WidthIncludingTrailingWhitespace} > {text.ActualWidth}: {text.Text}");
        }
        try {
            Render(window, Path.Combine(output, "accounts-full-before-compact-zh.png"));
            var fullHeight = window.ActualHeight;
            Assert(!settings.CompactAccountView, "The first run must default to full account information.");
            var toggle = Named("切换到精简显示");
            var search = Named("搜索账号");
            var twoFactor = Named("2FA");
            var settingsButton = Named("设置");
            Assert(toggle.TranslatePoint(new Point(), window).X >= search.TranslatePoint(new Point(), window).X + search.ActualWidth
                && twoFactor.TranslatePoint(new Point(), window).X >= toggle.TranslatePoint(new Point(), window).X + toggle.ActualWidth
                && settingsButton.TranslatePoint(new Point(), window).X >= twoFactor.TranslatePoint(new Point(), window).X + twoFactor.ActualWidth
                && settingsButton.TranslatePoint(new Point(), window).X + settingsButton.ActualWidth <= window.ActualWidth - 16,
                "The compact button must fit immediately after Search and before 2FA in the 420 DIP header.");
            var heading = All<TextBlock>(window).Single(text => text.Text == "账号");
            Fits(heading);
            Click("切换到精简显示");
            Render(window, Path.Combine(output, "accounts-compact-zh.png"));
            Assert(settings.CompactAccountView && FixtureSettings("Compact").CompactAccountView,
                "Compact view must persist in the isolated native settings.");
            Assert(ReferenceEquals(Named("切换到完整显示").BorderBrush, window.FindResource("Accent"))
                && Named("切换到完整显示").ToolTip as string == "切换到完整显示", "The active button must be highlighted and explain its action.");
            Assert(window.ActualHeight < fullHeight, "Compact rows must release their extra height.");
            Assert(!All<TextBlock>(window).Any(text => text.Text is "P" or "S" or "工作账号" or "满血"
                || text.Text.StartsWith("有效至") || text.Text.StartsWith("重置次数")),
                "Compact rows must hide avatars, note rows, category badges, subscription dates and reset credits.");
            var address = All<TextBlock>(window).Single(text => text.Text == "personal@example.test");
            Assert(address.ToolTip is string tip && tip.Contains("personal@example.test") && tip.Contains("工作账号"),
                "Compact identities must show email and expose the note in the tooltip.");
            var active = Named("personal@example.test");
            var grid = (Grid)active.Content;
            Assert(grid.ColumnDefinitions.Count == 1 && grid.Children.Count == 1
                && ((StackPanel)grid.Children[0]).Children.Count == 2,
                "A compact row must have exactly two lines and no avatar column.");
            Assert(ReferenceEquals(active.Background, window.FindResource("Selected"))
                && All<Border>((Grid)VisualTreeHelper.GetParent(active)).Any(border => border.Width == 3
                    && ReferenceEquals(border.Background, window.FindResource("Accent"))), "The active account must retain its selection markers.");
            var summary = Summary();
            var culture = CultureInfo.GetCultureInfo("zh-CN");
            var fiveHourReset = original.Accounts[0].Usage!.FiveHourResetsAt!.Value.ToLocalTime().ToString("HH:mm", culture);
            var weeklyReset = original.Accounts[0].Usage!.ResetsAt.ToLocalTime().ToString("M月d日 HH:mm", culture);
            Assert(summary.Text.Contains("5小时 91% 重置于 " + fiveHourReset) && summary.Text.Contains("7天 83% 重置于 " + weeklyReset),
                "Compact view must show both remaining percentages and their distinct reset dates even when full-view five-hour usage is disabled.");
            Assert(!All<Grid>(grid).Any(track => AutomationName(track).Contains("%")), "Compact quotas must not contain progress tracks.");
            foreach (var text in All<TextBlock>(window).Where(text => text.Text.StartsWith("5小时 "))) Fits(text);
            Click("personal@example.test");
            Assert(window.CurrentPage == "accounts" && client.Commands.Count == 0, "Clicking the active compact account must keep the list open.");
            Click("studio@example.test");
            Assert(window.CurrentPage == "switch" && client.Commands.Count == 0, "Compact account selection must still require confirmation.");
            window.Navigate("manage"); window.UpdateLayout();
            Assert(All<TextBlock>(window).Any(text => text.Text == "工作账号") && All<TextBlock>(window).Any(text => text.Text == "满血")
                && All<TextBlock>(window).Any(text => text.Text == "P") && !All<TextBlock>(window).Any(text => text.Text.StartsWith("5小时 ")),
                "Management must retain its existing full layout.");
            window.Navigate("accounts"); window.UpdateLayout();
            Click("搜索账号");
            All<TextBox>(window).Single().Text = "studio"; window.UpdateLayout();
            Click("切换到完整显示");
            Assert(All<TextBox>(window).Single().Text == "studio" && !All<TextBlock>(window).Any(text => text.Text == "personal@example.test"),
                "Switching display modes must preserve the search and its results.");
            Click("切换到精简显示");
            window.RefreshIfVisible(); window.UpdateLayout();
            Assert(All<TextBox>(window).Single().Text == "studio" && All<TextBlock>(window).Count(text => text.Text.StartsWith("5小时 ")) == 1,
                "Background refresh must preserve compact mode and its active search.");
            Click("清除条件");
            Click("筛选与排序");
            All<ComboBox>(window).Single(box => AutomationName(box) == "排序").SelectedIndex = 3;
            window.UpdateLayout();
            All<CheckBox>(window).Single(box => box.Content as string == "满血").IsChecked = true;
            window.UpdateLayout();
            Click("切换到完整显示"); Click("切换到精简显示");
            Assert(All<ComboBox>(window).Single(box => AutomationName(box) == "排序").SelectedIndex == 3
                && All<CheckBox>(window).Single(box => box.Content as string == "满血").IsChecked == true
                && All<TextBlock>(window).Count(text => text.Text.StartsWith("5小时 ")) == 1,
                "Display toggles must preserve sorting, tag filters and their results.");
            Click("清除条件"); Click("搜索账号");

            var row = original.Accounts[0];
            foreach (var usage in new Usage?[] {
                row.Usage! with { FiveHourRemainingPercent = 0, RemainingPercent = 100,
                    ResetsAt = new DateTimeOffset(2026, 12, 24, 23, 59, 0, TimeSpan.FromHours(8)) },
                row.Usage! with { FiveHourRemainingPercent = 100, FiveHourResetsAt = null },
                row.Usage! with { FiveHourRemainingPercent = null }, null
            }) {
                client.State = original with { Accounts = [row with { Usage = usage, UsageError = "Network timeout", UsageStatus = "stale" }] };
                window.Navigate("accounts"); window.UpdateLayout();
                summary = Summary();
                Fits(summary);
                Assert(summary.ToolTip is string errorTip && errorTip.Contains("Network timeout")
                    && All<TextBlock>(window).Any(text => text.Text == "\uE7BA" && text.ToolTip as string == "Network timeout"),
                    "Stale and failed quota retrieval must retain a visible warning and error details.");
                Assert(summary.Text.Contains(usage?.FiveHourRemainingPercent is { } five ? $"5小时 {five}%" : "5小时 —"),
                    "Missing percentage must use a dash, while zero and 100 percent stay numeric.");
                if (usage?.FiveHourResetsAt == null) Assert(summary.Text.Contains("重置于 —"), "Missing reset time must use a dash.");
                if (usage == null) Assert(summary.Text.Contains("7天 —"), "A missing quota response must not invent weekly percentages.");
            }
            foreach (var email in new[] { new string('a', 120) + "@example.test", null }) {
                client.State = original with { Accounts = [row with { Profile = row.Profile with { Email = email } }] };
                window.Navigate("accounts"); window.UpdateLayout();
                var title = email ?? row.Profile.DisplayName;
                var identity = All<TextBlock>(window).Single(text => text.Text == title);
                Assert(identity.ActualWidth > 0 && identity.TextTrimming == TextTrimming.CharacterEllipsis
                    && identity.ToolTip is string identityTip && identityTip.Contains(title),
                    "Long emails and missing emails must retain a usable title and full tooltip.");
            }
            var latestReset = new DateTimeOffset(2026, 12, 24, 23, 59, 0, TimeSpan.FromHours(8));
            client.State = original with { Accounts = Enumerable.Range(0, 20).Select(index => row with {
                Profile = row.Profile with { Id = Guid.NewGuid(), Email = $"account-{index}@example.test" },
                Usage = row.Usage! with { FiveHourRemainingPercent = 100, RemainingPercent = 100,
                    FiveHourResetsAt = latestReset, ResetsAt = latestReset },
                UsageStatus = "stale", UsageError = "Network timeout"
            }).ToArray() };
            window.MaxHeight = 360;
            window.Navigate("accounts");
            Render(window, Path.Combine(output, "accounts-compact-scroll-zh.png"));
            var viewer = All<ScrollViewer>(window).Single();
            Assert(viewer.ScrollableHeight > 50, "Many accounts must remain scrollable in compact mode.");
            Fits(Summary());
            viewer.ScrollToVerticalOffset(50);
            window.UpdateLayout();
            Click("切换到完整显示");
            Render(window, Path.Combine(output, "accounts-full-scroll-zh.png"));
            Assert(Math.Abs(All<ScrollViewer>(window).Single().VerticalOffset - 50) < 1,
                "Expanding account information must preserve a valid scroll position.");
            Click("切换到精简显示");
            Render(window, Path.Combine(output, "accounts-compact-scroll-zh.png"));
            Assert(Math.Abs(All<ScrollViewer>(window).Single().VerticalOffset - 50) < 1,
                "Collapsing account information must preserve a valid scroll position.");
            client.State = original;
            window.Navigate("accounts"); window.UpdateLayout();
        } finally { window.CloseForExit(); }

        var restarted = new MainWindow(client, native: FixtureSettings("Compact"), clock: () => now);
        try {
            restarted.Show(); restarted.UpdateLayout();
            Assert(All<TextBlock>(restarted).Count(text => text.Text.StartsWith("5小时 ")) == 2,
                "A new window and settings instance must restore compact view.");
            All<Button>(restarted).Single(button => AutomationName(button) == "切换到完整显示").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            restarted.UpdateLayout();
            Assert(!FixtureSettings("Compact").CompactAccountView && !client.State.Settings.ShowsFiveHourUsage
                && All<TextBlock>(restarted).Any(text => text.Text == "工作账号")
                && All<TextBlock>(restarted).Any(text => text.Text.StartsWith("重置次数")),
                "Full view must restore its fields and persist its state without changing the original five-hour preference.");
        } finally { restarted.CloseForExit(); }
        Console.WriteLine("PASS: compact account layout, numeric quotas and reset dates, missing data, identity, search, selection and persisted display preference.");
    }
}
