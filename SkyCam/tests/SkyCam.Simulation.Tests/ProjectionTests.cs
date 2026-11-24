using SkyCam.Simulation.Astronomy;
using SkyCam.Simulation.Rendering;

namespace SkyCam.Simulation.Tests;

public class ProjectionTests
{
    private readonly FisheyeProjection _p = new(1920, 1080, new OpticsOptions());

    [Fact]
    public void Zenith_is_at_the_centre_and_north_is_up_east_is_left()
    {
        Assert.True(_p.TryProject(new Vec3(0, 0, 1), out var x, out var y));
        Assert.Equal(960, x, 6);
        Assert.Equal(540, y, 6);

        _p.TryProject(Vec3.FromAltAz(45, 0), out _, out var yNorth);
        Assert.True(yNorth < 540);
        _p.TryProject(Vec3.FromAltAz(45, 90), out var xEast, out _);
        Assert.True(xEast < 960);
    }

    [Fact]
    public void Equidistant_radius_is_proportional_to_zenith_angle()
    {
        _p.TryProject(Vec3.FromAltAz(45, 30), out var x1, out var y1);
        _p.TryProject(Vec3.FromAltAz(0, 30), out var x2, out var y2);
        var r1 = Math.Sqrt(Math.Pow(x1 - 960, 2) + Math.Pow(y1 - 540, 2));
        var r2 = Math.Sqrt(Math.Pow(x2 - 960, 2) + Math.Pow(y2 - 540, 2));
        Assert.Equal(2.0, r2 / r1, 6);
    }

    [Fact]
    public void Edge_of_field_is_at_the_image_circle()
    {
        Assert.True(_p.TryProject(Vec3.FromAltAz(5.01, 123), out var x, out var y));
        Assert.True(_p.IsInsideCircle(x, y));
        Assert.False(_p.TryProject(Vec3.FromAltAz(4.9, 123), out _, out _));
        Assert.Equal(5, _p.MinAltitudeDeg, 6);
    }

    [Theory]
    [InlineData(80, 10)]
    [InlineData(30, 200)]
    [InlineData(10, 300)]
    public void Unproject_inverts_project(double alt, double az)
    {
        var v = Vec3.FromAltAz(alt, az);
        _p.TryProject(v, out var x, out var y);
        var back = _p.Unproject(x, y);
        Assert.True(v.AngleTo(back) < 1e-9);
    }

    [Fact]
    public void Rotation_turns_the_image()
    {
        var rotated = new FisheyeProjection(1920, 1080, new OpticsOptions { RotationDeg = 90 });
        var v = Vec3.FromAltAz(40, 70);
        rotated.TryProject(v, out var x, out var y);
        Assert.True(v.AngleTo(rotated.Unproject(x, y)) < 1e-9);
        _p.TryProject(v, out var x0, out var y0);
        Assert.True(Math.Abs(x - x0) + Math.Abs(y - y0) > 50);
    }
}
