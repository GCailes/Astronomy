using System.Windows;
using System.Windows.Media;

namespace SkyCam.Presentation.Controls;

/// <summary>
/// Shows digits, <c>:</c>, <c>-</c> and spaces as a seven-segment display (like a digital clock), drawn rather than
/// taken from a font, so nothing needs installing and it takes the theme's colour (red in night vision).
/// </summary>
/// <remarks>Unlit segments are drawn faintly in the same colour, as on a real display.</remarks>
public sealed class SevenSegmentDisplay : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(SevenSegmentDisplay),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(SevenSegmentDisplay),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DigitHeightProperty = DependencyProperty.Register(
        nameof(DigitHeight), typeof(double), typeof(SevenSegmentDisplay),
        new FrameworkPropertyMetadata(24.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Segments a to g (top, top right, bottom right, bottom, bottom left, top left, middle) lit for each character.</summary>
    private static readonly Dictionary<char, string> Lit = new()
    {
        ['0'] = "abcdef",
        ['1'] = "bc",
        ['2'] = "abged",
        ['3'] = "abgcd",
        ['4'] = "fgbc",
        ['5'] = "afgcd",
        ['6'] = "afgedc",
        ['7'] = "abc",
        ['8'] = "abcdefg",
        ['9'] = "abcdfg",
        ['-'] = "g",
        [' '] = string.Empty,
    };

    private const double SlantDegrees = 6;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public double DigitHeight
    {
        get => (double)GetValue(DigitHeightProperty);
        set => SetValue(DigitHeightProperty, value);
    }

    private double DigitWidth => DigitHeight * 0.55;

    private double Thickness => DigitHeight * 0.13;

    private double Spacing => DigitHeight * 0.14;

    private double ColonWidth => DigitHeight * 0.22;

    private double Slant => DigitHeight * Math.Tan(SlantDegrees * Math.PI / 180);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = 0.0;
        foreach (var c in Text ?? string.Empty)
        {
            width += (c is ':' or '.' ? ColonWidth : DigitWidth) + Spacing;
        }

        return new Size(Math.Max(0, width - Spacing) + Slant, DigitHeight);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var brush = Foreground;
        var h = DigitHeight;

        // Leaning slightly to the right, like most real displays.
        dc.PushTransform(new SkewTransform(-SlantDegrees, 0, 0, h));
        var x = 0.0;
        foreach (var c in Text ?? string.Empty)
        {
            if (c is ':' or '.')
            {
                DrawColon(dc, brush, x, c == ':');
                x += ColonWidth + Spacing;
                continue;
            }

            var lit = Lit.TryGetValue(c, out var segments) ? segments : string.Empty;
            foreach (var segment in "abcdefg")
            {
                var on = lit.Contains(segment, StringComparison.Ordinal);
                if (!on)
                {
                    dc.PushOpacity(0.08);
                }

                dc.DrawGeometry(brush, null, Segment(segment, x));
                if (!on)
                {
                    dc.Pop();
                }
            }

            x += DigitWidth + Spacing;
        }

        dc.Pop();
    }

    private void DrawColon(DrawingContext dc, Brush brush, double x, bool both)
    {
        var r = Thickness * 0.6;
        var cx = x + (ColonWidth / 2);
        if (both)
        {
            dc.DrawEllipse(brush, null, new Point(cx, DigitHeight * 0.32), r, r);
        }

        dc.DrawEllipse(brush, null, new Point(cx, DigitHeight * (both ? 0.72 : 0.92)), r, r);
    }

    /// <summary>One segment as a six-sided bar with pointed ends, in a digit cell starting at <paramref name="x"/>.</summary>
    private StreamGeometry Segment(char segment, double x)
    {
        var w = DigitWidth;
        var h = DigitHeight;
        var t = Thickness;
        var gap = t * 0.18;
        var left = x + (t / 2);
        var right = x + w - (t / 2);
        var top = t / 2;
        var middle = h / 2;
        var bottom = h - (t / 2);

        return segment switch
        {
            'a' => Horizontal(left, right, top),
            'g' => Horizontal(left, right, middle),
            'd' => Horizontal(left, right, bottom),
            'f' => Vertical(left, top, middle),
            'b' => Vertical(right, top, middle),
            'e' => Vertical(left, middle, bottom),
            'c' => Vertical(right, middle, bottom),
            _ => new StreamGeometry(),
        };

        StreamGeometry Horizontal(double x0, double x1, double y) => Bar(
            new Point(x0 + gap, y), new Point(x0 + gap + (t / 2), y - (t / 2)), new Point(x1 - gap - (t / 2), y - (t / 2)),
            new Point(x1 - gap, y), new Point(x1 - gap - (t / 2), y + (t / 2)), new Point(x0 + gap + (t / 2), y + (t / 2)));

        StreamGeometry Vertical(double xx, double y0, double y1) => Bar(
            new Point(xx, y0 + gap), new Point(xx + (t / 2), y0 + gap + (t / 2)), new Point(xx + (t / 2), y1 - gap - (t / 2)),
            new Point(xx, y1 - gap), new Point(xx - (t / 2), y1 - gap - (t / 2)), new Point(xx - (t / 2), y0 + gap + (t / 2)));
    }

    private static StreamGeometry Bar(params Point[] points)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], isFilled: true, isClosed: true);
            context.PolyLineTo(points[1..], isStroked: false, isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }
}
