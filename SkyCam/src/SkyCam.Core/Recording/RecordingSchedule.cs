using System.Globalization;
using SkyCam.Core.Astronomy;

namespace SkyCam.Core.Recording;

/// <summary>When the recorder should keep frames.</summary>
public interface IRecordingSchedule
{
    /// <summary>A short description for logs and sidecars.</summary>
    string Description { get; }

    bool IsActive(DateTimeOffset utc);

    /// <summary>The next time <see cref="IsActive"/> changes after <paramref name="utc"/>, if known.</summary>
    DateTimeOffset? NextChange(DateTimeOffset utc);
}

/// <summary>Records all the time.</summary>
public sealed class AlwaysRecordSchedule : IRecordingSchedule
{
    public static AlwaysRecordSchedule Instance { get; } = new();

    public string Description => "always";

    public bool IsActive(DateTimeOffset utc) => true;

    public DateTimeOffset? NextChange(DateTimeOffset utc) => null;
}

/// <summary>
/// Records while the Sun is below <see cref="SunAltitudeDeg"/> (default −12°: from nautical dusk to nautical
/// dawn) at the given site. East longitudes are positive.
/// </summary>
public sealed class SunBelowSchedule : IRecordingSchedule
{
    public SunBelowSchedule(double latitudeDeg, double longitudeDeg, double sunAltitudeDeg = SunPosition.NauticalTwilightDeg)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(latitudeDeg, -90);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(latitudeDeg, 90);
        ArgumentOutOfRangeException.ThrowIfLessThan(longitudeDeg, -180);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(longitudeDeg, 180);
        LatitudeDeg = latitudeDeg;
        LongitudeDeg = longitudeDeg;
        SunAltitudeDeg = sunAltitudeDeg;
    }

    public double LatitudeDeg { get; }

    public double LongitudeDeg { get; }

    public double SunAltitudeDeg { get; }

    public string Description => string.Create(
        CultureInfo.InvariantCulture,
        $"Sun below {SunAltitudeDeg:0.#}° at {LatitudeDeg:0.####}, {LongitudeDeg:0.####}");

    public bool IsActive(DateTimeOffset utc) => SunPosition.AltitudeDeg(utc, LatitudeDeg, LongitudeDeg) < SunAltitudeDeg;

    /// <summary>The next dusk (if now inactive) or dawn (if now active), within 36 hours.</summary>
    public DateTimeOffset? NextChange(DateTimeOffset utc) =>
        SunPosition.NextCrossing(utc, LatitudeDeg, LongitudeDeg, SunAltitudeDeg, setting: !IsActive(utc));
}
