namespace ScopeCam.Core;

/// <summary>A rectangle in image or view coordinates.</summary>
public readonly record struct ViewRect(double X, double Y, double Width, double Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>Where the picture lands in a view of a given size, for one <see cref="ViewTransform"/>.</summary>
/// <param name="Scale">View units per image pixel.</param>
/// <param name="OriginX">The image x coordinate at the view's left edge (may be negative: the image is narrower than the view).</param>
/// <param name="OriginY">The image y coordinate at the view's top edge.</param>
/// <param name="Source">The part of the image that is visible, clipped to the image.</param>
/// <param name="Destination">Where <paramref name="Source"/> goes in the view.</param>
public readonly record struct ViewGeometry(double Scale, double OriginX, double OriginY, ViewRect Source, ViewRect Destination)
{
    public (double X, double Y) ImageToView(double x, double y) => ((x - OriginX) * Scale, (y - OriginY) * Scale);

    public (double X, double Y) ViewToImage(double x, double y) => ((x / Scale) + OriginX, (y / Scale) + OriginY);
}

/// <summary>
/// How a camera's picture is zoomed and panned: <see cref="Zoom"/> 1 shows the whole picture fitted to the view, 2
/// shows half its width, and so on; the centre is where in the picture (0–1 across and down) the view is centred.
/// </summary>
/// <remarks>
/// Being relative to the fitted size and to the picture, the same transform works for any view size and in any
/// unit (screen pixels to draw the picture, device-independent units for the mouse and the crosshair). Immutable;
/// every change returns a new, clamped transform.
/// </remarks>
public sealed record ViewTransform(double Zoom = 1, double CenterX = 0.5, double CenterY = 0.5)
{
    /// <summary>Zooming in stops at this many screen pixels per camera pixel (at least the fitted size).</summary>
    public const double MaxPixelScale = 8;

    /// <summary>The whole picture, centred.</summary>
    public static ViewTransform Fit { get; } = new();

    public bool IsFit => Zoom <= 1 + 1e-9;

    /// <summary>View units per image pixel when the picture just fits the view.</summary>
    public static double FitScale(double imageWidth, double imageHeight, double viewWidth, double viewHeight) =>
        Math.Min(viewWidth / imageWidth, viewHeight / imageHeight);

    /// <summary>The largest zoom: <see cref="MaxPixelScale"/> view units per pixel, and never below 1.</summary>
    public static double MaxZoom(double imageWidth, double imageHeight, double viewWidth, double viewHeight) =>
        Math.Max(1, MaxPixelScale / FitScale(imageWidth, imageHeight, viewWidth, viewHeight));

    /// <summary>
    /// Keeps the zoom between fit and <see cref="MaxZoom"/>, and the centre where the view stays on the picture:
    /// a dimension the picture doesn't fill is centred.
    /// </summary>
    public ViewTransform Clamp(double imageWidth, double imageHeight, double viewWidth, double viewHeight)
    {
        if (!Valid(imageWidth, imageHeight, viewWidth, viewHeight))
        {
            return this;
        }

        var zoom = Math.Clamp(double.IsFinite(Zoom) ? Zoom : 1, 1, MaxZoom(imageWidth, imageHeight, viewWidth, viewHeight));
        var scale = FitScale(imageWidth, imageHeight, viewWidth, viewHeight) * zoom;
        var halfX = viewWidth / (2 * scale * imageWidth);
        var halfY = viewHeight / (2 * scale * imageHeight);
        var cx = halfX >= 0.5 ? 0.5 : Math.Clamp(double.IsFinite(CenterX) ? CenterX : 0.5, halfX, 1 - halfX);
        var cy = halfY >= 0.5 ? 0.5 : Math.Clamp(double.IsFinite(CenterY) ? CenterY : 0.5, halfY, 1 - halfY);
        var clamped = new ViewTransform(zoom, cx, cy);
        return clamped == this ? this : clamped;
    }

    /// <summary>Where the picture goes in a view of this size (after clamping).</summary>
    public ViewGeometry Layout(double imageWidth, double imageHeight, double viewWidth, double viewHeight)
    {
        if (!Valid(imageWidth, imageHeight, viewWidth, viewHeight))
        {
            return new ViewGeometry(1, 0, 0, default, default);
        }

        var t = Clamp(imageWidth, imageHeight, viewWidth, viewHeight);
        var scale = FitScale(imageWidth, imageHeight, viewWidth, viewHeight) * t.Zoom;
        var originX = (t.CenterX * imageWidth) - (viewWidth / (2 * scale));
        var originY = (t.CenterY * imageHeight) - (viewHeight / (2 * scale));
        var sx0 = Math.Max(0, originX);
        var sy0 = Math.Max(0, originY);
        var sx1 = Math.Min(imageWidth, originX + (viewWidth / scale));
        var sy1 = Math.Min(imageHeight, originY + (viewHeight / scale));
        var source = new ViewRect(sx0, sy0, Math.Max(0, sx1 - sx0), Math.Max(0, sy1 - sy0));
        var destination = new ViewRect((sx0 - originX) * scale, (sy0 - originY) * scale, source.Width * scale, source.Height * scale);
        return new ViewGeometry(scale, originX, originY, source, destination);
    }

    /// <summary>Zooms by <paramref name="factor"/>, keeping the picture point under (<paramref name="viewX"/>, <paramref name="viewY"/>) where it is.</summary>
    public ViewTransform ZoomAt(double factor, double viewX, double viewY, double imageWidth, double imageHeight, double viewWidth, double viewHeight)
    {
        if (!Valid(imageWidth, imageHeight, viewWidth, viewHeight) || !(factor > 0))
        {
            return this;
        }

        var before = Layout(imageWidth, imageHeight, viewWidth, viewHeight);
        var (px, py) = before.ViewToImage(viewX, viewY);
        var current = Clamp(imageWidth, imageHeight, viewWidth, viewHeight);
        var zoom = Math.Clamp(current.Zoom * factor, 1, MaxZoom(imageWidth, imageHeight, viewWidth, viewHeight));
        var scale = FitScale(imageWidth, imageHeight, viewWidth, viewHeight) * zoom;
        var originX = px - (viewX / scale);
        var originY = py - (viewY / scale);
        var cx = (originX + (viewWidth / (2 * scale))) / imageWidth;
        var cy = (originY + (viewHeight / (2 * scale))) / imageHeight;
        return new ViewTransform(zoom, cx, cy).Clamp(imageWidth, imageHeight, viewWidth, viewHeight);
    }

    /// <summary>Zooms by <paramref name="factor"/> about the view's centre (the + and − buttons).</summary>
    public ViewTransform ZoomBy(double factor, double imageWidth, double imageHeight, double viewWidth, double viewHeight) =>
        ZoomAt(factor, viewWidth / 2, viewHeight / 2, imageWidth, imageHeight, viewWidth, viewHeight);

    /// <summary>Moves the picture with the mouse: a drag of (dx, dy) view units moves it that far.</summary>
    public ViewTransform PanBy(double dx, double dy, double imageWidth, double imageHeight, double viewWidth, double viewHeight)
    {
        if (!Valid(imageWidth, imageHeight, viewWidth, viewHeight))
        {
            return this;
        }

        var t = Clamp(imageWidth, imageHeight, viewWidth, viewHeight);
        var scale = FitScale(imageWidth, imageHeight, viewWidth, viewHeight) * t.Zoom;
        return (t with { CenterX = t.CenterX - (dx / scale / imageWidth), CenterY = t.CenterY - (dy / scale / imageHeight) })
            .Clamp(imageWidth, imageHeight, viewWidth, viewHeight);
    }

    /// <summary>The same zoom, centred on the middle of the picture.</summary>
    public ViewTransform Recentre() => this with { CenterX = 0.5, CenterY = 0.5 };

    /// <summary>One camera pixel per view unit (1:1), keeping the centre.</summary>
    public ViewTransform ActualPixels(double imageWidth, double imageHeight, double viewWidth, double viewHeight) =>
        !Valid(imageWidth, imageHeight, viewWidth, viewHeight)
            ? this
            : (this with { Zoom = 1 / FitScale(imageWidth, imageHeight, viewWidth, viewHeight) }).Clamp(imageWidth, imageHeight, viewWidth, viewHeight);

    private static bool Valid(double iw, double ih, double vw, double vh) => iw > 0 && ih > 0 && vw > 0 && vh > 0;
}
