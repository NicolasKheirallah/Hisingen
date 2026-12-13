using Hisingen.Persistence.History;
using Hisingen.Persistence.Refresh;

namespace Hisingen.App;

public partial class App
{
    /// <summary>
    /// The first content of a cold start. With a restorable account the shell shows the last cached
    /// reading, labelled with its age, while discovery runs; without a cache it says it is loading.
    /// Only a launch with nothing to restore shows the signed-out state.
    /// </summary>
    private void PresentStartupLanding()
    {
        var restorable = accounts?.Restorable() ?? [];
        if (restorable.Count == 0 || dispatcher is null || !dispatcher.HasThreadAccess)
        {
            PresentUnavailable();
            return;
        }

        var landing = history is { } store && providers is { } registry
            ? StartupLanding.Find(store.LatestCachedScopes(), restorable,
                new HistorySnapshotCache(store), registry.Fleet.IsVisible)
            : null;
        if (landing?.Scope is { } scope && accounts is not null)
        {
            accounts.PreferredVehicle = scope;
        }

        var snapshot = Project(landing ?? SessionRefreshResult.NotSelected,
            landing is null ? new ShellHistoryData([], [], [], null) : ReadHistory(landing));

        // Presented directly, not queued: the first painted frame already has this content.
        Present(snapshot with { Now = snapshot.Now with { IsLoading = true, IsSignedIn = true } });
    }

    /// <summary>A restore that ends without a car must not leave the landing loading forever.</summary>
    private async Task SettleStartupLandingAsync(Task restore)
    {
        await restore;
        Enqueue(() =>
        {
            if (session?.SelectedScope() is not null || lastSnapshot is not { Now.IsLoading: true } current)
            {
                return;
            }

            if (accounts?.LastFailure is null)
            {
                PresentUnavailable();
                return;
            }

            var signInNeeded = accounts.Restorable().Count == 0;
            Present(current with
            {
                Now = current.Now with
                {
                    IsLoading = false,
                    IsOffline = current.Result.Selected,
                    ErrorText = signInNeeded
                        ? Localized("AccountSignInRequired", "The sign-in has expired. Sign in again.")
                        : Localized("NowRefreshFailed",
                            "The vehicle could not be reached. No new readings were shown.")
                }
            });
        });
    }

    /// <summary>True when discovery failed for an account whose grant is still stored.</summary>
    private bool AccountRestoreNeedsRetry() =>
        startupAccountRestore.IsCompleted && accounts is { LastFailure: not null }
        && accounts.Restorable().Count > 0;
}
