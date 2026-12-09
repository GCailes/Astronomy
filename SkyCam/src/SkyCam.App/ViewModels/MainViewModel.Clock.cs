using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SkyCam.App.ViewModels;

/// <summary>The seven-segment clock in the top bar (the same clock as ScopeCam's toolbar).</summary>
public sealed partial class MainViewModel
{
    /// <summary>The clock shows UTC (else local time).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClockLabel))]
    public partial bool ClockUtc { get; set; }

    /// <summary>HH:mm:ss in local time or UTC.</summary>
    [ObservableProperty]
    public partial string ClockText { get; private set; } = string.Empty;

    public string ClockLabel => ClockUtc ? "UTC" : "LOCAL";

    partial void OnClockUtcChanged(bool value)
    {
        SaveLiveSettings();
        UpdateClock(_time.GetUtcNow());
    }

    /// <summary>Called a few times a second by the window; the text changes once a second.</summary>
    public void UpdateClock(DateTimeOffset now)
    {
        var shown = ClockUtc ? now.ToUniversalTime() : now.ToLocalTime();
        var text = shown.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        if (text != ClockText && text.EndsWith(":00", StringComparison.Ordinal))
        {
            // Once a minute: the schedule line says when recording starts or stops.
            OnPropertyChanged(nameof(ScheduleSummary));
        }

        ClockText = text;
    }

    /// <summary>Click on the clock: UTC or local time.</summary>
    [RelayCommand]
    private void ToggleClock() => ClockUtc = !ClockUtc;
}
