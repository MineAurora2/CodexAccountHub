using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CodexAccountSwitcher;
using CodexAccountSwitcher.Core;

internal static class BatchLoginUiChecks
{
    internal static void Run(IAccountClient accounts)
    {
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var automation = new AutomationFixture();
        var busy = false;
        var window = new BatchLoginWindow(accounts, automation, value => busy = value);
        window.Show(); window.UpdateLayout();
        try {
            var input = Find<TextBox>(window).Single();
            var retries = Find<ComboBox>(window).Single();
            Require((int)retries.SelectedItem == 3, "Batch login must default to three total attempts.");
            input.Text = string.Join("\r\n", Enumerable.Range(1, 3).Select(i => $"batch{i}@example.test----fixture-password----GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"
                + (i == 1 ? "" : "----https://mail.example.test/get" + (i == 3 ? "----ignored-code" : ""))));
            Click(window, "解析预览");
            var list = Find<ListBox>(window).Single();
            Require(input.Text.Length == 0 && list.Items.Count == 3 && list.Items.Cast<string>().All(row => !row.Contains("fixture-password") && !row.Contains("GEZDG") && !row.Contains("mail.example.test") && !row.Contains("ignored-code")), "Parsed UI must clear raw input and hide passwords, secrets and retrieval fields.");
            Click(window, "开始登录");
            Wait(() => automation.Calls == 2);
            Require(busy && !input.IsEnabled && !retries.IsEnabled && !Button(window, "解析预览").IsEnabled, "Running batch must lock input, retry settings and account actions.");
            Require(list.Items.Cast<string>().First().Contains("账号已添加，登录资料保存失败"), "A secret-write failure must remain distinct from a failed login.");
            Click(window, "跳过当前账号");
            Wait(() => automation.Calls == 3);
            Require(list.Items.Cast<string>().ElementAt(1).Contains("已跳过"), "Skip must cancel and drain the current account before the next starts.");
            Click(window, "取消全部");
            Wait(() => !busy);
            Require(automation.Ends == 1 && list.Items.Cast<string>().Last().Contains("已取消"), "Cancel must release the batch lock and retain previous results.");
            RetryChecks(accounts);
        } finally { window.Close(); SynchronizationContext.SetSynchronizationContext(previousContext); }
        Console.WriteLine("PASS: batch UI masks credentials, preserves save failures, locks actions, skips serially and drains cancellation.");
    }

    private static void RetryChecks(IAccountClient accounts)
    {
        foreach (var (retries, failures, code, expectedCalls) in new[] {
            (3, 2, "oauthFailed", 3), (3, 9, "oauthFailed", 3), (1, 9, "timeout", 1), (0, 9, "oauthFailed", 1),
            (3, 9, "invalidCredentials", 1), (3, 9, "identityMismatch", 1), (3, 9, "invalidTotp", 1)
        }) {
            var fixture = new RetryFixture(failures, code);
            var window = new BatchLoginWindow(accounts, fixture, _ => { });
            window.Show(); window.UpdateLayout();
            try {
                Find<ComboBox>(window).Single().SelectedItem = retries;
                Find<TextBox>(window).Single().Text = "retry@example.test----fixture-only----GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
                Click(window, "解析预览"); Click(window, "开始登录");
                Wait(() => fixture.Ends == 1);
                Require(fixture.Calls == expectedCalls, "Configured retries must bound attempts; permanent failures must not retry.");
                var result = Find<ListBox>(window).Single().Items.Cast<string>().Single();
                Require(result.Contains(failures < expectedCalls ? "登录成功" : LoginFailure.MessageFor(code)), "Final row must reflect success or the last failure.");
                if (failures >= expectedCalls) Require(result.Contains($"已尝试 {expectedCalls} 次"), "Failure results must report total attempts.");
                Require(Find<ComboBox>(window).Single().IsEnabled, "Retry settings must unlock after completion.");
            } finally { window.Close(); }
        }
        foreach (var skip in new[] { false, true }) {
            var fixture = new RetryFixture(9, "oauthFailed");
            var busy = false;
            var window = new BatchLoginWindow(accounts, fixture, value => busy = value);
            window.Show(); window.UpdateLayout();
            try {
                Find<TextBox>(window).Single().Text = "retry@example.test----fixture-only----GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
                Click(window, "解析预览"); Click(window, "开始登录");
                Wait(() => Find<ListBox>(window).Single().Items.Cast<string>().Single().Contains("2 秒后自动重试"));
                Click(window, skip ? "跳过当前账号" : "取消全部");
                Wait(() => !busy);
                Require(fixture.Calls == 1 && fixture.Ends == 1, "Skip/cancel during retry delay must prevent another login and release the batch lock.");
                Require(Find<ListBox>(window).Single().Items.Cast<string>().Single().Contains(skip ? "已跳过" : "已取消"), "Retry cancellation must retain the user's requested outcome.");
            } finally { window.Close(); }
        }
        Console.WriteLine("PASS: default/configured/disabled retries, recovery, exhaustion, permanent errors and skip/cancel during retry delay.");
    }

    private static Button Button(Window window, string text) => Find<Button>(window).Single(button => button.Content as string == text);
    private static void Click(Window window, string text) => Button(window, text).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    private static System.Collections.Generic.IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T value) yield return value;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Find<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static void Wait(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition()) {
            if (timer.Elapsed > TimeSpan.FromSeconds(15)) throw new Exception("Batch UI wait timed out.");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame); Thread.Sleep(5);
        }
    }
    private static void Require(bool value, string message) { if (!value) throw new Exception(message); }

    private sealed class RetryFixture(int failures, string code) : IAutomatedAccountClient
    {
        internal int Calls;
        internal int Ends;
        public Task BeginBatchAsync() => Task.CompletedTask;
        public Task EndBatchAsync() { Ends++; return Task.CompletedTask; }
        public void ContinueAutomated() { }
        public Task<AutomatedAccountResult> AddAutomatedAsync(LoginCredential credential, Action<string> progress, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return ++Calls <= failures ? Task.FromException<AutomatedAccountResult>(new LoginFailure(code))
                : Task.FromResult(new AutomatedAccountResult(Guid.NewGuid(), true, false));
        }
    }

    private sealed class AutomationFixture : IAutomatedAccountClient
    {
        internal int Calls;
        internal int Ends;
        public Task BeginBatchAsync() => Task.CompletedTask;
        public Task EndBatchAsync() { Ends++; return Task.CompletedTask; }
        public void ContinueAutomated() { }
        public async Task<AutomatedAccountResult> AddAutomatedAsync(LoginCredential credential, Action<string> progress, CancellationToken ct)
        {
            Calls++;
            if (Calls == 1) return new(Guid.NewGuid(), false, false);
            await Task.Delay(Timeout.Infinite, ct);
            throw new Exception("Unreachable");
        }
    }
}
