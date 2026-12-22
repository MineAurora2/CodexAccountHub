using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using CodexAccountSwitcher.Core;

namespace CodexAccountSwitcher;

public sealed partial class MainWindow
{
    private bool wasCheckingUpdates;
    private bool wasInstallingUpdates;

    private void CaptureMessages()
    {
        messageLog.RecordState("automaticSwitch", "自动切换", State.AutomaticSwitchStatus);
        messageLog.RecordState("desktopResume", "会话恢复", client.DesktopResumeStatus);
        messageLog.RecordState("backendError", "后台", State.Error);
        messageLog.RecordState("localError", "操作", localError);
        messageLog.RecordState("proxy", "网络代理", proxyStatus);
        messageLog.RecordState("updateError", "更新", native.UpdateError == null ? null : T(native.UpdateError));
        if (native.IsChecking && !wasCheckingUpdates) messageLog.Add("更新", "正在检查软件更新。" );
        if (!native.IsChecking && wasCheckingUpdates && native.UpdateError == null)
            messageLog.Add("更新", native.AvailableUpdate is { } available ? "发现新版本 " + available.Version : "当前已是最新版本。");
        if (native.InstallPhase is { } phase)
            messageLog.RecordState("updateProgress", "更新", phase switch {
                UpdateInstallPhase.Downloading => $"正在下载更新：{native.DownloadPercent}%",
                UpdateInstallPhase.Verifying => "正在校验更新文件。",
                _ => "准备安装并重启切换器。"
            });
        else if (wasInstallingUpdates)
            messageLog.RecordState("updateProgress", "更新", "更新任务已结束。" );
        wasCheckingUpdates = native.IsChecking;
        wasInstallingUpdates = native.IsInstalling;
    }

    private void OnLogChanged()
    {
        if (logRefreshQueued || closingForExit || Dispatcher.HasShutdownStarted) return;
        logRefreshQueued = true;
        Dispatcher.BeginInvoke(new Action(() => {
            logRefreshQueued = false;
            if (!closingForExit && IsVisible && page == "settings" && selectedSettingsTab == 4)
                QueueExternalChanged();
        }));
    }

    private StackPanel LogsSettings()
    {
        var panel = SettingsPanel("日志");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var refresh = Button("刷新日志", () => Render(preserveScroll: true));
        refresh.IsEnabled = true;
        actions.Children.Add(refresh);
        var folder = Button("打开日志文件夹", () => {
            try {
                Directory.CreateDirectory(dataPath);
                using var process = Process.Start(new ProcessStartInfo(dataPath) { UseShellExecute = true });
            } catch (Exception ex) { messageLog.Add("日志", "无法打开日志文件夹：" + ex.Message); }
        });
        folder.IsEnabled = true;
        folder.Margin = new Thickness(8, 0, 0, 0);
        actions.Children.Add(folder);
        panel.Children.Add(actions);
        var hint = Text("集中显示系统通知、自动切换、会话恢复、代理、更新、操作消息和自动 reset 日志。按时间倒序显示最近 1000 条，连续相同状态仅记录一次。", 10.5, muted: true);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 0, 0, 12);
        panel.Children.Add(hint);
        if (messageLog.PersistenceError is { } error) {
            var warning = Text("ℹ " + error, 11, muted: true);
            warning.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(warning);
        }
        var entries = messageLog.Read();
        if (entries.Count == 0) {
            panel.Children.Add(Text("暂无消息和日志。", 12, muted: true));
            return panel;
        }
        foreach (var entry in entries)
        {
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            row.Children.Add(Text($"ℹ {entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", UiCulture)} · {entry.Category}", 10.5, muted: true));
            var message = Text(entry.Message, 12);
            message.TextWrapping = TextWrapping.Wrap;
            message.TextTrimming = TextTrimming.None;
            message.Margin = new Thickness(0, 4, 0, 8);
            AutomationProperties.SetName(message, "日志消息");
            row.Children.Add(message);
            row.Children.Add(Rule());
            panel.Children.Add(row);
        }
        return panel;
    }
}
