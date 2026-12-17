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
            input.Text = string.Join("\r\n", Enumerable.Range(1, 3).Select(i => $"batch{i}@example.test----fixture-password----GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"));
            Click(window, "解析预览");
            var list = Find<ListBox>(window).Single();
            Require(input.Text.Length == 0 && list.Items.Count == 3 && list.Items.Cast<string>().All(row => !row.Contains("fixture-password") && !row.Contains("GEZDG")), "Parsed UI must clear raw input and hide passwords and secrets.");
            Click(window, "开始登录");
            Wait(() => automation.Calls == 2);
            Require(busy && !input.IsEnabled && !Button(window, "解析预览").IsEnabled, "Running batch must lock input and account actions.");
            Require(list.Items.Cast<string>().First().Contains("账号已添加，登录资料保存失败"), "A secret-write failure must remain distinct from a failed login.");
            Click(window, "跳过当前账号");
            Wait(() => automation.Calls == 3);
            Require(list.Items.Cast<string>().ElementAt(1).Contains("已跳过"), "Skip must cancel and drain the current account before the next starts.");
            Click(window, "取消全部");
            Wait(() => !busy);
            Require(automation.Ends == 1 && list.Items.Cast<string>().Last().Contains("已取消"), "Cancel must release the batch lock and retain previous results.");
        } finally { window.Close(); SynchronizationContext.SetSynchronizationContext(previousContext); }
        Console.WriteLine("PASS: batch UI masks credentials, preserves save failures, locks actions, skips serially and drains cancellation.");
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
            if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw new Exception("Batch UI wait timed out.");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame); Thread.Sleep(5);
        }
    }
    private static void Require(bool value, string message) { if (!value) throw new Exception(message); }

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
