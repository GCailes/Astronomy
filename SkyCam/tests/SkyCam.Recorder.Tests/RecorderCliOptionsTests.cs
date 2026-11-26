using SkyCam.Recorder;

namespace SkyCam.Recorder.Tests;

public class RecorderCliOptionsTests
{
    [Theory]
    [InlineData("--list")]
    [InlineData("--list-devices")]
    [InlineData("--LIST-DEVICES")]
    public void List_devices_has_two_spellings(string arg) =>
        Assert.True(RecorderCliOptions.Parse([arg]).List);

    [Fact]
    public void Device_number_is_an_index()
    {
        var o = RecorderCliOptions.Parse(["--device", "1"]);
        Assert.Equal(1, o.DeviceIndex);
        Assert.Null(o.DeviceName);
        Assert.Equal("1", o.DeviceSpec);
    }

    [Theory]
    [InlineData("HD USB CAMERA")]
    [InlineData("HD USB CAMERA #2")]
    [InlineData("usb2.0")]
    [InlineData("-1")]
    public void Device_text_is_a_name(string name)
    {
        var o = RecorderCliOptions.Parse(["--device", name]);
        Assert.Null(o.DeviceIndex);
        Assert.Equal(name, o.DeviceName);
        Assert.Equal(name, o.DeviceSpec);
    }

    [Fact]
    public void Later_device_wins()
    {
        var o = RecorderCliOptions.Parse(["--device", "HD USB CAMERA", "--device", "0"]);
        Assert.Equal("0", o.DeviceSpec);
        Assert.Null(o.DeviceName);
    }

    [Fact]
    public void No_device_means_the_default_camera() =>
        Assert.Null(RecorderCliOptions.Parse([]).DeviceSpec);

    [Fact]
    public void Device_needs_a_value() =>
        Assert.Throws<ArgumentException>(() => RecorderCliOptions.Parse(["--device"]));

    [Fact]
    public void Usage_mentions_list_devices() =>
        Assert.Contains("--list-devices", RecorderCliOptions.Usage, StringComparison.Ordinal);
}
