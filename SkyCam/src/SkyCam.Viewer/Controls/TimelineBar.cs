using System.Windows;
using System.Windows.Media;

namespace SkyCam.Viewer.Controls;

/// <summary>A span of the timeline, in seconds from the session's first frame.</summary>
public readonly record struct TimelineSpan(double Start, double End);

/// <summary>
/// A thin bar under the timeline slider: recorded time in grey, gaps in red (at least 2 px wide so short ones show
/// on a long night) and the composite range as a blue band.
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

    private static readonly Brush Track = Freeze(new SolidColorBrush(Color.FromRgb(0x9A, 0xA4, 0xAE)));
    private static readonly Brush Gap = Freeze(new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F)));
    private static readonly Brush Selection = Freeze(new SolidColorBrush(Color.FromArgb(0x90, 0x1E, 0x6F, 0xD9)));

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
        dc.DrawRectangle(Track, null, new Rect(0, trackTop, width, height - (2 * trackTop)));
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
            dc.DrawRectangle(Selection, null, new Rect(x0, height - trackTop, x1 - x0, trackTop));
        }

        foreach (var gap in Gaps ?? [])
        {
            var x0 = X(gap.Start);
            var x1 = Math.Max(X(gap.End), x0 + 2);
            dc.DrawRectangle(Gap, null, new Rect(x0, trackTop - 1, x1 - x0, height - (2 * trackTop) + 2));
        }
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}
