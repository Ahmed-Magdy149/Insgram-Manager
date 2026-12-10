using System.Globalization;
using System.Text.RegularExpressions;

namespace Insgram_Manager.Automation.Instagram;

/// <summary>
/// Reads the summary Instagram puts in a profile's description tag, for example:
/// <c>1,234 Followers, 56 Following, 7 Posts - Name (@user) on Instagram: "bio text"</c>.
/// </summary>
public static partial class ProfileDescriptionParser
{
    public static ProfileDetails? Parse(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return null;

        var counts = CountsRegex().Match(description);
        if (!counts.Success)
            return null;

        var name = NameRegex().Match(description);
        var bio = BioRegex().Match(description);

        return new ProfileDetails(
            name.Success ? NullIfEmpty(name.Groups[1].Value) : null,
            bio.Success ? NullIfEmpty(bio.Groups[1].Value) : null,
            ParseCount(counts.Groups[1].Value),
            ParseCount(counts.Groups[2].Value));
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int? ParseCount(string value)
    {
        var text = value.Replace(",", string.Empty).Trim().ToUpperInvariant();
        var factor = text.EndsWith('K') ? 1_000 : text.EndsWith('M') ? 1_000_000 : 1;

        return double.TryParse(text.TrimEnd('K', 'M'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? (int)Math.Min(number * factor, int.MaxValue)
            : null;
    }

    [GeneratedRegex(@"([\d.,]+[KM]?)\s+Followers?,\s+([\d.,]+[KM]?)\s+Following", RegexOptions.IgnoreCase)]
    private static partial Regex CountsRegex();

    [GeneratedRegex(@"(?:Posts?\s+-\s+|videos from\s+)(.*?)\s*\(@", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NameRegex();

    [GeneratedRegex("on Instagram:\\s*[\"“](.*)[\"”]\\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex BioRegex();
}
