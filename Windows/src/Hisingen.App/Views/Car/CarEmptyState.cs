namespace Hisingen.App.Views.Car;

/// <summary>What the Car page has to say when it holds neither a snapshot nor a factory build.</summary>
public enum CarEmptyKind
{
    /// <summary>Content is present, so no empty state applies.</summary>
    None,
    Loading,
    SignedOut,
    FetchFailed,
    NoVehicle
}

/// <summary>
/// Separates the four reasons the Car page can be empty. A page that has not yet heard from the
/// shell cannot tell them apart, so it stays on the neutral no-vehicle line rather than telling a
/// signed-in reader to sign in.
/// </summary>
public static class CarEmptyStates
{
    public static CarEmptyKind Classify(
        bool hasSnapshot,
        bool hasBuild,
        bool loading,
        bool stateKnown,
        bool signedIn,
        string? fetchError)
    {
        if (hasSnapshot || hasBuild)
        {
            return CarEmptyKind.None;
        }

        if (loading)
        {
            return CarEmptyKind.Loading;
        }

        if (!stateKnown)
        {
            return CarEmptyKind.NoVehicle;
        }

        if (!signedIn)
        {
            return CarEmptyKind.SignedOut;
        }

        return string.IsNullOrWhiteSpace(fetchError) ? CarEmptyKind.NoVehicle : CarEmptyKind.FetchFailed;
    }
}
