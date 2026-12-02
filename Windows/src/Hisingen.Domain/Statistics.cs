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

    public static double? TheilSenSlope(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count < 2)
        {
            return null;
        }

        var slopes = new List<double>(points.Count * (points.Count - 1) / 2);
        for (var i = 0; i < points.Count; i++)
        {
            for (var j = i + 1; j < points.Count; j++)
            {
                var dx = points[j].X - points[i].X;
                if (dx != 0)
                {
                    slopes.Add((points[j].Y - points[i].Y) / dx);
                }
            }
        }

        return Median(slopes);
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
