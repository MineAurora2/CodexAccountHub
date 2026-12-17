using System;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;

internal static partial class Program
{
    private static void VerifyLogsUI(string output)
    {
        var root = Path.Combine(Path.GetTempPath(), "switcher-logs-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var log = new ApplicationLog(root);
        var client = new FixtureClient { MessageLog = log, DesktopResumeStatus = "没有需要自动继续的客户端会话。" };
        client.State = client.State with { AutomaticSwitchStatus = "当前账号额度充足。", Error = "测试后台错误" };
        log.Add("系统通知", "无可用额度会话");
        File.WriteAllText(Path.Combine(root, "auto-reset.jsonl"),
            "{\"timestamp\":\"2026-12-18T01:00:00Z\",\"event\":\"reset_result\",\"outcome\":\"reset\"}\n");
        var window = new MainWindow(client, native: FixtureSettings("Logs"), dataPath: root);
        try
        {
            Render(window, Path.Combine(output, "accounts-messages-moved-zh.png"));
            Assert(!All<TextBlock>(window).Any(text => text.Text is "当前账号额度充足。" or "没有需要自动继续的客户端会话。" or "测试后台错误"),
                "Home must start with account content, with status/error messages moved to Logs.");
            var initialCount = log.Read().Count;
            window.Navigate("accounts"); window.Navigate("accounts");
            Assert(log.Read().Count == initialCount, "Repeated home renders must not duplicate status messages.");
            window.Navigate("settings"); SelectSettingsTab(window, 4);
            Assert(All<TabControl>(window).Single().Items.Count == 5, "Logs must be its own settings category.");
            foreach (var message in new[] { "当前账号额度充足。", "没有需要自动继续的客户端会话。", "测试后台错误", "无可用额度会话" })
                Assert(All<TextBlock>(window).Any(text => text.Text == message), "Logs must include status, recovery, errors and system notifications: " + message);
            Assert(All<TextBlock>(window).Any(text => text.Text.Contains("reset_result")), "Logs must include existing reset events.");
            Assert(All<TextBlock>(window).Any(text => text.Text.StartsWith("ℹ ")), "Log rows must use the information symbol.");
            Assert(App.NotificationIcon == System.Windows.Forms.ToolTipIcon.Info, "Every Windows tray notification must use the information icon.");
            Render(window, Path.Combine(output, "settings-logs-zh.png"));
            client.State = client.State with { IsMutating = true };
            window.Navigate("accounts"); window.Navigate("settings"); SelectSettingsTab(window, 4);
            Assert(All<Button>(window).Single(button => AutomationName(button) == "刷新日志").IsEnabled,
                "Logs must remain readable during account operations.");
            Assert(new ApplicationLog(root).Read().Any(entry => entry.Message == "当前账号额度充足。"),
                "Moved messages must remain available after application restart.");
        }
        finally { window.CloseForExit(); SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root); }
        Console.WriteLine("PASS: dedicated log tab, clean home, timestamped merged messages, information icons, deduplication and restart history.");
    }
}
