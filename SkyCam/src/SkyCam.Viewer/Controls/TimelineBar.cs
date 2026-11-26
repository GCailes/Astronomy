using System.Windows;
using System.Windows.Media;

namespace SkyCam.Viewer.Controls;

/// <summary>A span of the timeline, in seconds from the session's first frame.</summary>
public readonly record struct TimelineSpan(double Start, double End);

/// <summary>
/// A thin bar under the timeline slider: recorded time, gaps (at least 2 px wide so short ones show on a long night)
/// and the composite range as a band underneath. The colours come from the theme (Theme.Timeline* brushes).
/// </summary>
public sealed class TimelineBar : FrameworkElement
{
    public static readonly DependencyProperty DurationProperty = DependencyProperty.Register(
        nameof(Duration), typeof(double), typeof(TimelineBar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GapsProperty = DependencyProperty.Register(
        nameof(Gaps), typeof(IReadOnlyList<TimelineSpan>), typeof(TimelineBar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectionStartProperty = DependencyProperty.Register(
        nameof(SelectionStart), typeof(double), typeof(TimelineBar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectionEndProperty = DependencyProperty.Register(
        nameof(SelectionEnd), typeof(double), typeof(TimelineBar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Recorded time (set from the theme: Theme.TimelineTrack).</summary>
    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(TimelineBar), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Gaps (Theme.TimelineGap; in night vision full red on a dim track, so gaps stay distinct).</summary>
    public static readonly DependencyProperty GapBrushProperty = DependencyProperty.Register(
        nameof(GapBrush), typeof(Brush), typeof(TimelineBar), new FrameworkPropertyMetadata(Brushes.Red, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The composite range (Theme.TimelineSelection).</summary>
    public static readonly DependencyProperty SelectionBrushProperty = DependencyProperty.Register(
        nameof(SelectionBrush), typeof(Brush), typeof(TimelineBar), new FrameworkPropertyMetadata(Brushes.SteelBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush GapBrush
    {
        get => (Brush)GetValue(GapBrushProperty);
        set => SetValue(GapBrushProperty, value);
    }

    public Brush SelectionBrush
    {
        get => (Brush)GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    public double Duration
    {
        get => (double)GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    public IReadOnlyList<TimelineSpan>? Gaps
    {
        get => (IReadOnlyList<TimelineSpan>?)GetValue(GapsProperty);
        set => SetValue(GapsProperty, value);
    }

    public double SelectionStart
    {
        get => (double)GetValue(SelectionStartProperty);
        set => SetValue(SelectionStartProperty, value);
    }

    public double SelectionEnd
    {
        get => (double)GetValue(SelectionEndProperty);
        set => SetValue(SelectionEndProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 100 : availableSize.Width, 10);

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var trackTop = height * 0.3;
        dc.DrawRectangle(TrackBrush, null, new Rect(0, trackTop, width, height - (2 * trackTop)));
        var duration = Duration;
        if (duration <= 0)
        {
            return;
        }

        double X(double seconds) => Math.Clamp(seconds / duration, 0, 1) * width;

        if (SelectionEnd > SelectionStart)
        {
            var x0 = X(SelectionStart);
            var x1 = Math.Max(X(SelectionEnd), x0 + 2);
            dc.DrawRectangle(SelectionBrush, null, new Rect(x0, height - trackTop, x1 - x0, trackTop));
        }

        foreach (var gap in Gaps ?? [])
        {
            var x0 = X(gap.Start);
            var x1 = Math.Max(X(gap.End), x0 + 2);
            dc.DrawRectangle(GapBrush, null, new Rect(x0, trackTop - 1, x1 - x0, height - (2 * trackTop) + 2));
        }
    }
}
