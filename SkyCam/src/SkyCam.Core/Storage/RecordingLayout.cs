using System.Globalization;

namespace SkyCam.Core.Storage;

/// <summary>The product folders inside each night's folder (plan §8.6 item 7).</summary>
public enum ProductKind
{
    Events,
    Stacks,
    Continuous,
    Logs,
}

/// <summary>
/// Maps instants to the on-disk layout <c>Root\YYYY\YYYY-MM-DD\{events,stacks,continuous,logs}</c>.
/// </summary>
/// <remarks>
/// The date is the <b>night</b> date: the local date (in <see cref="TimeProvider.LocalTimeZone"/>) of the evening
/// the night started. Instants before <see cref="NightRolloverHour"/> local time belong to the previous date, so a
/// whole dusk-to-dawn session lands in one folder. Set the rollover hour to 0 for plain calendar dates.
/// The current time always comes from the injected <see cref="TimeProvider"/>, so replayed or simulated footage
/// can "be" 02:00 on a given night.
/// </remarks>
public sealed class RecordingLayout
{
    private readonly TimeProvider _time;

    public RecordingLayout(string root, TimeProvider time, int nightRolloverHour = 12)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfNegative(nightRolloverHour);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(nightRolloverHour, 23);
        Root = root;
        _time = time;
        NightRolloverHour = nightRolloverHour;
    }

    public string Root { get; }

    /// <summary>Local hour before which an instant belongs to the previous night. Default 12 (noon).</summary>
    public int NightRolloverHour { get; }

    public DateOnly GetNightDate(DateTimeOffset instant)
    {
        var local = TimeZoneInfo.ConvertTime(instant, _time.LocalTimeZone);
        var date = DateOnly.FromDateTime(local.DateTime);
        return local.Hour < NightRolloverHour ? date.AddDays(-1) : date;
    }

    public DateOnly GetCurrentNightDate() => GetNightDate(_time.GetUtcNow());

    /// <summary><c>Root\YYYY\YYYY-MM-DD</c> for the given night.</summary>
    public string GetNightFolder(DateOnly night) =>
        Path.Combine(
            Root,
            night.Year.ToString("D4", CultureInfo.InvariantCulture),
            night.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>The product folder for <paramref name="instant"/>, or for "now" when omitted.</summary>
    public string GetFolder(ProductKind kind, DateTimeOffset? instant = null) =>
        Path.Combine(GetNightFolder(GetNightDate(instant ?? _time.GetUtcNow())), FolderName(kind));

    /// <summary>As <see cref="GetFolder"/>, creating the folder if needed.</summary>
    public string EnsureFolder(ProductKind kind, DateTimeOffset? instant = null)
    {
        var folder = GetFolder(kind, instant);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// The file name for a continuous-recording frame: <c>frame_yyyyMMdd_HHmmss_fff.jpg</c> in UTC, the format
    /// <see cref="Sources.ReplaySource"/> reads timestamps from.
    /// </summary>
    public static string ContinuousFrameFileName(DateTimeOffset instant, string extension = ".jpg") =>
        "frame_" + instant.UtcDateTime.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + extension;

    public static string FolderName(ProductKind kind) => kind switch
    {
        ProductKind.Events => "events",
        ProductKind.Stacks => "stacks",
        ProductKind.Continuous => "continuous",
        ProductKind.Logs => "logs",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
