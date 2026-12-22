using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CodexAccountSwitcher.Core;

namespace CodexAccountSwitcher;

internal sealed class TwoFactorView : UserControl, IDisposable
{
    private readonly Func<DateTimeOffset> clock;
    private readonly Action<string> copy;
    private readonly Action<string>? log;
    private readonly DispatcherTimer timer;
    private readonly TextBox secret = new() { Name = "TwoFactorSecret", MinHeight = 34, VerticalContentAlignment = VerticalAlignment.Center, IsUndoEnabled = false };
    private readonly TextBlock code = new() { Name = "TwoFactorCode", Text = "------", FontSize = 40, FontFamily = new FontFamily("Consolas"), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock countdown = new() { Name = "TwoFactorCountdown", HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock status = new() { Name = "TwoFactorStatus", TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
    private readonly ProgressBar progress = new() { Name = "TwoFactorProgress", Minimum = 0, Maximum = 30, Height = 5, Margin = new Thickness(0, 10, 0, 16) };
    private readonly Button copyButton;
    private DateTimeOffset? feedbackUntil;
    private bool closed;

    internal bool IsTimerRunning => timer.IsEnabled;

    internal TwoFactorView(Func<DateTimeOffset>? clock = null, Action<string>? copy = null, Action<string>? log = null)
    {
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        this.copy = copy ?? Clipboard.SetText;
        this.log = log;
        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(new TextBlock { Text = "输入 Base32 密钥", Margin = new Thickness(0, 0, 0, 8) });
        AutomationProperties.SetName(secret, "2FA 密钥");
        body.Children.Add(secret);
        code.Margin = new Thickness(0, 20, 0, 4);
        AutomationProperties.SetName(code, "验证码");
        body.Children.Add(code); body.Children.Add(countdown); body.Children.Add(progress);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        copyButton = new Button { Name = "CopyTwoFactorCode", Content = "复制验证码", Padding = new Thickness(14, 7, 14, 7), IsEnabled = false };
        copyButton.Click += CopyCode;
        var clear = new Button { Name = "ClearTwoFactorSecret", Content = "清空", Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0) };
        clear.Click += (_, _) => { if (!IsEnabled) return; secret.Clear(); secret.Focus(); };
        buttons.Children.Add(copyButton); buttons.Children.Add(clear); body.Children.Add(buttons);
        status.Margin = new Thickness(0, 14, 0, 0); status.SetResourceReference(ForegroundProperty, "Muted");
        body.Children.Add(status);
        var hint = new TextBlock { Text = "密钥仅在当前页面使用，离开页面或隐藏切换器后清空。验证码取决于电脑系统时间。", TextWrapping = TextWrapping.Wrap, FontSize = 11 };
        hint.SetResourceReference(ForegroundProperty, "Muted"); body.Children.Add(hint);
        Content = body;
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += OnTick;
        secret.TextChanged += OnSecretChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnVisibilityChanged;
        RefreshCode();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) { if (IsVisible) timer.Start(); secret.Focus(); RefreshCode(); }
    private void OnUnloaded(object sender, RoutedEventArgs e) => timer.Stop();
    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) { if (IsVisible && !closed) { timer.Start(); RefreshCode(); } else timer.Stop(); }

    internal void ClearSensitiveState()
    {
        timer.Stop(); secret.Clear(); code.Text = "------"; countdown.Text = ""; status.Text = "";
        progress.Value = 0; copyButton.IsEnabled = false; feedbackUntil = null;
    }
    private void OnTick(object? sender, EventArgs e) => RefreshCode();
    private void OnSecretChanged(object sender, TextChangedEventArgs e) { feedbackUntil = null; RefreshCode(); }

    internal void RefreshCode()
    {
        if (closed) return;
        var now = clock();
        var valid = TotpGenerator.TryGenerate(secret.Text, now, out var result);
        code.Text = valid ? result.Code : "------";
        countdown.Text = valid ? $"{result.RemainingSeconds} 秒后更新" : "";
        progress.Value = valid ? result.RemainingSeconds : 0;
        copyButton.IsEnabled = valid;
        if (!valid || feedbackUntil is null || now >= feedbackUntil) {
            feedbackUntil = null;
            status.Text = valid ? "" : string.IsNullOrWhiteSpace(secret.Text)
                ? "输入密钥后将自动显示验证码。"
                : "密钥无效，请检查 Base32 字符及末尾填充。";
            log?.Invoke(status.Text);
        }
    }

    private void CopyCode(object sender, RoutedEventArgs e)
    {
        if (!IsEnabled) return;
        feedbackUntil = null;
        RefreshCode();
        if (!copyButton.IsEnabled) return;
        try {
            copy(code.Text);
            status.Text = "验证码已复制。";
        }
        catch (ExternalException) {
            status.Text = "剪贴板暂时不可用，请重试。";
        }
        log?.Invoke(status.Text);
        feedbackUntil = clock().AddSeconds(3);
    }

    public void Dispose()
    {
        closed = true;
        timer.Stop(); timer.Tick -= OnTick;
        secret.TextChanged -= OnSecretChanged;
        copyButton.Click -= CopyCode;
        Loaded -= OnLoaded; Unloaded -= OnUnloaded; IsVisibleChanged -= OnVisibilityChanged;
        secret.Clear(); code.Text = "------"; countdown.Text = ""; status.Text = "";
        progress.Value = 0; copyButton.IsEnabled = false; feedbackUntil = null;
    }
}
