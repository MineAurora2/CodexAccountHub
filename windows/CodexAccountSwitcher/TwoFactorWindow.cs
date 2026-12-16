using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CodexAccountSwitcher.Core;

namespace CodexAccountSwitcher;

internal sealed class TwoFactorWindow : Window
{
    private readonly Func<DateTimeOffset> clock;
    private readonly Action<string> copy;
    private readonly Func<string, string, string> text;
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

    internal TwoFactorWindow(Func<string, string, string> text, Func<DateTimeOffset>? clock = null, Action<string>? copy = null)
    {
        this.text = text;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        this.copy = copy ?? Clipboard.SetText;
        Title = text("2FA 双因素认证码生成器", "2FA code generator");
        Icon = BitmapFrame.Create(App.IconUri);
        Width = 420; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        SetResourceReference(BackgroundProperty, "Surface");
        var body = new StackPanel { Margin = new Thickness(24) };
        body.Children.Add(new TextBlock { Text = text("输入 Base32 密钥", "Enter a Base32 secret"), Margin = new Thickness(0, 0, 0, 8) });
        AutomationProperties.SetName(secret, text("2FA 密钥", "2FA secret"));
        body.Children.Add(secret);
        code.Margin = new Thickness(0, 20, 0, 4);
        AutomationProperties.SetName(code, text("验证码", "Verification code"));
        body.Children.Add(code); body.Children.Add(countdown); body.Children.Add(progress);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        copyButton = new Button { Name = "CopyTwoFactorCode", Content = text("复制验证码", "Copy code"), Padding = new Thickness(14, 7, 14, 7), IsEnabled = false };
        copyButton.Click += CopyCode;
        var clear = new Button { Name = "ClearTwoFactorSecret", Content = text("清空", "Clear"), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0) };
        clear.Click += (_, _) => { secret.Clear(); secret.Focus(); };
        buttons.Children.Add(copyButton); buttons.Children.Add(clear); body.Children.Add(buttons);
        status.Margin = new Thickness(0, 14, 0, 0); status.SetResourceReference(ForegroundProperty, "Muted");
        body.Children.Add(status);
        var hint = new TextBlock { Text = text("密钥仅在当前窗口使用，关闭后清空。验证码取决于电脑系统时间。", "The secret is cleared when this window closes. Codes use your computer's clock."), TextWrapping = TextWrapping.Wrap, FontSize = 11 };
        hint.SetResourceReference(ForegroundProperty, "Muted"); body.Children.Add(hint);
        Content = body;
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += OnTick;
        secret.TextChanged += OnSecretChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;
        RefreshCode();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) { timer.Start(); secret.Focus(); RefreshCode(); }
    private void OnTick(object? sender, EventArgs e) => RefreshCode();
    private void OnSecretChanged(object sender, TextChangedEventArgs e) { feedbackUntil = null; RefreshCode(); }

    internal void RefreshCode()
    {
        if (closed) return;
        var now = clock();
        var valid = TotpGenerator.TryGenerate(secret.Text, now, out var result);
        code.Text = valid ? result.Code : "------";
        countdown.Text = valid ? text($"{result.RemainingSeconds} 秒后更新", $"Refreshes in {result.RemainingSeconds}s") : "";
        progress.Value = valid ? result.RemainingSeconds : 0;
        copyButton.IsEnabled = valid;
        if (!valid || feedbackUntil is null || now >= feedbackUntil) {
            feedbackUntil = null;
            status.Text = valid ? "" : string.IsNullOrWhiteSpace(secret.Text)
                ? text("输入密钥后将自动显示验证码。", "Enter a secret to generate a code.")
                : text("密钥无效，请检查 Base32 字符及末尾填充。", "Invalid secret. Check the Base32 characters and padding.");
        }
    }

    private void CopyCode(object sender, RoutedEventArgs e)
    {
        feedbackUntil = null;
        RefreshCode();
        if (!copyButton.IsEnabled) return;
        try {
            copy(code.Text);
            status.Text = text("验证码已复制。", "Code copied.");
        }
        catch (ExternalException) {
            status.Text = text("剪贴板暂时不可用，请重试。", "Clipboard unavailable. Please try again.");
        }
        feedbackUntil = clock().AddSeconds(3);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        closed = true;
        timer.Stop(); timer.Tick -= OnTick;
        secret.TextChanged -= OnSecretChanged;
        copyButton.Click -= CopyCode;
        Loaded -= OnLoaded; Closed -= OnClosed;
        secret.Clear(); code.Text = "------"; countdown.Text = ""; status.Text = "";
        progress.Value = 0; copyButton.IsEnabled = false; feedbackUntil = null;
    }
}
