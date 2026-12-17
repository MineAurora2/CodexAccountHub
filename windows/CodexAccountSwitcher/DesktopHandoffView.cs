using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace CodexAccountSwitcher;

public sealed partial class MainWindow
{
    private Border? handoffOverlay;
    private TextBlock? handoffHeading;
    private TextBlock? handoffDetail;
    private Button? endHandoffWaiting;
    private StackPanel? handoffPanel;
    private ScrollViewer? handoffDetailViewer;
    private DispatcherTimer? handoffTimer;
    private bool IsHandoffLocked => client.DesktopHandoff != null;

    private void UpdateHandoffView()
    {
        var state = client.DesktopHandoff;
        if (scrollViewer == null || Content is not Border root) return;
        if (handoffOverlay == null) {
            root.Child = null;
            var layer = new Grid();
            layer.Children.Add(scrollViewer);
            var panel = new StackPanel { Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Center };
            handoffPanel = panel;
            handoffHeading = Text("", 17, bold: true);
            handoffHeading.TextWrapping = TextWrapping.Wrap;
            handoffDetail = Text("", 13);
            handoffDetail.TextWrapping = TextWrapping.Wrap;
            handoffDetail.Margin = new Thickness(0, 12, 0, 16);
            endHandoffWaiting = new Button { Content = "结束等待", HorizontalAlignment = HorizontalAlignment.Right,
                Padding = new Thickness(14, 8, 14, 8) };
            AutomationProperties.SetName(endHandoffWaiting, "结束等待");
            endHandoffWaiting.Click += (_, _) => { client.EndDesktopWaiting(); UpdateHandoffView(); };
            panel.Children.Add(handoffHeading); panel.Children.Add(handoffDetail); panel.Children.Add(endHandoffWaiting);
            handoffOverlay = new Border { Child = panel, Background = B("Surface"), Visibility = Visibility.Collapsed,
                MinHeight = 220, Focusable = true };
            layer.Children.Add(handoffOverlay);
            root.Child = layer;
            handoffTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            handoffTimer.Tick += (_, _) => UpdateHandoffView();
        }
        var wasLocked = handoffOverlay.Visibility == Visibility.Visible;
        scrollViewer.IsEnabled = state == null;
        if (twoFactorWindow != null) twoFactorWindow.IsEnabled = state == null;
        if (batchLoginWindow != null) batchLoginWindow.IsEnabled = state == null;
        foreach (var owned in OwnedWindows.Cast<Window>()) owned.IsEnabled = state == null;
        handoffOverlay.Visibility = state == null ? Visibility.Collapsed : Visibility.Visible;
        if (state == null) {
            handoffTimer?.Stop();
            if (handoffDetailViewer != null) {
                handoffDetailViewer.Content = null;
                handoffPanel!.Children.Remove(handoffDetailViewer);
                handoffPanel.Children.Insert(1, handoffDetail!);
                handoffDetailViewer = null;
            }
            return;
        }
        if (handoffDetailViewer == null) {
            handoffPanel!.Children.Remove(handoffDetail!);
            handoffDetailViewer = new ScrollViewer { Content = handoffDetail,
                MaxHeight = Math.Max(60, Math.Min(240, MaxHeight - 180)),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            handoffPanel.Children.Insert(1, handoffDetailViewer);
        }
        if (!wasLocked) {
            foreach (var combo in activeComboBoxes.ToArray()) combo.IsDropDownOpen = false;
            Mouse.Capture(null);
            Keyboard.ClearFocus();
            handoffOverlay.Focus();
        }
        handoffHeading!.Text = state.Stage;
        var elapsed = DateTimeOffset.UtcNow - state.StartedAt;
        handoffDetail!.Text = state.Detail + $"\n\n已等待 {(int)Math.Max(0, elapsed.TotalMinutes)} 分 {Math.Max(0, elapsed.Seconds)} 秒";
        endHandoffWaiting!.IsEnabled = state.CanEndWaiting;
        handoffTimer!.Start();
    }
}
