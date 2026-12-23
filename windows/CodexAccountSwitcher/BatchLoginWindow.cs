using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using CodexAccountSwitcher.Core;

namespace CodexAccountSwitcher;

internal sealed class BatchLoginWindow : Window
{
    private readonly IAccountClient accounts;
    private readonly IAutomatedAccountClient automation;
    private readonly Action<bool> busyChanged;
    private readonly TextBox input = new() { AcceptsReturn = true, Height = 130, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsUndoEnabled = false };
    private readonly ObservableCollection<string> results = [];
    private readonly TextBlock status = new() { Text = "每行：账号----密码----2FA密钥[----取件URL]；URL 及取件码暂忽略，每次新开来宾窗口登录", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 10) };
    private readonly Button parse = new() { Content = "解析预览", Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button start = new() { Content = "开始登录", IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button resume = new() { Content = "继续检查", IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button skip = new() { Content = "跳过当前账号", IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button cancel = new() { Content = "取消全部", IsEnabled = false };
    private readonly ComboBox retries = new() { Name = "BatchLoginRetries", Width = 70, ItemsSource = Enumerable.Range(0, 11), SelectedItem = 3 };
    private IReadOnlyList<LoginImportRow> rows = [];
    private CancellationTokenSource? batch;
    private CancellationTokenSource? current;
    private TaskCompletionSource? paused;
    private bool closeRequested;
    private bool skipped;

    internal BatchLoginWindow(IAccountClient accounts, IAutomatedAccountClient automation, Action<bool> busyChanged)
    {
        this.accounts = accounts; this.automation = automation; this.busyChanged = busyChanged;
        Title = "批量自动登录"; Width = 720; Height = 590; MinWidth = 620; MinHeight = 470;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Surface");
        var body = new DockPanel { Margin = new Thickness(20) };
        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "粘贴账号列表（解析后清空输入，预览隐藏密码和密钥）", Margin = new Thickness(0, 0, 0, 8) });
        AutomationProperties.SetName(input, "批量登录账号列表");
        top.Children.Add(input); top.Children.Add(status);
        var retrySettings = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        retrySettings.Children.Add(new TextBlock { Text = "自动重试次数", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        AutomationProperties.SetName(retries, "自动重试次数");
        retrySettings.Children.Add(retries);
        retrySettings.Children.Add(new TextBlock { Text = "含首次登录，选 3 最多尝试 3 次；0 为不重试", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) });
        top.Children.Add(retrySettings);
        var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var button in new[] { parse, start, resume, skip, cancel }) { button.Padding = new Thickness(8, 6, 8, 6); button.Margin = new Thickness(0, 0, 8, 6); buttons.Children.Add(button); }
        top.Children.Add(buttons); DockPanel.SetDock(top, Dock.Top); body.Children.Add(top);
        var hint = new TextBlock { Text = "成功后明文保存密码及 2FA 密钥到本机账号目录。每次登录限时 10 分钟，重试间隔 2 秒；密码、2FA 或身份错误不重试。人工验证请操作浏览器，限流或网络故障会暂停队列。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(hint, Dock.Bottom); body.Children.Add(hint);
        var list = new ListBox { ItemsSource = results };
        AutomationProperties.SetName(list, "批量登录结果"); body.Children.Add(list); Content = body;
        parse.Click += (_, _) => Parse();
        input.TextChanged += (_, _) => { if (batch == null) start.IsEnabled = false; };
        start.Click += async (_, _) => await RunAsync();
        resume.Click += (_, _) => { paused?.TrySetResult(); automation.ContinueAutomated(); };
        skip.Click += (_, _) => { skipped = true; current?.Cancel(); };
        cancel.Click += (_, _) => batch?.Cancel();
        Closing += (_, e) => { if (batch != null) { closeRequested = true; batch.Cancel(); e.Cancel = true; SetStatus("正在取消并清理登录任务…"); } };
        Closed += (_, _) => { input.Clear(); rows = []; results.Clear(); };
    }

    private void Parse()
    {
        if (accounts.DesktopHandoff != null) return;
        rows = LoginImport.Parse(input.Text, accounts.State.Accounts.Select(row => row.Profile.Email).OfType<string>());
        input.Clear();
        results.Clear();
        foreach (var row in rows) results.Add($"第 {row.Line} 行  {row.Email}  —  {row.Status}");
        var valid = rows.Count(row => row.Credential != null);
        SetStatus($"共 {rows.Count} 行，可登录 {valid} 个；密码和密钥已隐藏。");
        start.IsEnabled = valid > 0;
    }

    private async Task RunAsync()
    {
        if (batch != null || accounts.DesktopHandoff != null) return;
        batch = new CancellationTokenSource();
        var ct = batch.Token;
        var acquired = false;
        var stopped = false;
        var maxAttempts = Math.Max(1, (int)retries.SelectedItem);
        busyChanged(true);
        input.IsEnabled = parse.IsEnabled = start.IsEnabled = retries.IsEnabled = false;
        cancel.IsEnabled = resume.IsEnabled = true;
        try {
            await automation.BeginBatchAsync(); acquired = true;
            for (var index = 0; index < rows.Count; index++) {
                ct.ThrowIfCancellationRequested();
                var row = rows[index];
                if (row.Credential is not { } credential) continue;
                var position = index;
                void Update(string message) {
                    if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => Update(message))); return; }
                    results[position] = $"第 {row.Line} 行  {row.Email}  —  {message}";
                    accounts.MessageLog?.Add("批量登录", results[position]);
                    status.Text = $"正在处理 {position + 1}/{rows.Count}：{row.Email} · {message}";
                }
                using var accountCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                current = accountCancellation; skipped = false; skip.IsEnabled = true;
                var attempts = 0;
                try {
                    AutomatedAccountResult result;
                    while (true) {
                        accountCancellation.Token.ThrowIfCancellationRequested();
                        attempts++;
                        Update($"正在启动登录（第 {attempts}/{maxAttempts} 次尝试）");
                        try {
                            result = await automation.AddAutomatedAsync(credential, Update, accountCancellation.Token);
                            break;
                        } catch (LoginFailure ex) when (IsRetryable(ex.Code) && attempts < maxAttempts) {
                            Update($"{ex.Message}；2 秒后自动重试（下一次为第 {attempts + 1}/{maxAttempts} 次尝试）");
                            await Task.Delay(TimeSpan.FromSeconds(2), accountCancellation.Token);
                        }
                    }
                    Update(result.LoginSaved ? "登录成功，登录资料已保存" : "账号已添加，登录资料保存失败");
                    if (result.CleanupFailed) {
                        skip.IsEnabled = false;
                        stopped = true;
                        Update((result.LoginSaved ? "账号已添加，登录资料已保存" : "账号已添加，登录资料保存失败") + "；浏览器资料清理失败，队列已停止");
                        SetStatus("账号已添加，但浏览器资料清理失败。队列已停止，请关闭登录浏览器后重试。");
                        break;
                    }
                } catch (OperationCanceledException) { Update(skipped && !ct.IsCancellationRequested ? "已跳过" : "已取消"); }
                catch (LoginFailure ex) {
                    Update(ex.Message + $"（已尝试 {attempts} 次）");
                    if (ex.Code == "cleanup") { stopped = true; break; }
                    if (ex.Code is "network" or "rateLimited" or "browserMissing" or "browserStart") {
                        skip.IsEnabled = false;
                        paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        SetStatus(ex.Message + "；处理后点击“继续检查”继续下一账号。");
                        await paused.Task.WaitAsync(ct); paused = null;
                    }
                } catch (Exception) {
                    stopped = true;
                    Update("后台通信或任务失败，已停止队列");
                    break;
                } finally {
                    current = null; skip.IsEnabled = false;
                    // Drop secrets as soon as each row completes.
                    if (rows is LoginImportRow[] mutable) mutable[index] = row with { Credential = null };
                }
            }
            if (!stopped) SetStatus(ct.IsCancellationRequested ? "批量登录已取消，已完成的账号保留。" : "批量登录已结束，请查看逐条结果。");
        } catch (OperationCanceledException) { SetStatus("批量登录已取消，已完成的账号保留。"); }
        catch (Exception) { SetStatus("无法执行批量登录，请检查是否有其他账号操作正在进行。"); }
        finally {
            if (acquired) {
                try { await automation.EndBatchAsync(); }
                catch (Exception) { SetStatus("登录任务清理失败，请重启软件后再操作账号。"); }
            }
            batch.Dispose(); batch = null; current = null; paused = null; rows = [];
            cancel.IsEnabled = resume.IsEnabled = skip.IsEnabled = false;
            input.IsEnabled = parse.IsEnabled = retries.IsEnabled = true;
            busyChanged(false);
            if (closeRequested) Close();
        }
    }

    private void SetStatus(string message) { status.Text = message; accounts.MessageLog?.Add("批量登录", message); }

    private static bool IsRetryable(string code) => code is "oauthFailed" or "timeout" or "automation"
        or "browserClosed" or "backendClosed" or "backendRejected" or "loginRejected"
        or "identityUnavailable" or "invalidResponse" or "invalidCredential";
}
