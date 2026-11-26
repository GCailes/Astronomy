using System.ComponentModel;
using System.Windows.Media;
using OpenCvSharp;

namespace SkyCam.Presentation;

/// <summary>
/// Shows images produced on worker threads without flooding the UI thread: at most one update is queued at a time,
/// and an image offered while one is queued replaces it (the newest wins; the replaced one is disposed). Suited to
/// scrubbing and fast playback, where only the latest image matters.
/// </summary>
/// <remarks>
/// <see cref="Present"/> may be called from any thread and takes ownership of the prepared image (8-bit, 1/3/4
/// channels, e.g. from <see cref="IFramePreviewRenderer.Prepare"/>). <see cref="Image"/>, property-change
/// notifications and <see cref="Presented"/> happen on the UI thread.
/// </remarks>
public sealed class ThrottledImagePresenter : INotifyPropertyChanged, IDisposable
{
    private readonly IFramePreviewRenderer _renderer;
    private readonly SynchronizationContext _ui;
    private readonly Lock _gate = new();
    private (Mat Image, object? Tag)? _pending;
    private bool _posted;
    private bool _disposed;
    private ImageSource? _image;

    public ThrottledImagePresenter(IFramePreviewRenderer renderer, SynchronizationContext ui)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(ui);
        _renderer = renderer;
        _ui = ui;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised on the UI thread after an image is shown, with the tag it was presented with.</summary>
    public event EventHandler<object?>? Presented;

    /// <summary>Raised on the UI thread when an image couldn't be shown.</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>The image on show (bind an <c>Image</c>'s <c>Source</c> to it).</summary>
    public ImageSource? Image
    {
        get => _image;
        private set
        {
            _image = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image)));
        }
    }

    /// <summary>Images replaced before they were shown.</summary>
    public long Superseded { get; private set; }

    /// <summary>Queues <paramref name="prepared"/> for display, taking ownership of it.</summary>
    public void Present(Mat prepared, object? tag = null)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        Mat? replaced = null;
        var post = false;
        lock (_gate)
        {
            if (_disposed)
            {
                replaced = prepared;
            }
            else
            {
                if (_pending is { } old)
                {
                    replaced = old.Image;
                    Superseded++;
                }

                _pending = (prepared, tag);
                if (!_posted)
                {
                    _posted = true;
                    post = true;
                }
            }
        }

        replaced?.Dispose();
        if (post)
        {
            _ui.Post(_ => ShowPending(), null);
        }
    }

    /// <summary>Clears the image (on the UI thread).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _pending?.Image.Dispose();
            _pending = null;
        }

        Image = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _pending?.Image.Dispose();
            _pending = null;
        }
    }

    private void ShowPending()
    {
        (Mat Image, object? Tag)? item;
        lock (_gate)
        {
            item = _pending;
            _pending = null;
            _posted = false;
        }

        if (item is not { } shown)
        {
            return;
        }

        try
        {
            Image = _renderer.Render(shown.Image);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException or OpenCVException)
        {
            Failed?.Invoke(this, ex);
            return;
        }
        finally
        {
            shown.Image.Dispose();
        }

        Presented?.Invoke(this, shown.Tag);
    }
}
