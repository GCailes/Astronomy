using System.IO;
using System.Windows.Media;
using OpenCvSharp;
using SkyCam.App.Services;
using SkyCam.App.ViewModels;
using SkyCam.Core;
using SkyCam.Core.Devices;
using SkyCam.Core.Recording;
using SkyCam.Core.Sources;
using SkyCam.Presentation;

namespace SkyCam.App.Tests;

/// <summary>What Live view remembers between runs (recording folder, rates, schedule, clock).</summary>
public sealed class LiveSettingsTests
{
    [Fact]
    public void Settings_round_trip_through_the_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"skycam-live-{Guid.NewGuid():N}.json");
        try
        {
            var store = new LiveSettingsStore(path);
            var saved = new LiveSettings
            {
                RecordRoot = @"D:\Sky",
                RecordFps = 2,
                MinFreeGb = 50,
                Schedule = true,
                Latitude = 51.5,
                Longitude = -0.1,
                SunAltitude = -18,
                ClockUtc = true,
            };

            store.Save(saved);

            Assert.Equal(saved, store.Load());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_missing_or_broken_file_gives_the_defaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"skycam-live-{Guid.NewGuid():N}.json");
        Assert.Equal(new LiveSettings(), new LiveSettingsStore(path).Load());
        File.WriteAllText(path, "{ not json");
        try
        {
            Assert.Equal(new LiveSettings(), new LiveSettingsStore(path).Load());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Changes_are_saved_and_used_next_time()
    {
        var store = new MemoryLiveStore();
        var vm = NewViewModel(store);

        vm.RecordOnSchedule = true;
        vm.SiteLatitude = 40;
        vm.RecordFps = 1;
        vm.ToggleClockCommand.Execute(null);

        var next = NewViewModel(store);
        Assert.True(next.RecordOnSchedule);
        Assert.Equal(40, next.SiteLatitude);
        Assert.Equal(1, next.RecordFps);
        Assert.True(next.ClockUtc);
        Assert.Equal("UTC", next.ClockLabel);
    }

    [Fact]
    public void Command_line_choices_are_for_that_run_only()
    {
        var store = new MemoryLiveStore();
        store.Save(new LiveSettings { RecordFps = 3, Schedule = false });
        var vm = NewViewModel(store);

        vm.ApplyStartupOptions(new AppOptions { RecordFps = 1, Schedule = true, Latitude = 10, Quiet = true });

        Assert.Equal(1, vm.RecordFps);
        Assert.True(vm.RecordOnSchedule);
        Assert.True(vm.IsQuietView);
        Assert.Equal(3, store.Current.RecordFps);
        Assert.False(store.Current.Schedule);
    }

    [Fact]
    public void The_clock_shows_local_time_or_utc()
    {
        var vm = NewViewModel(new MemoryLiveStore());
        var now = new DateTimeOffset(2026, 12, 9, 21, 4, 5, TimeSpan.FromHours(2));

        vm.UpdateClock(now);
        Assert.Equal(now.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), vm.ClockText);

        vm.ClockUtc = true;
        vm.UpdateClock(now);
        Assert.Equal("19:04:05", vm.ClockText);
    }

    private static MainViewModel NewViewModel(ILiveSettingsStore store) =>
        new(new Nothing(), new Nothing(), new Nothing(), TimeProvider.System, new Nothing(), new Nothing(), new Nothing(), store);

    private sealed class MemoryLiveStore : ILiveSettingsStore
    {
        public LiveSettings Current { get; private set; } = new();

        public LiveSettings Load() => Current;

        public void Save(LiveSettings settings) => Current = settings;
    }

    private sealed class Nothing : IFrameSourceFactory, IRecorderFactory, IFileDialogService, IFramePreviewRenderer, ICameraDeviceEnumerator, ICameraSelectionStore
    {
        public IFrameSource Create(SourceRequest request) => throw new NotSupportedException();

        public IFrameRecorder Create(RecorderOptions options) => throw new NotSupportedException();

        public string? PickFile(string title, string filter) => null;

        public string? PickFolder(string title) => null;

        public Mat Prepare(Mat image) => new();

        public ImageSource Render(Mat prepared) => null!;

        public IReadOnlyList<CameraDevice> List() => [];

        public CameraPreferences Load() => CameraPreferences.Empty;

        public void Save(CameraPreferences preferences)
        {
        }
    }
}
