using System.Globalization;
using System.Text;
using SkyCam.Core;
using SkyCam.Simulation.GroundTruth;

namespace SkyCam.Simulation.Scoring;

public sealed record ScoringOptions
{
    /// <summary>How far a detection's time span may sit outside the object's and still overlap it.</summary>
    public TimeSpan TimeTolerance { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Largest mean distance, in pixels, from a detection's track to the object's track.</summary>
    public double TrackTolerancePixels { get; init; } = 25;

    /// <summary>
    /// Ground-truth types that count as misses when nothing detects them (e.g. only meteors and fireballs for a
    /// meteor detector). Null: every type present.
    /// </summary>
    public IReadOnlyCollection<string>? TargetTypes { get; init; }

    /// <summary>Whether a detection kind can be a hit on a ground-truth type. Default: equal, and "meteor" ↔ "fireball".</summary>
    public Func<string, string, bool> KindsMatch { get; init; } = DefaultKindsMatch;

    public static bool DefaultKindsMatch(string detectionKind, string truthType)
    {
        ArgumentNullException.ThrowIfNull(detectionKind);
        ArgumentNullException.ThrowIfNull(truthType);
        static bool IsMeteor(string k) => k.Equals(SimObjectTypes.Meteor, StringComparison.OrdinalIgnoreCase)
            || k.Equals(SimObjectTypes.Fireball, StringComparison.OrdinalIgnoreCase);
        return detectionKind.Equals(truthType, StringComparison.OrdinalIgnoreCase) || (IsMeteor(detectionKind) && IsMeteor(truthType));
    }
}

/// <summary>A detection matched to the object it found.</summary>
/// <param name="MeanDistancePixels">Mean distance from the detection's track to the object's, or NaN without a track.</param>
public sealed record ScoreMatch(DetectionEvent Detection, GroundTruthRecord Truth, double MeanDistancePixels);

/// <summary>A detection that found nothing it should have; <paramref name="Overlapped"/> is what it probably saw instead.</summary>
public sealed record FalsePositive(DetectionEvent Detection, GroundTruthRecord? Overlapped)
{
    /// <summary>"aircraft", "satellite", … or "none" when it overlaps no object at all (noise, stars, artefacts).</summary>
    public string Cause => Overlapped?.Type ?? "none";
}

public sealed record TypeScore(string Type, int Total, int Hits)
{
    public int Misses => Total - Hits;

    public double HitRate => Total == 0 ? double.NaN : (double)Hits / Total;
}

/// <summary>Detection rate within a range of peak magnitude or angular speed.</summary>
public sealed record BinScore(double From, double To, int Total, int Hits)
{
    public double HitRate => Total == 0 ? double.NaN : (double)Hits / Total;
}

/// <summary>Hits, misses and false positives by type, plus detection rate against brightness and speed (plan §6.6).</summary>
public sealed record ScoreReport(
    IReadOnlyList<TypeScore> ByType,
    IReadOnlyList<ScoreMatch> Hits,
    IReadOnlyList<GroundTruthRecord> Misses,
    IReadOnlyList<FalsePositive> FalsePositives,
    IReadOnlyList<BinScore> ByMagnitude,
    IReadOnlyList<BinScore> BySpeed)
{
    public IReadOnlyDictionary<string, int> FalsePositivesByCause =>
        FalsePositives.GroupBy(f => f.Cause).ToDictionary(g => g.Key, g => g.Count());

    public string ToText()
    {
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("Type          Total   Hits  Misses  Hit rate");
        foreach (var t in ByType)
        {
            sb.AppendLine(c, $"{t.Type,-12} {t.Total,6} {t.Hits,6} {t.Misses,7}  {Percent(t.HitRate),8}");
        }

        sb.AppendLine(c, $"False positives: {FalsePositives.Count}");
        foreach (var (cause, count) in FalsePositivesByCause.OrderByDescending(p => p.Value))
        {
            sb.AppendLine(c, $"  {cause,-12} {count,6}");
        }

        AppendBins(sb, "Peak magnitude", ByMagnitude, "0.#");
        AppendBins(sb, "Speed (deg/s)", BySpeed, "0");
        return sb.ToString();
    }

    private static void AppendBins(StringBuilder sb, string title, IReadOnlyList<BinScore> bins, string format)
    {
        if (bins.Count == 0)
        {
            return;
        }

        var c = CultureInfo.InvariantCulture;
        sb.AppendLine(c, $"{title}:");
        foreach (var b in bins)
        {
            var range = $"{b.From.ToString(format, c)} to {b.To.ToString(format, c)}";
            sb.AppendLine(c, $"  {range,-14} {b.Hits,5}/{b.Total,-5} {Percent(b.HitRate),8}");
        }
    }

    private static string Percent(double rate) => double.IsNaN(rate) ? "-" : rate.ToString("0.0%", CultureInfo.InvariantCulture);
}

/// <summary>
/// Matches a detector's events against simulated ground truth by time overlap and track proximity, one-to-one
/// (plan §6.6).
/// </summary>
public static class Scorer
{
    private static readonly double[] SpeedEdges = [0, 5, 10, 20, 30, 45, 90];

    public static ScoreReport Score(IReadOnlyList<GroundTruthRecord> truth, IReadOnlyList<DetectionEvent> detections, ScoringOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(truth);
        ArgumentNullException.ThrowIfNull(detections);
        options ??= new ScoringOptions();

        // Every compatible, close-enough pair, best (closest) first.
        var candidates = new List<(int D, int T, double Distance)>();
        for (var d = 0; d < detections.Count; d++)
        {
            for (var t = 0; t < truth.Count; t++)
            {
                if (options.KindsMatch(detections[d].Kind, truth[t].Type)
                    && TryMatch(detections[d], truth[t], options, out var distance))
                {
                    candidates.Add((d, t, distance));
                }
            }
        }

        candidates.Sort((a, b) => (double.IsNaN(a.Distance) ? double.MaxValue : a.Distance).CompareTo(double.IsNaN(b.Distance) ? double.MaxValue : b.Distance));

        var detectionUsed = new bool[detections.Count];
        var truthUsed = new bool[truth.Count];
        var hits = new List<ScoreMatch>();
        foreach (var (d, t, distance) in candidates)
        {
            if (!detectionUsed[d] && !truthUsed[t])
            {
                detectionUsed[d] = true;
                truthUsed[t] = true;
                hits.Add(new ScoreMatch(detections[d], truth[t], distance));
            }
        }

        var falsePositives = new List<FalsePositive>();
        for (var d = 0; d < detections.Count; d++)
        {
            if (!detectionUsed[d])
            {
                var overlapped = truth
                    .Select(t => (Truth: t, Ok: TryMatch(detections[d], t, options, out var distance), Distance: distance))
                    .Where(x => x.Ok)
                    .OrderBy(x => double.IsNaN(x.Distance) ? double.MaxValue : x.Distance)
                    .Select(x => x.Truth)
                    .FirstOrDefault();
                falsePositives.Add(new FalsePositive(detections[d], overlapped));
            }
        }

        var targets = options.TargetTypes is { } types
            ? new HashSet<string>(types, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(truth.Select(t => t.Type), StringComparer.OrdinalIgnoreCase);
        var targetIndices = Enumerable.Range(0, truth.Count).Where(i => targets.Contains(truth[i].Type)).ToList();

        var byType = targetIndices
            .GroupBy(i => truth[i].Type, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new TypeScore(g.Key, g.Count(), g.Count(i => truthUsed[i])))
            .ToList();
        var misses = targetIndices.Where(i => !truthUsed[i]).Select(i => truth[i]).ToList();

        var byMagnitude = Bins(targetIndices, truthUsed, i => truth[i].PeakMagnitude, MagnitudeEdges(targetIndices.Select(i => truth[i].PeakMagnitude)));
        var bySpeed = Bins(targetIndices, truthUsed, i => truth[i].Parameters?.GetValueOrDefault("angularSpeedDegPerSec") ?? double.NaN, SpeedEdges);

        return new ScoreReport(byType, hits, misses, falsePositives, byMagnitude, bySpeed);
    }

    /// <summary>Whether a detection overlaps an object in time and (when both have tracks) in position.</summary>
    public static bool TryMatch(DetectionEvent detection, GroundTruthRecord truth, ScoringOptions options, out double meanDistance)
    {
        ArgumentNullException.ThrowIfNull(detection);
        ArgumentNullException.ThrowIfNull(truth);
        ArgumentNullException.ThrowIfNull(options);
        meanDistance = double.NaN;
        if (detection.StartUtc - options.TimeTolerance > truth.EndUtc || detection.EndUtc + options.TimeTolerance < truth.StartUtc)
        {
            return false;
        }

        if (detection.Track is not { Count: > 0 } track || truth.Track.Count == 0)
        {
            return true; // time overlap is all we can check
        }

        meanDistance = track.Average(p => DistanceToTrack(truth.Track, p.X, p.Y));
        return meanDistance <= options.TrackTolerancePixels;
    }

    /// <summary>Distance from a point to the nearest segment of a polyline track.</summary>
    public static double DistanceToTrack(IReadOnlyList<TrackPoint> track, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (track.Count == 1)
        {
            return Math.Sqrt(Math.Pow(track[0].X - x, 2) + Math.Pow(track[0].Y - y, 2));
        }

        var best = double.MaxValue;
        for (var i = 1; i < track.Count; i++)
        {
            var a = track[i - 1];
            var b = track[i];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var len2 = (dx * dx) + (dy * dy);
            var u = len2 > 0 ? Math.Clamp((((x - a.X) * dx) + ((y - a.Y) * dy)) / len2, 0, 1) : 0;
            var px = a.X + (u * dx) - x;
            var py = a.Y + (u * dy) - y;
            best = Math.Min(best, Math.Sqrt((px * px) + (py * py)));
        }

        return best;
    }

    private static double[] MagnitudeEdges(IEnumerable<double> magnitudes)
    {
        var list = magnitudes.Where(double.IsFinite).ToList();
        if (list.Count == 0)
        {
            return [];
        }

        var lo = Math.Floor(list.Min());
        var hi = Math.Floor(list.Max()) + 1;
        return Enumerable.Range(0, (int)(hi - lo) + 1).Select(i => lo + i).ToArray();
    }

    private static List<BinScore> Bins(List<int> indices, bool[] used, Func<int, double> value, double[] edges)
    {
        var bins = new List<BinScore>();
        for (var b = 1; b < edges.Length; b++)
        {
            var inBin = indices.Where(i => value(i) >= edges[b - 1] && value(i) < edges[b]).ToList();
            if (inBin.Count > 0)
            {
                bins.Add(new BinScore(edges[b - 1], edges[b], inBin.Count, inBin.Count(i => used[i])));
            }
        }

        return bins;
    }
}
