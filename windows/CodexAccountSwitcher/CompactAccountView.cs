using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace CodexAccountSwitcher;

public sealed partial class MainWindow
{
    private Button CompactViewButton()
    {
        var compact = native.CompactAccountView;
        var name = compact ? "切换到完整显示" : "切换到精简显示";
        var button = Button("", () => {
            try { native.CompactAccountView = !native.CompactAccountView; }
            catch (Exception ex) { localError = ex.Message; }
            Render(preserveScroll: true);
        }, "\uE8FD");
        button.Margin = new Thickness(8, 0, 0, 0);
        button.Padding = new Thickness(8, 6, 8, 6);
        button.ToolTip = name;
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetHelpText(button, name);
        if (compact) {
            button.Background = B("Selected");
            button.BorderBrush = B("Accent");
            if (button.Content is StackPanel content)
                foreach (var child in content.Children)
                    if (child is TextBlock glyph) glyph.Foreground = B("Accent");
        }
        return button;
    }

    private static string CompactAccountTitle(Core.AccountRow row) =>
        string.IsNullOrWhiteSpace(row.Profile.Email) ? row.Profile.DisplayName : row.Profile.Email;

    private Grid CompactUsageLine(Core.AccountRow row)
    {
        string Percent(int? percent) => percent is { } value ? value.ToString(UiCulture) + "%" : "—";
        string ResetTime(DateTimeOffset? time, bool includeDate) => time is { } value ? Reset(value, includeDate) : T("resets") + " —";
        var usage = row.Usage;
        var summary = Text($"5小时 {Percent(usage?.FiveHourRemainingPercent)} {ResetTime(usage?.FiveHourResetsAt, false)}    "
            + $"7天 {Percent(usage?.RemainingPercent)} {ResetTime(usage?.ResetsAt, true)}", 10.5, muted: true);
        summary.TextTrimming = TextTrimming.None;
        summary.ToolTip = string.IsNullOrEmpty(row.UsageError) ? summary.Text : summary.Text + "\n" + row.UsageError;
        var line = new Grid { Margin = new Thickness(0, 5, 0, 0) };
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.Children.Add(summary);
        if (!string.IsNullOrEmpty(row.UsageError) && (row.UsageStatus == "stale" || usage == null)) {
            var warning = StaleUsageWarning(row.UsageError);
            Grid.SetColumn(warning, 1);
            line.Children.Add(warning);
        }
        return line;
    }
}
