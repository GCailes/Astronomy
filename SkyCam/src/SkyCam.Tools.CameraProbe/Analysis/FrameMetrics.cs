using OpenCvSharp;

namespace SkyCam.Tools.CameraProbe.Analysis;

/// <summary>Simple per-frame statistics used to decide whether a control changed the image.</summary>
public sealed record FrameStats(
    double Mean,
    double StdDev,
    double SaturatedFraction,
    double MeanSaturation,
    double BlueRedRatio,
    double Sharpness)
{
    /// <summary>Computes the statistics on a BGR or grey 8-bit frame. Large frames are measured at reduced size, except sharpness.</summary>
    public static FrameStats Measure(Mat frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        using var gray = new Mat();
        if (frame.Channels() == 3)
        {
            Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
        }
        else
        {
            frame.CopyTo(gray);
        }

        Cv2.MeanStdDev(gray, out var mean, out var sd);
        using var saturatedMask = new Mat();
        Cv2.Threshold(gray, saturatedMask, 249, 255, ThresholdTypes.Binary);
        var saturated = Cv2.CountNonZero(saturatedMask) / (double)gray.Total();

        double meanSat = 0, blueRed = 1;
        if (frame.Channels() == 3)
        {
            using var hsv = new Mat();
            Cv2.CvtColor(frame, hsv, ColorConversionCodes.BGR2HSV);
            meanSat = Cv2.Mean(hsv)[1];
            var bgr = Cv2.Mean(frame);
            blueRed = (bgr[0] + 1) / (bgr[2] + 1);
        }

        using var lap = new Mat();
        Cv2.Laplacian(gray, lap, MatType.CV_32F);
        Cv2.MeanStdDev(lap, out _, out var lapSd);

        return new FrameStats(mean[0], sd[0], saturated, meanSat, blueRed, lapSd[0] * lapSd[0]);
    }

    /// <summary>Mean absolute per-pixel difference between two frames of the same size, in grey levels.</summary>
    public static double MeanAbsDiff(Mat a, Mat b)
    {
        using var diff = new Mat();
        Cv2.Absdiff(a, b, diff);
        var m = Cv2.Mean(diff);
        return a.Channels() == 3 ? (m[0] + m[1] + m[2]) / 3 : m[0];
    }
}
