using System;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace CodexAccountSwitcher;

public sealed partial class MainWindow
{
    // Only changes to the page structure need new controls. Quotas, subscription
    // timestamps and read errors update the existing presentation subtree.
    private string AccountStructureSignature() => JsonSerializer.Serialize(new {
        page,
        Accounts = State.Accounts.Select(row => new {
            row.Profile.Id, row.Profile.DisplayName, row.Profile.Email, row.Profile.Note,
            row.Profile.TagIDs, row.Profile.GroupID, row.Initials, row.Title
        }),
        Visible = AccountQueryIDs(),
        State.ActiveAccountID, State.IsAddingAccount, State.ActiveIdentityConfirmed,
        State.Settings.ShowsFiveHourUsage, State.Tags, State.Groups, IsBusy, refreshingAccounts,
        native.CompactAccountView, native.IsInstalling, Update = native.AvailableUpdate?.Version.ToString(),
        Proxy = Core.NetworkProxy.Current.Enabled, Surface = B("Surface").ToString()
    });

    private Guid[] AccountQueryIDs() => Core.AccountQuery.Apply(State, query).Select(row => row.Profile.Id).ToArray();

    private bool TryUpdateAccountDetails()
    {
        if (page is not ("accounts" or "manage") || renderedAccountStructure != AccountStructureSignature()) return false;
        foreach (var row in State.Accounts) {
            if (!accountDetails.TryGetValue(row.Profile.Id, out var details)) continue;
            UpdatePresentation(details, BuildAccountDetails(row, page == "accounts" && native.CompactAccountView, page == "manage"), updatePlacement: false);
        }
        renderedAccountSignature = AccountVisualSignature();
        pendingBackgroundRender = false;
        return true;
    }

    // This routine is intentionally limited to the passive account presentation:
    // no buttons, editors, bindings or event handlers are copied from a new tree.
    private static bool UpdatePresentation(FrameworkElement current, FrameworkElement next, bool updatePlacement = true)
    {
        if (current.GetType() != next.GetType()) return false;
        if (current is Grid grid && next is Grid nextGrid
            && (grid.ColumnDefinitions.Count != nextGrid.ColumnDefinitions.Count
                || grid.RowDefinitions.Count != nextGrid.RowDefinitions.Count)) return false;
        current.ToolTip = next.ToolTip;
        current.Margin = next.Margin;
        current.HorizontalAlignment = next.HorizontalAlignment;
        current.VerticalAlignment = next.VerticalAlignment;
        if (updatePlacement) {
            Grid.SetColumn(current, Grid.GetColumn(next));
            Grid.SetRow(current, Grid.GetRow(next));
        }
        AutomationProperties.SetName(current, AutomationProperties.GetName(next));
        switch (current) {
            case TextBlock text when next is TextBlock replacement:
                text.Text = replacement.Text;
                text.Foreground = replacement.Foreground;
                text.FontSize = replacement.FontSize;
                text.FontWeight = replacement.FontWeight;
                // Detached temporary elements have no inherited window font yet.
                // Preserve inheritance unless the glyph explicitly sets its font.
                if (replacement.ReadLocalValue(TextBlock.FontFamilyProperty) == DependencyProperty.UnsetValue)
                    text.ClearValue(TextBlock.FontFamilyProperty);
                else text.FontFamily = replacement.FontFamily;
                text.TextTrimming = replacement.TextTrimming;
                text.TextWrapping = replacement.TextWrapping;
                return true;
            case Border border when next is Border replacement:
                border.Background = replacement.Background;
                border.Padding = replacement.Padding;
                border.CornerRadius = replacement.CornerRadius;
                if (border.Child is FrameworkElement child && replacement.Child is FrameworkElement nextChild
                    && UpdatePresentation(child, nextChild)) return true;
                var content = replacement.Child;
                replacement.Child = null;
                border.Child = content;
                return true;
            case Panel panel when next is Panel replacement:
                panel.Background = replacement.Background;
                var children = replacement.Children.Cast<FrameworkElement>().ToArray();
                replacement.Children.Clear();
                for (var index = 0; index < children.Length; index++) {
                    if (index < panel.Children.Count
                        && UpdatePresentation((FrameworkElement)panel.Children[index], children[index])) continue;
                    if (index < panel.Children.Count) panel.Children.RemoveAt(index);
                    panel.Children.Insert(index, children[index]);
                }
                while (panel.Children.Count > children.Length) panel.Children.RemoveAt(panel.Children.Count - 1);
                // UsageLine's size handler reads the current percentage from Tag.
                // Update its fill now as a quota change may not resize the track.
                if (panel is Grid track && next.Tag is int percent && track.Children.Count == 2
                    && track.Children[1] is Border fill) {
                    track.Tag = percent;
                    fill.Width = track.ActualWidth * percent / 100.0;
                }
                return true;
            default:
                throw new InvalidOperationException("Unsupported account presentation element: " + current.GetType().Name);
        }
    }
}
