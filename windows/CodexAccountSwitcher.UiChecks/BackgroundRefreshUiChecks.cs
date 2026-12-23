using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;

internal static partial class Program
{
    private static void VerifyManualRefresh(string output)
    {
        var client = new FixtureClient();
        var settings = FixtureSettings("ManualRefresh");
        var window = new MainWindow(client, native: settings) { MaxHeight = 360 };
        Button Refresh() {
            window.UpdateLayout();
            return All<Button>(window).Single(button => AutomationName(button) == "刷新账号信息");
        }
        try {
            window.Show(); window.UpdateLayout();
            foreach (var page in new[] { "accounts", "manage" }) {
                window.Navigate(page); window.UpdateLayout();
                var completion = new TaskCompletionSource();
                client.CommandHandler = _ => completion.Task;
                var button = Refresh();
                Assert(button.IsEnabled, "Home and management must expose an enabled manual refresh button.");
                var bounds = button.TranslatePoint(new Point(), window);
                Assert(bounds.X >= 0 && bounds.X + button.ActualWidth <= window.ActualWidth,
                    "Refresh must fit inside the compact window.");
                Assert(All<TextBlock>(button).Count() == 1 && All<TextBlock>(button).Single().Text == "\uE72C",
                    "Refresh must show only the refresh icon.");
                if (page == "accounts") {
                    var search = All<TextBox>(window).Single();
                    Assert(bounds.X >= search.TranslatePoint(new Point(), window).X + search.ActualWidth,
                        "Refresh must sit at the right edge of the search toolbar.");
                }
                var before = client.Commands.Count;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Assert(client.Commands.Count == before + 1 && client.Commands.Last() == "refresh:",
                    "Refresh must query the backend, not just redraw cached account data.");
                Assert(!Refresh().IsEnabled && All<TextBlock>(Refresh()).Single().RenderTransform is System.Windows.Media.RotateTransform { HasAnimatedProperties: true },
                    "Refresh must stay disabled and spin its icon until the backend finishes.");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.RefreshUsage();
                Assert(client.Commands.Count == before + 1, "Repeated refresh requests must share the pending operation.");
                window.Navigate(page == "accounts" ? "manage" : "accounts");
                Assert(!Refresh().IsEnabled, "Navigating between account pages must retain refresh progress.");
                client.State = client.State with { Accounts = client.State.Accounts.Select((row, index) => index == 0
                    ? row with { Usage = row.Usage! with { RemainingPercent = 37, FiveHourRemainingPercent = 37 } } : row).ToArray() };
                completion.SetResult(); PumpBackground(); window.UpdateLayout();
                Assert(Refresh().IsEnabled && !All<TextBlock>(Refresh()).Single().RenderTransform.HasAnimatedProperties,
                    "Refresh must become available again after completion.");
            }
            window.Navigate("accounts"); window.UpdateLayout();
            Assert(All<TextBlock>(window).Any(text => text.Text.Contains("37%")), "Refreshed quota must reach the account list.");
            var pendingDraftRefresh = new TaskCompletionSource();
            client.CommandHandler = _ => pendingDraftRefresh.Task;
            Refresh().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Navigate("manage"); window.UpdateLayout();
            All<Button>(window).First(button => AutomationName(button) == "编辑账号资料")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            All<TextBox>(window).Single().Text = "刷新期间的未保存草稿";
            pendingDraftRefresh.SetResult(); PumpBackground(); window.UpdateLayout();
            Assert(window.CurrentPage == "note" && All<TextBox>(window).Single().Text == "刷新期间的未保存草稿",
                "Finishing a refresh must preserve an account editor draft opened during the request.");
            window.Navigate("accounts");
            settings.CompactAccountView = true; PumpBackground(); window.UpdateLayout();
            Assert(Refresh().IsEnabled, "Manual refresh must also be available in compact view.");
            client.CommandHandler = _ => Task.FromException(new IOException("模拟刷新连接失败"));
            Refresh().RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); PumpBackground();
            Assert(Refresh().IsEnabled && client.MessageLog.Read().Any(entry => entry.Message.Contains("模拟刷新连接失败")),
                "A failed refresh must release the button and record the error in logs.");
            foreach (var state in new[] {
                client.State with { IsMutating = true },
                client.State with { IsAddingAccount = true }
            }) {
                client.State = state; client.RaiseChanged(); PumpBackground();
                Assert(!Refresh().IsEnabled, "Account mutation and login must prevent manual refresh.");
            }
            client.State = client.State with { IsMutating = false, IsAddingAccount = false };
            client.RaiseChanged(); PumpBackground();
            Render(window, Path.Combine(output, "accounts-manual-refresh-zh.png"));
        }
        finally { window.CloseForExit(); }
        Console.WriteLine("PASS: manual account refresh, pending state across navigation, duplicate suppression, live quotas, failure recovery and operation locks.");
    }

    private static void VerifyBackgroundRefresh(string output)
    {
        VerifyQuotaPresentationUpdates();
        var client = new FixtureClient();
        var template = client.State.Accounts[0];
        client.State = client.State with { Accounts = Enumerable.Range(0, 15).Select(index => template with {
            Profile = template.Profile with { Id = Guid.NewGuid(), Email = $"poll-{index}@example.test" }
        }).ToArray() };
        var now = new DateTimeOffset(2026, 9, 15, 9, 30, 0, TimeSpan.FromHours(8));
        var window = new MainWindow(client, native: FixtureSettings("Background"), clock: () => now) { MaxHeight = 360 };
        try {
            window.Show(); window.UpdateLayout();
            var root = window.Content;
            var viewer = All<ScrollViewer>(window).Single(viewer => viewer.Content is StackPanel);
            var body = viewer.Content;
            viewer.ScrollToVerticalOffset(140); window.UpdateLayout();
            var offset = viewer.VerticalOffset;
            var height = window.ActualHeight;
            TextBlock Identity() => All<TextBlock>(window).First(text => text.Text == "poll-0@example.test");
            var firstIdentity = Identity();
            for (var tick = 0; tick < 4; tick++) {
                // Real RPC snapshots deserialize into fresh objects even when values are unchanged.
                client.State = JsonSerializer.Deserialize<AccountSnapshot>(JsonSerializer.Serialize(client.State), AccountSnapshot.JsonOptions)!
                    with { AutomaticSwitchStatus = "当前账号额度充足。", Error = "仅日志更新" };
                client.DesktopResumeStatus = "没有需要自动继续的客户端会话。";
                window.RefreshIfVisible();
                Assert(ReferenceEquals(firstIdentity, Identity()), "Unchanged polling and log-only state must not rebuild account controls.");
            }
            foreach (var busy in new[] { true, false }) {
                client.State = client.State with { IsMutating = busy };
                client.RaiseChanged(); client.RaiseChanged(); client.RaiseChanged();
                PumpBackground(); window.UpdateLayout();
                Assert(ReferenceEquals(root, window.Content) && ReferenceEquals(viewer, All<ScrollViewer>(window).Single(viewer => viewer.Content is StackPanel))
                    && ReferenceEquals(body, viewer.Content), "Polling must keep the native root, viewport and page body attached.");
                Assert(Math.Abs(window.ActualHeight - height) < 1 && Math.Abs(viewer.VerticalOffset - offset) < 1,
                    "Background busy transitions must preserve window size and scroll position.");
                Assert(All<Button>(window).Single(button => AutomationName(button) == "启动 Codex").IsEnabled == !busy,
                    "Coalescing refreshes must preserve operation locks and restore enabled buttons.");
            }
            client.State = client.State with { Accounts = client.State.Accounts.Select((row, index) => index == 0
                ? row with { Usage = row.Usage! with { RemainingPercent = 27, FiveHourRemainingPercent = 27 } } : row).ToArray() };
            client.RaiseChanged(); PumpBackground(); window.UpdateLayout();
            Assert(All<TextBlock>(window).Any(text => text.Text.Contains("27%")), "Changed quota values must still reach the visible account row.");
            Assert(ReferenceEquals(root, window.Content) && ReferenceEquals(body, viewer.Content), "Real quota updates must also preserve the root and body.");
            var afterUpdate = Identity();
            client.RaiseChanged(); client.RaiseChanged(); PumpBackground();
            Assert(ReferenceEquals(afterUpdate, Identity()), "A burst of duplicate snapshots must not trigger additional redraws.");
            Render(window, Path.Combine(output, "accounts-background-refresh-zh.png"));
        }
        finally { window.CloseForExit(); }
        Console.WriteLine("PASS: stable window root/viewport/body, unchanged snapshot suppression, coalesced polling, busy controls, live quota values and scroll/size preservation.");
    }

    private static void VerifyQuotaPresentationUpdates()
    {
        var client = new FixtureClient();
        var now = new DateTimeOffset(2026, 9, 15, 9, 30, 0, TimeSpan.FromHours(8));
        client.State = client.State with { Settings = client.State.Settings with { ShowsFiveHourUsage = true } };
        var settings = FixtureSettings("QuotaPresentation");
        var window = new MainWindow(client, native: settings, clock: () => now);
        byte[] Pixels() {
            PumpBackground(); window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * 2), (int)Math.Ceiling(window.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen()) drawing.DrawRectangle(new VisualBrush(window), null, new Rect(0, 0, window.ActualWidth, window.ActualHeight));
            bitmap.Render(visual);
            var data = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(data, bitmap.PixelWidth * 4, 0);
            return data;
        }
        try {
            window.Show(); PumpBackground(); window.UpdateLayout();
            foreach (var compact in new[] { false, true }) {
                settings.CompactAccountView = compact; window.RefreshIfVisible(); PumpBackground(); window.UpdateLayout();
                var rows = All<Button>(window).Where(button => button.Style == window.FindResource("AccountRow")).ToArray();
                var title = All<TextBlock>(rows[0]).First(text => text.FontSize == 13);
                var unloaded = 0;
                rows[0].Unloaded += (_, _) => unloaded++;
                Pixels();
                var before = Pixels();
                for (var tick = 0; tick < 3; tick++) {
                    now = now.AddMinutes(1);
                    client.State = client.State with {
                        AutomaticSwitchStatus = "当前账号额度充足。",
                        Accounts = client.State.Accounts.Select(row => row with {
                            Profile = row.Profile with { LastUsedAt = now },
                            // Only successful reads can refresh the live timestamp. A failed
                            // first sync still has no live record and keeps its historical snapshot.
                            SubscriptionView = row.SubscriptionView!.FetchedAt == null ? row.SubscriptionView
                                : row.SubscriptionView with { FetchedAt = now, StaleAfter = now.AddHours(1) }
                        }).ToArray()
                    };
                    client.RaiseChanged(); PumpBackground(); window.RefreshIfVisible(); window.UpdateLayout();
                    Assert(unloaded == 0 && ReferenceEquals(title, All<TextBlock>(rows[0]).First(text => text.FontSize == 13)),
                        $"Minute checks with fresh metadata must keep account controls attached (compact={compact}, tick={tick}, unloaded={unloaded}, sameTitle={ReferenceEquals(title, All<TextBlock>(rows[0]).First(text => text.FontSize == 13))}).");
                    var after = Pixels();
                    Assert(before.SequenceEqual(after), $"Metadata-only minute checks must produce identical pixels (compact={compact}, tick={tick}, changedBytes={before.Zip(after).Count(pair => pair.First != pair.Second)}).");
                }
                var tracks = All<Grid>(rows[0]).Where(grid => grid.Tag is int).ToArray();
                client.State = client.State with { Accounts = client.State.Accounts.Select((row, index) => index == 0
                    ? row with { Usage = row.Usage! with { RemainingPercent = 27, FiveHourRemainingPercent = 27 } } : row).ToArray() };
                client.RaiseChanged(); PumpBackground(); window.UpdateLayout();
                Assert(unloaded == 0 && All<TextBlock>(rows[0]).Any(text => text.Text.Contains("27%")),
                    "Live quota updates must change the existing row without unloading it.");
                foreach (var track in tracks) {
                    Assert((int)track.Tag == 27 && Math.Abs(((Border)track.Children[1]).Width - track.ActualWidth * .27) < .1,
                        "Existing quota bars must update their fill even when their width is unchanged.");
                }
                client.State = client.State with { Accounts = client.State.Accounts.Select((row, index) => index == 0
                    ? row with { UsageStatus = "stale", UsageError = "模拟网络失败" } : row).ToArray() };
                client.RaiseChanged(); PumpBackground();
                Assert(unloaded == 0, "A quota error must update only the presentation, retaining the row.");
                client.State = client.State with { Accounts = client.State.Accounts.Select(row => row with { UsageStatus = "loaded", UsageError = null }).ToArray() };
                client.RaiseChanged(); PumpBackground();
                Assert(unloaded == 0 && rows[0].IsEnabled, "Quota recovery must keep the row attached and usable.");
            }
        }
        finally { window.CloseForExit(); }
        Console.WriteLine("PASS: pixel-identical minute metadata refresh, attached rows/text, in-place quota bars, compact mode and error recovery.");
    }

    private static void PumpBackground()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
