using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Insgram_Manager.Services.People;

/// <summary>
/// Text helpers for searching names and bios in Arabic and English.
/// </summary>
public static partial class PeopleText
{
    /// <summary>
    /// Makes spelling variants comparable: ignores case, accents, Arabic diacritics and tatweel,
    /// unifies Arabic letter forms and digits, and folds decorative letters into plain ones.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var result = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormKD))
        {
            if (c == 'ـ' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;

            result.Append(c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ى' => 'ي',
                'ة' => 'ه',
                _ when char.IsDigit(c) => (char)('0' + (int)char.GetNumericValue(c)),
                _ => char.ToLowerInvariant(c)
            });
        }

        return result.ToString();
    }

    public static IReadOnlyList<string> SplitTerms(string? text) =>
        (text ?? string.Empty)
            .Split([',', '،', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Normalize)
            .Where(t => t.Length > 0)
            .Distinct()
            .ToList();

    /// <summary>
    /// Finds an age only when the bio states one ("25 y/o", "25 سنة", "born 2001", "مواليد 2001").
    /// A bare number is never treated as an age.
    /// </summary>
    public static int? FindAge(string? biography, int currentYear)
    {
        var text = Normalize(biography);
        if (text.Length == 0)
            return null;

        var stated = AgeRegex().Match(text);
        if (stated.Success)
            return Plausible(int.Parse(stated.Groups["age"].Value));

        var born = BirthYearRegex().Match(text);
        return born.Success ? Plausible(currentYear - int.Parse(born.Groups["year"].Value)) : null;
    }

    private static int? Plausible(int age) => age is >= 13 and <= 99 ? age : null;

    // "سنه خبره" (years of experience) is a job history, not an age.
    [GeneratedRegex(@"(?<!\d)(?<age>\d{2})\s*(?:y\s*/\s*o\b|y\.o\b|yo\b|yrs?\s+old\b|years?\s+old\b|(?:سنه|عاما?)(?!\p{L})(?!\s*(?:من\s+)?(?:ال)?خبره))|\b(?:age|aged)\s*:?\s*(?<age>\d{2})(?!\d)|(?:عمري|السن|العمر)\s*:?\s*(?<age>\d{2})(?!\d)")]
    private static partial Regex AgeRegex();

    [GeneratedRegex(@"(?:\bborn(?:\s+in)?|مواليد)\s*:?\s*(?:\d{1,2}[/.-]\d{1,2}[/.-])?(?<year>(?:19|20)\d{2})(?!\d)")]
    private static partial Regex BirthYearRegex();
}
