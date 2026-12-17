using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;

internal static partial class Program
{
    private static void GenerateReadmePosters(string output)
    {
        var now = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.FromHours(8));
        var client = new FixtureClient();
        var logTime = now;
        client.MessageLog = new ApplicationLog(now: () => { logTime = logTime.AddSeconds(5); return logTime; });
        client.State = client.State with {
            Settings = new(ShowsFiveHourUsage: true, AutoSwitch: new(true)),
            Tags = [new(Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"), "满血", true)],
            Groups = [new(Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"), "工作账号")],
            Accounts = client.State.Accounts.Select((row, i) => row with {
                Profile = row.Profile with { Email = i == 0 ? "personal@example.test" : "studio@example.test",
                    TagIDs = [Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa")],
                    GroupID = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb") },
                Usage = new(i == 0 ? 83 : 64, now.AddDays(4), i == 0 ? 32 : 76, now.AddHours(2 + i), i == 0 ? 2 : 0),
                SubscriptionView = new("activeUntil", ActiveUntil: now.AddDays(30), PlanType: i == 0 ? "plus" : "pro",
                    FetchedAt: now, StaleAfter: now.AddHours(1), AutoRenew: "yes", PaymentDelinquent: "no")
            }).ToArray()
        };
        var native = FixtureSettings("Readme");
        native.AutoContinueDesktopSessions = true;
        var window = new MainWindow(client, native: native, clock: () => now) { MaxHeight = 980 };
        try {
            void Capture(string name) => Render(window, Path.Combine(output, name + "-source.png"));
            Capture("hero");
            Poster("hero", "Codex账号切换器", "多账号管理\n自动切换与继续", "Windows 10 / 11 x64\n额度、订阅、日志，一处查看", (FrameworkElement)window.Content);
            Poster("usage-and-subscription", "额度与订阅", "双周期额度\n清楚掌握", "5 小时与每周剩余\n套餐、重置时间与订阅日期", (FrameworkElement)window.Content);
            native.CompactAccountView = true;
            window.Navigate("accounts"); Capture("compact");
            native.CompactAccountView = false;
            window.Navigate("manage"); Capture("account-management");
            Poster("account-management", "账号管理", "搜索与分类\n多账号更有序", "备注、标签、分组与筛选\n批量分类和浏览器登录", (FrameworkElement)window.Content);
            window.Navigate("settings"); SelectSettingsTab(window, 2); Capture("automation");
            var tabs = All<TabControl>(window).Single();
            var border = (Border)((TabItem)tabs.Items[2]).Content;
            var panel = (StackPanel)border.Child;
            var toggle = All<CheckBox>(panel).Single(control => AutomationName(control) == "切换账号后自动继续客户端会话");
            var recoveryY = ((FrameworkElement)toggle.Parent).TranslatePoint(new Point(), border).Y;
            var resetToggle = All<CheckBox>(panel).Single(control => AutomationName(control) == client.State.Text("auto_reset"));
            var resetY = ((FrameworkElement)resetToggle.Parent).TranslatePoint(new Point(), border).Y;
            Poster("automatic-switching", "自动切换账号", "低额度时\n自动选下一个", "三种策略 · 默认 5% 阈值\n客户端运行时每分钟检测", border, new Rect(0, 0, border.ActualWidth, recoveryY - 8));
            Poster("session-recovery", "客户端会话恢复", "切换账号后\n在原会话继续", "记录 → 切换 → 启动 → 继续\n独立开关，结果在日志中查看", border,
                new Rect(0, recoveryY - 8, border.ActualWidth, resetY - recoveryY + 4));
            foreach (var entry in new[] {
                ("网络代理", "代理连接成功：ChatGPT HTTP 200"),
                ("自动切换", "当前账号额度不足，正在检查可用账号。"),
                ("自动切换", "已自动切换到 studio@example.test。"),
                ("会话恢复", "已记录 1 个待继续的客户端会话。"),
                ("会话恢复", "账号已切换。客户端会话：已继续 1 个，未确认 0 个。")
            }) client.MessageLog.Add(entry.Item1, entry.Item2);
            window.Navigate("settings"); SelectSettingsTab(window, 4); Capture("logs");
            var logsBorder = (Border)((TabItem)All<TabControl>(window).Single().Items[4]).Content;
            Poster("message-logs", "消息与日志", "切换与恢复\n都有记录", "时间、来源、结果集中查看\n本机保存 · 信息通知 ℹ", logsBorder,
                new Rect(0, 0, logsBorder.ActualWidth, Math.Min(720, logsBorder.ActualHeight)));
            Console.WriteLine("README: six posters generated from real WPF controls with demonstration data.");
        }
        finally { window.CloseForExit(); }

        void Poster(string name, string eyebrow, string headline, string description, FrameworkElement source, Rect? crop = null)
        {
            window.UpdateLayout();
            var bounds = crop ?? new Rect(0, 0, source.ActualWidth, source.ActualHeight);
            Assert(bounds.Width > 0 && bounds.Height > 0, "README source must be arranged.");
            var capture = new DrawingVisual();
            using (var draw = capture.RenderOpen()) draw.DrawRectangle(new VisualBrush(source) {
                ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds, Stretch = Stretch.Fill
            }, null, new Rect(0, 0, bounds.Width, bounds.Height));
            var screenshot = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width * 3), (int)Math.Ceiling(bounds.Height * 3), 288, 288, PixelFormats.Pbgra32);
            screenshot.Render(capture);
            var visual = new DrawingVisual();
            using (var draw = visual.RenderOpen()) {
                draw.DrawRectangle(new SolidColorBrush(Color.FromRgb(245, 246, 250)), null, new Rect(0, 0, 1800, 1000));
                TextAt(draw, eyebrow, 42, 80, 100, true);
                draw.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0, 100, 230)), null, new Rect(80, 195, 84, 8), 4, 4);
                TextAt(draw, headline, 78, 80, 260, true);
                TextAt(draw, description, 31, 84, 535, false);
                TextAt(draw, name is "automatic-switching" or "session-recovery"
                    ? "真实界面 · 演示数据\n此开关默认关闭，按需开启"
                    : "真实界面 · 演示数据\nWindows 10 / 11 x64", 23, 84, 850, false);
                var scale = Math.Min(930 / bounds.Width, 850 / bounds.Height);
                var destination = new Rect(790 + (930 - bounds.Width * scale) / 2, 75 + (850 - bounds.Height * scale) / 2,
                    bounds.Width * scale, bounds.Height * scale);
                draw.DrawRoundedRectangle(Brushes.White, new Pen(new SolidColorBrush(Color.FromRgb(210, 214, 223)), 2),
                    new Rect(destination.X - 12, destination.Y - 12, destination.Width + 24, destination.Height + 24), 14, 14);
                draw.DrawImage(screenshot, destination);
            }
            var bitmap = new RenderTargetBitmap(1800, 1000, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(output, name + ".png")); encoder.Save(file);
        }
    }

    private static void TextAt(DrawingContext draw, string text, double size, double x, double y, bool bold)
    {
        var formatted = new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Microsoft YaHei"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            size, new SolidColorBrush(Color.FromRgb(20, 24, 32)), 1);
        draw.DrawText(formatted, new Point(x, y));
    }
}
