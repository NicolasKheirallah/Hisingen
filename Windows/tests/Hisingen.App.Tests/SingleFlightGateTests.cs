using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Single-flight regression tests: automation evaluation and the manual-refresh bypass each
/// hold a gate for their whole pass, so a later refresh or manual request cannot start a
/// second overlapping pass. Overlapping callers are dropped; the next pass re-evaluates.
/// </summary>
[TestClass]
public sealed class SingleFlightGateTests
{
    [TestMethod]
    public void ExactlyOneConcurrentClaimantWins()
    {
        var gate = new SingleFlightGate();
        using var start = new ManualResetEventSlim(false);
        var wins = 0;
        var tasks = new Task[64];
        for (var index = 0; index < tasks.Length; index++)
        {
            tasks[index] = Task.Run(() =>
            {
                start.Wait();
                if (gate.TryAcquire())
                {
                    Interlocked.Increment(ref wins);
                }
            });
        }

        start.Set();
        Task.WaitAll(tasks);

        Assert.AreEqual(1, wins,
            "Exactly one concurrent claimant must win the gate; the rest are dropped.");
        Assert.IsFalse(gate.TryAcquire(), "The gate stays held until the winner releases it.");
    }

    [TestMethod]
    public void ReleaseReenablesAcquisition()
    {
        var gate = new SingleFlightGate();

        Assert.IsTrue(gate.TryAcquire());
        Assert.IsFalse(gate.TryAcquire(), "A held gate rejects a second claimant.");

        gate.Release();

        Assert.IsTrue(gate.TryAcquire(), "Release must let the next pass in.");
        Assert.IsFalse(gate.TryAcquire());
        gate.Release();
        Assert.IsTrue(gate.TryAcquire(), "The gate stays reusable after repeated release.");
    }

    [TestMethod]
    public void IndependentGatesDoNotBlockEachOther()
    {
        var automation = new SingleFlightGate();
        var manualRefresh = new SingleFlightGate();

        Assert.IsTrue(automation.TryAcquire());
        Assert.IsTrue(manualRefresh.TryAcquire(),
            "The automation and manual-refresh gates are separate single-flights.");
    }

    [TestMethod]
    public void AppHoldsBothSingleFlightGates()
    {
        foreach (var name in new[] { "automationEvaluationGate", "manualRefreshGate" })
        {
            var field = typeof(global::Hisingen.App.App).GetField(
                name, BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.IsNotNull(field, $"App must hold the {name} single-flight gate.");
            Assert.AreEqual(typeof(SingleFlightGate), field!.FieldType);
        }
    }
}
