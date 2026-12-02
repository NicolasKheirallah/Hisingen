using System.Text.RegularExpressions;

namespace Hisingen.Domain;

/// <summary>Which shipped outline belongs to a reported model name.</summary>
public static class PolestarOutlines
{
    /// <summary>The SVG file name for a Polestar 2, 3 or 4; null for any other or unknown model.</summary>
    public static string? AssetFor(string? modelName)
    {
        if (modelName is null)
        {
            return null;
        }

        var match = Regex.Match(
            modelName, @"polestar\s*([234])(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return !match.Success
            ? null
            : match.Groups[1].Value switch
            {
                "2" => "polestar_outline.svg",
                "3" => "Polestar3silhouette.svg",
                _ => "Polestar4silhouette.svg"
            };
    }
}
