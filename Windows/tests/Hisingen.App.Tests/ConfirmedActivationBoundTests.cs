using System.Collections.Concurrent;
using Hisingen.App.Platform;
using Hisingen.Persistence.Notifications;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Fix B regression tests: dismissed/expired confirmed-banner activations must not
/// accumulate in the tray-singleton publisher for the process lifetime. These exercise
/// the prune routine Post runs (under `gate`) directly, with the injected-clock
/// timestamps an entry carries, without needing the native notification manager.
/// </summary>
[TestClass]
public sealed class ConfirmedActivationBoundTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static NativeNotificationPublisher.ConfirmedActivation Entry(
        DateTimeOffset queuedAt, long sequence) => new(
            new ActivationRequest(
                NotificationKind.ChargingStarted, "VIN-1", "hisingen://now",
                queuedAt, Confirmed: true),
            queuedAt,
            sequence);

    private static ConcurrentDictionary<string, NativeNotificationPublisher.ConfirmedActivation> Map() =>
        new(StringComparer.Ordinal);

    [TestMethod]
    public void PruneRemovesEntriesPastTheLifetimeAndKeepsRecentBanners()
    {
        var activations = Map();
        var lifetime = NativeNotificationPublisher.ConfirmedActivationLifetime;
        activations["expired"] = Entry(Now - lifetime - TimeSpan.FromTicks(1), 1);
        activations["boundary"] = Entry(Now - lifetime, 2);
        activations["recent"] = Entry(Now - TimeSpan.FromHours(1), 3);

        NativeNotificationPublisher.PruneConfirmedActivations(activations, Now);

        Assert.IsFalse(activations.ContainsKey("expired"),
            "An activation older than the lifetime horizon must be pruned.");
        Assert.IsTrue(activations.ContainsKey("boundary"),
            "An activation exactly at the horizon is still within it, like the invoke-time check.");
        Assert.IsTrue(activations.ContainsKey("recent"),
            "A recent banner keeps its confirmed activation so a tap still resolves correctly.");
    }

    [TestMethod]
    public void PruneEnforcesTheCapacityCapFifoByPostSequence()
    {
        var activations = Map();
        var total = NativeNotificationPublisher.MaximumConfirmedActivations + 5;
        for (var sequence = 1; sequence <= total; sequence++)
        {
            activations[$"tag-{sequence}"] =
                Entry(Now - TimeSpan.FromMinutes(total - sequence), sequence);
        }

        NativeNotificationPublisher.PruneConfirmedActivations(activations, Now);

        Assert.AreEqual(NativeNotificationPublisher.MaximumConfirmedActivations, activations.Count);
        for (var sequence = 1; sequence <= 5; sequence++)
        {
            Assert.IsFalse(activations.ContainsKey($"tag-{sequence}"),
                $"Oldest activation {sequence} must be FIFO-evicted at the cap.");
        }

        Assert.IsTrue(activations.ContainsKey("tag-6"));
        Assert.IsTrue(activations.ContainsKey($"tag-{total}"),
            "The newest banner must survive eviction.");
    }

    [TestMethod]
    public void PruneEvictsByPostSequenceEvenWhenTimestampsTie()
    {
        // Same enqueue instant for every entry (one clock tick, or a backward-skewed
        // clock): eviction must still drop the lowest post sequences, not whichever
        // dictionary enumeration happens to reach first.
        var activations = Map();
        var total = NativeNotificationPublisher.MaximumConfirmedActivations + 2;
        for (var sequence = total; sequence >= 1; sequence--)
        {
            activations[$"tag-{sequence}"] = Entry(Now, sequence);
        }

        NativeNotificationPublisher.PruneConfirmedActivations(activations, Now);

        Assert.AreEqual(NativeNotificationPublisher.MaximumConfirmedActivations, activations.Count);
        Assert.IsFalse(activations.ContainsKey("tag-1"));
        Assert.IsFalse(activations.ContainsKey("tag-2"));
        Assert.IsTrue(activations.ContainsKey("tag-3"));
        Assert.IsTrue(activations.ContainsKey($"tag-{total}"));
    }
}
