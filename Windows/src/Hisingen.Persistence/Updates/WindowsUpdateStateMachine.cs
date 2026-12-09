using Hisingen.Persistence.Diagnostics;
using Hisingen.Persistence.Release;

namespace Hisingen.Persistence.Updates;

/// <summary>Where an update run currently is, for a progress surface and a retry decision.</summary>
public enum WindowsUpdatePhase
{
    Idle,
    Checking,
    Downloading,
    Installing,
    Submitted,
    Failed
}

/// <summary>One observable step. Percent is clamped; zero means the host reported no measure.</summary>
public readonly record struct WindowsUpdateProgress(
    WindowsUpdatePhase Phase,
    int Percent,
    string Detail);

/// <summary>
/// The updater's state, progress and failure memory. Every state change goes through
/// <see cref="WindowsUpdateChannel.Transition"/>; a failure keeps its last progress and a safe
/// sentence so the next check or install is a retry rather than a dead end.
/// </summary>
public sealed class WindowsUpdateStateMachine
{
    private readonly object gate = new();
    private WindowsUpdateState state;
    private WindowsUpdatePhase phase = WindowsUpdatePhase.Idle;
    private int percent;
    private string detail = string.Empty;
    private string? lastError;
    private WindowsUpdateEvent lastEvent;

    public WindowsUpdateStateMachine(WindowsUpdateState initial = WindowsUpdateState.Ready)
    {
        if (!Enum.IsDefined(initial))
        {
            throw new ArgumentOutOfRangeException(nameof(initial), initial, "Unknown update state.");
        }

        state = initial;
    }

    public WindowsUpdateState State
    {
        get { lock (gate) return state; }
    }

    public WindowsUpdatePhase Phase
    {
        get { lock (gate) return phase; }
    }

    public int ProgressPercent
    {
        get { lock (gate) return percent; }
    }

    public string? LastError
    {
        get { lock (gate) return lastError; }
    }

    public WindowsUpdateEvent LastEvent
    {
        get { lock (gate) return lastEvent; }
    }

    /// <summary>A failed check or install can be repeated; a deferred update can be installed.</summary>
    public bool CanRetry =>
        State is WindowsUpdateState.Failed or WindowsUpdateState.UpdateAvailable
            or WindowsUpdateState.Deferred;

    public WindowsUpdateProgress Progress
    {
        get { lock (gate) return new WindowsUpdateProgress(phase, percent, detail); }
    }

    public WindowsUpdateTransition Apply(WindowsUpdateEvent @event)
    {
        lock (gate)
        {
            var transition = WindowsUpdateChannel.Transition(state, @event);
            if (!transition.Accepted)
            {
                return transition;
            }

            state = transition.State;
            lastEvent = @event;
            switch (@event)
            {
                case WindowsUpdateEvent.CheckStarted:
                    phase = WindowsUpdatePhase.Checking;
                    percent = 0;
                    detail = "Checking the update channel.";
                    lastError = null;
                    break;
                case WindowsUpdateEvent.CheckFoundNoUpdate:
                    phase = WindowsUpdatePhase.Idle;
                    percent = 100;
                    detail = "Hisingen is up to date.";
                    lastError = null;
                    break;
                case WindowsUpdateEvent.CheckFoundUpdate:
                    phase = WindowsUpdatePhase.Idle;
                    percent = 100;
                    detail = "An update is available.";
                    lastError = null;
                    break;
                case WindowsUpdateEvent.InstallStarted:
                    phase = WindowsUpdatePhase.Downloading;
                    percent = 0;
                    detail = "Windows is downloading and staging the update.";
                    lastError = null;
                    break;
                case WindowsUpdateEvent.InstallDeferred:
                    phase = WindowsUpdatePhase.Idle;
                    detail = "The update is available when you are ready.";
                    lastError = null;
                    break;
                case WindowsUpdateEvent.InstallAccepted:
                    phase = WindowsUpdatePhase.Submitted;
                    percent = 100;
                    detail = "Windows accepted the update request.";
                    lastError = null;
                    break;
                case WindowsUpdateEvent.Reset:
                    phase = WindowsUpdatePhase.Idle;
                    percent = 0;
                    detail = string.Empty;
                    break;
            }

            return transition;
        }
    }

    /// <summary>Records package-manager progress without allowing a value outside 0–100.</summary>
    public void ReportProgress(int value, WindowsUpdatePhase nextPhase, string? note = null)
    {
        lock (gate)
        {
            percent = Math.Clamp(value, 0, 100);
            if (Enum.IsDefined(nextPhase))
            {
                phase = nextPhase;
            }

            detail = Safe(note);
        }
    }

    /// <summary>
    /// Records a failure in the state the transition table expects. Any exception text is reduced
    /// to one redacted sentence before it can reach a log or a status line.
    /// </summary>
    public void Fail(string? message)
    {
        lock (gate)
        {
            var @event = state == WindowsUpdateState.Installing
                ? WindowsUpdateEvent.InstallFailed
                : WindowsUpdateEvent.CheckFailed;
            var transition = WindowsUpdateChannel.Transition(state, @event);
            if (transition.Accepted)
            {
                state = transition.State;
                lastEvent = @event;
            }

            phase = WindowsUpdatePhase.Failed;
            lastError = Safe(message) is { Length: > 0 } text
                ? text
                : "Windows could not complete the update. Try again.";
            detail = lastError;
        }
    }

    /// <summary>Returns a failed updater to Ready so the next check is an ordinary retry.</summary>
    public WindowsUpdateTransition ResetAfterFailure() => Apply(WindowsUpdateEvent.Reset);

    private static string Safe(string? message) =>
        string.IsNullOrWhiteSpace(message)
            ? string.Empty
            : DiagnosticRedaction.SingleLine(message.Trim());
}
