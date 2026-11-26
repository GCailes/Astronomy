using SkyCam.Core;
using SkyCam.Tools.CameraProbe.Devices;
using SkyCam.Tools.CameraProbe.Model;
using SkyCam.Tools.CameraProbe.Probing;
using SkyCam.Tools.CameraProbe.Reporting;

namespace SkyCam.Tools.CameraProbe.Tests;

public class ReportJsonTests
{
    [Fact]
    public void A_report_round_trips_through_json()
    {
        var report = SampleReport();

        var json = ReportJson.Serialize(report);
        var back = ReportJson.Deserialize(json);

        Assert.Equal(report.Device, back.Device);
        Assert.Equal(report.AdvertisedFormats, back.AdvertisedFormats);
        Assert.Equal(report.DriverControls, back.DriverControls);
        var b = Assert.Single(back.Backends);
        Assert.Equal("DSHOW", b.Backend);
        Assert.Equal(report.Backends[0].Modes[0].Timing, b.Modes[0].Timing);
        Assert.Equal("works", b.Controls[0].Verdict);
        Assert.Equal(["mean", "diff"], b.Controls[0].Trials[0].Changed);
        Assert.Equal("Log2Seconds", b.ExposureSweep!.Analysis!.Units);
        Assert.True(b.Passthrough!.Works);
        Assert.Equal(report.Backends[0].Passthrough!.FrameSizes, b.Passthrough.FrameSizes);
    }

    [Fact]
    public void Json_uses_camel_case_and_omits_nulls()
    {
        var json = ReportJson.Serialize(SampleReport());

        Assert.Contains("\"advertisedFormats\"", json, StringComparison.Ordinal);
        Assert.Contains("\"measuredFps\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"error\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Nan_values_survive_serialisation()
    {
        var report = SampleReport() with
        {
            Backends = [new BackendReport { Backend = "MSMF", Controls = [new ControlResult { Name = "X", Trials = [new ControlTrial { Requested = double.NaN }] }] }],
        };

        var back = ReportJson.Deserialize(ReportJson.Serialize(report));

        Assert.True(double.IsNaN(back.Backends[0].Controls[0].Trials[0].Requested));
    }

    [Fact]
    public void The_summary_mentions_the_key_results()
    {
        var md = SummaryWriter.Write(SampleReport());

        Assert.Contains("# Camera capabilities: HD USB CAMERA", md, StringComparison.Ordinal);
        Assert.Contains("| 3840×2160 MJPG | 21.7 |", md, StringComparison.Ordinal);
        Assert.Contains("MJPEG passthrough: **works** via CONVERT_RGB=0", md, StringComparison.Ordinal);
        Assert.Contains("units **Log2Seconds**", md, StringComparison.Ordinal);
        Assert.Contains("| Exposure | works | yes |", md, StringComparison.Ordinal);
        Assert.Contains("All driver controls were restored", md, StringComparison.Ordinal);
    }

    internal static CapabilitiesReport SampleReport() => new()
    {
        ToolVersion = "0.1.0",
        OpenCvVersion = "5.1.0",
        StartedUtc = new DateTimeOffset(2026, 11, 26, 8, 0, 0, TimeSpan.Zero),
        Device = new DeviceInfo { Name = "HD USB CAMERA", DevicePath = @"\\?\usb#vid_32e4&pid_0317", DShowIndex = 1, MsmfIndex = 1 },
        AdvertisedFormats = [new DirectShowFormat(3840, 2160, "MJPG", 30, 1), new DirectShowFormat(3840, 2160, "YUY2", 1, 1)],
        DriverControls = [new DirectShowControl("IAMCameraControl", "Exposure", 4, -13, 0, 1, -6, true, true, -6, true)],
        Backends =
        [
            new BackendReport
            {
                Backend = "DSHOW",
                DeviceIndex = 1,
                Opened = true,
                Modes =
                [
                    new ModeResult
                    {
                        RequestedWidth = 3840, RequestedHeight = 2160, RequestedFourCC = "MJPG", Accepted = true,
                        ActualWidth = 3840, ActualHeight = 2160, ActualFourCC = "MJPG",
                        Timing = IntervalStats.FromArrivals([0, 0.046, 0.092, 0.138], 0),
                    },
                ],
                Passthrough = new PassthroughResult { Works = true, Method = "CONVERT_RGB=0", FrameSizes = [new MjpegSize(3840, 2160, 10, 500_000, 480_000, 520_000, 21.7)] },
                Controls =
                [
                    new ControlResult
                    {
                        Name = "Exposure", PropertyId = 15, Initial = -6, ReadBackFollows = true, ImageChanges = true, Verdict = "works",
                        Trials = [new ControlTrial { Requested = -10, ReadBack = -10, Changed = ["mean", "diff"] }],
                    },
                ],
                ExposureSweep = new ExposureSweepResult
                {
                    Width = 3840, Height = 2160, FourCC = "MJPG", Gain = 100,
                    Analysis = new ExposureAnalysisResult { Units = "Log2Seconds", MaxAcceptedValue = 0, MaxExposureSeconds = 1 },
                },
            },
        ],
    };
}

public class ProbeOptionsTests
{
    [Fact]
    public void Defaults_probe_both_backends()
    {
        var o = ProbeOptions.Parse([]);

        Assert.Equal(ProbeCommand.Probe, o.Command);
        Assert.Equal([CaptureBackend.DShow, CaptureBackend.Msmf], o.Backends);
        Assert.Null(o.Device);
        Assert.False(o.Quick);
    }

    [Fact]
    public void Parses_all_options()
    {
        var o = ProbeOptions.Parse(["--device", "1", "--backend", "msmf", "--out", "x.json", "--samples", "s", "--quick", "--skip-modes", "--skip-controls", "--skip-exposure", "--scene", "desk"]);

        Assert.Equal(1, o.DeviceIndex);
        Assert.Equal([CaptureBackend.Msmf], o.Backends);
        Assert.Equal("x.json", o.OutPath);
        Assert.Equal("s", o.SamplesDir);
        Assert.True(o.Quick && o.SkipModes && o.SkipControls && o.SkipExposure);
        Assert.Equal("desk", o.SceneNotes);
    }

    [Fact]
    public void A_device_name_is_not_an_index()
    {
        var o = ProbeOptions.Parse(["--device", "HD USB"]);

        Assert.Null(o.DeviceIndex);
        Assert.Equal("HD USB", o.Device);
    }

    [Theory]
    [InlineData("list", ProbeCommand.List)]
    [InlineData("--help", ProbeCommand.Help)]
    [InlineData("reanalyse", ProbeCommand.Reanalyse)]
    [InlineData("restore", ProbeCommand.Restore)]
    public void Commands(string arg, ProbeCommand expected) => Assert.Equal(expected, ProbeOptions.Parse([arg]).Command);

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--device")]
    public void Bad_arguments_throw(string arg) => Assert.Throws<ArgumentException>(() => ProbeOptions.Parse([arg]));

    [Fact]
    public void Bad_backend_throws() => Assert.Throws<ArgumentException>(() => ProbeOptions.Parse(["--backend", "v4l2"]));
}

public class DeviceMapTests
{
    private const string DShowPath = @"\\?\usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global";
    private const string MsmfPath = @"\\?\usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000#{e5323777-f976-4f5b-9b55-b94699c46e44}\global";

    [Fact]
    public void Instance_key_drops_the_prefix_and_interface_guid()
    {
        Assert.Equal("usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000", DeviceMap.InstanceKey(DShowPath));
        Assert.Equal(DeviceMap.InstanceKey(DShowPath), DeviceMap.InstanceKey(MsmfPath));
        Assert.Null(DeviceMap.InstanceKey(null));
    }

    [Fact]
    public void Matches_by_path_even_when_the_orders_differ()
    {
        var msmf = new (int, string, string?)[]
        {
            (0, "HD USB CAMERA", MsmfPath),
            (1, "USB2.0 HD UVC WebCam", @"\\?\usb#vid_13d3&pid_5497&mi_00#6&8eee0cc&0&0000#{e5323777-f976-4f5b-9b55-b94699c46e44}\global"),
        };

        Assert.Equal(0, DeviceMap.Match(DShowPath, "HD USB CAMERA", msmf));
    }

    [Fact]
    public void Falls_back_to_a_unique_name()
    {
        var msmf = new (int, string, string?)[] { (3, "HD USB CAMERA", null) };

        Assert.Equal(3, DeviceMap.Match(null, "hd usb camera", msmf));
        Assert.Null(DeviceMap.Match(null, "Other", msmf));
    }

    [Fact]
    public void Fourcc_comes_from_a_fourcc_subtype_guid()
    {
        // MEDIASUBTYPE_MJPG = 47504A4D-0000-0010-8000-00AA00389B71
        Assert.Equal("MJPG", DirectShowDevices.SubtypeToFourCC(new Guid("47504A4D-0000-0010-8000-00AA00389B71")));
        Assert.Equal("YUY2", DirectShowDevices.SubtypeToFourCC(new Guid("32595559-0000-0010-8000-00AA00389B71")));
    }
}
