using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;

internal static partial class Program
{
    private static void VerifyBackgroundRefresh(string output)
    {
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
            var viewer = All<ScrollViewer>(window).Single();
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
                Assert(ReferenceEquals(root, window.Content) && ReferenceEquals(viewer, All<ScrollViewer>(window).Single())
                    && ReferenceEquals(body, viewer.Content), "Polling must keep the native root, viewport and page body attached.");
                Assert(Math.Abs(window.ActualHeight - height) < 1 && Math.Abs(viewer.VerticalOffset - offset) < 1,
                    "Background busy transitions must preserve window size and scroll position.");
                Assert(All<Button>(window).Single(button => AutomationName(button) == "正常启动 Codex").IsEnabled == !busy,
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

    private static void PumpBackground()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
