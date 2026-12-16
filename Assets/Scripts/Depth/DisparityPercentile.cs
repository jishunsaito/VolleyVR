using System;

/// <summary>
/// Exact 0.1 degree histogram counts on cached, sorted inverse-depth samples.
/// The vergence angle is monotonic in disparity and disparity is monotonic in
/// inverse depth for a non-negative baseline. Each bin uses binary searches:
/// no O(number of image pixels) CPU work when adjusting baseline or shift.
/// </summary>
public static class DisparityPercentile
{
    public const double BinWidthDeg = 0.1;

    public struct Result
    {
        public int sampleCount;
        public double minSignedDeg, maxSignedDeg;
        public double p90UpperDeg;
        public double actualMaxAbsDeg;
        public double withinOneDegreeFraction, p90CoverageFraction;
        public int[] bins;
        public int overflow;
    }

    private struct Geometry
    {
        public double focalBaselineM, shiftPx, pitch, distance, ipd, screenHalfVergence;

        public double Angle(float invZ)
        {
            double d = focalBaselineM * invZ - 2.0 * shiftPx;
            return (2.0 * 180.0 / Math.PI) *
                (Math.Atan((ipd + d * pitch) / (2.0 * distance)) - screenHalfVergence);
        }
    }

    // Lower bound for >= bound, upper bound for > bound.
    private static int Bound(float[] sorted, Geometry g, double bound, bool strict)
    {
        int low = 0, high = sorted.Length;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            double a = g.Angle(sorted[mid]);
            if (a < bound || (strict && a <= bound)) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    private static int CountWithin(float[] sorted, Geometry g, double limit)
    {
        return Bound(sorted, g, limit, true) - Bound(sorted, g, -limit, false);
    }

    /// <param name="sortedInverseDepth">Finite positive inverse depths, ascending (m^-1).</param>
    /// <param name="focalPx">Focal length in native display pixels, not SSAA texels.</param>
    /// <param name="baselineMm">Separation of left/right camera centres in mm.</param>
    /// <param name="perEyeShiftPx">ImageController's native-pixel per-eye shift.</param>
    public static Result Evaluate(float[] sortedInverseDepth, double focalPx, double baselineMm,
        double perEyeShiftPx, double pixelPitchMm, double viewingDistanceMm, double ipdMm, int histogramBins)
    {
        if (sortedInverseDepth == null || sortedInverseDepth.Length == 0 ||
            !Finite(focalPx) || focalPx <= 0 || !Finite(baselineMm) || baselineMm < 0 ||
            !Finite(perEyeShiftPx) || !Finite(pixelPitchMm) || pixelPitchMm <= 0 ||
            !Finite(viewingDistanceMm) || viewingDistanceMm <= 0 ||
            !Finite(ipdMm) || ipdMm <= 0 || histogramBins <= 0)
            throw new ArgumentException("Invalid depth or disparity geometry.");

        var g = new Geometry
        {
            focalBaselineM = focalPx * baselineMm * 0.001,
            shiftPx = perEyeShiftPx,
            pitch = pixelPitchMm,
            distance = viewingDistanceMm,
            ipd = ipdMm,
            screenHalfVergence = Math.Atan(ipdMm / (2.0 * viewingDistanceMm))
        };

        int n = sortedInverseDepth.Length;
        var result = new Result
        {
            sampleCount = n,
            minSignedDeg = g.Angle(sortedInverseDepth[0]),
            maxSignedDeg = g.Angle(sortedInverseDepth[n - 1]),
            bins = new int[histogramBins]
        };

        result.actualMaxAbsDeg = Math.Max(Math.Abs(result.minSignedDeg), Math.Abs(result.maxSignedDeg));
        // Find first 0.1-degree upper edge containing >=90% of the valid pixels.
        // Bin 1: [0,0.1], Bin 2: (0.1,0.2], etc.; exact boundaries stay in lower bin.
        int target = (int)((9L * n + 9L) / 10L);
        int low = 1, high = Math.Max(1, (int)Math.Ceiling(result.actualMaxAbsDeg * 10.0));
        while (high / 10.0 < result.actualMaxAbsDeg) high++;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (CountWithin(sortedInverseDepth, g, mid / 10.0) >= target) high = mid;
            else low = mid + 1;
        }
        result.p90UpperDeg = low / 10.0;
        result.p90CoverageFraction = (double)CountWithin(sortedInverseDepth, g, result.p90UpperDeg) / n;
        result.withinOneDegreeFraction = (double)CountWithin(sortedInverseDepth, g, 1.0) / n;

        int previous = 0;
        for (int i = 0; i < histogramBins; i++)
        {
            int count = CountWithin(sortedInverseDepth, g, (i + 1) / 10.0);
            result.bins[i] = count - previous;
            previous = count;
        }
        result.overflow = n - previous;
        return result;
    }

    private static bool Finite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
}
