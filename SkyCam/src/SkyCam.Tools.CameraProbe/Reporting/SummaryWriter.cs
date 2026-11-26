using System.Globalization;
using System.Text;
using SkyCam.Tools.CameraProbe.Model;

namespace SkyCam.Tools.CameraProbe.Reporting;

/// <summary>A short human-readable Markdown summary of a capabilities report.</summary>
public static class SummaryWriter
{
    public static string Write(CapabilitiesReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var sb = new StringBuilder();
        void L(string s = "") => sb.Append(s).Append('\n');
        string F(double? v, string format = "0.##") => v is null ? "–" : v.Value.ToString(format, CultureInfo.InvariantCulture);

        L($"# Camera capabilities: {report.Device.Name}");
        L();
        L($"Probed {report.StartedUtc:yyyy-MM-dd HH:mm} UTC with OpenCV {report.OpenCvVersion}{(report.Quick ? " (quick)" : "")}. DSHOW index {F(report.Device.DShowIndex)}, MSMF index {F(report.Device.MsmfIndex)}.");
        if (report.SceneNotes is not null)
        {
            L($"Scene: {report.SceneNotes}");
        }

        L();
        if (report.AdvertisedFormats.Count > 0)
        {
            L("## Advertised formats (DirectShow)");
            L();
            foreach (var g in report.AdvertisedFormats.GroupBy(f => f.FourCC))
            {
                L($"- **{g.Key}**: {string.Join(", ", g.Select(f => $"{f.Width}×{f.Height}@{F(f.MaxFps)}"))}");
            }

            L();
        }

        if (report.DriverControls.Count > 0)
        {
            L("## Driver controls");
            L();
            L("| Control | Range | Step | Default | Initial | Auto |");
            L("|---|---|---|---|---|---|");
            foreach (var c in report.DriverControls)
            {
                L($"| {c.Name} | {c.Min} … {c.Max} | {c.Step} | {c.Default} | {c.Value} | {(c.CanAuto ? (c.IsAuto ? "yes (on)" : "yes (off)") : "no")} |");
            }

            L();
        }

        foreach (var b in report.Backends)
        {
            L($"## {b.Backend} (index {b.DeviceIndex})");
            L();
            if (b.Error is not null)
            {
                L($"Error: {b.Error}");
                L();
            }

            var measured = b.Modes.Where(m => m.Timing is not null).ToList();
            if (measured.Count > 0)
            {
                L("| Mode | Measured fps (unique frames) | Reported fps | Jitter (ms) | Gaps | Repeated frames |");
                L("|---|---|---|---|---|---|");
                foreach (var m in measured)
                {
                    L($"| {m.ActualWidth}×{m.ActualHeight} {m.ActualFourCC} | {F(m.Timing!.MeasuredFps, "0.0")} | {F(m.ReportedFps)} | {F(m.Timing.StdDevIntervalMs, "0.0")} | {m.Timing.Gaps} | {m.Timing.DuplicateFrames} |");
                }

                var rejected = b.Modes.Where(m => !m.Accepted).Select(m => $"{m.RequestedWidth}×{m.RequestedHeight} {m.RequestedFourCC}→{m.ActualWidth}×{m.ActualHeight}").ToList();
                if (rejected.Count > 0)
                {
                    L();
                    L($"Not accepted (snapped): {string.Join(", ", rejected)}");
                }

                L();
            }

            if (b.Passthrough is { } p)
            {
                L(p.Works
                    ? $"MJPEG passthrough: **works** via {p.Method}. " + string.Join("; ", p.FrameSizes.Select(s => $"{s.Width}×{s.Height}: {F(s.MeanBytes / 1024, "0")} KiB/frame ({F(s.MinBytes / 1024.0, "0")}–{F(s.MaxBytes / 1024.0, "0")})"))
                    : $"MJPEG passthrough: **not available** ({string.Join("; ", p.Attempts)}).");
                L();
            }

            if (b.Controls.Count > 0)
            {
                L("| Control | Verdict | Reads back | Trials (requested→read back [changed]) |");
                L("|---|---|---|---|");
                foreach (var c in b.Controls)
                {
                    var trials = string.Join("; ", c.Trials.Select(t =>
                        $"{F(t.Requested)}→{F(t.ReadBack)}{(t.DriverAuto is null ? "" : t.DriverAuto.Value ? " auto" : " man")} [{string.Join(",", t.Changed)}]"));
                    L($"| {c.Name} | {c.Verdict} | {(c.ReadBackFollows ? "yes" : "no")} | {trials} |");
                }

                L();
            }

            if (b.ExposureSweep is { } e)
            {
                var a = e.Analysis;
                L($"Exposure sweep at {e.Width}×{e.Height} {e.FourCC}, gain {F(e.Gain)}: units **{a?.Units}**, interval slope {F(a?.IntervalSlope, "0.000")}, intercept {F(a?.IntervalInterceptLog2Seconds, "0.000")} (log2 s), max accepted value {F(a?.MaxAcceptedValue)}, frame interval there {F(a?.MaxExposureSeconds, "0.000")} s.");
                L();
                L("| Exposure | Read back | Median interval (ms) | fps (unique) | Repeated | Mean | Saturated |");
                L("|---|---|---|---|---|---|---|");
                foreach (var s in e.Steps)
                {
                    L($"| {F(s.Requested)} | {F(s.ReadBack)} | {F(s.Timing?.MedianIntervalMs, "0.0")} | {F(s.Timing?.MeasuredFps, "0.00")} | {s.Timing?.DuplicateFrames} | {F(s.Mean, "0.0")} | {F(s.SaturatedFraction, "0.0000")} |");
                }

                foreach (var n in a?.Notes ?? [])
                {
                    L($"- {n}");
                }

                L();
            }

            if (b.LongExposureLook is { } d)
            {
                L($"Long-exposure look (exp {F(d.Exposure)}, gain {F(d.Gain)}): dark fraction {F(d.DarkPixelFraction, "0.00")}, dark mean {F(d.DarkMean, "0.0")} DN, temporal σ {F(d.TemporalNoise, "0.00")} DN, hot-pixel candidates {d.HotPixelCandidates}. {d.Notes}");
                L();
            }
        }

        L(report.RestoreFailures.Count == 0
            ? "All driver controls were restored to their initial values."
            : $"Restore problems: {string.Join(", ", report.RestoreFailures)}");
        foreach (var n in report.Notes)
        {
            L($"- {n}");
        }

        return sb.ToString();
    }
}
