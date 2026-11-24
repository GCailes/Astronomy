using SkyCam.Core;
using SkyCam.Simulation.GroundTruth;
using SkyCam.Simulation.Scoring;

namespace SkyCam.Simulation.Tests;

public class ScorerTests
{
    private static readonly DateTimeOffset T0 = TestScenes.Night;

    private static GroundTruthRecord Truth(string id, string type, double startSeconds, double duration, double x0, double y0, double x1, double y1, double magnitude = 0, double speed = 20)
    {
        var start = T0 + TimeSpan.FromSeconds(startSeconds);
        var track = Enumerable.Range(0, 11)
            .Select(i => new TrackPoint(start + TimeSpan.FromSeconds(duration * i / 10), x0 + ((x1 - x0) * i / 10), y0 + ((y1 - y0) * i / 10)))
            .ToList();
        return new GroundTruthRecord(id, type, start, start + TimeSpan.FromSeconds(duration), magnitude, track)
        {
            Parameters = new Dictionary<string, double> { ["angularSpeedDegPerSec"] = speed },
        };
    }

    private static DetectionEvent Detection(string kind, double startSeconds, double duration, params (double X, double Y)[] points)
    {
        var start = T0 + TimeSpan.FromSeconds(startSeconds);
        return new DetectionEvent(Guid.NewGuid(), "test", kind, start, start + TimeSpan.FromSeconds(duration), 0, 0, 0.9)
        {
            Track = points.Length == 0 ? null : points.Select((p, i) => new TrackPoint(start + TimeSpan.FromSeconds(i * 0.1), p.X, p.Y)).ToList(),
        };
    }

    [Fact]
    public void Perfect_detections_are_all_hits()
    {
        var truth = new[]
        {
            Truth("m1", "meteor", 10, 1, 100, 100, 200, 100),
            Truth("m2", "meteor", 20, 0.5, 300, 300, 300, 400),
        };
        var detections = new[]
        {
            Detection("meteor", 10.1, 0.8, (120, 101), (150, 99), (180, 100)),
            Detection("meteor", 20, 0.5, (301, 320), (299, 380)),
        };

        var report = Scorer.Score(truth, detections);
        Assert.Equal(2, report.Hits.Count);
        Assert.Empty(report.Misses);
        Assert.Empty(report.FalsePositives);
        var meteors = Assert.Single(report.ByType);
        Assert.Equal(("meteor", 2, 2, 0), (meteors.Type, meteors.Total, meteors.Hits, meteors.Misses));
        Assert.All(report.Hits, h => Assert.True(h.MeanDistancePixels < 2));
    }

    [Fact]
    public void A_detection_in_the_wrong_place_is_a_miss_and_a_false_positive()
    {
        var truth = new[] { Truth("m1", "meteor", 10, 1, 100, 100, 200, 100) };
        var detections = new[] { Detection("meteor", 10, 1, (400, 400), (450, 420)) };
        var report = Scorer.Score(truth, detections);
        Assert.Empty(report.Hits);
        Assert.Single(report.Misses);
        var fp = Assert.Single(report.FalsePositives);
        Assert.Equal("none", fp.Cause);
    }

    [Fact]
    public void A_detection_at_the_wrong_time_does_not_match()
    {
        var truth = new[] { Truth("m1", "meteor", 10, 1, 100, 100, 200, 100) };
        var report = Scorer.Score(truth, [Detection("meteor", 13, 0.5, (150, 100))]);
        Assert.Empty(report.Hits);

        // …but within the tolerance it does.
        report = Scorer.Score(truth, [Detection("meteor", 11.5, 0.5, (150, 100))]);
        Assert.Single(report.Hits);
    }

    [Fact]
    public void Aircraft_seen_as_meteors_are_false_positives_by_cause()
    {
        var truth = new[]
        {
            Truth("m1", "meteor", 10, 1, 100, 100, 200, 100),
            Truth("a1", "aircraft", 0, 120, 0, 500, 600, 500, speed: 1),
        };
        var detections = new[]
        {
            Detection("meteor", 10, 1, (150, 100)),
            Detection("meteor", 30, 1, (150, 501), (155, 501)),
        };

        var report = Scorer.Score(truth, detections, new ScoringOptions { TargetTypes = ["meteor", "fireball"] });
        Assert.Single(report.Hits);
        Assert.Empty(report.Misses); // the undetected aircraft is not a target, so not a miss
        var fp = Assert.Single(report.FalsePositives);
        Assert.Equal("aircraft", fp.Cause);
        Assert.Equal("a1", fp.Overlapped!.Id);
        Assert.Equal(1, report.FalsePositivesByCause["aircraft"]);
        Assert.Equal(["meteor"], report.ByType.Select(t => t.Type));
    }

    [Fact]
    public void Matching_is_one_to_one()
    {
        var truth = new[] { Truth("m1", "meteor", 10, 1, 100, 100, 200, 100) };
        var detections = new[]
        {
            Detection("meteor", 10, 1, (150, 100)),
            Detection("meteor", 10, 1, (152, 103)),
        };
        var report = Scorer.Score(truth, detections);
        Assert.Single(report.Hits);
        Assert.Equal(0, report.Hits[0].MeanDistancePixels, 6); // the closer one wins
        var duplicate = Assert.Single(report.FalsePositives);
        Assert.Equal("meteor", duplicate.Cause);
    }

    [Fact]
    public void Fireballs_count_as_meteors_and_tracks_are_optional()
    {
        var truth = new[] { Truth("f1", "fireball", 10, 2, 100, 100, 300, 100, magnitude: -6) };
        var report = Scorer.Score(truth, [Detection("meteor", 10.5, 1)]);
        var hit = Assert.Single(report.Hits);
        Assert.True(double.IsNaN(hit.MeanDistancePixels));
    }

    [Fact]
    public void Report_bins_detection_rate_by_brightness_and_speed()
    {
        var truth = new[]
        {
            Truth("m1", "meteor", 10, 1, 100, 100, 200, 100, magnitude: -2.5, speed: 25),
            Truth("m2", "meteor", 20, 1, 100, 100, 200, 100, magnitude: 1.5, speed: 8),
            Truth("m3", "meteor", 30, 1, 100, 100, 200, 100, magnitude: 1.2, speed: 40),
        };
        var report = Scorer.Score(truth, [Detection("meteor", 10, 1, (150, 100))]);
        Assert.Equal(new BinScore(-3, -2, 1, 1), report.ByMagnitude.Single(b => b.From == -3));
        Assert.Equal(new BinScore(1, 2, 2, 0), report.ByMagnitude.Single(b => b.From == 1));
        Assert.Equal(1, report.BySpeed.Single(b => b.From == 20).Hits);
        Assert.Equal(1, report.BySpeed.Single(b => b.From == 5).Total);

        var text = report.ToText();
        Assert.Contains("meteor", text, StringComparison.Ordinal);
        Assert.Contains("33.3%", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Scores_a_simulated_scene_against_its_own_ground_truth()
    {
        // Detections made from the ground truth itself all hit.
        using var scene = new SkyScene(TestScenes.Options());
        var random = new SimRandom(3);
        for (var i = 0; i < 20; i++)
        {
            scene.Add(Objects.SimObjectFactory.Meteor(random, T0 + TimeSpan.FromSeconds(i * 5), new Objects.MeteorSpec()), 1920, 1080);
        }

        var truth = scene.GroundTruth.Where(t => t.Track.Count > 0).ToList();
        var detections = truth
            .Select(t => new DetectionEvent(Guid.NewGuid(), "oracle", "meteor", t.StartUtc, t.EndUtc, 0, 0, 1) { Track = t.Track.Where((_, i) => i % 3 == 0).ToList() })
            .ToList();
        var report = Scorer.Score(truth, detections);
        Assert.Equal(truth.Count, report.Hits.Count);
        Assert.Empty(report.FalsePositives);
    }
}
