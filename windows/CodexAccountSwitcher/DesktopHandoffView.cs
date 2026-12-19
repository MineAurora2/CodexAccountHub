using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using CodexAccountSwitcher.Core;

namespace CodexAccountSwitcher;

public sealed partial class MainWindow
{
    private Border? handoffOverlay;
    private Grid? handoffLayer;
    private Grid? handoffPanel;
    private Grid? handoffProgress;
    private TextBlock? handoffHeading;
    private TextBlock? handoffStep;
    private TextBlock? handoffDetail;
    private TextBlock? handoffHint;
    private TextBlock? handoffExtra;
    private TextBlock? handoffElapsed;
    private Button? endHandoffWaiting;
    private StackPanel? handoffNotes;
    private ScrollViewer? handoffDetailViewer;
    private DispatcherTimer? handoffTimer;
    private readonly Border[] handoffBands = new Border[4];
    private readonly WindowsLoadingDots[] handoffDots = new WindowsLoadingDots[4];
    private readonly TextBlock[] handoffLabels = new TextBlock[4];
    private Guid? renderedHandoffID;
    private string? renderedHandoffHeading;
    private double? handoffScrollOffset;
    private bool IsHandoffLocked => client.DesktopHandoff != null;

    private void CreateHandoffView(Border root)
    {
        root.Child = null;
        handoffLayer = new Grid();
        handoffLayer.Children.Add(scrollViewer!);
        handoffPanel = new Grid { Margin = new Thickness(28, 28, 28, 20) };
        foreach (var height in new[] { GridLength.Auto, new GridLength(20), new GridLength(31), new GridLength(22),
            new GridLength(1, GridUnitType.Star), new GridLength(24), new GridLength(30) })
            handoffPanel.RowDefinitions.Add(new RowDefinition { Height = height });

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        handoffHeading = Text("", 21, bold: true);
        handoffHeading.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        handoffHeading.FontWeight = FontWeights.SemiBold;
        handoffHeading.TextWrapping = TextWrapping.Wrap;
        handoffHeading.Margin = new Thickness(0, 0, 12, 0);
        handoffStep = Text("", 10.5);
        handoffStep.SetResourceReference(TextBlock.ForegroundProperty, "HandoffSubtle");
        Grid.SetColumn(handoffStep, 1);
        header.Children.Add(handoffHeading); header.Children.Add(handoffStep);
        handoffPanel.Children.Add(header);

        handoffProgress = new Grid();
        Grid.SetRow(handoffProgress, 2);
        var labels = new[] { "准备切换", "启动客户端", "恢复会话", "完成" };
        for (var i = 0; i < 4; i++) {
            handoffProgress.ColumnDefinitions.Add(new ColumnDefinition());
            var column = new Grid { Margin = new Thickness(0, 0, i == 3 ? 0 : 5, 0) };
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });
            handoffBands[i] = new Border { CornerRadius = new CornerRadius(2.5) };
            handoffBands[i].SetResourceReference(Border.BackgroundProperty, "HandoffTrack");
            handoffDots[i] = new WindowsLoadingDots { Height = 5 };
            handoffDots[i].SetResourceReference(WindowsLoadingDots.DotBrushProperty, "HandoffAccent");
            column.Children.Add(handoffBands[i]); column.Children.Add(handoffDots[i]);
            handoffLabels[i] = Text(labels[i], 10.5);
            handoffLabels[i].HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetRow(handoffLabels[i], 2);
            column.Children.Add(handoffLabels[i]);
            Grid.SetColumn(column, i); handoffProgress.Children.Add(column);
        }
        handoffPanel.Children.Add(handoffProgress);

        handoffDetail = Text("", 11.8);
        handoffDetail.TextWrapping = TextWrapping.Wrap;
        handoffDetail.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        handoffHint = Text("", 10.8);
        handoffHint.TextWrapping = TextWrapping.Wrap;
        handoffHint.Margin = new Thickness(0, 4, 0, 0);
        handoffHint.SetResourceReference(TextBlock.ForegroundProperty, "HandoffSubtle");
        handoffExtra = Text("", 10.8);
        handoffExtra.TextWrapping = TextWrapping.Wrap;
        handoffExtra.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        handoffNotes = new StackPanel();
        handoffNotes.Children.Add(handoffDetail); handoffNotes.Children.Add(handoffHint); handoffNotes.Children.Add(handoffExtra);
        Grid.SetRow(handoffNotes, 4); handoffPanel.Children.Add(handoffNotes);

        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var elapsed = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var dot = new Ellipse { Width = 4, Height = 4, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, "HandoffSubtle");
        handoffElapsed = Text("", 10.5);
        handoffElapsed.SetResourceReference(TextBlock.ForegroundProperty, "HandoffSubtle");
        elapsed.Children.Add(dot); elapsed.Children.Add(handoffElapsed); footer.Children.Add(elapsed);
        endHandoffWaiting = new Button { Content = "结束等待", Style = (Style)FindResource("HandoffEndWaiting"),
            Visibility = Visibility.Hidden, IsEnabled = false };
        AutomationProperties.SetName(endHandoffWaiting, "结束等待");
        endHandoffWaiting.Click += (_, _) => {
            if (client.DesktopHandoff is not { CanEndWaiting: true } state
                || !state.HasEndWaitingDelayElapsed(DateTimeOffset.UtcNow)) return;
            client.EndDesktopWaiting(); UpdateHandoffView();
        };
        Grid.SetColumn(endHandoffWaiting, 1); footer.Children.Add(endHandoffWaiting);
        Grid.SetRow(footer, 6); handoffPanel.Children.Add(footer);

        handoffOverlay = new Border { Child = handoffPanel, Visibility = Visibility.Collapsed, MinHeight = 220, Focusable = true };
        handoffOverlay.SetResourceReference(Border.BackgroundProperty, "ListSurface");
        handoffLayer.Children.Add(handoffOverlay); root.Child = handoffLayer;
        handoffTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        handoffTimer.Tick += (_, _) => UpdateHandoffView();
    }

    private void UpdateHandoffView()
    {
        var state = client.DesktopHandoff;
        if (scrollViewer == null || Content is not Border root) return;
        if (handoffOverlay == null) CreateHandoffView(root);
        var wasLocked = handoffOverlay!.Visibility == Visibility.Visible;
        scrollViewer.IsEnabled = state == null;
        if (twoFactorWindow != null) twoFactorWindow.IsEnabled = state == null;
        if (batchLoginWindow != null) batchLoginWindow.IsEnabled = state == null;
        foreach (var owned in OwnedWindows.Cast<Window>()) owned.IsEnabled = state == null;
        handoffOverlay.Visibility = state == null ? Visibility.Collapsed : Visibility.Visible;
        if (state == null) {
            handoffTimer!.Stop();
            foreach (var dots in handoffDots) dots.IsActive = false;
            handoffLayer!.Height = double.NaN;
            if (handoffDetailViewer != null) {
                handoffDetailViewer.Content = null;
                handoffPanel!.Children.Remove(handoffDetailViewer);
                handoffPanel.Children.Add(handoffNotes!);
                handoffDetailViewer = null;
            }
            if (handoffScrollOffset is { } offset) scrollViewer.ScrollToVerticalOffset(offset);
            handoffScrollOffset = null; renderedHandoffID = null; renderedHandoffHeading = null;
            return;
        }
        if (!wasLocked) {
            handoffScrollOffset = scrollViewer.VerticalOffset;
            foreach (var combo in activeComboBoxes.ToArray()) combo.IsDropDownOpen = false;
            Mouse.Capture(null); Keyboard.ClearFocus(); handoffOverlay.Focus();
        }
        var waitingForExit = state.Phase == DesktopHandoffPhase.WaitingForExit;
        handoffLayer!.Height = Math.Min(waitingForExit ? 320 : 262, Math.Max(220, MaxHeight - 48));
        if (handoffDetailViewer == null) {
            handoffPanel!.Children.Remove(handoffNotes!);
            handoffDetailViewer = new ScrollViewer { Content = handoffNotes,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Grid.SetRow(handoffDetailViewer, 4); handoffPanel.Children.Add(handoffDetailViewer);
        }

        var phase = waitingForExit ? 0 : Math.Clamp((int)state.Phase, 0, 3);
        var completed = state.Phase == DesktopHandoffPhase.Completed;
        var special = waitingForExit || state.Stage.Contains("异常", StringComparison.Ordinal) || state.Stage == "正在结束等待";
        var heading = completed ? "切换完成" : special ? state.Stage
            : new[] { "正在切换账号", "正在启动客户端", "正在恢复会话", "正在完成切换" }[phase];
        if ((renderedHandoffID != state.ID || renderedHandoffHeading != heading) && SystemParameters.ClientAreaAnimation)
            handoffHeading!.BeginAnimation(OpacityProperty, new DoubleAnimation(0.65, 1, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop });
        renderedHandoffID = state.ID; renderedHandoffHeading = heading;
        handoffHeading!.Text = heading;
        handoffStep!.Text = completed ? "已完成" : $"步骤 {phase + 1} / 4";
        AutomationProperties.SetName(handoffProgress!, completed ? "账号切换进度：切换完成"
            : $"账号切换进度：{handoffLabels[phase].Text}，步骤 {phase + 1} / 4");
        AutomationProperties.SetItemStatus(handoffProgress!, state.Stage);
        for (var i = 0; i < 4; i++) {
            handoffBands[i].SetResourceReference(Border.BackgroundProperty, i <= phase ? "HandoffAccent" : "HandoffTrack");
            handoffBands[i].Opacity = !completed && i == phase ? 0.10 : 1;
            handoffDots[i].IsActive = !completed && i == phase;
            handoffLabels[i].SetResourceReference(TextBlock.ForegroundProperty, completed || i == phase ? "HandoffAccent" : "HandoffSubtle");
            handoffLabels[i].FontWeight = i == phase ? FontWeights.Medium : FontWeights.Normal;
        }
        var lines = state.Detail.Replace("\r", "", StringComparison.Ordinal).Split('\n');
        handoffDetail!.Text = lines[0];
        handoffHint!.Text = completed ? "即将恢复切换器的全部操作。"
            : waitingForExit ? state.Stage == "正在结束等待" ? "完成取消后恢复操作，原账号未更改。"
                : "退出后将自动继续切换，无需再次点击切换。"
            : state.Stage == "正在结束等待" ? "完成收尾后恢复操作，已发送的消息仍可能执行。"
            : new[] { "完成后将自动启动客户端，请稍候。", native.AutoContinueDesktopSessions
                    ? "启动完成后，将继续恢复之前的会话。" : "客户端就绪后，切换器将自动恢复操作。",
                "全部确认后，切换器将自动恢复操作。", "客户端界面加载就绪后，自动完成切换。" }[phase];
        handoffExtra!.Text = string.Join("\n", lines.Skip(1));
        handoffExtra.Margin = new Thickness(0, handoffExtra.Text.Length == 0 ? 0 : 6, 0, 0);
        var now = DateTimeOffset.UtcNow;
        var elapsed = now - state.StartedAt;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        handoffElapsed!.Text = $"已等待 {(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
        var showEndWaiting = state.HasEndWaitingDelayElapsed(now);
        endHandoffWaiting!.Content = waitingForExit ? "取消本次切换" : "结束等待";
        AutomationProperties.SetName(endHandoffWaiting, (string)endHandoffWaiting.Content);
        endHandoffWaiting!.Visibility = showEndWaiting ? Visibility.Visible : Visibility.Hidden;
        endHandoffWaiting.IsEnabled = showEndWaiting && state.CanEndWaiting;
        if (IsVisible && WindowState != WindowState.Minimized) handoffTimer!.Start(); else handoffTimer!.Stop();
    }
}
