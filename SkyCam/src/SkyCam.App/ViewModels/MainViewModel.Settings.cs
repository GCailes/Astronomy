using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using SkyCam.App.Services;
using SkyCam.Core.Recording;

namespace SkyCam.App.ViewModels;

/// <summary>
/// The recording schedule (record only while the Sun is down, as the separate Recorder app could) and the settings
/// Live view remembers between runs (<see cref="LiveSettings"/>).
/// </summary>
public sealed partial class MainViewModel
{
    private ILiveSettingsStore _liveStore = new NoLiveSettingsStore();
    private bool _liveSavingSuppressed = true;

    /// <summary>Record only while the Sun is below <see cref="SunAltitude"/> at the site (else whenever the camera runs).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScheduleSummary))]
    public partial bool RecordOnSchedule { get; set; }

    /// <summary>Site latitude, degrees north.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScheduleSummary))]
    public partial double SiteLatitude { get; set; } = 52.5;

    /// <summary>Site longitude, degrees east (west is negative).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScheduleSummary))]
    public partial double SiteLongitude { get; set; } = -1.5;

    /// <summary>The Sun's altitude below which recording runs: −12° is nautical dusk to dawn, −18° full darkness.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScheduleSummary))]
    public partial double SunAltitude { get; set; } = -12;

    /// <summary>E.g. "Records tonight from 17:02 (local)", or why the site is not valid.</summary>
    public string ScheduleSummary
    {
        get
        {
            if (!RecordOnSchedule)
            {
                return "Records whenever the camera runs.";
            }

            if (TryBuildSchedule(out var schedule, out var error) is false)
            {
                return error;
            }

            var now = _time.GetUtcNow();
            var change = schedule.NextChange(now);
            var when = change is { } c ? c.ToLocalTime().ToString("ddd HH:mm", CultureInfo.CurrentCulture) : null;
            return schedule.IsActive(now)
                ? when is null ? "Dark now: recording." : $"Dark now: recording until {when}."
                : when is null ? "Not dark enough here at this time of year." : $"Waiting for dark: recording starts {when}.";
        }
    }

    /// <summary>Uses the saved settings; called once by the constructor.</summary>
    private void LoadLiveSettings(ILiveSettingsStore? store)
    {
        _liveStore = store ?? new NoLiveSettingsStore();
        var s = _liveStore.Load();
        if (!string.IsNullOrWhiteSpace(s.RecordRoot))
        {
            RecordRoot = s.RecordRoot;
        }

        RecordFps = s.RecordFps;
        RecordMinFreeGb = s.MinFreeGb;
        RecordOnSchedule = s.Schedule;
        SiteLatitude = s.Latitude;
        SiteLongitude = s.Longitude;
        SunAltitude = s.SunAltitude;
        ClockUtc = s.ClockUtc;
        _liveSavingSuppressed = false;
    }

    /// <summary>Changes made for this run only (command-line options) are not saved.</summary>
    private void WithoutSavingLive(Action change)
    {
        var was = _liveSavingSuppressed;
        _liveSavingSuppressed = true;
        try
        {
            change();
        }
        finally
        {
            _liveSavingSuppressed = was;
        }
    }

    private void SaveLiveSettings()
    {
        if (_liveSavingSuppressed)
        {
            return;
        }

        _liveStore.Save(new LiveSettings
        {
            RecordRoot = RecordRoot,
            RecordFps = RecordFps,
            MinFreeGb = RecordMinFreeGb,
            Schedule = RecordOnSchedule,
            Latitude = SiteLatitude,
            Longitude = SiteLongitude,
            SunAltitude = SunAltitude,
            ClockUtc = ClockUtc,
        });
    }

    partial void OnRecordRootChanged(string value) => SaveLiveSettings();

    partial void OnRecordFpsChanged(double value) => SaveLiveSettings();

    partial void OnRecordMinFreeGbChanged(double value) => SaveLiveSettings();

    partial void OnRecordOnScheduleChanged(bool value) => SaveLiveSettings();

    partial void OnSiteLatitudeChanged(double value) => SaveLiveSettings();

    partial void OnSiteLongitudeChanged(double value) => SaveLiveSettings();

    partial void OnSunAltitudeChanged(double value) => SaveLiveSettings();

    /// <summary>The schedule for a new recording, or an error for a site out of range.</summary>
    private bool TryBuildSchedule(out IRecordingSchedule schedule, out string error)
    {
        error = string.Empty;
        schedule = AlwaysRecordSchedule.Instance;
        if (!RecordOnSchedule)
        {
            return true;
        }

        if (SiteLatitude is < -90 or > 90 || SiteLongitude is < -180 or > 180 || !double.IsFinite(SunAltitude))
        {
            error = "The site is not valid: latitude −90 to 90, longitude −180 to 180 (east positive).";
            return false;
        }

        schedule = new SunBelowSchedule(SiteLatitude, SiteLongitude, SunAltitude);
        return true;
    }
}
