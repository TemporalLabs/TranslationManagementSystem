using System.Text.RegularExpressions;

namespace Tms.Api.Services;

/// <summary>
/// Last line of defence before a translated value is persisted.
/// The provider path is meant to throw rather than hand back source text, but a value that is
/// obviously not a translation must never reach a target-language column: once written it is
/// non-empty, so the "missing translation" checks in the scheduler and job worker will never
/// look at it again and the cell is wrong forever.
/// </summary>
public static class TranslationSanity
{
    /// <summary>
    /// Languages whose translations are written in a non-Latin script. A value for one of these
    /// that is pure ASCII and contains letters is not a translation.
    /// </summary>
    private static readonly HashSet<string> NonLatinScriptLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "ja", "ko", "zh", "zh-cn", "zh-tw", "ar", "he", "ru", "uk", "bg", "el",
        "th", "hi", "bn", "ta", "te", "kn", "ml", "mr", "gu", "pa", "ne", "si",
        "am", "ka", "hy", "fa", "ur", "my", "km", "lo"
    };

    private static readonly Regex AsciiOnly = new(@"^[\x00-\x7F]*$", RegexOptions.Compiled);
    private static readonly Regex ContainsLetter = new(@"\p{L}", RegexOptions.Compiled);

    /// <summary>
    /// True when <paramref name="translated"/> looks like the untranslated source rather than a translation.
    /// </summary>
    /// <remarks>
    /// Short single-token strings are deliberately allowed through: "OK", "Email", "PDF" and similar
    /// are legitimately identical across many languages, and rejecting them would loop forever.
    /// </remarks>
    public static bool LooksLikeSourceEcho(string sourceText, string translated, string targetLanguage)
    {
        if (string.IsNullOrWhiteSpace(translated) || string.IsNullOrWhiteSpace(sourceText))
        {
            return false;
        }

        if (string.Equals(targetLanguage, "en", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var source = sourceText.Trim();
        var value = translated.Trim();

        if (!string.Equals(source, value, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Identical to the source. Only treat that as an echo when the string is substantial enough
        // that a real translation would almost certainly have differed.
        var isMultiWord = source.Contains(' ', StringComparison.Ordinal);
        return isMultiWord || source.Length >= 12;
    }

    /// <summary>
    /// True when <paramref name="translated"/> violates the expected script for <paramref name="targetLanguage"/>
    /// (e.g. an all-ASCII value returned for Japanese).
    /// </summary>
    public static bool ViolatesExpectedScript(string translated, string targetLanguage)
    {
        if (string.IsNullOrWhiteSpace(translated))
        {
            return false;
        }

        var normalized = (targetLanguage ?? string.Empty).Trim().ToLowerInvariant();
        if (!NonLatinScriptLanguages.Contains(normalized))
        {
            return false;
        }

        var value = translated.Trim();

        // Values with no letters at all are placeholders/numbers ("{count}", "123", "-") and are fine as-is.
        if (!ContainsLetter.IsMatch(value))
        {
            return false;
        }

        return AsciiOnly.IsMatch(value);
    }

    /// <summary>
    /// Returns a reason string when the value must not be persisted, or null when it is acceptable.
    /// </summary>
    public static string? RejectionReason(string sourceText, string translated, string targetLanguage)
    {
        if (LooksLikeSourceEcho(sourceText, translated, targetLanguage))
        {
            return "value identical to source text";
        }

        if (ViolatesExpectedScript(translated, targetLanguage))
        {
            return $"value is ASCII-only but '{targetLanguage}' expects a non-Latin script";
        }

        return null;
    }
}
