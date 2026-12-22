using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodexAccountSwitcher;

internal sealed class StageProgress : Grid
{
    private readonly (Border Track, Border Fill, WindowsLoadingDots Dots, TextBlock Label)[] segments;

    public StageProgress(params string[] labels)
    {
        segments = new (Border, Border, WindowsLoadingDots, TextBlock)[labels.Length];
        for (var i = 0; i < labels.Length; i++)
        {
            ColumnDefinitions.Add(new ColumnDefinition());
            var column = new Grid { Margin = new Thickness(0, 0, i == labels.Length - 1 ? 0 : 5, 0) };
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });

            var track = new Border { CornerRadius = new CornerRadius(2.5) };
            track.SetResourceReference(Border.BackgroundProperty, "HandoffTrack");
            var fill = new Border { CornerRadius = new CornerRadius(2.5), Opacity = 0.55,
                RenderTransform = new ScaleTransform(), Visibility = Visibility.Collapsed };
            fill.SetResourceReference(Border.BackgroundProperty, "HandoffAccent");
            track.Child = fill;
            var dots = new WindowsLoadingDots { Height = 5 };
            dots.SetResourceReference(WindowsLoadingDots.DotBrushProperty, "HandoffAccent");
            var label = new TextBlock { Text = labels[i], FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center };
            SetRow(label, 2);
            column.Children.Add(track);
            column.Children.Add(dots);
            column.Children.Add(label);
            SetColumn(column, i);
            Children.Add(column);
            segments[i] = (track, fill, dots, label);
        }
    }

    public string LabelAt(int phase) => segments[phase].Label.Text;

    public void ShowStage(int phase, bool completed = false, int? percent = null)
    {
        for (var i = 0; i < segments.Length; i++)
        {
            var (track, fill, dots, label) = segments[i];
            var active = !completed && i == phase;
            var showFill = active && percent.HasValue;
            track.SetResourceReference(Border.BackgroundProperty, i <= phase && !showFill ? "HandoffAccent" : "HandoffTrack");
            track.Opacity = active && !showFill ? 0.10 : 1;
            fill.Visibility = showFill ? Visibility.Visible : Visibility.Collapsed;
            if (showFill) ((ScaleTransform)fill.RenderTransform).ScaleX = percent.GetValueOrDefault() / 100.0;
            dots.IsActive = active;
            label.SetResourceReference(TextBlock.ForegroundProperty, completed || i == phase ? "HandoffAccent" : "HandoffSubtle");
            label.FontWeight = i == phase ? FontWeights.Medium : FontWeights.Normal;
        }
    }

    public void Stop()
    {
        foreach (var segment in segments) segment.Dots.IsActive = false;
    }
}
