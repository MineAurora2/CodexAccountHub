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
    private string O(string key, string chinese, string english) => State.Strings?.TryGetValue(key, out var value) == true ? value : P(chinese, english);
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
        var name = O("organization_search_accounts", "搜索账号", "Search accounts");
        var button = Button("", () => {
            homeSearchExpanded = !homeSearchExpanded;
            searchCompositionActive = false;
            Render(preserveScroll: true);
            UpdateLayout();
            if (homeSearchExpanded) searchBox?.Focus();
        }, "\uE721");
        button.Margin = new Thickness(8, 0, 0, 0);
        button.ToolTip = homeSearchExpanded
            ? O("organization_hide_search", "收起搜索区域", "Hide search panel")
            : O("organization_show_search", "展开搜索区域", "Show search panel");
        if (hasConditions) {
            button.Background = B("Selected");
            button.BorderBrush = B("Accent");
            if (button.Content is StackPanel content)
                foreach (var glyph in content.Children.OfType<TextBlock>()) glyph.Foreground = B("Accent");
            button.ToolTip += " · " + O("organization_conditions_active", "搜索、筛选或排序条件正在生效", "Search, filter or sort conditions are active");
        }
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetHelpText(button, button.ToolTip.ToString());
        return button;
    }

    private ComboBox GroupPicker(Guid? selected)
    {
        var box = new ComboBox { Margin = new Thickness(0, 4, 0, 8), MinHeight = 28 };
        box.Items.Add(new CategoryOption(null, O("organization_ungrouped", "未分组", "Ungrouped")));
        foreach (var group in State.Groups ?? []) box.Items.Add(new CategoryOption(group.Id, group.Name));
        box.SelectedItem = box.Items.Cast<CategoryOption>().FirstOrDefault(g => g.Id == selected) ?? box.Items[0];
        AutomationProperties.SetName(box, O("organization_group", "分组", "Group"));
        activeComboBoxes.Add(box);
        return box;
    }
    private WrapPanel TagChecks(HashSet<Guid> selection, Action? changed = null)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        foreach (var tag in State.Tags ?? []) {
            var check = new CheckBox { Content = tag.Name, IsChecked = selection.Contains(tag.Id), Margin = new Thickness(0, 4, 10, 4) };
            check.Checked += (_, _) => { selection.Add(tag.Id); changed?.Invoke(); };
            check.Unchecked += (_, _) => { selection.Remove(tag.Id); changed?.Invoke(); };
            panel.Children.Add(check);
        }
        return panel;
    }
    private void CategoryBadges(StackPanel details, Profile profile)
    {
        var badges = new WrapPanel();
        var group = (State.Groups ?? []).FirstOrDefault(g => g.Id == profile.GroupID);
        var labels = (State.Tags ?? []).Where(t => (profile.TagIDs ?? []).Contains(t.Id)).Select(t => t.Name).ToList();
        if (group != null) labels.Insert(0, O("organization_group_prefix", "分组：", "Group: ") + group.Name);
        foreach (var label in labels) badges.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = B("Hover"),
            Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 3, 4, 0), Child = Text(label, 10.5, muted: true) });
        if (labels.Count > 0) details.Children.Add(badges);
    }
    private void UpdateSelectionCount() { if (selectionCount != null) selectionCount.Text = O("organization_selected", "已选择 ", "Selected: ") + selectedAccounts.Count; }
    private void QueryChanged(bool clearSelection = true) { if (clearSelection) selectedAccounts.Clear(); Render(preserveScroll: true); }

    private void OrganizationToolbar(StackPanel body, bool manage, AccountRow[] rows)
    {
        if (!manage && !homeSearchExpanded) return;
        var panel = new StackPanel { Margin = new Thickness(20, 0, 20, 12) };
        var search = new TextBox { Text = query.Search, MinHeight = 28, ToolTip = O("organization_search_email_note_tags_or_group", "搜索邮箱、备注、标签或分组", "Search email, note, tags or group") };
        AutomationProperties.SetName(search, O("organization_search_accounts", "搜索账号", "Search accounts"));
        searchBox = search;
        TextCompositionManager.AddPreviewTextInputStartHandler(search, (_, _) => searchCompositionActive = true);
        TextCompositionManager.AddPreviewTextInputHandler(search, (_, _) => {
            if (!searchCompositionActive) return;
            searchCompositionActive = false;
            Dispatcher.BeginInvoke(new Action(() => { if (page is "accounts" or "manage") RefreshSearch(); }));
        });
        search.TextChanged += (_, _) => { query.Search = search.Text; if (!searchCompositionActive) RefreshSearch(); };
        void RefreshSearch() {
            if (!ReferenceEquals(search, searchBox)) return;
            var caret = search.CaretIndex;
            query.Search = search.Text;
            QueryChanged();
            // Render replaces controls; restore focus and insertion point to the new search field.
            var next = searchBox;
            UpdateLayout();
            if (next != null) { next.Focus(); next.CaretIndex = Math.Min(caret, next.Text.Length); }
        };
        panel.Children.Add(Text(O("organization_search_accounts", "搜索账号", "Search accounts"), 11, muted: true));
        panel.Children.Add(search);
        panel.Children.Add(Text(P($"显示 {rows.Length} / {State.Accounts.Length} 个账号", $"Showing {rows.Length} / {State.Accounts.Length} accounts"), 11, muted: true));
        var controls = new WrapPanel();
        controls.Children.Add(Button(O("organization_filter_and_sort", "筛选与排序", "Filter and sort"), () => { filtersExpanded = !filtersExpanded; Render(true); }));
        controls.Children.Add(Button(O("organization_clear_filters", "清除条件", "Clear filters"), () => { query = new(); QueryChanged(); }));
        if (manage) {
            controls.Children.Add(Button(O("organization_manage_categories", "标签与分组管理", "Manage categories"), () => Navigate("categories")));
            controls.Children.Add(Button(batchMode ? O("organization_exit_selection", "退出批量", "Exit selection") : O("organization_select_accounts", "批量操作", "Select accounts"), () => { batchMode = !batchMode; selectedAccounts.Clear(); Render(true); }));
        }
        panel.Children.Add(controls);
        if (filtersExpanded) {
            var group = GroupPicker(query.GroupID);
            group.Items.Insert(0, new CategoryOption(Guid.Empty, O("organization_all_groups", "全部分组", "All groups")));
            group.SelectedItem = group.Items.Cast<CategoryOption>().First(g => query.Ungrouped ? g.Id == null : query.GroupID != null ? g.Id == query.GroupID : g.Id == Guid.Empty);
            group.SelectionChanged += (_, _) => {
                var id = (group.SelectedItem as CategoryOption)?.Id;
                query.Ungrouped = id == null; query.GroupID = id == Guid.Empty ? null : id;
                QueryChanged();
            };
            panel.Children.Add(group);
            var untagged = new CheckBox { Content = O("organization_untagged", "无标签", "Untagged"), IsChecked = query.Untagged };
            untagged.Click += (_, _) => { query.Untagged = untagged.IsChecked == true; query.TagIDs.Clear(); QueryChanged(); };
            panel.Children.Add(untagged);
            panel.Children.Add(TagChecks(query.TagIDs, () => { query.Untagged = false; QueryChanged(); }));
            var all = new CheckBox { Content = O("organization_match_all_selected_tags", "包含全部选中标签", "Match all selected tags"), IsChecked = query.MatchAll };
            all.Click += (_, _) => { query.MatchAll = all.IsChecked == true; QueryChanged(); };
            panel.Children.Add(all);
            var sort = new ComboBox { ItemsSource = new[] { O("organization_manual_order", "手动顺序", "Manual order"), O("organization_name_ascending", "名称升序", "Name"), O("organization_recently_used", "最近使用优先", "Recently used"), O("organization_weekly_remaining_high_to_low", "周剩余额度从高到低", "Weekly remaining (high to low)") }, SelectedIndex = (int)query.Sort, Margin = new Thickness(0, 6, 0, 6) };
            AutomationProperties.SetName(sort, O("organization_sort", "排序", "Sort")); activeComboBoxes.Add(sort);
            sort.SelectionChanged += (_, _) => { query.Sort = (AccountSort)sort.SelectedIndex; QueryChanged(false); };
            panel.Children.Add(sort);
        }
        if (manage && batchMode) {
            selectionCount = Text("", 11); UpdateSelectionCount(); panel.Children.Add(selectionCount);
            var actions = new WrapPanel();
            actions.Children.Add(Button(O("organization_select_visible", "全选当前结果", "Select visible"), () => { selectedAccounts.UnionWith(rows.Select(r => r.Profile.Id)); Render(true); }));
            actions.Children.Add(Button(O("organization_clear_selection", "取消选择", "Clear selection"), () => { selectedAccounts.Clear(); Render(true); }));
            actions.Children.Add(Button(O("organization_edit_selected", "设置所选账号", "Edit selected"), OpenBatchEditor));
            panel.Children.Add(actions);
        }
        body.Children.Add(panel);
    }
    private void ShowOrganizationDialog(Window window)
    {
        organizationDialogOpen = true;
        try { window.ShowDialog(); }
        finally { organizationDialogOpen = false; }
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
        panel.Children.Add(Text(P($"操作 {ids.Length} 个已选账号", $"Edit {ids.Length} selected accounts"), 14, bold: true));
        var tags = new HashSet<Guid>(); panel.Children.Add(TagChecks(tags));
        var group = GroupPicker(null); panel.Children.Add(group);
        var error = Text("", 11); error.TextWrapping = TextWrapping.Wrap;
        var window = EditorWindow(O("organization_batch_edit", "批量设置", "Batch edit"), panel);
        foreach (var action in new[] { "addTags", "removeTags", "setGroup" }) {
            var label = action == "addTags" ? O("organization_add_selected_tags", "追加所选标签", "Add selected tags") : action == "removeTags" ? O("organization_remove_selected_tags", "移除所选标签", "Remove selected tags") : O("organization_move_to_selected_group", "移动至所选分组", "Move to selected group");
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
            panel.Children.Add(Text(kind == "tag" ? O("organization_tags", "标签", "Tags") : O("organization_groups", "分组", "Groups"), 16, bold: true));
            foreach (var item in kind == "tag" ? State.Tags ?? [] : State.Groups ?? []) {
                var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
                row.Children.Add(Text(item.Name, 13));
                if (!item.BuiltIn) {
                    row.Children.Add(Button(O("organization_rename", "改名", "Rename"), () => EditCategory(kind, item)));
                    row.Children.Add(Button(O("organization_delete", "删除", "Delete"), async () => {
                        var count = State.Accounts.Count(a => kind == "tag" ? (a.Profile.TagIDs ?? []).Contains(item.Id) : a.Profile.GroupID == item.Id);
                        if (MessageBox.Show(this, P($"删除“{item.Name}”？影响 {count} 个账号，账号将被保留。", $"Delete '{item.Name}'? Affects {count} accounts; accounts will be kept."), O("organization_delete_category", "删除分类", "Delete category"), MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                        await ChangeCategory(new("delete", kind, item.Id));
                    }));
                }
                panel.Children.Add(row);
            }
            panel.Children.Add(Button(kind == "tag" ? O("organization_new_tag", "新增标签", "New tag") : O("organization_new_group", "新增分组", "New group"), () => EditCategory(kind, null)));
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
        AutomationProperties.SetName(input, O("organization_name", "名称", "Name")); panel.Children.Add(input);
        var error = Text("", 11); error.TextWrapping = TextWrapping.Wrap;
        var window = EditorWindow(O("organization_edit_category", "编辑分类", "Edit category"), panel);
        panel.Children.Add(Button(O("organization_save", "保存", "Save"), async () => {
            panel.IsEnabled = false;
            try { await client.OrganizeAsync(new(item == null ? "create" : "rename", kind, item?.Id, input.Text)); window.Close(); Render(true); }
            catch (Exception ex) { error.Text = ex.Message; panel.IsEnabled = true; }
        }));
        panel.Children.Add(error); input.Loaded += (_, _) => input.Focus(); ShowOrganizationDialog(window);
    }
}
