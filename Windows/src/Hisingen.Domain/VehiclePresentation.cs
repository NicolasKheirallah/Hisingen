namespace Hisingen.Domain;

/// <summary>The label formats the Appearance settings write.</summary>
public enum VehicleLabelFormat
{
    ModelAndYear,
    Registration,
    Nickname,
    ModelOnly,
    NicknameAndRegistration,
    RegistrationAndModel
}

/// <summary>
/// The title and badge rules the Appearance cards promise. Redaction always wins: a redacted
/// title is the model name (or the brand when no model is known), and no plate is drawn.
/// </summary>
public static class VehiclePresentation
{
    public static VehicleLabelFormat ParseLabelFormat(string? value) => value switch
    {
        "registration" => VehicleLabelFormat.Registration,
        "nickname" => VehicleLabelFormat.Nickname,
        "model-only" => VehicleLabelFormat.ModelOnly,
        "nickname-and-registration" => VehicleLabelFormat.NicknameAndRegistration,
        "registration-and-model" => VehicleLabelFormat.RegistrationAndModel,
        _ => VehicleLabelFormat.ModelAndYear
    };

    /// <summary>
    /// The Now hero title. The first value the chosen format can show wins; with none, the brand
    /// name is the last resort rather than a blank header.
    /// </summary>
    public static string Title(
        VehicleLabelFormat format,
        string? nickname,
        string? registration,
        string? model,
        string? modelYear,
        string fallbackBrand,
        bool redacted)
    {
        var nick = Clean(nickname);
        var reg = Clean(registration);
        var cleanModel = Clean(model);
        var year = Clean(modelYear);
        var modelAndYear = string.Join(" · ",
            new[] { cleanModel, year }.Where(value => value.Length > 0));
        if (redacted)
        {
            return cleanModel.Length > 0 ? cleanModel : Clean(fallbackBrand);
        }

        string? both = null;
        string[] order;
        switch (format)
        {
            case VehicleLabelFormat.Registration:
                order = [reg, nick, modelAndYear, cleanModel];
                break;
            case VehicleLabelFormat.Nickname:
                order = [nick, reg, modelAndYear, cleanModel];
                break;
            case VehicleLabelFormat.ModelOnly:
                order = [cleanModel, modelAndYear, nick, reg];
                break;
            case VehicleLabelFormat.NicknameAndRegistration:
                both = nick.Length > 0 && reg.Length > 0 ? $"{nick} ({reg})" : null;
                order = [nick, reg, modelAndYear];
                break;
            case VehicleLabelFormat.RegistrationAndModel:
                both = reg.Length > 0 && cleanModel.Length > 0 ? $"{reg} · {cleanModel}" : null;
                order = [reg, modelAndYear, nick];
                break;
            default:
                order = [modelAndYear, cleanModel, nick, reg];
                break;
        }

        if (both is not null)
        {
            return both;
        }

        foreach (var value in order)
        {
            if (value.Length > 0)
            {
                return value;
            }
        }

        return Clean(fallbackBrand);
    }

    /// <summary>The model badge is hidden when the title already names the model.</summary>
    public static string? ModelBadge(string title, string? model, string? modelYear)
    {
        var name = Clean(model);
        if (name.Length == 0 || title.Contains(name, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var year = Clean(modelYear);
        return year.Length == 0 ? name : name + " · " + year;
    }

    /// <summary>The plate badge is hidden under redaction or when the title already contains it.</summary>
    public static string? RegistrationBadge(string title, string? registration, bool redacted)
    {
        var plate = Clean(registration);
        if (redacted || plate.Length == 0
            || title.Contains(plate, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return plate;
    }

    private static string Clean(string? value) => value?.Trim() ?? string.Empty;
}
