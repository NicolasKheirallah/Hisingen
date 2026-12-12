namespace Hisingen.App.Views;

/// <summary>Why the add-session dialog refuses to save, so it can stay open and name the field.</summary>
internal enum ManualSessionIssue
{
    None,
    EnergyMissing,
    EndBeforeStart
}

/// <summary>Pure rules for the hand-entered session dialog, shared by the dialog and its tests.</summary>
internal static class ManualSessionValidation
{
    /// <summary>
    /// Energy must be a positive, finite figure; an end earlier than the start is refused instead
    /// of being dropped. An end equal to the start means the end was not entered.
    /// </summary>
    internal static ManualSessionIssue Check(double? energyKwh, DateTimeOffset started, DateTimeOffset ended)
    {
        if (energyKwh is not { } energy || !double.IsFinite(energy) || energy <= 0)
        {
            return ManualSessionIssue.EnergyMissing;
        }

        return ended < started ? ManualSessionIssue.EndBeforeStart : ManualSessionIssue.None;
    }
}
