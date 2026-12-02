using Hisingen.Domain;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.Persistence.Tests;

[TestClass]
public sealed class KeepAwakeControllerTests
{
    private const uint Hold = 0x80000001;
    private const uint Release = 0x80000000;

    private static readonly DateTimeOffset Start = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly PlannerWindow Window = new(Start.AddHours(-1), Start.AddHours(2));
    private DateTimeOffset now = Start;

    [TestInitialize]
    public void SetUp() => now = Start;

    [TestMethod]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, false)]
    [DataRow(false, false, false)]
    public void NoWindowOrConsentMeansNoHold(bool hasWindow, bool autoStart, bool keepAwake)
    {
        var setter = new FakeSetter();
        using var controller = new KeepAwakeController(() => now, setter.Set);

        controller.Update(hasWindow ? Window : null, autoStart, keepAwake);

        Assert.AreEqual(0, setter.Calls.Count);
    }

    [TestMethod]
    public void AnActiveWindowHoldsExactlyOnce()
    {
        var setter = new FakeSetter();
        using var controller = new KeepAwakeController(() => now, setter.Set);

        controller.Update(Window, true, true);
        controller.Update(Window, true, true);
        controller.Update(Window with { Start = Start }, true, true);

        CollectionAssert.AreEqual(new[] { Hold }, setter.Calls);
    }

    [TestMethod]
    public void ReachingTheWindowEndReleasesTheHoldOnce()
    {
        var setter = new FakeSetter();
        using var controller = new KeepAwakeController(() => now, setter.Set);
        controller.Update(Window, true, true);

        now = Window.End;
        controller.Update(Window, true, true);
        controller.Update(Window, true, true);

        CollectionAssert.AreEqual(new[] { Hold, Release }, setter.Calls);
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    public void EitherConsentTurningOffReleasesTheHold(bool autoStart, bool keepAwake)
    {
        var setter = new FakeSetter();
        using var controller = new KeepAwakeController(() => now, setter.Set);
        controller.Update(Window, true, true);

        controller.Update(Window, autoStart, keepAwake);

        CollectionAssert.AreEqual(new[] { Hold, Release }, setter.Calls);
    }

    [TestMethod]
    public void ExplicitReleaseIsIdempotent()
    {
        var setter = new FakeSetter();
        using var controller = new KeepAwakeController(() => now, setter.Set);
        controller.Update(Window, true, true);

        controller.Release();
        controller.Release();

        CollectionAssert.AreEqual(new[] { Hold, Release }, setter.Calls);
    }

    [TestMethod]
    public void DisposeReleasesOnceAndStopsUpdating()
    {
        var setter = new FakeSetter();
        var controller = new KeepAwakeController(() => now, setter.Set);
        controller.Update(Window, true, true);

        controller.Dispose();
        controller.Dispose();
        controller.Update(Window, true, true);

        CollectionAssert.AreEqual(new[] { Hold, Release }, setter.Calls);
    }

    [TestMethod]
    public void AFailedHoldIsRetriedWithoutLeakingTheAssertion()
    {
        var attempts = 0;
        var setter = new FakeSetter(flags =>
        {
            if (flags == Hold)
            {
                return ++attempts > 1;
            }

            return true;
        });
        var controller = new KeepAwakeController(() => now, setter.Set);

        controller.Update(Window, true, true);
        controller.Update(Window, true, true);
        controller.Dispose();

        CollectionAssert.AreEqual(new[] { Hold, Release, Hold, Release }, setter.Calls);
    }

    [TestMethod]
    public void SetterExceptionsNeverEscape()
    {
        var setter = new FakeSetter(_ => throw new InvalidOperationException("native call unavailable"));
        using var controller = new KeepAwakeController(() => now, setter.Set);

        controller.Update(Window, true, true);
        controller.Release();
        controller.Dispose();

        CollectionAssert.AreEqual(new[] { Hold, Release }, setter.Calls);
    }

    [TestMethod]
    public void MissingSetterIsSafe()
    {
        using var controller = new KeepAwakeController(() => now);

        controller.Update(Window, true, true);
        controller.Release();
    }

    private sealed class FakeSetter(Func<uint, bool>? result = null)
    {
        public List<uint> Calls { get; } = [];

        public bool Set(uint flags)
        {
            Calls.Add(flags);
            return result?.Invoke(flags) ?? true;
        }
    }
}
