namespace ScopeCam.Core;

/// <summary>The two cameras on the telescope.</summary>
public enum ScopeCamera
{
    /// <summary>The camera on the finder scope: a wide view for finding and centring a target.</summary>
    Finder,

    /// <summary>The camera in the eyepiece holder (or prime focus): the close-up view.</summary>
    Eyepiece,
}

/// <summary>What the image area shows.</summary>
public enum ViewLayout
{
    /// <summary>Both cameras, side by side.</summary>
    SideBySide,

    /// <summary>Only the finder camera, filling the image area.</summary>
    Finder,

    /// <summary>Only the eyepiece camera, filling the image area.</summary>
    Eyepiece,
}

public static class ScopeCameras
{
    public static IReadOnlyList<ScopeCamera> All { get; } = [ScopeCamera.Finder, ScopeCamera.Eyepiece];

    /// <summary>"Finder" or "Eyepiece", as shown in the window.</summary>
    public static string DisplayName(ScopeCamera camera) => camera switch
    {
        ScopeCamera.Finder => "Finder",
        ScopeCamera.Eyepiece => "Eyepiece",
        _ => throw new ArgumentOutOfRangeException(nameof(camera)),
    };

    /// <summary>The sub-folder of the recordings folder that this camera's recordings go in.</summary>
    public static string FolderName(ScopeCamera camera) => DisplayName(camera);

    /// <summary>The other camera.</summary>
    public static ScopeCamera Other(ScopeCamera camera) =>
        camera == ScopeCamera.Finder ? ScopeCamera.Eyepiece : ScopeCamera.Finder;

    /// <summary>The layout that shows only <paramref name="camera"/>.</summary>
    public static ViewLayout Alone(ScopeCamera camera) =>
        camera == ScopeCamera.Finder ? ViewLayout.Finder : ViewLayout.Eyepiece;

    /// <summary>True when <paramref name="layout"/> shows <paramref name="camera"/>.</summary>
    public static bool Shows(this ViewLayout layout, ScopeCamera camera) =>
        layout == ViewLayout.SideBySide || layout == Alone(camera);

    /// <summary>
    /// The layout after double-clicking <paramref name="camera"/>'s picture: side by side becomes that camera
    /// alone, and a camera shown alone goes back to side by side.
    /// </summary>
    public static ViewLayout ToggleAlone(ViewLayout current, ScopeCamera camera) =>
        current == Alone(camera) ? ViewLayout.SideBySide : Alone(camera);
}
