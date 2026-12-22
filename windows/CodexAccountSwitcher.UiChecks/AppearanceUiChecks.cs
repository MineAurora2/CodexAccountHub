using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CodexAccountSwitcher.Core;
using CodexAccountSwitcher;

internal static partial class Program
{
    private static void VerifyAppearanceUI(string output)
    {
        var settings = FixtureSettings("Appearance");
        settings.DarkAppearance = true;
        var client = new FixtureClient();
        client.State = client.State with { Settings = client.State.Settings with { ShowsFiveHourUsage = true } };
        var window = new MainWindow(client, native: settings);
        try {
            Assert(window.Width == 420 && window.Height <= 560, "Default size must match the original compact window.");
            foreach (var dark in new[] { true, false }) {
                var prefix = dark ? "night" : "day";
                Render(window, Path.Combine(output, prefix + "-accounts.png"));
                Assert(settings.DarkAppearance == dark, "Theme preference must persist.");
                var surface = (SolidColorBrush)window.Background;
                Assert(dark ? surface.Color.R < 40 : surface.Color.R > 230, "Window must use selected theme.");
                foreach (var label in new[] { "账号", "管理账号", "添加账号", "设置" })
                    Assert(All<Button>(window).Any(b => AutomationName(b) == label), "Sidebar must contain " + label);
                Assert(!All<Button>(window).Any(b => AutomationName(b).Contains("精简")), "Compact control must be removed.");
                Assert(!All<TextBlock>(window).Any(t => t.Text.Contains("默认：")), "Launch subtitle must be removed.");
                var launch = All<Button>(window).Single(b => AutomationName(b) == "启动 Codex");
                var arrow = All<Button>(window).Single(b => AutomationName(b) == "选择启动方式");
                var search = All<TextBox>(window).Single();
                var refresh = All<Button>(window).Single(b => AutomationName(b) == "刷新账号信息");
                Assert(Math.Abs(search.TranslatePoint(new Point(), window).X - launch.TranslatePoint(new Point(), window).X) < 5,
                    "Search and launch must align at left edge.");
                Assert(Math.Abs(refresh.TranslatePoint(new Point(refresh.ActualWidth, 0), window).X - arrow.TranslatePoint(new Point(arrow.ActualWidth, 0), window).X) < 5,
                    "Refresh and launch must align at right edge.");
                Assert(launch.ToolTip!.ToString()!.Contains("代理"), "Launch must default to proxy.");
                arrow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu = window.Dispatcher.Invoke(() => PresentationSource.CurrentSources.Cast<PresentationSource>()
                    .SelectMany(source => source.RootVisual == null ? [] : All<ContextMenu>(source.RootVisual)).FirstOrDefault());
                Assert(menu != null && menu.Items.Count == 2, "Launch menu must offer two modes.");
                menu!.UpdateLayout(); PumpBackground();
                var popup = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth * 2), (int)Math.Ceiling(menu.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
                popup.Render(menu);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(popup));
                using (var stream = File.Create(Path.Combine(output, prefix + "-launch-menu.png"))) encoder.Save(stream);
                var pixel = new byte[4]; popup.CopyPixels(new Int32Rect(20, 20, 1, 1), pixel, 4, 0);
                Assert(!dark || pixel.Take(3).All(channel => channel < 100), "Night menu must not contain a white icon gutter.");
                var checkedItem = (MenuItem)menu.Items[0];
                var checkmark = (TextBlock)checkedItem.Template.FindName("Checkmark", checkedItem);
                Assert(checkmark.Visibility == Visibility.Visible && checkedItem.Foreground == window.FindResource("Ink"),
                    "Selected launch mode must have a visible themed checkmark and text.");
                var direct = (MenuItem)menu!.Items[1];
                direct.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); menu.IsOpen = false; window.UpdateLayout();
                Assert(All<Button>(window).Single(b => AutomationName(b) == "启动 Codex").ToolTip!.ToString()!.Contains("不使用"), "Direct launch selection must affect launch action.");
                // Restore proxy for the next pass.
                All<Button>(window).Single(b => AutomationName(b) == "选择启动方式").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var proxyMenu = PresentationSource.CurrentSources.Cast<PresentationSource>().SelectMany(source => source.RootVisual == null ? [] : All<ContextMenu>(source.RootVisual)).First(m => m.IsOpen);
                ((MenuItem)proxyMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); proxyMenu.IsOpen = false;
                search = All<TextBox>(window).Single(); search.Text = "studio"; window.UpdateLayout();
                Assert(!All<TextBlock>(window).Any(t => t.Text == "personal@example.test"), "Search must filter account rows.");
                All<TextBox>(window).Single().Text = ""; window.UpdateLayout();
                window.Navigate("manage"); Render(window, Path.Combine(output, prefix + "-manage.png"));
                Assert(All<Button>(window).Any(b => AutomationName(b) == "编辑账号资料"), "Management must retain editing.");
                window.Navigate("add"); Render(window, Path.Combine(output, prefix + "-add.png"));
                Assert(All<Button>(window).Any(b => AutomationName(b) == "开始登录"), "Adding must be an independent page.");
                Assert(!All<Button>(window).Any(b => AutomationName(b) == "启动 Codex"), "Add page must not contain launch actions.");
                window.Navigate("settings"); Render(window, Path.Combine(output, prefix + "-settings.png"));
                window.Navigate("accounts");
                client.DesktopHandoff = new(Guid.NewGuid(), DateTimeOffset.UtcNow, "正在准备账号切换", "等待客户端就绪。", false);
                client.RaiseChanged(); PumpBackground(); window.UpdateLayout();
                AssertOverlayCoverage(window, "AccountSwitchOverlay");
                Render(window, Path.Combine(output, prefix + "-full-switch.png"));
                window.Height = 700; window.UpdateLayout(); AssertOverlayCoverage(window, "AccountSwitchOverlay");
                window.Height = 560; client.DesktopHandoff = null; client.RaiseChanged(); PumpBackground();
                if (dark) All<Button>(window).Single(b => AutomationName(b) == "日间模式").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            window.Width = 640; window.UpdateLayout();
            Assert(All<TextBlock>(window).Any(text => text.Text == "管理账号"), "Wider windows must show sidebar labels.");
            window.Width = window.MinWidth; window.Height = window.MinHeight;
            Render(window, Path.Combine(output, "day-minimum.png"));
            Assert(All<TextBox>(window).Single().ActualWidth > 220, "Minimum window must keep search usable.");
        } finally { window.CloseForExit(); }
        // Verify persistence through a fresh settings instance using the same isolated key.
        Assert(!FixtureSettings("Appearance").DarkAppearance, "Appearance must survive settings recreation.");
        Console.WriteLine("Appearance UI checks passed (both themes, navigation, search, launch menu, persistence, minimum size).");
    }

    private static void AssertOverlayCoverage(Window window, string name)
    {
        window.UpdateLayout();
        var root = (Border)window.Content;
        var overlay = All<Border>(window).Single(border => border.Name == name);
        var position = overlay.TranslatePoint(new Point(), root);
        Assert(overlay.IsVisible && Math.Abs(position.X) < 1 && Math.Abs(position.Y) < 1
            && Math.Abs(overlay.ActualWidth - root.ActualWidth) < 1 && Math.Abs(overlay.ActualHeight - root.ActualHeight) < 1,
            name + " must cover the entire client area, including the sidebar and bottom, after resizing.");
        Assert(overlay.Background is SolidColorBrush brush && brush.Color.A == 255 && brush.Opacity == 1,
            name + " must use an opaque full-window background.");
    }

}
