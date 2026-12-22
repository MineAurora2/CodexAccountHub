using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using CodexAccountSwitcher.Core;

namespace CodexAccountSwitcher;

public sealed partial class MainWindow
{
    private static readonly Guid DegradedTagID = Guid.Parse("00000000-0000-4000-8000-000000000001");
    private string O(string key, string chinese) => State.Strings?.TryGetValue(key, out var value) == true ? value : chinese;
    private AccountQueryOptions query = new();
    private readonly HashSet<Guid> selectedAccounts = [];
    private bool batchMode;
    private bool filtersExpanded;
    private bool homeSearchExpanded;
    private TextBlock? selectionCount;
    private TextBox? searchBox;
    private bool organizationDialogOpen;
    private bool searchCompositionActive;
    private sealed record CategoryOption(Guid? Id, string Name) { public override string ToString() => Name; }

    private Button HomeSearchButton()
    {
        var hasConditions = query.HasFilter || query.Sort != AccountSort.Manual;
        var name = O("organization_search_accounts", "搜索账号");
        var button = Button("", () => {
            homeSearchExpanded = !homeSearchExpanded;
            searchCompositionActive = false;
            Render(preserveScroll: true);
            UpdateLayout();
            if (homeSearchExpanded) searchBox?.Focus();
        }, "\uE721");
        button.Margin = new Thickness(8, 0, 0, 0);
        button.ToolTip = homeSearchExpanded
            ? O("organization_hide_search", "收起搜索区域")
            : O("organization_show_search", "展开搜索区域");
        if (hasConditions) {
            button.Background = B("Selected");
            button.BorderBrush = B("Accent");
            if (button.Content is StackPanel content)
                foreach (var glyph in content.Children.OfType<TextBlock>()) glyph.Foreground = B("Accent");
            button.ToolTip += " · " + O("organization_conditions_active", "搜索、筛选或排序条件正在生效");
        }
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetHelpText(button, button.ToolTip.ToString());
        return button;
    }

    private ComboBox GroupPicker(Guid? selected)
    {
        var box = new ComboBox { Margin = new Thickness(0, 4, 0, 8), MinHeight = 28 };
        box.Items.Add(new CategoryOption(null, O("organization_ungrouped", "未分组")));
        foreach (var group in State.Groups ?? []) box.Items.Add(new CategoryOption(group.Id, group.Name));
        box.SelectedItem = box.Items.Cast<CategoryOption>().FirstOrDefault(g => g.Id == selected) ?? box.Items[0];
        AutomationProperties.SetName(box, O("organization_group", "分组"));
        activeComboBoxes.Add(box);
        return box;
    }
    private WrapPanel TagChecks(HashSet<Guid> selection, Action? changed = null)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        foreach (var tag in State.Tags ?? []) {
            var check = new CheckBox { Content = tag.Name, IsChecked = selection.Contains(tag.Id), Margin = new Thickness(0, 4, 10, 4) };
            check.Checked += (_, _) => { if (!IsHandoffLocked) { selection.Add(tag.Id); changed?.Invoke(); } };
            check.Unchecked += (_, _) => { if (!IsHandoffLocked) { selection.Remove(tag.Id); changed?.Invoke(); } };
            panel.Children.Add(check);
        }
        return panel;
    }
    private void CategoryBadges(StackPanel details, Profile profile)
    {
        var badges = new WrapPanel();
        var group = (State.Groups ?? []).FirstOrDefault(g => g.Id == profile.GroupID);
        var labels = (State.Tags ?? []).Where(t => t.Id != DegradedTagID && (profile.TagIDs ?? []).Contains(t.Id)).Select(t => t.Name).ToList();
        if (group != null) labels.Insert(0, O("organization_group_prefix", "分组：") + group.Name);
        foreach (var label in labels) badges.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = B("Hover"),
            Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 3, 4, 0), Child = Text(label, 10.5, muted: true) });
        if (labels.Count > 0) details.Children.Add(badges);
    }
    private void UpdateSelectionCount() { if (selectionCount != null) selectionCount.Text = O("organization_selected", "已选择 ") + selectedAccounts.Count; }
    private void QueryChanged(bool clearSelection = true) { if (IsHandoffLocked) return; if (clearSelection) selectedAccounts.Clear(); Render(preserveScroll: true); }

    private void OrganizationToolbar(StackPanel body, bool manage, AccountRow[] rows)
    {

        var panel = new StackPanel { Margin = new Thickness(12, 0, 12, 10) };
        var search = new TextBox { Text = query.Search, MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(12, 4, 12, 4), ToolTip = O("organization_search_email_note_tags_or_group", "搜索邮箱、备注、标签或分组") };
        AutomationProperties.SetName(search, O("organization_search_accounts", "搜索账号"));
        searchBox = search;
        TextCompositionManager.AddPreviewTextInputStartHandler(search, (_, _) => searchCompositionActive = true);
        TextCompositionManager.AddPreviewTextInputHandler(search, (_, _) => {
            if (!searchCompositionActive) return;
            searchCompositionActive = false;
            Dispatcher.BeginInvoke(new Action(() => { if (page is "accounts" or "manage") RefreshSearch(); }));
        });
        search.TextChanged += (_, _) => { if (IsHandoffLocked) return; query.Search = search.Text; if (!searchCompositionActive) RefreshSearch(); };
        void RefreshSearch() {
            if (IsHandoffLocked) return;
            if (!ReferenceEquals(search, searchBox)) return;
            var caret = search.CaretIndex;
            query.Search = search.Text;
            QueryChanged();
            // Render replaces controls; restore focus and insertion point to the new search field.
            var next = searchBox;
            UpdateLayout();
            if (next != null) { next.Focus(); next.CaretIndex = Math.Min(caret, next.Text.Length); }
        };
        var refresh = RefreshAccountsButton(); refresh.Width = 34; refresh.Height = 32; refresh.Margin = new Thickness(8, 0, 0, 0);
        search.Tag = "搜索账号（邮箱 / 备注）";
        panel.Children.Add(Pair(search, refresh));
        if (!manage) { body.Children.Add(panel); return; }
        var resultCount = Text($"显示 {rows.Length} / {State.Accounts.Length} 个账号", 11, muted: true);
        resultCount.Margin = new Thickness(0, 10, 0, 8); panel.Children.Add(resultCount);
        var controls = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        controls.Children.Add(Button(O("organization_filter_and_sort", "筛选与排序"), () => { filtersExpanded = !filtersExpanded; Render(true); }));
        controls.Children.Add(Button(O("organization_clear_filters", "清除条件"), () => { query = new(); QueryChanged(); }));
        if (manage) {
            controls.Children.Add(Button(O("organization_manage_categories", "标签与分组管理"), () => Navigate("categories")));
            controls.Children.Add(Button(batchMode ? O("organization_exit_selection", "退出批量") : O("organization_select_accounts", "批量操作"), () => { batchMode = !batchMode; selectedAccounts.Clear(); Render(true); }));
        }
        foreach (FrameworkElement control in controls.Children) control.Margin = new Thickness(0, 0, 6, 6);
        panel.Children.Add(controls);
        if (filtersExpanded) {
            var group = GroupPicker(query.GroupID);
            group.Items.Insert(0, new CategoryOption(Guid.Empty, O("organization_all_groups", "全部分组")));
            group.SelectedItem = group.Items.Cast<CategoryOption>().First(g => query.Ungrouped ? g.Id == null : query.GroupID != null ? g.Id == query.GroupID : g.Id == Guid.Empty);
            group.SelectionChanged += (_, _) => {
                if (IsHandoffLocked) return;
                var id = (group.SelectedItem as CategoryOption)?.Id;
                query.Ungrouped = id == null; query.GroupID = id == Guid.Empty ? null : id;
                QueryChanged();
            };
            panel.Children.Add(group);
            var untagged = new CheckBox { Content = O("organization_untagged", "无标签"), IsChecked = query.Untagged };
            untagged.Click += (_, _) => { if (IsHandoffLocked) return; query.Untagged = untagged.IsChecked == true; query.TagIDs.Clear(); QueryChanged(); };
            panel.Children.Add(untagged);
            panel.Children.Add(TagChecks(query.TagIDs, () => { query.Untagged = false; QueryChanged(); }));
            var all = new CheckBox { Content = O("organization_match_all_selected_tags", "包含全部选中标签"), IsChecked = query.MatchAll };
            all.Click += (_, _) => { if (IsHandoffLocked) return; query.MatchAll = all.IsChecked == true; QueryChanged(); };
            panel.Children.Add(all);
            var sort = new ComboBox { ItemsSource = new[] { O("organization_manual_order", "手动顺序"), O("organization_name_ascending", "名称升序"), O("organization_recently_used", "最近使用优先"), O("organization_weekly_remaining_high_to_low", "周剩余额度从高到低") }, SelectedIndex = (int)query.Sort, Margin = new Thickness(0, 6, 0, 6) };
            AutomationProperties.SetName(sort, O("organization_sort", "排序")); activeComboBoxes.Add(sort);
            sort.SelectionChanged += (_, _) => { if (IsHandoffLocked) return; query.Sort = (AccountSort)sort.SelectedIndex; QueryChanged(false); };
            panel.Children.Add(sort);
        }
        if (manage && batchMode) {
            selectionCount = Text("", 11); UpdateSelectionCount(); panel.Children.Add(selectionCount);
            var actions = new WrapPanel();
            actions.Children.Add(Button(O("organization_select_visible", "全选当前结果"), () => { selectedAccounts.UnionWith(rows.Select(r => r.Profile.Id)); Render(true); }));
            actions.Children.Add(Button(O("organization_clear_selection", "取消选择"), () => { selectedAccounts.Clear(); Render(true); }));
            actions.Children.Add(Button(O("organization_edit_selected", "设置所选账号"), OpenBatchEditor));
            foreach (FrameworkElement action in actions.Children) action.Margin = new Thickness(0, 6, 6, 0);
            panel.Children.Add(actions);
        }
        body.Children.Add(panel);
    }
    private void ShowOrganizationDialog(Window window)
    {
        organizationDialogOpen = true;
        try { window.ShowDialog(); }
        finally { organizationDialogOpen = false; QueueUpdatePrompt(); }
    }
    private Window EditorWindow(string title, StackPanel panel) => new() { Owner = this, Title = title, Width = 390,
        SizeToContent = SizeToContent.Height, MaxHeight = SystemParameters.WorkArea.Height - 48, ResizeMode = ResizeMode.NoResize,
        WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = B("Surface"),
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
    private void OpenBatchEditor()
    {
        if (selectedAccounts.Count == 0) return;
        var ids = selectedAccounts.ToArray();
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(Text($"操作 {ids.Length} 个已选账号", 14, bold: true));
        var tags = new HashSet<Guid>(); panel.Children.Add(TagChecks(tags));
        var group = GroupPicker(null); panel.Children.Add(group);
        var error = Text("", 11); error.TextWrapping = TextWrapping.Wrap;
        var window = EditorWindow(O("organization_batch_edit", "批量设置"), panel);
        foreach (var action in new[] { "addTags", "removeTags", "setGroup" }) {
            var label = action == "addTags" ? O("organization_add_selected_tags", "追加所选标签") : action == "removeTags" ? O("organization_remove_selected_tags", "移除所选标签") : O("organization_move_to_selected_group", "移动至所选分组");
            panel.Children.Add(Button(label, async () => {
                panel.IsEnabled = false;
                try {
                    await client.OrganizeAsync(new(action, AccountIDs: ids, TagIDs: tags.ToArray(), GroupID: (group.SelectedItem as CategoryOption)?.Id));
                    selectedAccounts.Clear(); window.Close(); Render(true);
                } catch (Exception ex) { error.Text = ex.Message; panel.IsEnabled = true; }
            }));
        }
        panel.Children.Add(error);
        ShowOrganizationDialog(window);
    }
    private void Categories(StackPanel body)
    {
        var panel = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };
        foreach (var kind in new[] { "tag", "group" }) {
            panel.Children.Add(Text(kind == "tag" ? O("organization_tags", "标签") : O("organization_groups", "分组"), 16, bold: true));
            foreach (var item in kind == "tag" ? State.Tags ?? [] : State.Groups ?? []) {
                var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
                var name = Text(item.Name, 13); name.Margin = new Thickness(0, 0, 12, 0); row.Children.Add(name);
                if (!item.BuiltIn) {
                    row.Children.Add(Button(O("organization_rename", "改名"), () => EditCategory(kind, item)));
                    row.Children.Add(Button(O("organization_delete", "删除"), async () => {
                        var count = State.Accounts.Count(a => kind == "tag" ? (a.Profile.TagIDs ?? []).Contains(item.Id) : a.Profile.GroupID == item.Id);
                        var confirmation = $"删除“{item.Name}”？影响 {count} 个账号，账号将被保留。";
                        messageLog.Add("分类管理", confirmation);
                        if (MessageBox.Show(this, confirmation, O("organization_delete_category", "删除分类"), MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
                        await ChangeCategory(new("delete", kind, item.Id));
                    }));
                }
                foreach (FrameworkElement action in row.Children) action.Margin = new Thickness(0, 4, 8, 4);
                panel.Children.Add(row);
            }
            panel.Children.Add(Button(kind == "tag" ? O("organization_new_tag", "新增标签") : O("organization_new_group", "新增分组"), () => EditCategory(kind, null)));
        }
        body.Children.Add(panel);
    }
    private async Task ChangeCategory(OrganizationChange change)
    {
        try { await client.OrganizeAsync(change); localError = null; }
        catch (Exception ex) { localError = ex.Message; }
        Render(true);
    }
    private void EditCategory(string kind, AccountCategory? item)
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        var input = new TextBox { Text = item?.Name ?? "", MinHeight = 28 };
        AutomationProperties.SetName(input, O("organization_name", "名称")); panel.Children.Add(input);
        var error = Text("", 11); error.TextWrapping = TextWrapping.Wrap;
        var window = EditorWindow(O("organization_edit_category", "编辑分类"), panel);
        panel.Children.Add(Button(O("organization_save", "保存"), async () => {
            panel.IsEnabled = false;
            try { await client.OrganizeAsync(new(item == null ? "create" : "rename", kind, item?.Id, input.Text)); window.Close(); Render(true); }
            catch (Exception ex) { error.Text = ex.Message; panel.IsEnabled = true; }
        }));
        panel.Children.Add(error); input.Loaded += (_, _) => input.Focus(); ShowOrganizationDialog(window);
    }
}
