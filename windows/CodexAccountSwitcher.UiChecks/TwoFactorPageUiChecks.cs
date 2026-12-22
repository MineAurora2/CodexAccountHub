using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;

internal static partial class Program
{
    private static void VerifyTwoFactorUI(string output)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(29);
        var client = new FixtureClient();
        var main = new MainWindow(client, native: FixtureSettings("TwoFactorPage"), clock: () => now);
        T Named<T>(DependencyObject root, string name) where T : FrameworkElement => All<T>(root).Single(c => c.Name == name);
        void Click(DependencyObject root, string name) => Named<Button>(root, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TwoFactorView Tool() => All<TwoFactorView>(main).Single();
        try {
            Render(main, Path.Combine(output, "accounts-2fa-zh.png"));
            var windows = Application.Current.Windows.Count;
            All<Button>(main).Single(b => AutomationName(b) == "2FA").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout(); PumpBackground();
            var tool = Tool();
            Assert(main.CurrentPage == "twofactor" && windows == Application.Current.Windows.Count,
                "2FA must be embedded in the main window, with no extra window or taskbar entry.");
            var input = Named<TextBox>(tool, "TwoFactorSecret");
            var code = Named<TextBlock>(tool, "TwoFactorCode");
            var copy = Named<Button>(tool, "CopyTwoFactorCode");
            Assert(input.Text == "" && !copy.IsEnabled && tool.IsTimerRunning, "Embedded 2FA starts empty with a running timer.");
            input.Text = "ER5HB5I72UDKN4VTRQI4HOLHYS7HHEZ2";
            Assert(code.Text == "132976" && copy.IsEnabled && Named<ProgressBar>(tool, "TwoFactorProgress").Value == 1,
                "Existing code generation must remain interoperable.");
            main.OpenTwoFactorPage(); main.UpdateLayout(); PumpBackground();
            Assert(ReferenceEquals(tool, Tool()) && input.Text.Length > 0, "Repeated navigation to 2FA must retain current input.");
            now = now.AddSeconds(1);
            var frame = new DispatcherFrame();
            var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            wait.Tick += (_, _) => { wait.Stop(); frame.Continue = false; };
            wait.Start(); Dispatcher.PushFrame(frame);
            Assert(code.Text == "766595" && Named<ProgressBar>(tool, "TwoFactorProgress").Value == 30,
                "Timer must refresh the code at the time boundary.");
            now = DateTimeOffset.FromUnixTimeSeconds(20000000000); tool.RefreshCode();
            Assert(code.Text == "803698", "Refresh must recover from sleep or clock jumps.");
            now = DateTimeOffset.FromUnixTimeSeconds(29); tool.RefreshCode();
            Assert(code.Text == "132976", "Refresh must handle a backwards clock adjustment.");
            input.Text = "invalid!";
            Assert(code.Text == "------" && !copy.IsEnabled && Named<TextBlock>(tool, "TwoFactorStatus").Text.Contains("无效"),
                "Invalid input must remove stale code state.");
            input.Text = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
            Render(main, Path.Combine(output, "two-factor-zh.png"));
            All<Button>(main).Single(b => AutomationName(b) is "日间模式" or "夜间模式").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout(); PumpBackground();
            Assert(ReferenceEquals(tool, Tool()) && input.Text.Length > 0, "Theme changes must retain the embedded page and input.");
            Render(main, Path.Combine(output, "two-factor-alternate-theme-zh.png"));
            client.RaiseChanged(); PumpBackground();
            Assert(ReferenceEquals(tool, Tool()) && input.Text.Length > 0, "Background snapshots must retain 2FA input.");
            client.DesktopHandoff = new(Guid.NewGuid(), DateTimeOffset.UtcNow, "正在准备账号切换", "正在保存凭据", false);
            client.RaiseChanged();
            Assert(!copy.IsEnabled && !input.IsEnabled, "Handoff must lock embedded 2FA controls.");
            main.Navigate("accounts");
            Assert(main.CurrentPage == "twofactor", "Handoff must block sidebar navigation.");
            client.DesktopHandoff = null; client.RaiseChanged(); PumpBackground();
            Assert(input.IsEnabled && input.Text.Length > 0, "Unlock must preserve 2FA input.");
            Click(tool, "ClearTwoFactorSecret");
            Assert(input.Text == "" && code.Text == "------" && !copy.IsEnabled && !input.CanUndo, "Clear resets all input and code state.");
            input.Text = "MY======";
            main.Navigate("accounts"); main.UpdateLayout(); PumpBackground();
            Assert(input.Text == "" && !tool.IsTimerRunning, "Leaving 2FA must clear the key and stop the timer.");
            main.OpenTwoFactorPage(); main.UpdateLayout(); PumpBackground();
            Assert(tool.IsTimerRunning && input.Text == "", "Reopening the embedded page must restart empty.");
            input.Text = "MY======"; main.Close();
            Assert(!main.IsVisible && input.Text == "" && !tool.IsTimerRunning, "Hiding the switcher must clear the key and stop the timer.");
            main.Show(); main.UpdateLayout(); PumpBackground();
            Assert(main.CurrentPage == "twofactor" && tool.IsTimerRunning && input.Text == "", "Showing the switcher restores the empty 2FA page.");
            main.CloseForExit();
            Assert(!tool.IsTimerRunning && input.Text == "", "Exiting must clean up the embedded timer.");
        } finally { if (Application.Current.Windows.OfType<MainWindow>().Contains(main)) main.CloseForExit(); }

        string? copied = null;
        var clipboardBusy = false;
        using var copyTool = new TwoFactorView(() => now, value => {
            if (clipboardBusy) throw new System.Runtime.InteropServices.ExternalException("Clipboard busy");
            copied = value;
        });
        copyTool.ApplyTemplate();
        copyTool.Measure(new Size(320, 400));
        copyTool.Arrange(new Rect(0, 0, 320, 400));
        copyTool.UpdateLayout();
        Named<TextBox>(copyTool, "TwoFactorSecret").Text = "ER5HB5I72UDKN4VTRQI4HOLHYS7HHEZ2";
        now = DateTimeOffset.FromUnixTimeSeconds(30);
        Click(copyTool, "CopyTwoFactorCode");
        Assert(copied == "766595" && Named<TextBlock>(copyTool, "TwoFactorStatus").Text == "验证码已复制。", "Copy refreshes the code at click time.");
        clipboardBusy = true; Click(copyTool, "CopyTwoFactorCode");
        Assert(Named<TextBlock>(copyTool, "TwoFactorStatus").Text.Contains("剪贴板暂时不可用"), "Clipboard errors allow retry.");
        clipboardBusy = false; Click(copyTool, "CopyTwoFactorCode");
        now = now.AddSeconds(4); copyTool.RefreshCode();
        Assert(Named<TextBlock>(copyTool, "TwoFactorStatus").Text == "", "Copy feedback must expire.");
        Console.WriteLine("PASS: embedded 2FA navigation, both themes, refresh, clipboard, handoff lock, background preservation, leave/hide/exit cleanup and timer lifecycle.");
    }
}
