using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CodexAccountSwitcher.Core;

namespace CodexAccountSwitcher;

public sealed partial class MainWindow : Window
{
    private const string AccountDragFormat = "CodexAccountSwitcher.AccountID";
    private static readonly CultureInfo UiCulture = CultureInfo.GetCultureInfo("zh-CN");
    private readonly IAccountClient client;
    private readonly NativeSettings native;
    private readonly ApplicationLog messageLog;
    private bool logRefreshQueued;
    private readonly UpdateRestartHooks restartHooks;
    private readonly string dataPath;
    private readonly string updatesRoot;
    private readonly bool launchedInBackground;
    private readonly Func<DateTimeOffset> clock;
    private readonly DispatcherTimer stalenessTimer;
    private readonly List<ComboBox> activeComboBoxes = [];
    private ScrollViewer? scrollViewer;
    private StackPanel? pageBody;
    private bool externalRefreshQueued;
    private string? renderedAccountSignature;
    private string? renderedAccountStructure;
    private readonly Dictionary<Guid, StackPanel> accountDetails = [];
    private TwoFactorWindow? twoFactorWindow;
    private BatchLoginWindow? batchLoginWindow;
    private bool automatedBatchBusy;
    private bool refreshingAccounts;
    private string page = "accounts";
    private AccountRow? target;
    private string? localError;
    private bool closingForExit;
    private bool isDragging;
    private bool pendingBackgroundRender;
    private bool proxyOperation;
    private bool proxyDraftEnabled = NetworkProxy.Current.Enabled;
    private string proxyDraftAddress = NetworkProxy.Current.Address;
    private string? proxyStatus;
    private string? startupProxyError;
    private bool startupProxyChecked;
    private bool startupProxyChecking;
    internal bool IsAccountOperationBusy => IsHandoffLocked || client.State.IsMutating || proxyOperation || automatedBatchBusy;
    public bool IsBusy => IsAccountOperationBusy || native.IsInstalling || updatePrompt != null;
    internal bool IsAutomationBlocked => IsHandoffLocked || proxyOperation || automatedBatchBusy || updatePrompt != null;
    private bool IsContentLocked => IsHandoffLocked || native.IsInstalling;
    public string CurrentPage => page;
    internal string DataPath => dataPath;
    private AccountSnapshot State => client.State;
    private string T(string key) => State.Text(key);
    private Brush B(string key) => (Brush)FindResource(key);

    public MainWindow(
        IAccountClient client,
        NativeSettings? native = null,
        UpdateRestartHooks? restartHooks = null,
        string? dataPath = null,
        string? updatesRoot = null,
        bool launchedInBackground = false,
        Func<DateTimeOffset>? clock = null)
    {
        this.client = client;
        this.native = native ?? new NativeSettings();
        messageLog = client.MessageLog ?? new ApplicationLog();
        this.restartHooks = restartHooks ?? new UpdateRestartHooks(() => false, () => { }, () => Task.CompletedTask);
        this.dataPath = !string.IsNullOrWhiteSpace(dataPath)
            ? dataPath
            : Environment.GetEnvironmentVariable("CODEX_SWITCHER_DATA_HOME")
                ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Codex Account Switcher");
        this.updatesRoot = updatesRoot ?? System.IO.Path.Combine(this.dataPath, "updates");
        this.launchedInBackground = launchedInBackground;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        stalenessTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        stalenessTimer.Tick += (_, _) => RefreshIfVisible();
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(App.IconUri);
        Title = App.DisplayName; Width = 420; SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.SingleBorderWindow; ResizeMode = ResizeMode.CanMinimize;
        Background = B("Surface"); ShowInTaskbar = true;
        Topmost = this.native.AlwaysOnTop;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        MaxHeight = SystemParameters.WorkArea.Height - 24;
        client.Changed += QueueExternalChanged; this.native.Changed += QueueExternalChanged;
        messageLog.Changed += OnLogChanged;
        IsVisibleChanged += (_, _) => {
            if (IsVisible) {
                stalenessTimer.Start();
                if (pendingBackgroundRender) {
                    pendingBackgroundRender = false;
                    Render(preserveScroll: true);
                }
            } else {
                stalenessTimer.Stop();
            }
            UpdateOperationViews();
            QueueUpdatePrompt();
        };
        StateChanged += (_, _) => { UpdateOperationViews(); QueueUpdatePrompt(); };
        Activated += (_, _) => QueueUpdatePrompt();
        LostKeyboardFocus += (_, _) => QueueUpdatePrompt();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !IsBusy && page != "accounts") { Navigate(page is "remove" or "note" or "categories" ? "manage" : "accounts"); e.Handled = true; } };
        Closing += (_, e) => {
            if (closingForExit) return;
            e.Cancel = true;
            Hide();
        };
        Closed += (_, _) => { handoffTimer?.Stop(); twoFactorWindow?.Close(); batchLoginWindow?.Close(); stalenessTimer.Stop(); client.Changed -= QueueExternalChanged; this.native.Changed -= QueueExternalChanged; messageLog.Changed -= OnLogChanged; };
        Render();
    }

    internal void RefreshIfVisible() { if (IsVisible) OnExternalChanged(); }

    private void QueueExternalChanged()
    {
        if (Dispatcher.CheckAccess()) UpdateOperationViews();
        else Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(UpdateOperationViews));
        CaptureMessages();
        if (externalRefreshQueued || closingForExit || Dispatcher.HasShutdownStarted) return;
        externalRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
            externalRefreshQueued = false;
            if (!closingForExit) OnExternalChanged();
        }));
    }

    private string AccountVisualSignature()
    {
        var now = clock();
        return JsonSerializer.Serialize(new {
            page, State.Accounts, State.ActiveAccountID, State.IsAddingAccount, State.ActiveIdentityConfirmed,
            State.Settings.ShowsFiveHourUsage, State.Tags, State.Groups, IsBusy, refreshingAccounts,
            native.CompactAccountView, native.IsInstalling, Update = native.AvailableUpdate?.Version.ToString(),
            Proxy = NetworkProxy.Current.Enabled, Surface = B("Surface").ToString(),
            Dates = State.Accounts.Select(row => new {
                Primary = row.SubscriptionView?.FormatPrimary(now, T),
                Detail = row.SubscriptionView?.FormatDetail(now, T, UiCulture),
                Stale = row.SubscriptionView?.NeedsUpdate(now),
                Reset = row.Usage == null ? null : Reset(row.Usage.ResetsAt)
            })
        });
    }

    private void OnExternalChanged()
    {
        UpdateOperationViews();
        CaptureMessages();
        QueueUpdatePrompt();
        if (native.IsInstalling) return;
        if (page is "note" or "categories" || organizationDialogOpen) return;
        if (page is "accounts" or "manage" && renderedAccountSignature == AccountVisualSignature()) return;
        if (IsVisible && !isDragging && !activeComboBoxes.Any(box => box.IsDropDownOpen)
            && TryUpdateAccountDetails()) return;
        if (Keyboard.FocusedElement is TextBox focused) {
            if (ReferenceEquals(focused, searchBox) && !searchCompositionActive) {
                var start = focused.SelectionStart;
                var length = focused.SelectionLength;
                Render(preserveScroll: true);
                UpdateLayout();
                searchBox?.Focus();
                searchBox?.Select(Math.Min(start, searchBox.Text.Length), Math.Min(length, Math.Max(0, searchBox.Text.Length - start)));
            } else pendingBackgroundRender = true;
            return;
        }
        if (!IsVisible || isDragging || activeComboBoxes.Any(box => box.IsDropDownOpen)) {
            pendingBackgroundRender = true;
            return;
        }
        pendingBackgroundRender = false;
        Render(preserveScroll: true);
    }

    public void CloseForExit() { closingForExit = true; Close(); }

    internal void OpenTwoFactorWindow()
    {
        if (IsContentLocked) return;
        if (twoFactorWindow == null) {
            twoFactorWindow = new TwoFactorWindow(clock, log: text => messageLog.RecordState("twoFactor", "2FA", text));
            twoFactorWindow.Closed += (_, _) => twoFactorWindow = null;
        }
        twoFactorWindow.Show();
        if (twoFactorWindow.WindowState == WindowState.Minimized) twoFactorWindow.WindowState = WindowState.Normal;
        twoFactorWindow.Activate();
    }

    internal void OpenBatchLogin()
    {
        if (IsContentLocked) return;
        if (client is not IAutomatedAccountClient automation) return;
        if (batchLoginWindow == null) {
            batchLoginWindow = new BatchLoginWindow(client, automation, busy => { automatedBatchBusy = busy; Render(preserveScroll: true); }) { Owner = this };
            batchLoginWindow.Closed += (_, _) => batchLoginWindow = null;
        }
        batchLoginWindow.Show(); batchLoginWindow.Activate();
    }

    public void OpenWindow()
    {
        if (updatePrompt != null) { updatePrompt.Activate(); return; }
        if (State.IsAddingAccount) Navigate("manage");
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        RefreshUsage();
        QueueUpdatePrompt();
    }
    internal void RefreshUsage() => _ = RefreshAccountsAsync();
    private async Task RefreshAccountsAsync()
    {
        if (refreshingAccounts || IsBusy || State.IsAddingAccount || native.IsInstalling) return;
        refreshingAccounts = true;
        OnExternalChanged();
        try { await client.CommandAsync("refresh"); }
        catch (Exception ex) { localError = ex.Message; }
        finally {
            refreshingAccounts = false;
            if (!closingForExit) OnExternalChanged();
        }
    }
    private Button RefreshAccountsButton()
    {
        var button = Button("", RefreshUsage, "\uE72C");
        button.Padding = new Thickness(8, 6, 8, 6);
        button.IsEnabled &= !refreshingAccounts && !State.IsAddingAccount && !native.IsInstalling;
        button.ToolTip = refreshingAccounts ? "正在刷新账号信息…" : "刷新所有已保存账号的额度、重置次数和订阅信息";
        if (refreshingAccounts && button.Content is StackPanel content && content.Children[0] is TextBlock glyph) {
            var rotation = new RotateTransform();
            glyph.RenderTransformOrigin = new Point(0.5, 0.5);
            glyph.RenderTransform = rotation;
            rotation.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        AutomationProperties.SetName(button, "刷新账号信息");
        AutomationProperties.SetHelpText(button, (string)button.ToolTip);
        return button;
    }
    public void Navigate(string destination) { if (IsContentLocked) return; page = destination; target = null; localError = null; Render(preserveScroll: false); }
    private async Task Run(string command, Guid? id = null, bool? value = null, string? language = null,
        Guid? targetAccountID = null)
    {
        if (IsContentLocked || command == "switch" && (automatedBatchBusy || proxyOperation)) return;
        try { await client.CommandAsync(command, id, value, language, targetAccountID); }
        catch (Exception ex) { localError = ex.Message; Render(preserveScroll: true); }
    }
    private TextBlock Text(string text, double size = 13, bool muted = false, bool bold = false) => new() {
        Text = text, FontSize = size, Foreground = B(muted ? "Muted" : "Ink"),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private Button Button(string label, Action action, string? glyph = null, bool left = false)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Center };
        if (glyph != null) content.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), Margin = new Thickness(0, 0, label.Length > 0 ? 7 : 0, 0), VerticalAlignment = VerticalAlignment.Center });
        if (label.Length > 0) content.Children.Add(new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = content, IsEnabled = !IsBusy, Padding = new Thickness(12, 6, 12, 6), MinHeight = 32, MinWidth = 32 };
        AutomationProperties.SetName(button, label); button.Click += (_, _) => { if (!IsContentLocked) action(); }; return button;
    }
    private Border Rule() => new() { Height = 1, Background = B("Line") };
    private Grid Pair(UIElement left, UIElement right)
    {
        var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(right, 1); grid.Children.Add(left); grid.Children.Add(right); return grid;
    }

    private void Render(bool preserveScroll = false)
    {
        CaptureMessages();
        pendingBackgroundRender = false;
        var previousOffset = preserveScroll ? scrollViewer?.VerticalOffset ?? 0 : 0;
        activeComboBoxes.Clear();
        accountDetails.Clear();
        searchBox = null;
        var body = new StackPanel();
        if (page == "accounts") {
            var commands = new StackPanel { Orientation = Orientation.Horizontal };
            commands.Children.Add(Button(T("manage"), () => Navigate("manage"), "\uE716"));
            var refresh = RefreshAccountsButton();
            refresh.Margin = new Thickness(8, 0, 0, 0);
            commands.Children.Add(refresh);
            commands.Children.Add(HomeSearchButton());
            commands.Children.Add(CompactViewButton());
            var twoFactor = Button("2FA", OpenTwoFactorWindow);
            twoFactor.Margin = new Thickness(8, 0, 0, 0);
            twoFactor.ToolTip = "2FA 双因素认证码生成器";
            twoFactor.IsEnabled = true;
            commands.Children.Add(twoFactor);
            var settings = Button("", () => Navigate("settings"), "\uE713");
            settings.IsEnabled = true;
            settings.Margin = new Thickness(8, 0, 0, 0); settings.ToolTip = T("settings");
            AutomationProperties.SetName(settings, T("settings"));
            if (native.AvailableUpdate != null) {
                var glyph = (UIElement)settings.Content; settings.Content = null;
                var indicator = new Grid(); indicator.Children.Add(glyph);
                indicator.Children.Add(new System.Windows.Shapes.Ellipse { Width = 5, Height = 5, Fill = B("Accent"),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -3, -4, 0) });
                settings.Content = indicator;
            }
            commands.Children.Add(settings);
            foreach (var command in commands.Children.OfType<Button>()) {
                command.Padding = new Thickness(8, 6, 8, 6);
                if (command.Margin.Left > 0) command.Margin = new Thickness(6, 0, 0, 0);
            }
            var heading = Pair(Text(T("accounts"), 20, bold: true), commands);
            heading.Margin = new Thickness(20, 16, 20, 16); body.Children.Add(heading);
            var launch = Button(NetworkProxy.Current.Enabled ? "通过代理启动 Codex" : "启动 Codex",
                async () => await LaunchCodexAsync(), "\uE768");
            var launchButtons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 0, 20, 8) };
            var normalLaunch = Button("正常启动 Codex", async () => await LaunchCodexAsync(normalLaunch: true), "\uE768");
            normalLaunch.ToolTip = "按系统默认方式打开，不注入本工具代理；允许使用 Windows 系统代理。已运行的客户端会保持原来的网络方式。";
            normalLaunch.Margin = new Thickness(0, 0, 8, 4);
            normalLaunch.IsEnabled &= !State.IsAddingAccount && !native.IsInstalling;
            launchButtons.Children.Add(normalLaunch);
            launch.Margin = new Thickness(0, 0, 0, 4);
            launch.IsEnabled &= !State.IsAddingAccount && !native.IsInstalling;
            launchButtons.Children.Add(launch);
            body.Children.Add(launchButtons);
        } else {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 16, 20, 16) };
            header.Children.Add(Button("", () => Navigate(page is "remove" or "note" or "categories" ? "manage" : "accounts"), "\uE72B"));
            AutomationProperties.SetName(header.Children[0], T("back"));
            var title = target != null && page is "switch" or "remove"
                ? T(page + "_title").Replace("%@", target.Profile.ConfirmationTitle)
                : page == "categories" ? O("organization_manage_categories", "标签与分组管理")
                : T(page switch { "settings" => "settings", "note" => "edit_account_note", _ => "accounts" });
            var heading = Text(title, 20, bold: true); heading.Margin = new Thickness(12, 0, 0, 0); header.Children.Add(heading);
            if (page == "manage") {
                var refresh = RefreshAccountsButton();
                refresh.Margin = new Thickness(0, 16, 20, 16);
                body.Children.Add(Pair(header, refresh));
            } else body.Children.Add(header);
        }
        if (page is "switch" or "remove") Confirmation(body);
        else if (page == "categories") Categories(body);
        else if (page == "settings") Settings(body);
        else if (page == "note" && target is { } edited) EditNote(body, edited.Profile);
        else Accounts(body, page == "manage");
        if (scrollViewer == null) {
            pageBody = body;
            scrollViewer = new ScrollViewer {
                Content = pageBody,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            Content = new Border { Background = B("Surface"), Child = scrollViewer };
        } else {
            // Keep the Window content, viewport and body attached. Replacing the Window
            // content during polling resets native sizing/layout and can flash white.
            var children = body.Children.Cast<UIElement>().ToArray();
            body.Children.Clear();
            pageBody!.Children.Clear();
            foreach (var child in children) pageBody.Children.Add(child);
            ((Border)Content).Background = B("Surface");
        }
        scrollViewer.ScrollToVerticalOffset(previousOffset);
        renderedAccountSignature = page is "accounts" or "manage" ? AccountVisualSignature() : null;
        renderedAccountStructure = page is "accounts" or "manage" ? AccountStructureSignature() : null;
        UpdateOperationViews();
        QueueUpdatePrompt();
    }

    private Guid? DraggedAccount(IDataObject data, Guid targetID)
    {
        if (IsBusy || State.IsAddingAccount || !data.GetDataPresent(AccountDragFormat, autoConvert: false)
            || !Guid.TryParse(data.GetData(AccountDragFormat, autoConvert: false) as string, out var sourceID))
            return null;
        return sourceID != targetID && State.Accounts.Any(account => account.Profile.Id == sourceID)
            ? sourceID : null;
    }

    private TextBlock BuildSubscriptionLine(AccountRow row)
    {
        var presentation = row.SubscriptionView ?? new SubscriptionPresentation("pending");
        var now = clock();
        var block = Text(presentation.FormatPrimary(now, T), 10.5, muted: true);
        if (presentation.NeedsUpdate(now)) block.Foreground = B("Warning");
        block.ToolTip = presentation.FormatDetail(now, T, UiCulture);
        return block;
    }

    private UIElement WithPlanBadge(TextBlock identity, AccountRow row)
    {
        var presentation = row.SubscriptionView ?? new SubscriptionPresentation("pending");
        var now = clock();
        var plan = presentation.PlanType?.Trim().ToLowerInvariant();
        var label = Text(!string.IsNullOrEmpty(plan) ? plan : string.IsNullOrEmpty(presentation.RefreshError) ? "待同步" : "未知",
            10.5, muted: true);
        if (presentation.NeedsUpdate(now)) label.Foreground = B("Warning");
        var badge = new Border {
            CornerRadius = new CornerRadius(3), Background = B("Hover"), Padding = new Thickness(4, 2, 4, 2),
            Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = label, ToolTip = presentation.FormatDetail(now, T, UiCulture)
        };
        AutomationProperties.SetName(badge, "自动套餐：" + label.Text);
        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.Children.Add(badge);
        identity.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(identity, 1);
        line.Children.Add(identity);
        return line;
    }

    private StackPanel BuildAccountDetails(AccountRow row, bool compact, bool manage)
    {
        var title = compact ? CompactAccountTitle(row) : row.DisplayTitle;
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = Text(title, 14, bold: true);
        name.ToolTip = compact && !string.IsNullOrWhiteSpace(row.Profile.Note) ? title + "\n备注：" + row.Profile.Note.Trim() : title;
        UIElement nameLine = compact || row.Profile.LabeledEmail == null ? WithPlanBadge(name, row) : name;
        if (compact) {
            details.Children.Add(nameLine);
            details.Children.Add(CompactUsageLine(row));
        } else if (manage) {
            details.Children.Add(nameLine);
        } else {
            var staleError = row.UsageStatus == "stale" && !string.IsNullOrEmpty(row.UsageError) ? row.UsageError : null;
            UIElement headerRight;
            if (row.Usage != null && !State.Settings.ShowsFiveHourUsage) {
                var reset = Text(Reset(row.Usage.ResetsAt), 10.5, muted: true);
                reset.Margin = new Thickness(7, 0, 0, 0);
                headerRight = reset;
            } else if (staleError != null) {
                headerRight = StaleUsageWarning(staleError);
            } else {
                headerRight = Text("", 10.5, muted: true);
            }
            details.Children.Add(Pair(nameLine, headerRight));
            if (row.Usage is { } usage) {
                if (State.Settings.ShowsFiveHourUsage && usage.FiveHourRemainingPercent is { } five && usage.FiveHourResetsAt is { } time)
                    details.Children.Add(UsageLine(T("five_hour"), five, Reset(time, false)));
                details.Children.Add(UsageLine(T(State.Settings.ShowsFiveHourUsage ? "weekly" : "usage"), usage.RemainingPercent,
                    State.Settings.ShowsFiveHourUsage ? Reset(usage.ResetsAt) : null,
                    staleWarning: !State.Settings.ShowsFiveHourUsage ? staleError : null));
                details.ToolTip = row.UsageError;
            } else { var missing = Text(row.UsageStatus == "idle" ? T("usage") + " —" : T("usage_unavailable"), 10.5, muted: true); missing.ToolTip = row.UsageError; details.Children.Add(missing); }
            UIElement accountInfo = BuildSubscriptionLine(row);
            if (row.Usage is { } infoUsage) {
                var resetCredits = Text(T("reset_credits") + ": " + (infoUsage.ResetCreditsRemaining?.ToString(UiCulture) ?? T("unknown")), 10.5, muted: true);
                resetCredits.Margin = new Thickness(8, 0, 0, 0);
                accountInfo = Pair(accountInfo, resetCredits);
            }
            details.Children.Add(accountInfo);
        }
        if (!compact && row.Profile.LabeledEmail is { } email) {
            var address = Text(email, 11, muted: true);
            address.ToolTip = email;
            details.Children.Insert(1, WithPlanBadge(address, row));
        }
        if (!compact) CategoryBadges(details, row.Profile);
        return details;
    }

    private void Accounts(StackPanel body, bool manage)
    {
        if (!manage && !State.ActiveIdentityConfirmed) {
            var warning = new StackPanel { Margin = new Thickness(12, 8, 12, 4) };
            warning.Children.Add(Text(T("active_unconfirmed"), 11, muted: true));
            warning.Children.Add(Button(T("manage"), () => Navigate("manage"), left: true)); body.Children.Add(warning);
        }
        query.TagIDs.IntersectWith((State.Tags ?? []).Select(t => t.Id));
        if (query.GroupID != null && !(State.Groups ?? []).Any(g => g.Id == query.GroupID)) query.GroupID = null;
        var rows = AccountQuery.Apply(State, query).ToArray();
        selectedAccounts.IntersectWith(State.Accounts.Select(a => a.Profile.Id));
        OrganizationToolbar(body, manage, rows);
        var list = new StackPanel();
        var compact = !manage && native.CompactAccountView;
        var canReorder = manage && !batchMode && !query.HasFilter && query.Sort == AccountSort.Manual && State.Accounts.Length > 1;
        foreach (var row in rows) {
            var avatar = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(4), Background = B("Hover"),
                Child = Text(row.Initials, 11, bold: true) };
            ((TextBlock)avatar.Child).HorizontalAlignment = HorizontalAlignment.Center;
            var active = row.Profile.Id == State.ActiveAccountID;
            var title = compact ? CompactAccountTitle(row) : row.DisplayTitle;
            var details = BuildAccountDetails(row, compact, manage);
            accountDetails[row.Profile.Id] = details;
            var grid = new Grid { MinHeight = compact ? 0 : manage ? 32 : 50 };
            if (!compact) {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
                grid.Children.Add(avatar);
                Grid.SetColumn(details, 1);
            }
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(details);
            if (manage) {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                UIElement action = active ? Text(T("active"), 11, muted: true) : Button("", () => { target = row; page = "remove"; Render(); }, "\uE74D");
                AutomationProperties.SetName(action, active ? T("active") : T("remove"));
                var edit = Button("", () => { target = row; page = "note"; Render(); }, "\uE70F");
                edit.IsEnabled &= !State.IsAddingAccount;
                edit.ToolTip = T("edit_account_note");
                AutomationProperties.SetName(edit, T("edit_account_note"));
                edit.Margin = new Thickness(0, 0, 6, 0);
                var rowActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (batchMode) {
                    var check = new CheckBox { IsChecked = selectedAccounts.Contains(row.Profile.Id), VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = O("organization_select_account", "选择账号"), Margin = new Thickness(4) };
                    AutomationProperties.SetName(check, O("organization_select_account_prefix", "选择账号：") + row.DisplayTitle);
                    check.Checked += (_, _) => { if (!IsHandoffLocked) { selectedAccounts.Add(row.Profile.Id); UpdateSelectionCount(); } };
                    check.Unchecked += (_, _) => { if (!IsHandoffLocked) { selectedAccounts.Remove(row.Profile.Id); UpdateSelectionCount(); } };
                    rowActions.Children.Add(check);
                }
                rowActions.Children.Add(edit);
                rowActions.Children.Add(action);
                Grid.SetColumn(rowActions, 2);
                grid.Children.Add(rowActions);
                var item = new Border { Padding = new Thickness(16, 12, 16, 12), Child = grid };
                if (canReorder) {
                    var handle = Text("☰", 17, muted: true);
                    handle.Cursor = Cursors.SizeAll;
                    handle.ToolTip = T("drag_to_reorder");
                    AutomationProperties.SetName(handle, T("drag_to_reorder"));
                    handle.MouseMove += (_, e) => {
                        if (!IsBusy && !State.IsAddingAccount && e.LeftButton == MouseButtonState.Pressed) {
                            isDragging = true;
                            try {
                                DragDrop.DoDragDrop(handle, new DataObject(AccountDragFormat, row.Profile.Id.ToString()), DragDropEffects.Move);
                            } finally {
                                isDragging = false;
                                if (pendingBackgroundRender) { pendingBackgroundRender = false; Render(preserveScroll: true); }
                            }
                        }
                    };
                    grid.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = new GridLength(26) });
                    Grid.SetColumn(avatar, 1);
                    Grid.SetColumn(details, 2);
                    Grid.SetColumn(rowActions, 3);
                    grid.Children.Add(handle);
                    item.AllowDrop = true;
                    item.Background = Brushes.Transparent;
                    item.DragOver += (_, e) => {
                        e.Effects = DraggedAccount(e.Data, row.Profile.Id) != null ? DragDropEffects.Move : DragDropEffects.None;
                        e.Handled = true;
                    };
                    item.Drop += (_, e) => {
                        e.Handled = true;
                        if (DraggedAccount(e.Data, row.Profile.Id) is { } sourceID)
                            _ = Run("move", sourceID, targetAccountID: row.Profile.Id);
                    };
                }
                list.Children.Add(item);
            } else {
                var button = new Button { Content = grid, Style = (Style)FindResource("AccountRow"), Background = active ? B("Selected") : Brushes.Transparent, IsEnabled = !IsBusy };
                if (compact) button.Padding = new Thickness(16, 8, 16, 8);
                AutomationProperties.SetName(button, title);
                button.Click += (_, _) => { if (!IsHandoffLocked && !active) { target = row; page = "switch"; Render(); } };
                var selection = new Border { Width = 3, Height = 24, Background = active ? B("Accent") : Brushes.Transparent,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
                var rowContainer = new Grid(); rowContainer.Children.Add(button); rowContainer.Children.Add(selection);
                list.Children.Add(rowContainer);
            }
        }
        if (rows.Length == 0) { var empty = Text(State.Accounts.Length == 0 ? T("no_accounts") : O("organization_no_matching_accounts", "没有符合条件的账号"), 12, muted: true); empty.Margin = new Thickness(12, 24, 12, 24); list.Children.Add(empty); }
        body.Children.Add(new Border { Margin = new Thickness(20, 0, 20, 20), BorderBrush = B("Line"), BorderThickness = new Thickness(1),
            Background = B("ListSurface"), CornerRadius = new CornerRadius(4), Child = list });
        if (manage) {
            var actions = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };
            var add = Button(T(State.IsAddingAccount ? "cancel_add_account" : "add_account"), () => _ = Run(State.IsAddingAccount ? "cancelAdd" : "add"), State.IsAddingAccount ? "\uE711" : "\uE710");
            var hint = Text(T(State.IsAddingAccount ? "sign_in_pending_hint" : "sign_in_hint"), 12, muted: true);
            hint.ToolTip = hint.Text;
            hint.Margin = new Thickness(8, 0, 0, 0);
            var addRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            addRow.ColumnDefinitions.Add(new ColumnDefinition());
            addRow.Children.Add(add); Grid.SetColumn(hint, 1); addRow.Children.Add(hint);
            add.IsEnabled &= !automatedBatchBusy;
            actions.Children.Add(addRow);
            var automatic = Button("批量自动登录", OpenBatchLogin);
            automatic.IsEnabled = client is IAutomatedAccountClient && !IsBusy && !State.IsAddingAccount;
            automatic.HorizontalAlignment = HorizontalAlignment.Left;
            automatic.Margin = new Thickness(0, 0, 0, 8);
            actions.Children.Add(automatic);
            var register = Button(T("register_current_account"), () => _ = Run("register"));
            register.IsEnabled &= !State.IsAddingAccount; register.HorizontalAlignment = HorizontalAlignment.Left;
            actions.Children.Add(register); body.Children.Add(actions);
        }
    }

    private void EditNote(StackPanel body, Profile profile)
    {
        var form = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };
        var input = new TextBox { Text = profile.Note ?? "", Margin = new Thickness(0, 4, 0, 6), MinHeight = 30 };
        AutomationProperties.SetName(input, T("account_note"));
        form.Children.Add(Text(T("account_note")));
        form.Children.Add(input);
        form.Children.Add(Text(T("account_note_hint"), 11, muted: true));
        var tagSelection = (profile.TagIDs ?? []).ToHashSet();
        form.Children.Add(Text(O("organization_tags_multiple", "标签（可多选）")));
        form.Children.Add(TagChecks(tagSelection));
        form.Children.Add(Text(O("organization_group", "分组")));
        var group = GroupPicker(profile.GroupID);
        form.Children.Add(group);
        var error = Text("", 11);
        error.TextWrapping = TextWrapping.Wrap;
        form.Children.Add(error);
        var actions = new StackPanel {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0),
        };
        var cancel = Button(T("cancel"), () => Navigate("manage"));
        var save = Button(T("save_account_note"), () => _ = SaveNoteAsync());
        save.IsDefault = true;
        save.Margin = new Thickness(8, 0, 0, 0);
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        form.Children.Add(actions);
        body.Children.Add(form);
        input.Loaded += (_, _) => input.Focus();

        async Task SaveNoteAsync()
        {
            form.IsEnabled = false;
            try {
                await client.OrganizeAsync(new("details", AccountIDs: [profile.Id], TagIDs: tagSelection.ToArray(),
                    GroupID: (group.SelectedItem as CategoryOption)?.Id, Note: input.Text));
                Navigate("manage");
            } catch (Exception ex) {
                error.Text = ex.Message;
                form.IsEnabled = true;
            }
        }
    }

    private TextBlock StaleUsageWarning(string error)
    {
        var warning = new TextBlock
        {
            Text = "\uE7BA",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 10.5,
            Foreground = B("Warning"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            ToolTip = error,
        };
        AutomationProperties.SetName(warning, error);
        return warning;
    }

    private string Reset(DateTimeOffset date, bool includeDate = true) => T("resets") + " " + date.ToLocalTime().ToString(includeDate ? "M月d日 HH:mm" : "HH:mm", UiCulture);
    private Grid UsageLine(string title, int percent, string? reset, string? staleWarning = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (staleWarning != null) {
            var labelRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            labelRow.Children.Add(Text(title, 10.5, muted: true));
            labelRow.Children.Add(StaleUsageWarning(staleWarning));
            grid.Children.Add(labelRow);
        } else {
            grid.Children.Add(Text(title, 10.5, muted: true));
        }
        var track = new Grid { Height = 4, Margin = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        track.Children.Add(new Border { Background = B("Line"), CornerRadius = new CornerRadius(1) });
        var fill = new Border { Background = B("Accent"), CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left };
        track.Tag = percent;
        track.SizeChanged += (_, _) => fill.Width = track.ActualWidth * (int)track.Tag / 100.0;
        track.Children.Add(fill);
        AutomationProperties.SetName(track, title + " " + percent + "%"); Grid.SetColumn(track, 1); grid.Children.Add(track);
        var remaining = Text(reset == null ? percent + T("left") : percent + "%  " + reset, reset == null ? 10.5 : 9.5, muted: true);
        Grid.SetColumn(remaining, 2); grid.Children.Add(remaining); return grid;
    }
    private void Confirmation(StackPanel body)
    {
        if (target == null) return;
        var content = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };
        if (target.Profile.LabeledEmail is { } email) {
            var address = Text(email, 12, muted: true);
            address.ToolTip = email;
            address.Margin = new Thickness(0, 0, 0, 8);
            content.Children.Add(address);
        }
        var copy = T(page == "switch" ? "switch_body_windows" : "remove_body_windows");
        if (page == "switch" && native.AutoContinueDesktopSessions)
            copy += "\n\n切换前将记录正在运行或已因额度耗尽暂停的客户端会话，切换成功并启动客户端后自动继续原任务。已终止的命令会由会话检查进度后重新处理。";
        var text = Text(copy, 13, muted: true); text.TextWrapping = TextWrapping.Wrap; text.Margin = new Thickness(0, 0, 0, 14); content.Children.Add(text);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(Button(T("cancel"), () => Navigate(page == "remove" ? "manage" : "accounts")));
        var command = page; var id = target.Profile.Id;
        var confirm = Button(T(command), () => { Navigate(command == "remove" ? "manage" : "accounts"); _ = Run(command, id); });
        confirm.Margin = new Thickness(8, 0, 0, 0); confirm.BorderBrush = B("Accent"); confirm.IsDefault = true; buttons.Children.Add(confirm); content.Children.Add(buttons); body.Children.Add(content);
    }
    private ComboBox TrackedComboBox(string[] items, int selectedIndex)
    {
        var box = new ComboBox { Width = 160, VerticalAlignment = VerticalAlignment.Center, ItemsSource = items, SelectedIndex = selectedIndex };
        box.DropDownClosed += (_, _) => {
            if (pendingBackgroundRender) { pendingBackgroundRender = false; Render(preserveScroll: true); }
            QueueUpdatePrompt();
        };
        activeComboBoxes.Add(box);
        return box;
    }
    private async Task LaunchCodexAsync(bool normalLaunch = false)
    {
        if (IsBusy || State.IsAddingAccount || native.IsInstalling) return;
        proxyOperation = true; Render(preserveScroll: true);
        try {
            var desktop = new DesktopController(ct => DesktopController.DiscoverAsync(ct));
            if (normalLaunch) await desktop.OpenNormallyAsync(System.Threading.CancellationToken.None);
            else await desktop.OpenAsync(System.Threading.CancellationToken.None);
        } catch (Exception ex) { localError = ex.Message; }
        finally { proxyOperation = false; Render(preserveScroll: true); }
    }

    internal async Task CheckStartupProxyAsync(System.Threading.CancellationToken cancellationToken,
        Func<System.Threading.CancellationToken, Task<string>>? test = null)
    {
        if (startupProxyChecked) return;
        startupProxyChecked = true;
        var policy = NetworkProxy.Current;
        if (!policy.Enabled) {
            proxyStatus = "代理已关闭，已跳过启动检查。";
            OnExternalChanged();
            return;
        }
        startupProxyChecking = true;
        proxyStatus = "正在检查启动代理连接…";
        OnExternalChanged();
        try {
            proxyStatus = await (test ?? policy.TestAsync)(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
        catch (Exception ex) {
            startupProxyError = "启动代理检查失败：" + ex.Message;
            proxyStatus = startupProxyError;
        }
        finally {
            startupProxyChecking = false;
            if (!cancellationToken.IsCancellationRequested) OnExternalChanged();
        }
    }

    private async Task TestProxyAsync()
    {
        if (IsBusy || State.IsAddingAccount || native.IsInstalling || startupProxyChecking) return;
        var policy = new NetworkProxy(proxyDraftEnabled, proxyDraftAddress);
        proxyOperation = true; proxyStatus = "正在测试…"; Render(preserveScroll: true);
        try { proxyStatus = await policy.TestAsync(); startupProxyError = null; }
        catch (Exception ex) { proxyStatus = "代理测试失败：" + ex.Message; }
        finally { proxyOperation = false; Render(preserveScroll: true); }
    }

    private async Task SaveProxyAsync()
    {
        if (IsBusy || State.IsAddingAccount || native.IsInstalling) return;
        var reserved = false;
        try {
            var policy = new NetworkProxy(proxyDraftEnabled, proxyDraftAddress);
            _ = policy.Endpoint;
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("无法定位切换器程序。");
            if (!restartHooks.TryBegin()) throw new InvalidOperationException("当前有操作正在执行，请稍后重试。");
            reserved = true;
            policy.Save(dataPath);
            var start = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false };
            start.ArgumentList.Add("--restart");
            if (launchedInBackground) start.ArgumentList.Add("--background");
            using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("无法重启切换器。");
            await restartHooks.Complete();
            reserved = false;
        } catch (Exception ex) { localError = ex.Message; Render(preserveScroll: true); }
        finally { if (reserved) restartHooks.Cancel(); }
    }
}
