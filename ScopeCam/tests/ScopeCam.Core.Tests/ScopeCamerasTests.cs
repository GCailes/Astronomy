using ScopeCam.Core;

namespace ScopeCam.Core.Tests;

public class ScopeCamerasTests
{
    [Theory]
    [InlineData(ViewLayout.SideBySide, ScopeCamera.Finder, ViewLayout.Finder)]
    [InlineData(ViewLayout.SideBySide, ScopeCamera.Eyepiece, ViewLayout.Eyepiece)]
    [InlineData(ViewLayout.Finder, ScopeCamera.Finder, ViewLayout.SideBySide)]
    [InlineData(ViewLayout.Eyepiece, ScopeCamera.Eyepiece, ViewLayout.SideBySide)]
    [InlineData(ViewLayout.Finder, ScopeCamera.Eyepiece, ViewLayout.Eyepiece)]
    public void Double_click_toggles_between_alone_and_side_by_side(ViewLayout current, ScopeCamera clicked, ViewLayout expected) =>
        Assert.Equal(expected, ScopeCameras.ToggleAlone(current, clicked));

    [Fact]
    public void Layout_shows_the_right_cameras()
    {
        Assert.True(ViewLayout.SideBySide.Shows(ScopeCamera.Finder));
        Assert.True(ViewLayout.SideBySide.Shows(ScopeCamera.Eyepiece));
        Assert.True(ViewLayout.Finder.Shows(ScopeCamera.Finder));
        Assert.False(ViewLayout.Finder.Shows(ScopeCamera.Eyepiece));
        Assert.False(ViewLayout.Eyepiece.Shows(ScopeCamera.Finder));
    }

    [Fact]
    public void Each_camera_records_into_its_own_folder()
    {
        var root = Path.Combine("D:", "Scope");
        Assert.Equal(Path.Combine(root, "Finder"), ScopeRecording.RootFor(root, ScopeCamera.Finder));
        Assert.Equal(Path.Combine(root, "Eyepiece"), ScopeRecording.RootFor($"\"{root}\" ", ScopeCamera.Eyepiece));
    }

    [Fact]
    public void Exposure_steps_run_longest_first_with_times()
    {
        var steps = ExposureSteps.Build(new SkyCam.Core.ValueRange(-3, 0, 1), usbId: null);
        Assert.Equal([0, -1, -2, -3], steps.Select(s => s.Value));
        Assert.StartsWith("1 s", steps[0].Label, StringComparison.Ordinal);
        Assert.StartsWith("1/8 s", steps[3].Label, StringComparison.Ordinal);
    }
}
