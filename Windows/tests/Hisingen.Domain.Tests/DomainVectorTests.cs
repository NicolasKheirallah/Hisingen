using System.Text.Json;
using Hisingen.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Domain.Tests;

/// <summary>Runs the same calculation vectors as the Swift harness in the repository root.</summary>
[TestClass]
public sealed class DomainVectorTests
{
    [TestMethod]
    public void MatchesSharedDomainVectors()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "domain-calculations.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var checkedCases = 0;
        foreach (var item in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            var group = item.GetProperty("group").GetString()!;
            var name = item.GetProperty("name").GetString()!;
            var input = item.GetProperty("input");
            var expected = item.GetProperty("expected");
            switch (group)
            {
                case "median":
                    ExpectNumber(Statistics.Median(Doubles(input.GetProperty("values"))), expected, name);
                    break;
                case "percentile":
                    ExpectNumber(Statistics.Percentile(Doubles(input.GetProperty("values")),
                        input.GetProperty("p").GetDouble()), expected, name);
                    break;
                case "regression":
                    var fit = Statistics.LinearRegression(Points(input.GetProperty("points")));
                    if (IsNull(expected))
                    {
                        Assert.IsNull(fit, name);
                    }
                    else
                    {
                        Assert.IsNotNull(fit, name);
                        Assert.AreEqual(expected.GetProperty("slope").GetDouble(), fit.Value.Slope, 1e-9, name);
                        Assert.AreEqual(expected.GetProperty("intercept").GetDouble(), fit.Value.Intercept, 1e-9, name);
                    }
                    break;
                case "theil-sen":
                    ExpectNumber(Statistics.TheilSenSlope(Points(input.GetProperty("points"))), expected, name);
                    break;
                case "pearson":
                    ExpectNumber(Statistics.PearsonCorrelation(Points(input.GetProperty("points"))), expected, name);
                    break;
                case "moving-average":
                    var actual = Statistics.MovingAverage(Doubles(input.GetProperty("values")),
                        input.GetProperty("windowSize").GetInt32());
                    var wanted = Doubles(expected.GetProperty("values"));
                    Assert.AreEqual(wanted.Count, actual.Count, name);
                    for (var index = 0; index < wanted.Count; index++)
                    {
                        Assert.AreEqual(wanted[index], actual[index], 1e-9, name);
                    }
                    break;
                case "limit-size":
                    ExpectNumber(LimitStepping.Size(input.GetProperty("upperBound").GetInt32(),
                        (LimitStep)input.GetProperty("step").GetInt32()), expected, name);
                    break;
                case "limit-raised":
                    ExpectNumber(LimitStepping.Raised(input.GetProperty("current").GetInt32(), Range(input),
                        (LimitStep)input.GetProperty("step").GetInt32()), expected, name);
                    break;
                case "limit-lowered":
                    ExpectNumber(LimitStepping.Lowered(input.GetProperty("current").GetInt32(), Range(input),
                        (LimitStep)input.GetProperty("step").GetInt32()), expected, name);
                    break;
                case "limit-restart":
                    ExpectNumber(LimitStepping.RestartValue(Range(input)), expected, name);
                    break;
                case "limit-pressed":
                    var pressed = LimitStepping.Pressed(input.GetProperty("current").GetInt32(), Range(input),
                        (LimitStep)input.GetProperty("step").GetInt32());
                    ExpectNumber(pressed.Value, expected, name);
                    Assert.AreEqual(expected.GetProperty("restarts").GetBoolean(), pressed.Restarts, name);
                    break;
                case "limit-entry":
                    ExpectNumber(LimitStepping.Entry(input.GetProperty("text").GetString()!, Range(input)), expected, name);
                    break;
                case "countdown":
                    var reportedAt = DateTimeOffset.FromUnixTimeSeconds(document.RootElement.GetProperty("epoch").GetInt64());
                    ExpectNumber(ClimateCountdown.MinutesRemaining(input.GetProperty("minutes").GetInt32(),
                        reportedAt, reportedAt.AddSeconds(input.GetProperty("elapsedSeconds").GetDouble())), expected, name);
                    break;
                default:
                    Assert.Fail($"Unknown vector group {group}.");
                    break;
            }

            checkedCases++;
        }

        Assert.AreEqual(29, checkedCases);
    }

    private static bool IsNull(JsonElement expected) =>
        expected.TryGetProperty("isNull", out var flag) && flag.GetBoolean();

    private static void ExpectNumber(double? actual, JsonElement expected, string name)
    {
        if (IsNull(expected))
        {
            Assert.IsNull(actual, name);
            return;
        }

        Assert.IsNotNull(actual, name);
        Assert.AreEqual(expected.GetProperty("value").GetDouble(), actual.Value, 1e-9, name);
    }

    private static IReadOnlyList<double> Doubles(JsonElement array) =>
        array.EnumerateArray().Select(item => item.GetDouble()).ToArray();

    private static IReadOnlyList<(double X, double Y)> Points(JsonElement array) =>
        array.EnumerateArray()
            .Select(point =>
            {
                var pair = point.EnumerateArray().ToArray();
                return (pair[0].GetDouble(), pair[1].GetDouble());
            })
            .ToArray();

    private static IntegerRange Range(JsonElement input) =>
        new(input.GetProperty("lower").GetInt32(), input.GetProperty("upper").GetInt32());
}
