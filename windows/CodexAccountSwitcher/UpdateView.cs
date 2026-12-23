using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace CodexAccountSwitcher;

public sealed partial class MainWindow
{
    private readonly HashSet<Version> promptedUpdateVersions = [];
    private Window? updatePrompt;
    private bool updatePromptQueued;
    private Border? updateOverlay;
    private StageProgress? updateProgress;
    private TextBlock? updateHeading;
    private TextBlock? updatePercent;
    private TextBlock? updateDetail;
    private Button? cancelUpdate;
    private UpdateInstallPhase? renderedUpdatePhase;

    private void QueueUpdatePrompt()
    {
        if (native.UpdateStrategy != SoftwareUpdateStrategy.Notify || updatePromptQueued || closingForExit || Dispatcher.HasShutdownStarted
            || native.IsChecking || native.UpdateError != null || native.AvailableUpdate is not { } update
            || promptedUpdateVersions.Contains(update.Version)) return;

        updatePromptQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () => {
            updatePromptQueued = false;
            await ShowUpdatePromptAsync();
        }));
    }

    private async Task ShowUpdatePromptAsync(bool manual = false)
    {
        if (closingForExit || !IsVisible || WindowState == WindowState.Minimized || IsBusy
            || native.IsChecking || native.IsPreparingSilentUpdate || refreshingAccounts || State.IsAddingAccount || organizationDialogOpen
            || isDragging || native.AvailableUpdate is not { } update) return;
        if (!manual && (native.UpdateStrategy != SoftwareUpdateStrategy.Notify || !IsActive || native.UpdateError != null || promptedUpdateVersions.Contains(update.Version)
            || Keyboard.FocusedElement is TextBox || activeComboBoxes.Any(box => box.IsDropDownOpen))) return;

        var version = update.Version.ToString(3);
        var heading = Text($"发现新版本 {version}", 21, bold: true);
        var message = Text($"当前版本 {native.Version}。更新下载并校验通过后，切换器将自动安装并重启。", muted: true);
        message.TextWrapping = TextWrapping.Wrap;
        message.Margin = new Thickness(0, 10, 0, 22);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(heading);
        panel.Children.Add(message);
        panel.Children.Add(actions);
        var dialog = new Window {
            Owner = this, Name = "UpdateConfirmation", Title = "软件更新", Content = panel, Width = 390,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.SetResourceReference(BackgroundProperty, "Surface");
        var later = Button("稍后", () => dialog.DialogResult = false);
        later.IsCancel = true;
        later.Margin = new Thickness(0, 0, 8, 0);
        actions.Children.Add(later);
        actions.Children.Add(Button("立即更新", () => dialog.DialogResult = true));
        dialog.Loaded += (_, _) => later.Focus();

        updatePrompt = dialog;
        promptedUpdateVersions.Add(update.Version);
        bool confirmed;
        try { confirmed = dialog.ShowDialog() == true; }
        finally { updatePrompt = null; }

        if (!confirmed || closingForExit || Dispatcher.HasShutdownStarted) return;
        if (native.AvailableUpdate?.Version != update.Version || IsAccountOperationBusy || State.IsAddingAccount) return;
        await native.InstallUpdateAsync(restartHooks, relaunchInBackground: false, updatesRoot);
        if (!closingForExit && !Dispatcher.HasShutdownStarted && native.UpdateError != null) {
            selectedSettingsTab = 3;
            Navigate("settings");
        }
    }

    private void CreateUpdateView(Grid layer)
    {
        updateHeading = Text("", 21, bold: true);
        updateHeading.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        updatePercent = Text("", 13, bold: true);
        updatePercent.SetResourceReference(TextBlock.ForegroundProperty, "HandoffAccent");
        var header = Pair(updateHeading, updatePercent);
        header.Margin = new Thickness(0, 0, 0, 20);

        updateProgress = new StageProgress("下载更新", "校验文件", "安装并重启") { Name = "UpdateProgress" };
        updateDetail = Text("", 11.8, muted: true);
        updateDetail.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        updateDetail.TextWrapping = TextWrapping.Wrap;
        updateDetail.Margin = new Thickness(0, 22, 0, 16);

        cancelUpdate = new Button { Content = "取消下载", HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)FindResource("HandoffEndWaiting") };
        cancelUpdate.Click += (_, _) => native.CancelUpdate();

        var panel = new StackPanel {
            Margin = new Thickness(28), MaxWidth = 520,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(header);
        panel.Children.Add(updateProgress);
        panel.Children.Add(updateDetail);
        panel.Children.Add(cancelUpdate);
        updateOverlay = new Border { Name = "UpdateOverlay", Child = panel, Visibility = Visibility.Collapsed, Focusable = true };
        updateOverlay.SetResourceReference(Border.BackgroundProperty, "ListSurface");
        layer.Children.Add(updateOverlay);
    }

    private void UpdateOperationViews()
    {
        UpdateHandoffView();
        if (native.InstallPhase is not { } phase) {
            if (updateOverlay?.Visibility == Visibility.Visible) {
                updateOverlay.Visibility = Visibility.Collapsed;
                updateProgress!.Stop();
                renderedUpdatePhase = null;
                shell!.Visibility = Visibility.Visible;
            }
            return;
        }

        if (handoffLayer == null) return;
        if (updateOverlay == null) CreateUpdateView(handoffLayer);
        if (updateOverlay!.Visibility != Visibility.Visible) {
            shell!.Visibility = Visibility.Hidden;
            updateOverlay.Visibility = Visibility.Visible;
            Mouse.Capture(null);
            Keyboard.ClearFocus();
            updateOverlay.Focus();
        }

        var percent = native.DownloadPercent;
        var heading = phase switch {
            UpdateInstallPhase.Downloading => "正在下载更新",
            UpdateInstallPhase.Verifying => "正在校验更新",
            _ => "即将重启"
        };
        if (renderedUpdatePhase != phase && SystemParameters.ClientAreaAnimation)
            updateHeading!.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0.65, 1, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop });
        renderedUpdatePhase = phase;
        updateHeading!.Text = heading;
        updatePercent!.Text = percent is { } value ? value.ToString(CultureInfo.InvariantCulture) + "%" : "";
        updateDetail!.Text = phase switch {
            UpdateInstallPhase.Downloading => $"正在获取版本 {native.AvailableUpdate?.Version.ToString(3)}。下载完成后会自动校验。",
            UpdateInstallPhase.Verifying => "校验通过后，切换器会自动安装并重启。",
            _ => "切换器将关闭，安装完成后会自动重新打开。"
        };
        updateProgress!.ShowStage((int)phase, percent: percent);
        AutomationProperties.SetName(updateProgress, percent.HasValue ? $"{heading}，{updatePercent.Text}" : heading);
        cancelUpdate!.IsEnabled = native.CanCancelInstall;
        cancelUpdate.Visibility = phase == UpdateInstallPhase.Downloading ? Visibility.Visible : Visibility.Hidden;
    }
}
