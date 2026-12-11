namespace Hisingen.Domain;

/// <summary>Pure numeric helpers shared by history, trend and chart calculations.</summary>
public static class Statistics
{
    // Swift Double.ulpOfOne (2^-52), not .NET double.Epsilon (smallest subnormal).
    private const double UlpOfOne = 2.220446049250313E-16;

    public static double? Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
    }

    public static double? Percentile(IReadOnlyList<double> values, double percentile)
    {
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.Order().ToArray();
        if (sorted.Length == 1)
        {
            return sorted[0];
        }

        var clamped = Math.Clamp(percentile, 0, 100);
        var rank = clamped / 100 * (sorted.Length - 1);
        var lower = (int)Math.Floor(rank);
        var upper = (int)Math.Ceiling(rank);
        if (lower == upper)
        {
            return sorted[lower];
        }

        var weight = rank - lower;
        return sorted[lower] * (1 - weight) + sorted[upper] * weight;
    }

    public readonly record struct LinearFit(double Slope, double Intercept)
    {
        public double ValueAt(double x) => Slope * x + Intercept;
    }

    public static LinearFit? LinearRegression(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count < 2)
        {
            return null;
        }

        var n = (double)points.Count;
        var sumX = points.Sum(point => point.X);
        var sumY = points.Sum(point => point.Y);
        var sumXY = points.Sum(point => point.X * point.Y);
        var sumXX = points.Sum(point => point.X * point.X);
        var denominator = n * sumXX - sumX * sumX;
        if (Math.Abs(denominator) <= UlpOfOne)
        {
            return null;
        }

        var slope = (n * sumXY - sumX * sumY) / denominator;
        return new LinearFit(slope, (sumY - slope * sumX) / n);
    }

    // Theil-Sen is O(n^2) in time and memory. Beyond this many points an evenly spaced
    // sample (first and last kept) bounds the pair count instead of letting a dense
    // series allocate hundreds of millions of slopes; at or below it the exact median
    // of every pair is returned unchanged.
    private const int MaxTheilSenPoints = 2000;

    public static double? TheilSenSlope(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count < 2)
        {
            return null;
        }

        var effective = EvenlyThinned(points, MaxTheilSenPoints);
        // Long arithmetic: Count * (Count - 1) overflows int long before the cap above
        // is reached, and the capped pair count comfortably fits a list capacity.
        var pairCount = (long)effective.Count * (effective.Count - 1) / 2;
        var slopes = new List<double>((int)pairCount);
        for (var i = 0; i < effective.Count; i++)
        {
            for (var j = i + 1; j < effective.Count; j++)
            {
                var dx = effective[j].X - effective[i].X;
                if (dx != 0)
                {
                    slopes.Add((effective[j].Y - effective[i].Y) / dx);
                }
            }
        }

        return Median(slopes);
    }

    /// <summary>
    /// At most <paramref name="limit"/> evenly spaced points, keeping the first and last,
    /// mirroring the stride selection the log charts use before a quadratic fit. A series
    /// already within the limit is returned as-is, so small inputs stay bit-identical.
    /// </summary>
    private static IReadOnlyList<(double X, double Y)> EvenlyThinned(
        IReadOnlyList<(double X, double Y)> points, int limit)
    {
        if (points.Count <= limit || limit < 2)
        {
            return points;
        }

        var stride = (double)(points.Count - 1) / (limit - 1);
        var thinned = new (double X, double Y)[limit];
        for (var index = 0; index < limit; index++)
        {
            var sourceIndex = (int)Math.Round(index * stride);
            thinned[index] = points[Math.Min(sourceIndex, points.Count - 1)];
        }

        return thinned;
    }

    public static double? PearsonCorrelation(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count < 2)
        {
            return null;
        }

        var n = (double)points.Count;
        var sumX = points.Sum(point => point.X);
        var sumY = points.Sum(point => point.Y);
        var sumXY = points.Sum(point => point.X * point.Y);
        var sumXX = points.Sum(point => point.X * point.X);
        var sumYY = points.Sum(point => point.Y * point.Y);
        var numerator = n * sumXY - sumX * sumY;
        var denominator = Math.Sqrt((n * sumXX - sumX * sumX) * (n * sumYY - sumY * sumY));
        return denominator > UlpOfOne ? numerator / denominator : null;
    }

    public static IReadOnlyList<double> MovingAverage(IReadOnlyList<double> values, int windowSize)
    {
        if (windowSize <= 1 || values.Count == 0)
        {
            return [.. values];
        }

        var result = new List<double>(values.Count);
        var window = new Queue<double>(windowSize);
        var sum = 0.0;
        foreach (var value in values)
        {
            window.Enqueue(value);
            sum += value;
            if (window.Count > windowSize)
            {
                sum -= window.Dequeue();
            }

            result.Add(sum / window.Count);
        }

        return result;
    }
}
