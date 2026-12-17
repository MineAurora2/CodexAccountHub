using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;

internal static partial class Program
{
    private static void VerifyDesktopHandoffUI(string output)
    {
        var client = new FixtureClient();
        var window = new MainWindow(client, native: FixtureSettings("DesktopHandoff")) { MaxHeight = 420 };
        try {
            window.Show(); window.UpdateLayout();
            var originalRoot = window.Content;
            var originalBody = All<ScrollViewer>(window).First().Content;
            var staleSettings = All<Button>(window).Single(button => AutomationName(button) == "设置");
            var staleAccount = All<Button>(window).Single(button => AutomationName(button) == client.State.Accounts[1].Profile.Email);
            window.OpenTwoFactorWindow();
            var twoFactor = Application.Current.Windows.OfType<TwoFactorWindow>().Single();
            window.Navigate("manage"); window.UpdateLayout();
            All<Button>(window).First(button => AutomationName(button) == "编辑账号资料")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var editor = All<TextBox>(window).Single();
            editor.Text = "切换期间保留的草稿"; editor.Focus();
            var before = client.Commands.Count;
            client.DesktopHandoff = new(Guid.NewGuid(), DateTimeOffset.UtcNow, "正在等待客户端界面", "客户端尚未显示。", false);
            client.RaiseChanged();
            Assert(window.IsBusy && !editor.IsEnabled && !twoFactor.IsEnabled,
                "The switch gate must immediately disable focused editors and existing child windows even without a busy backend snapshot.");
            window.Navigate("settings");
            staleSettings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            staleAccount.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.RefreshUsage(); window.OpenTwoFactorWindow();
            Assert(window.CurrentPage == "note" && client.Commands.Count == before && Application.Current.Windows.OfType<TwoFactorWindow>().Count() == 1,
                "Navigation, stale callbacks, refresh and child-window entrypoints must not bypass the switch gate.");
            var end = All<Button>(window).Single(button => AutomationName(button) == "结束等待");
            Assert(!end.IsEnabled, "Credential handoff must not expose a usable end-waiting action.");
            client.DesktopHandoff = client.DesktopHandoff with { Stage = "正在恢复客户端会话", Detail = "已确认恢复 1/2 个", CanEndWaiting = true };
            client.RaiseChanged(); window.UpdateLayout();
            Assert(end.IsEnabled && All<TextBlock>(window).Any(text => text.Text.Contains("已确认恢复 1/2 个")),
                "Recovery progress and end-waiting availability must update while an editor owns focus.");
            Render(window, Path.Combine(output, "desktop-handoff-waiting-zh.png"));
            client.DesktopHandoff = client.DesktopHandoff with { Detail = string.Join("\n", Enumerable.Repeat("会话恢复异常，仍在等待确认。", 40)) };
            client.RaiseChanged(); PumpBackground(); window.UpdateLayout();
            Assert(end.TranslatePoint(new Point(), window).Y + end.ActualHeight <= window.ActualHeight,
                "Long per-session errors must remain scrollable without pushing end-waiting outside the window.");
            end.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(client.EndWaitingCalls == 1 && window.IsBusy && !end.IsEnabled && !editor.IsEnabled,
                "Ending waiting must stay locked until backend cleanup finishes.");
            client.DesktopHandoff = null; client.RaiseChanged(); PumpBackground();
            Assert(!window.IsBusy && editor.IsEnabled && twoFactor.IsEnabled && editor.Text == "切换期间保留的草稿",
                "Cleanup must restore child-window access and preserve the editor draft.");
            Assert(ReferenceEquals(originalRoot, window.Content) && ReferenceEquals(originalBody, All<ScrollViewer>(window).First().Content),
                "The waiting overlay must preserve the attached window root and scrolling body.");
        }
        finally { window.CloseForExit(); }
        Console.WriteLine("PASS: whole-window handoff lock, focused draft and child-window preservation, stale action guards, progress and explicit end-waiting cleanup.");
    }
}
