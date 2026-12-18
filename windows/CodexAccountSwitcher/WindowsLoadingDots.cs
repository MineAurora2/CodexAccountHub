using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace CodexAccountSwitcher;

// Draw only the three moving points. The surrounding progress segment owns its track.
internal sealed class WindowsLoadingDots : FrameworkElement
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(nameof(IsActive),
        typeof(bool), typeof(WindowsLoadingDots), new FrameworkPropertyMetadata(false, OnActivityChanged));
    public static readonly DependencyProperty DotBrushProperty = DependencyProperty.Register(nameof(DotBrush),
        typeof(Brush), typeof(WindowsLoadingDots), new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    private readonly Stopwatch elapsed = new();
    private Window? owner;
    internal bool IsAnimating { get; private set; }
    internal long AnimationFrameCount { get; private set; }
    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    public Brush DotBrush { get => (Brush)GetValue(DotBrushProperty); set => SetValue(DotBrushProperty, value); }

    public WindowsLoadingDots()
    {
        IsHitTestVisible = false;
        Focusable = false;
        ClipToBounds = true;
        Loaded += (_, _) => {
            SystemParameters.StaticPropertyChanged += OnSystemSettingChanged;
            owner = Window.GetWindow(this);
            if (owner != null) owner.StateChanged += OnOwnerStateChanged;
            UpdateAnimation();
        };
        Unloaded += (_, _) => {
            SystemParameters.StaticPropertyChanged -= OnSystemSettingChanged;
            if (owner != null) owner.StateChanged -= OnOwnerStateChanged;
            owner = null;
            StopAnimation();
        };
        IsVisibleChanged += (_, _) => UpdateAnimation();
    }

    private static void OnActivityChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        => ((WindowsLoadingDots)sender).UpdateAnimation();

    private void OnOwnerStateChanged(object? sender, EventArgs args) => UpdateAnimation();

    private void OnSystemSettingChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) {
            if (Dispatcher.CheckAccess()) UpdateAnimation();
            else Dispatcher.BeginInvoke(new Action(UpdateAnimation));
        }
    }

    private void UpdateAnimation()
    {
        if (IsActive && IsLoaded && IsVisible && owner?.WindowState != WindowState.Minimized && SystemParameters.ClientAreaAnimation) {
            if (!IsAnimating) {
                elapsed.Restart();
                CompositionTarget.Rendering += OnRendering;
                IsAnimating = true;
            }
        }
        else StopAnimation();
        InvalidateVisual();
    }

    private void StopAnimation()
    {
        if (IsAnimating) CompositionTarget.Rendering -= OnRendering;
        IsAnimating = false;
        elapsed.Reset();
    }

    private void OnRendering(object? sender, EventArgs args)
    {
        AnimationFrameCount++;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (!IsActive || ActualWidth <= 0 || ActualHeight <= 0) return;
        var radius = Math.Min(2.1, ActualHeight / 2);
        for (var dot = 0; dot < 3; dot++) {
            double position, opacity;
            if (!SystemParameters.ClientAreaAnimation) {
                position = ActualWidth / 2 + (dot - 1) * 6;
                opacity = 1;
            }
            else {
                const double cycle = 2.3, travel = 1.76, stagger = 0.20;
                var phase = (elapsed.Elapsed.TotalSeconds - dot * stagger) % cycle;
                if (phase < 0) phase += cycle;
                if (phase > travel) continue;
                var p = phase / travel;
                var fraction = p < 0.23 ? -0.07 + 0.43 * (1 - Math.Pow(1 - p / 0.23, 2))
                    : p < 0.70 ? 0.36 + (p - 0.23) / 0.47 * 0.28
                    : 0.64 + 0.43 * Math.Pow((p - 0.70) / 0.30, 2);
                position = fraction * ActualWidth;
                opacity = Ease(phase / 0.12) * Ease((travel - phase) / 0.13);
            }
            drawing.PushOpacity(opacity);
            drawing.DrawEllipse(DotBrush, null, new Point(position, ActualHeight / 2), radius, radius);
            drawing.Pop();
        }
    }

    private static double Ease(double value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * (3 - 2 * value);
    }
}
