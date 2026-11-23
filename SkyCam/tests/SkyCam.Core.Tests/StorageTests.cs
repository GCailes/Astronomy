using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using SkyCam.Core.Storage;

namespace SkyCam.Core.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SkyCamTests", Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 14, 2, 15, 30, TimeSpan.Zero));

    public StorageTests() => _time.SetLocalTimeZone(TimeZoneInfo.Utc);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData(ProductKind.Events, "events")]
    [InlineData(ProductKind.Stacks, "stacks")]
    [InlineData(ProductKind.Continuous, "continuous")]
    [InlineData(ProductKind.Logs, "logs")]
    public void Folder_layout_is_year_then_night_date_then_product(ProductKind kind, string folder)
    {
        var layout = new RecordingLayout(_root, _time);

        // 02:15 on the 14th belongs to the night that started on the evening of the 13th.
        Assert.Equal(Path.Combine(_root, "2026", "2026-12-13", folder), layout.GetFolder(kind));
    }

    [Fact]
    public void Night_date_rolls_over_at_the_configured_local_hour()
    {
        var layout = new RecordingLayout(_root, _time);
        Assert.Equal(new DateOnly(2026, 12, 13), layout.GetNightDate(new DateTimeOffset(2026, 12, 14, 11, 59, 59, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2026, 12, 14), layout.GetNightDate(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2026, 12, 14), layout.GetNightDate(new DateTimeOffset(2026, 12, 14, 23, 0, 0, TimeSpan.Zero)));

        var calendar = new RecordingLayout(_root, _time, nightRolloverHour: 0);
        Assert.Equal(new DateOnly(2026, 12, 14), calendar.GetCurrentNightDate());
    }

    [Fact]
    public void Night_date_uses_the_time_providers_local_time_zone()
    {
        // 23:30 UTC on 31 Dec is 00:30 on 1 Jan in UTC+1; with calendar dates that lands in the new year's folder.
        _time.SetUtcNow(new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero));
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC+1", TimeSpan.FromHours(1), "UTC+1", "UTC+1"));
        var layout = new RecordingLayout(_root, _time, nightRolloverHour: 0);

        Assert.Equal(Path.Combine(_root, "2027", "2027-01-01", "logs"), layout.GetFolder(ProductKind.Logs));
    }

    [Fact]
    public void EnsureFolder_creates_the_directory()
    {
        var layout = new RecordingLayout(_root, _time);
        var folder = layout.EnsureFolder(ProductKind.Events);
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public async Task Sidecar_round_trips_through_json()
    {
        var layout = new RecordingLayout(_root, _time);
        var product = Path.Combine(layout.EnsureFolder(ProductKind.Events), "meteor_021530.mp4");
        var writer = new SidecarWriter(_time, new SoftwareInfo("SkyCam.Tests", "1.2.3+abc"));
        var camera = new CameraSettings
        {
            Width = 3840,
            Height = 2160,
            FramesPerSecond = 1,
            FourCC = "MJPG",
            AutoExposure = false,
            Exposure = -1,
            Gain = 64,
            Backend = "DSHOW",
        };
        var metadata = writer.Create(
            product,
            new SourceInfo("Webcam 0 (DSHOW)", "webcam", "device 0"),
            camera,
            [DetectorInfo.Create("meteor", new MeteorParams(4.5, 3, "streak"))],
            ProductKind.Events) with
        {
            FirstFrameUtc = _time.GetUtcNow().AddSeconds(-3),
            LastFrameUtc = _time.GetUtcNow().AddSeconds(3),
            FrameCount = 7,
        };

        var path = await SidecarWriter.WriteAsync(product, metadata);
        Assert.Equal(product + ".json", path);
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));

        var read = await SidecarWriter.ReadAsync(path);

        Assert.Equal(SidecarMetadata.CurrentSchemaVersion, read.SchemaVersion);
        Assert.Equal(_time.GetUtcNow(), read.CreatedUtc);
        Assert.Equal("meteor_021530.mp4", read.Product);
        Assert.Equal(ProductKind.Events, read.Kind);
        Assert.Equal(metadata.Source, read.Source);
        Assert.Equal(camera, read.Camera);
        Assert.Equal(metadata.Software, read.Software);
        Assert.Equal(metadata.FirstFrameUtc, read.FirstFrameUtc);
        Assert.Equal(metadata.LastFrameUtc, read.LastFrameUtc);
        Assert.Equal(7, read.FrameCount);
        var detector = Assert.Single(read.Detectors);
        Assert.Equal("meteor", detector.Name);
        Assert.Equal(new MeteorParams(4.5, 3, "streak"), detector.GetParameters<MeteorParams>());
    }

    [Fact]
    public async Task Sidecar_json_is_readable_camel_case_with_string_enums()
    {
        var product = Path.Combine(_root, "stack.png");
        var writer = new SidecarWriter(_time, new SoftwareInfo("SkyCam", "0.1.0"));
        var metadata = writer.Create(product, new SourceInfo("Replay", "replay"), null, kind: ProductKind.Stacks);

        var path = await SidecarWriter.WriteAsync(product, metadata);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var root = doc.RootElement;

        Assert.Equal("stacks", root.GetProperty("kind").GetString());
        Assert.Equal("2026-12-14T02:15:30+00:00", root.GetProperty("createdUtc").GetString());
        Assert.Equal("replay", root.GetProperty("source").GetProperty("kind").GetString());
        Assert.False(root.TryGetProperty("camera", out _));
    }

    [Fact]
    public void SoftwareInfo_reads_the_assembly_version()
    {
        var info = SoftwareInfo.FromAssembly(typeof(Frame).Assembly);
        Assert.Equal("SkyCam.Core", info.Name);
        Assert.False(string.IsNullOrWhiteSpace(info.Version));
    }

    private sealed record MeteorParams(double SigmaThreshold, int MinFrames, string Mode);
}
