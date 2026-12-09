using System.Globalization;

namespace Hisingen.Domain;

/// <summary>
/// The complete jump-list argument contract. Shell storage receives one of these navigation
/// tokens only: a car is addressed by its index in the in-memory fleet, never by provider,
/// account or VIN. These types live in the domain so both the Win32 writer and its tests use the
/// same implementation.
/// </summary>
public static class JumpListTokens
{
    public const string RefreshToken = "jump:refresh";
    public const string NowToken = "jump:now";
    public const string PlanToken = "jump:plan";
    public const string LogToken = "jump:log";
    public const string CarPageToken = "jump:car-page";
    public const string SettingsToken = "jump:settings";
    public const string CarTokenPrefix = "jump:car:";

    public enum JumpAction
    {
        Refresh = 1,
        Plan = 2,
        SwitchCar = 3,
        Now = 4,
        Log = 5,
        CarPage = 6,
        Settings = 7
    }

    /// <summary>A parsed navigation request. CarIndex is -1 for the non-car actions.</summary>
    public readonly record struct JumpArgument(JumpAction Action, int CarIndex);

    public static string CarToken(int index) =>
        CarTokenPrefix + index.ToString(CultureInfo.InvariantCulture);

    public static bool TryParseToken(string? token, out JumpArgument argument)
    {
        argument = default;
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        if (string.Equals(token, RefreshToken, StringComparison.Ordinal))
        {
            argument = new JumpArgument(JumpAction.Refresh, -1);
            return true;
        }

        if (string.Equals(token, NowToken, StringComparison.Ordinal))
        {
            argument = new JumpArgument(JumpAction.Now, -1);
            return true;
        }

        if (string.Equals(token, PlanToken, StringComparison.Ordinal))
        {
            argument = new JumpArgument(JumpAction.Plan, -1);
            return true;
        }

        if (string.Equals(token, LogToken, StringComparison.Ordinal))
        {
            argument = new JumpArgument(JumpAction.Log, -1);
            return true;
        }

        if (string.Equals(token, CarPageToken, StringComparison.Ordinal))
        {
            argument = new JumpArgument(JumpAction.CarPage, -1);
            return true;
        }

        if (string.Equals(token, SettingsToken, StringComparison.Ordinal))
        {
            argument = new JumpArgument(JumpAction.Settings, -1);
            return true;
        }

        if (!token.StartsWith(CarTokenPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var digits = token.AsSpan(CarTokenPrefix.Length);
        if (digits.IsEmpty
            || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            || index < 0)
        {
            return false;
        }

        argument = new JumpArgument(JumpAction.SwitchCar, index);
        return true;
    }

    /// <summary>Keeps a shell-persisted label short, single-line and free of VIN-shaped text.</summary>
    public static string SafeLabel(string? label, int maxLength = 64, string fallback = "Hisingen")
    {
        var scrubbed = DiagnosticRedactor.RedactVins(label ?? string.Empty);
        var visible = new string(scrubbed.Where(character => !char.IsControl(character))
            .Take(maxLength).ToArray()).Trim();
        return visible.Length == 0 ? fallback : visible;
    }
}
