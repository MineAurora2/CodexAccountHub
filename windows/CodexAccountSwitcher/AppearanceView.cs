using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodexAccountSwitcher;

public sealed partial class MainWindow
{
    private Grid? shell;
    private Border? sidebar;
    private bool launchWithoutProxy;
    private bool SidebarExpanded => Width >= 620;
    private void UpdateSidebarWidth()
    {
        if (settingsTabs != null) settingsTabs.Height = Math.Max(200, ActualHeight - 160);
        if (shell == null || sidebar == null) return;
        var width = SidebarExpanded ? 144 : 44;
        if (Math.Abs(shell.ColumnDefinitions[0].Width.Value - width) < 1) return;
        shell.ColumnDefinitions[0].Width = new GridLength(width);
        sidebar.Child = BuildSidebar();
    }

    private Button SidebarButton(string label, Action action, string glyph)
    {
        var button = Button(SidebarExpanded ? label : "", action, glyph, left: SidebarExpanded);
        AutomationProperties.SetName(button, label);
        button.ToolTip = label;
        button.Padding = new Thickness(SidebarExpanded ? 10 : 4, 6, SidebarExpanded ? 10 : 4, 6);
        button.MinHeight = 34;
        return button;
    }

    private void ApplyAppearance()
    {
        var dark = native.DarkAppearance;
#pragma warning disable WPF0001
        Application.Current.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        var colors = new Dictionary<string, (string Dark, string Light)> {
            ["Surface"] = ("#101219", "#F5F6FB"), ["Sidebar"] = ("#151822", "#ECEEF8"),
            ["ListSurface"] = ("#1D212C", "#FFFFFF"), ["Ink"] = ("#F1F2FA", "#222438"),
            ["Muted"] = ("#AEB4C7", "#626A80"), ["Line"] = ("#3A4051", "#D8DCE9"),
            ["Danger"] = ("#FF909A", "#B42332"), ["DangerSurface"] = ("#442831", "#FDECEE"),
            ["Accent"] = ("#9385FF", "#6854DD"), ["Selected"] = ("#343052", "#EBE7FF"),
            ["Hover"] = ("#292D3C", "#E6E9F5"), ["Warning"] = ("#F2BE70", "#A95612"),
            ["Track"] = ("#484D5F", "#DFE2EE"), ["HandoffAccent"] = ("#9385FF", "#6854DD"),
            ["HandoffTrack"] = ("#34394B", "#E3E5F0"), ["HandoffSubtle"] = ("#AEB4C7", "#626A80"),
            ["HandoffButton"] = ("#292D3C", "#E6E9F5")
        };
        foreach (var (key, color) in colors) {
            var value = (Color)ColorConverter.ConvertFromString(dark ? color.Dark : color.Light);
            // Mutate shared brushes so already open auxiliary windows also change theme.
            if (Application.Current.Resources[key] is SolidColorBrush brush && !brush.IsFrozen) brush.Color = value;
            else Application.Current.Resources[key] = new SolidColorBrush(value);
        }
    }

    private void ToggleAppearance()
    {
        try { native.DarkAppearance = !native.DarkAppearance; ApplyAppearance(); Render(true); }
        catch (Exception ex) { localError = ex.Message; Render(true); }
    }

    private UIElement BuildSidebar()
    {
        var panel = new DockPanel { Margin = new Thickness(4, 12, 4, 8), LastChildFill = true };
        var footer = new StackPanel();
        var theme = SidebarButton(native.DarkAppearance ? "日间模式" : "夜间模式", ToggleAppearance, native.DarkAppearance ? "\uE706" : "\uE708");
        theme.Margin = new Thickness(0, 0, 0, 8); footer.Children.Add(theme);
        footer.Children.Add(Nav("设置", "settings", "\uE713"));
        DockPanel.SetDock(footer, Dock.Bottom); panel.Children.Add(footer);
        var items = new StackPanel();
        items.Children.Add(Nav("账号", "accounts", "\uE77B"));
        items.Children.Add(Nav("管理账号", "manage", "\uE8F1"));
        items.Children.Add(Nav("添加账号", "add", "\uE710"));
        items.Children.Add(Nav("2FA", "twofactor", "\uE83D"));
        panel.Children.Add(items); return panel;

        Button Nav(string label, string destination, string glyph) {
            var button = SidebarButton(label, () => Navigate(destination), glyph);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.MinHeight = 34; button.Margin = new Thickness(0, 0, 0, 6);
            var selected = page == destination || destination == "manage" && page is "note" or "remove" or "categories";
            button.Background = B(selected ? "Selected" : "Sidebar");
            button.BorderBrush = B(selected ? "Accent" : "Sidebar");
            return button;
        }
    }

    private UIElement LaunchBar()
    {
        var grid = new Grid { Margin = new Thickness(12, 0, 12, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        var main = Button("启动 Codex", async () => await LaunchCodexAsync(normalLaunch: launchWithoutProxy), "\uE768");
        var arrow = Button("", () => { }, "\uE70D");
        AutomationProperties.SetName(arrow, "选择启动方式");
        foreach (var button in new[] { main, arrow }) {
            button.Style = (Style)FindResource("LaunchButton");
            button.Height = 36; button.IsEnabled &= !State.IsAddingAccount && !native.IsInstalling;
            if (button.Content is StackPanel content)
                foreach (TextBlock text in content.Children) { text.Foreground = Brushes.White; text.FontSize = 13; }
        }
        main.ToolTip = launchWithoutProxy ? "不使用工具代理启动" : "通过已配置的代理启动";
        var menu = new ContextMenu { Style = (Style)FindResource("LaunchMenu") };
        foreach (var direct in new[] { false, true }) {
            var item = new MenuItem { Header = direct ? "不使用代理启动" : "通过代理启动", IsCheckable = true, IsChecked = launchWithoutProxy == direct };
            item.Style = (Style)FindResource("LaunchMenuItem");
            item.Click += (_, _) => { if (IsBusy || IsContentLocked) return; launchWithoutProxy = direct; Render(true); };
            menu.Items.Add(item);
        }
        arrow.Click += (_, _) => {
            if (IsBusy || IsContentLocked) return;
            foreach (MenuItem item in menu.Items) item.IsChecked = (menu.Items.IndexOf(item) == 1) == launchWithoutProxy;
            menu.PlacementTarget = arrow; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true;
        };
        Grid.SetColumn(arrow, 1); grid.Children.Add(main); grid.Children.Add(arrow);
        grid.Children.Add(new Border { Width = 1, Background = Brushes.White, Opacity = .3, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 8), IsHitTestVisible = false });
        grid.SizeChanged += (_, _) => grid.Clip = new RectangleGeometry(new Rect(0, 0, grid.ActualWidth, grid.ActualHeight), 9, 9);
        return grid;
    }

    private void AddAccountPage(StackPanel body)
    {
        var options = new StackPanel { Margin = new Thickness(12, 0, 12, 12) };
        Card("浏览器登录", State.IsAddingAccount ? T("sign_in_pending_hint") : "在浏览器中完成授权并添加账号",
            State.IsAddingAccount ? T("cancel_add_account") : "开始登录", () => _ = Run(State.IsAddingAccount ? "cancelAdd" : "add"), "\uE774");
        Card("登记当前账号", "将本机已登录的 Codex 账号加入列表", "登记账号", () => _ = Run("register"), "\uE77B", !State.IsAddingAccount);
        Card("批量自动登录", "批量添加多个账号", "开始添加", OpenBatchLogin, "\uE716", client is Core.IAutomatedAccountClient && !State.IsAddingAccount);
        body.Children.Add(options);
        void Card(string title, string hint, string action, Action handler, string glyph, bool enabled = true) {
            var content = new StackPanel();
            content.Children.Add(Text(title, 15, bold: true));
            var description = Text(hint, 12, muted: true); description.TextWrapping = TextWrapping.Wrap;
            description.Margin = new Thickness(0, 6, 0, 10); content.Children.Add(description);
            var button = Button(action, handler, glyph); button.HorizontalAlignment = HorizontalAlignment.Right;
            button.IsEnabled &= enabled; content.Children.Add(button);
            options.Children.Add(new Border { Background = B("ListSurface"), BorderBrush = B("Line"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10), Child = content });
        }
    }
}
