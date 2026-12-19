using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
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
            client.DesktopHandoff = new(Guid.NewGuid(), DateTimeOffset.UtcNow, "正在准备账号切换", "正在保存凭据，并核验目标账号。", false);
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
            Assert(end.Visibility == Visibility.Hidden && !end.IsEnabled,
                "The end-waiting action must be hidden and disabled during the first 15 seconds.");
            window.UpdateLayout();
            var dots = All<WindowsLoadingDots>(window).ToArray();
            Assert(dots.Length == 4 && dots[0].IsActive && dots.Count(dot => dot.IsActive) == 1,
                "Four progress segments must use exactly one three-dot indicator for the actual phase.");
            Assert(All<TextBlock>(window).Any(text => text.Text == "步骤 1 / 4"), "Credential handoff must report the first real stage.");
            client.DesktopHandoff = client.DesktopHandoff with { Phase = DesktopHandoffPhase.Starting,
                Stage = "正在等待客户端界面", Detail = "等待 Codex 主界面显示并稳定响应。", CanEndWaiting = true };
            client.RaiseChanged(); window.UpdateLayout();
            Assert(dots[1].IsActive && !dots[0].IsActive && !dots[0].IsAnimating,
                "Advancing the backend phase must complete the prior segment and stop its animation.");
            end.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(end.Visibility == Visibility.Hidden && !end.IsEnabled && client.EndWaitingCalls == 0,
                "An eligible stage and a stale click callback must not bypass the initial 15-second delay.");
            Render(window, Path.Combine(output, "desktop-handoff-starting-zh.png"));
            client.DesktopHandoff = client.DesktopHandoff with { StartedAt = DateTimeOffset.UtcNow.AddSeconds(-14) };
            client.RaiseChanged();
            Assert(end.Visibility == Visibility.Hidden && !end.IsEnabled, "At 14 seconds the button must remain hidden.");
            WaitForHandoffAnimation(2200);
            Assert(end.Visibility == Visibility.Visible && end.IsEnabled,
                "The existing timer must reveal the button after 15 seconds without a backend notification.");
            var waitingState = client.DesktopHandoff;
            client.DesktopHandoff = waitingState with { Phase = DesktopHandoffPhase.Switching, CanEndWaiting = false };
            client.RaiseChanged();
            end.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(end.Visibility == Visibility.Visible && !end.IsEnabled && client.EndWaitingCalls == 0,
                "After 15 seconds credential switching must still reject end-waiting callbacks.");
            client.DesktopHandoff = waitingState;
            client.DesktopHandoff = client.DesktopHandoff with { Phase = DesktopHandoffPhase.Recovering,
                Stage = "正在恢复客户端会话", Detail = "已确认恢复 1/2 个", CanEndWaiting = true };
            client.RaiseChanged(); window.UpdateLayout();
            Assert(end.IsEnabled && All<TextBlock>(window).Any(text => text.Text.Contains("已确认恢复 1/2 个")),
                "Recovery progress and end-waiting availability must update while an editor owns focus.");
            Assert(dots[2].IsActive && dots.Count(dot => dot.IsActive) == 1
                && All<TextBlock>(window).Any(text => text.Text == "步骤 3 / 4"),
                "Session recovery must use the third stage, without estimating a completion percentage.");
            window.Activate();
            var frames = dots[2].AnimationFrameCount;
            WaitForHandoffAnimation(350);
            Assert(dots[2].IsAnimating == SystemParameters.ClientAreaAnimation
                && (!SystemParameters.ClientAreaAnimation || dots[2].AnimationFrameCount > frames),
                "Visible dots must animate with rendering frames and respect the Windows animation preference.");
            var animated = dots[2];
            for (var refresh = 0; refresh < 10; refresh++) client.RaiseChanged();
            Assert(ReferenceEquals(animated, All<WindowsLoadingDots>(window).ElementAt(2)),
                "Repeated progress notifications must reuse the current dot control.");
            WaitForHandoffAnimation(600);
            Render(window, Path.Combine(output, "desktop-handoff-waiting-zh.png"));
            window.WindowState = WindowState.Minimized;
            Assert(dots.All(dot => !dot.IsAnimating), "Minimizing the switcher must stop animation rendering callbacks.");
            window.WindowState = WindowState.Normal;
            Assert(dots[2].IsAnimating == SystemParameters.ClientAreaAnimation, "Restoring the switcher must resume only the active phase.");
            window.Hide();
            Assert(dots.All(dot => !dot.IsAnimating), "Hiding the switcher must detach every rendering callback.");
            window.Show(); window.UpdateLayout();
            Assert(dots[2].IsAnimating == SystemParameters.ClientAreaAnimation, "Showing the locked switcher must resume its current animation.");
            VerifyHandoffDarkTheme(window, output);
            client.DesktopHandoff = client.DesktopHandoff with { Phase = DesktopHandoffPhase.Finishing,
                Stage = "正在完成账号切换", CanEndWaiting = true };
            client.RaiseChanged(); window.UpdateLayout();
            Assert(dots[3].IsActive && dots.Take(3).All(dot => !dot.IsActive && !dot.IsAnimating) && end.IsEnabled
                && All<TextBlock>(window).Any(text => text.Text == "步骤 4 / 4"),
                "Final interface loading must occupy the last stage and permit explicitly ending an unconfirmed wait.");
            client.DesktopHandoff = client.DesktopHandoff with { Phase = DesktopHandoffPhase.Completed,
                Stage = "切换完成", Detail = "已确认恢复 2/2 个会话。", CanEndWaiting = false };
            client.RaiseChanged(); window.UpdateLayout();
            Assert(window.IsBusy && !end.IsEnabled && dots.All(dot => !dot.IsActive && !dot.IsAnimating)
                && All<TextBlock>(window).Any(text => text.Text == "切换完成"),
                "Completed presentation must fill all segments, stop dots and remain locked until cleanup.");
            var bands = dots.Select(dot => ((Grid)dot.Parent).Children.OfType<Border>().Single()).ToArray();
            Assert(bands.All(band => band.Opacity == 1
                && ReferenceEquals(band.Background, window.FindResource("HandoffAccent"))),
                "All four progress bands must be completely filled in the completed presentation.");
            WaitForHandoffAnimation(200);
            Render(window, Path.Combine(output, "desktop-handoff-completed-zh.png"));
            client.DesktopHandoff = client.DesktopHandoff with { Phase = DesktopHandoffPhase.Recovering,
                Stage = "正在恢复客户端会话", CanEndWaiting = true };
            client.DesktopHandoff = client.DesktopHandoff with { Detail = string.Join("\n", Enumerable.Repeat("会话恢复异常，仍在等待确认。", 40)) };
            client.RaiseChanged(); PumpBackground(); window.UpdateLayout();
            Assert(end.TranslatePoint(new Point(), window).Y + end.ActualHeight <= window.ActualHeight,
                "Long per-session errors must remain scrollable without pushing end-waiting outside the window.");
            var width = window.Width;
            window.Width = 320; window.UpdateLayout();
            Assert(end.TranslatePoint(new Point(), window).X + end.ActualWidth <= window.ActualWidth
                && end.TranslatePoint(new Point(), window).Y + end.ActualHeight <= window.ActualHeight,
                "At narrow widths, long details must not hide the end-waiting action.");
            window.Width = width; window.UpdateLayout();
            end.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(client.EndWaitingCalls == 1 && window.IsBusy && !end.IsEnabled && !editor.IsEnabled,
                "Ending waiting must stay locked until backend cleanup finishes.");
            client.DesktopHandoff = null; client.RaiseChanged(); PumpBackground();
            Assert(!window.IsBusy && editor.IsEnabled && twoFactor.IsEnabled && editor.Text == "切换期间保留的草稿",
                "Cleanup must restore child-window access and preserve the editor draft.");
            Assert(dots.All(dot => !dot.IsActive && !dot.IsAnimating), "Finishing the handoff must stop and detach every dot animation.");
            Assert(ReferenceEquals(originalRoot, window.Content) && ReferenceEquals(originalBody, All<ScrollViewer>(window).First().Content),
                "The waiting overlay must preserve the attached window root and scrolling body.");
            client.DesktopHandoff = new(Guid.NewGuid(), DateTimeOffset.UtcNow, "正在等待客户端界面", "等待客户端就绪。",
                true, DesktopHandoffPhase.Starting);
            client.RaiseChanged();
            end.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(end.Visibility == Visibility.Hidden && !end.IsEnabled && client.EndWaitingCalls == 1,
                "A subsequent switch must restart the delay and reject callbacks from the previous switch.");
            client.DesktopHandoff = null; client.RaiseChanged();
            Assert(!window.IsBusy && editor.IsEnabled,
                "A switch completed within 15 seconds must unlock normally without waiting for the button.");
        }
        finally { window.CloseForExit(); }
        VerifyHandoffScrollRecovery();
        VerifyManualExitUI(output);
        Console.WriteLine("PASS: flat four-stage handoff, Windows three-dot motion, actual phase changes, hidden/finished animation cleanup, dark/narrow layouts, whole-window lock and preserved drafts.");
    }

    private static void VerifyManualExitUI(string output)
    {
        var client = new FixtureClient {
            DesktopHandoff = new(Guid.NewGuid(), DateTimeOffset.UtcNow.AddSeconds(-16), "请手动退出 Codex",
                "请在右下角系统托盘（含隐藏图标）中右键 Codex 图标，选择“退出”。"
                + "\n正在检测客户端及相关子进程，退出后自动继续。账号尚未更改。", true, DesktopHandoffPhase.WaitingForExit)
        };
        var window = new MainWindow(client, native: FixtureSettings("ManualExit")) { MaxHeight = 420, Width = 320 };
        try {
            window.Show(); window.UpdateLayout();
            var cancel = All<Button>(window).Single(button => AutomationName(button) == "取消本次切换");
            Assert(window.IsBusy && cancel.IsEnabled && cancel.Visibility == Visibility.Visible
                && All<TextBlock>(window).Any(text => text.Text == "请手动退出 Codex")
                && All<TextBlock>(window).Any(text => text.Text.Contains("系统托盘"))
                && All<TextBlock>(window).Any(text => text.Text.Contains("退出后将自动继续切换"))
                && All<TextBlock>(window).Any(text => text.Text == "步骤 1 / 4"),
                "Manual exit must explain tray exit, automatic continuation and the unchanged credential stage.");
            Assert(cancel.TranslatePoint(new Point(), window).X + cancel.ActualWidth <= window.ActualWidth
                && cancel.TranslatePoint(new Point(), window).Y + cancel.ActualHeight <= window.ActualHeight,
                "The close-stage cancel action must remain visible at 320 DIP.");
            Render(window, Path.Combine(output, "desktop-handoff-manual-exit-zh.png"));
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(client.EndWaitingCalls == 1 && window.IsBusy && !cancel.IsEnabled,
                "Close-stage cancellation must remain locked until backend cleanup.");
            client.DesktopHandoff = null; client.RaiseChanged();
            Assert(!window.IsBusy, "Cancelled close waiting must restore switcher operations.");
        }
        finally { window.CloseForExit(); }
    }

    private static void VerifyHandoffScrollRecovery()
    {
        var client = new FixtureClient();
        var template = client.State.Accounts[0];
        client.State = client.State with { Accounts = Enumerable.Range(0, 15).Select(index => template with {
            Profile = template.Profile with { Id = Guid.NewGuid(), Email = $"handoff-{index}@example.test" }
        }).ToArray() };
        var window = new MainWindow(client, native: FixtureSettings("HandoffScroll")) { MaxHeight = 360 };
        try {
            window.Show(); window.UpdateLayout();
            var viewer = All<ScrollViewer>(window).Single();
            viewer.ScrollToVerticalOffset(200); PumpBackground(); window.UpdateLayout();
            var offset = viewer.VerticalOffset;
            var height = window.ActualHeight;
            Assert(offset > 0, "The scroll recovery fixture must begin with a scrolled account list.");
            client.DesktopHandoff = new(Guid.NewGuid(), DateTimeOffset.UtcNow, "正在等待客户端界面", "等待客户端就绪。",
                true, DesktopHandoffPhase.Starting);
            client.RaiseChanged(); PumpBackground(); window.UpdateLayout();
            client.DesktopHandoff = null;
            client.RaiseChanged(); PumpBackground(); window.UpdateLayout();
            Assert(Math.Abs(viewer.VerticalOffset - offset) < 1 && Math.Abs(window.ActualHeight - height) < 1,
                "The compact waiting surface must restore the account list's original height and scroll position.");
        }
        finally { window.CloseForExit(); }
    }

    private static void WaitForHandoffAnimation(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }

    private static void VerifyHandoffDarkTheme(MainWindow window, string output)
    {
        var colors = new[] { ("ListSurface", "#2D2D2D"), ("Ink", "#F5F5F5"), ("Muted", "#BEBEBE"),
            ("HandoffAccent", "#80ABFF"), ("HandoffTrack", "#414750"), ("HandoffSubtle", "#ADB5C0"), ("HandoffButton", "#373D47") };
        var resources = Application.Current.Resources;
        var original = colors.ToDictionary(pair => pair.Item1, pair => resources[pair.Item1]);
        try {
            foreach (var (key, color) in colors) resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            window.UpdateLayout();
            Assert(All<WindowsLoadingDots>(window).All(dot => ((SolidColorBrush)dot.DotBrush).Color == Color.FromRgb(128, 171, 255)),
                "Dot brushes must update with the current dark theme without recreating controls.");
            WaitForHandoffAnimation(900);
            Render(window, Path.Combine(output, "desktop-handoff-waiting-dark-zh.png"));
        }
        finally { foreach (var pair in original) resources[pair.Key] = pair.Value; }
    }
}
