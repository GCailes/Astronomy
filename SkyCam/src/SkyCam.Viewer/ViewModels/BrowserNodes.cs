using System.Collections.ObjectModel;
using System.Globalization;
using SkyCam.Core.Recordings;

namespace SkyCam.Viewer.ViewModels;

/// <summary>A night in the browser tree.</summary>
public sealed class NightNode(RecordingNight night)
{
    public RecordingNight Night { get; } = night;

    public string Header { get; } = string.Create(
        CultureInfo.CurrentCulture,
        $"{night.Date:ddd yyyy-MM-dd}  ·  {night.Sessions.Count} session{(night.Sessions.Count == 1 ? "" : "s")}  ·  {night.FrameCount:N0} frames  ·  {Format.Bytes(night.Bytes)}");

    public ObservableCollection<SessionNode> Sessions { get; } = new(night.Sessions.Select(s => new SessionNode(s)));
}

/// <summary>A session in the browser tree.</summary>
public sealed class SessionNode(RecordingSession session)
{
    public RecordingSession Session { get; } = session;

    public string Header { get; } = string.Create(
        CultureInfo.CurrentCulture,
        $"{Format.LocalSpan(session.FirstFrameUtc, session.LastFrameUtc)}  ·  {session.Id}{(session.IsOpen ? "  ● recording" : "")}");

    public string Details { get; } = Format.SessionDetails(session);
}

/// <summary>Display formatting shared by the view model and the tree.</summary>
public static class Format
{
    public static string Bytes(long bytes) => bytes switch
    {
        >= 1L << 30 => string.Create(CultureInfo.CurrentCulture, $"{bytes / (double)(1L << 30):0.00} GB"),
        >= 1L << 20 => string.Create(CultureInfo.CurrentCulture, $"{bytes / (double)(1L << 20):0.0} MB"),
        >= 1L << 10 => string.Create(CultureInfo.CurrentCulture, $"{bytes / (double)(1L << 10):0} KB"),
        _ => string.Create(CultureInfo.CurrentCulture, $"{bytes} B"),
    };

    public static string Local(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.CurrentCulture) + " " + Offset(t);

    public static string Utc(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " UTC";

    public static string LocalSpan(DateTimeOffset? first, DateTimeOffset? last)
    {
        if (first is not { } f)
        {
            return "(no frames)";
        }

        var start = f.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        return last is { } l ? $"{start}–{l.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture)}" : start;
    }

    public static string Duration(TimeSpan d) => d.TotalHours >= 1
        ? string.Create(CultureInfo.InvariantCulture, $"{(int)d.TotalHours}h {d.Minutes:00}m {d.Seconds:00}s")
        : d.TotalMinutes >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{d.Minutes}m {d.Seconds:00}s")
            : string.Create(CultureInfo.InvariantCulture, $"{d.TotalSeconds:0.0} s");

    public static string Percent(double? fraction) =>
        fraction is { } f ? string.Create(CultureInfo.CurrentCulture, $"{f * 100:0.0} %") : "unknown";

    public static string Number(double? value) =>
        value is { } v ? v.ToString("0.###", CultureInfo.CurrentCulture) : "?";

    public static string SessionDetails(RecordingSession s)
    {
        var parts = new List<string>
        {
            string.Create(CultureInfo.CurrentCulture, $"{s.FrameCount:N0} frames"),
            Bytes(s.Bytes),
        };
        if (s.Coverage is not null)
        {
            parts.Add("coverage " + Percent(s.Coverage));
        }

        if (s.Gaps is { } gaps)
        {
            parts.Add(string.Create(CultureInfo.CurrentCulture, $"{gaps} gap{(gaps == 1 ? "" : "s")}"));
        }

        if (s.Exposure is not null || s.Gain is not null)
        {
            parts.Add($"exp {Number(s.Exposure)}, gain {Number(s.Gain)}");
        }

        if (s.FirstFrameUtc is { } first && s.LastFrameUtc is { } last)
        {
            parts.Add(Duration(last - first));
        }

        return string.Join("  ·  ", parts);
    }

    private static string Offset(DateTimeOffset t)
    {
        var offset = t.ToLocalTime().Offset;
        return offset == TimeSpan.Zero
            ? "(UTC+0)"
            : string.Create(CultureInfo.InvariantCulture, $"(UTC{(offset < TimeSpan.Zero ? "−" : "+")}{offset.Duration():hh\\:mm})");
    }
}
