using Hisingen.Domain;

namespace Hisingen.Persistence.Refresh;

/// <summary>
/// Holds a continuous system-required execution state while the displayed charging-plan candidate
/// is running and both consents are on. The assertion is per-process and Windows clears it when
/// the process exits; until S10 supplies an auto-start host it guards the displayed window only.
/// </summary>
public sealed class KeepAwakeController : IDisposable
{
    private const uint HoldFlags = 0x80000001; // ES_CONTINUOUS | ES_SYSTEM_REQUIRED
    private const uint ReleaseFlags = 0x80000000; // ES_CONTINUOUS

    private readonly object gate = new();
    private readonly Func<DateTimeOffset> now;
    private readonly Func<uint, bool>? setter;
    private bool held;
    private bool disposed;

    public KeepAwakeController(Func<DateTimeOffset> now, Func<uint, bool>? setter = null)
    {
        ArgumentNullException.ThrowIfNull(now);
        this.now = now;
        this.setter = setter;
    }

    public void Update(PlannerWindow? window, bool autoStartEnabled, bool keepAwakeEnabled)
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            var shouldHold = ChargingPlannerDecisions.ShouldPreventSleep(
                window, now(), autoStartEnabled, keepAwakeEnabled);
            if (shouldHold == held)
            {
                return;
            }

            if (shouldHold && TrySetLocked(HoldFlags))
            {
                held = true;
                return;
            }

            held = false;
            ClearLocked();
        }
    }

    public void Release()
    {
        lock (gate)
        {
            if (!held)
            {
                return;
            }

            held = false;
            ClearLocked();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            if (held)
            {
                held = false;
                ClearLocked();
            }
        }
    }

    private bool TrySetLocked(uint flags)
    {
        if (setter is null)
        {
            return false;
        }

        try
        {
            return setter(flags);
        }
        catch
        {
            return false;
        }
    }

    private void ClearLocked()
    {
        if (setter is null)
        {
            return;
        }

        try
        {
            setter(ReleaseFlags);
        }
        catch
        {
            // A failed clear is bounded by process exit; never let it break shutdown.
        }
    }
}
