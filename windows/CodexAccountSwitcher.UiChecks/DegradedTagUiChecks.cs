using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;

internal static partial class Program
{
    private static void VerifyDegradedTagUI(string output)
    {
        var client = new FixtureClient();
        var original = client.State;
        var degradedID = Guid.Parse("00000000-0000-4000-8000-000000000001");
        var otherID = Guid.NewGuid();
        var groupID = Guid.NewGuid();
        var settings = FixtureSettings("DegradedTag"); settings.DarkAppearance = true;
        var window = new MainWindow(client, settings);
        try {
            foreach (var dark in new[] { true, false }) {
                if (settings.DarkAppearance != dark)
                    All<Button>(window).Single(b => AutomationName(b) == "日间模式").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                foreach (var page in new[] { "accounts", "manage" }) {
                    foreach (var note in new[] { false, true }) {
                        var profile = original.Accounts[0].Profile with {
                            Email = "long-account-name-that-needs-ellipsis@example.test",
                            Note = note ? "主力工作账号" : null,
                            TagIDs = [degradedID, otherID], GroupID = groupID
                        };
                        client.State = original with {
                            Accounts = [original.Accounts[0] with { Profile = profile }],
                            Tags = [new(degradedID, "降智", true), new(otherID, "满血", true)],
                            Groups = [new(groupID, "工作组")],
                            Settings = original.Settings with { ShowsFiveHourUsage = true }
                        };
                        window.Navigate(page);
                        Render(window, Path.Combine(output, $"degraded-{(dark ? "night" : "day")}-{page}-{(note ? "note" : "email")}.png"));
                        VerifyBadges();
                        var existingTag = All<Border>(window).Single(b => AutomationName(b) == "账号标签：降智");
                        client.State = client.State with { Accounts = [client.State.Accounts[0] with {
                            Usage = client.State.Accounts[0].Usage! with { RemainingPercent = 27 }
                        }] };
                        client.RaiseChanged(); PumpBackground(); window.UpdateLayout();
                        VerifyBadges();
                        Assert(ReferenceEquals(existingTag, All<Border>(window).Single(b => AutomationName(b) == "账号标签：降智")),
                            "Background quota updates must keep the inline tag attached.");
                    }
                }
            }
            client.State = client.State with { Accounts = [client.State.Accounts[0] with { Profile = client.State.Accounts[0].Profile with { TagIDs = [otherID] } }] };
            client.RaiseChanged(); PumpBackground(); window.UpdateLayout();
            Assert(!All<TextBlock>(window).Any(t => t.Text == "降智"), "Removing tag must remove its inline badge immediately.");
            Assert(All<TextBlock>(window).Any(t => t.Text == "满血"), "Removing degraded tag must preserve other tags.");
        } finally { window.CloseForExit(); }
        Console.WriteLine("PASS: red degraded badge beside plan in both themes/pages, long emails, notes, other tags/groups, in-place quota updates and tag removal.");

        void VerifyBadges()
        {
            var badge = All<Border>(window).Single(b => AutomationName(b) == "账号标签：降智");
            var plan = All<Border>(window).Single(b => AutomationName(b) == "自动套餐：plus");
            var text = (TextBlock)badge.Child;
            var color = ((SolidColorBrush)text.Foreground).Color;
            Assert(color.R > color.G * 1.5 && color.R > color.B * 1.3, "Degraded text must use clear red in both themes.");
            var position = badge.TranslatePoint(new Point(), window);
            var planPosition = plan.TranslatePoint(new Point(), window);
            Assert(Math.Abs(position.Y - planPosition.Y) < 1 && position.X >= planPosition.X + plan.ActualWidth,
                "Degraded badge must be beside plan without overlap.");
            Assert(All<TextBlock>(window).Count(t => t.Text == "降智") == 1, "Degraded tag must not repeat on the ordinary tag row.");
            var identity = ((Grid)badge.Parent).Children.OfType<TextBlock>().Single();
            Assert(identity.ActualWidth > 20 && identity.TranslatePoint(new Point(), window).X >= position.X + badge.ActualWidth,
                "Long email must retain usable width and follow the badges.");
            Assert(All<TextBlock>(window).Any(t => t.Text == "满血") && All<TextBlock>(window).Any(t => t.Text == "分组：工作组"),
                "Other tags and groups must retain their ordinary presentation.");
        }
    }
}
