using CommunityToolkit.Mvvm.ComponentModel;
using SkyCam.Core;
using SkyCam.Core.Devices;

namespace SkyCam.App.ViewModels;

/// <summary>
/// One entry in the camera drop-down: a connected camera, or the remembered one shown as "not connected"
/// (so the app never quietly switches to another camera).
/// </summary>
public sealed partial class CameraChoice : ObservableObject
{
    private CameraChoice(CameraDevice? device, CameraSelection selection)
    {
        Device = device;
        Selection = selection;
        Title = device?.DisplayName ?? selection.Describe();
        Details = device is null ? "not connected" : string.Empty;
        ToolTip = device is null
            ? $"{selection.Describe()} is not connected. Plug it in (the list refreshes by itself) or pick another camera."
            : string.Join(Environment.NewLine, new[] { device.DisplayName, device.UsbId, device.DevicePath }.Where(s => !string.IsNullOrEmpty(s)));
    }

    public CameraDevice? Device { get; }

    /// <summary>What to remember: id, display name and index.</summary>
    public CameraSelection Selection { get; }

    public bool IsConnected => Device is not null;

    /// <summary>The camera's (unique) name.</summary>
    public string Title { get; }

    /// <summary>E.g. <c>4K MJPEG (index 1)</c>, <c>4K MJPEG (MSMF index 1)</c> or <c>not connected</c>.</summary>
    [ObservableProperty]
    public partial string Details { get; private set; }

    public string ToolTip { get; }

    public static CameraChoice Connected(CameraDevice device, CaptureBackend backend)
    {
        ArgumentNullException.ThrowIfNull(device);
        var choice = new CameraChoice(device, CameraSelection.From(device));
        choice.ShowIndexFor(backend);
        return choice;
    }

    public static CameraChoice Missing(CameraSelection selection) => new(null, selection);

    /// <summary>Shows the index the chosen backend will open (DirectShow and MSMF can number cameras differently).</summary>
    public void ShowIndexFor(CaptureBackend backend)
    {
        if (Device is { } d)
        {
            Details = d.CapabilityHint is { } hint ? $"{hint} ({d.IndexText(backend)})" : $"({d.IndexText(backend)})";
        }
    }

    public override string ToString() => $"{Title} — {Details}";
}
