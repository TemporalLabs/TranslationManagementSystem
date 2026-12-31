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
        if (!ContainsLetter.IsMatch(Placeholder.Replace(value, string.Empty)))
        {
            return false;
        }

        return AsciiOnly.IsMatch(value);
    }

    private static readonly Regex Placeholder = new(
        @"\{\{[^{}]+\}\}|\{[^{}]+\}|%(?:\d+\$)?[sd](?![A-Za-z])|</?[A-Za-z][^<>]*>",
        RegexOptions.Compiled);

    private static readonly Regex IcuArgument = new(
        @"\{\s*(\w+)\s*,\s*(plural|select|selectordinal)\s*,",
        RegexOptions.Compiled);

    /// <summary>
    /// True when the translation lost, renamed, repeated or invented a placeholder or HTML tag.
    /// Order is free, because languages reorder them.
    /// </summary>
    public static bool ChangesPlaceholders(string sourceText, string translated)
    {
        // The branches of an ICU message hold translatable text in braces, so only its arguments are compared.
        var tokens = IcuArgument.IsMatch(sourceText) || IcuArgument.IsMatch(translated)
            ? (Func<string, IEnumerable<string>>)(text => IcuArgument.Matches(text).Select(x => $"{x.Groups[1].Value},{x.Groups[2].Value}"))
            : text => Placeholder.Matches(text).Select(x => NormalizePlaceholder(x.Value));

        return !tokens(sourceText).Order(StringComparer.Ordinal)
            .SequenceEqual(tokens(translated).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    private static string NormalizePlaceholder(string token)
    {
        if (token[0] != '<')
        {
            return string.Concat(token.Where(x => !char.IsWhiteSpace(x)));
        }

        // Attributes such as title="..." may be translated, so a tag is compared by name only.
        var nameStart = token[1] == '/' ? 2 : 1;
        var name = token[nameStart..].TakeWhile(char.IsLetterOrDigit);
        return token[..nameStart] + string.Concat(name).ToLowerInvariant();
    }

    /// <summary>
    /// Returns a reason string when the value must not be persisted, or null when it is acceptable.
    /// </summary>
    /// <param name="keptTerms">Glossary terms that stay as they are, so they do not count as untranslated text.</param>
    public static string? RejectionReason(
        string sourceText,
        string translated,
        string targetLanguage,
        IReadOnlyCollection<string>? keptTerms = null)
    {
        if (ChangesPlaceholders(sourceText, translated))
        {
            return "placeholders or tags do not match the source text";
        }

        return UntranslatedReason(sourceText, translated, targetLanguage, keptTerms);
    }

    /// <summary>False when nothing is left to translate besides placeholders, tags, numbers and kept terms.</summary>
    public static bool HasWords(string sourceText, IReadOnlyCollection<string>? keptTerms = null) =>
        ContainsLetter.IsMatch((keptTerms ?? []).Aggregate(
            Placeholder.Replace(sourceText, string.Empty),
            (text, term) => text.Replace(term, string.Empty, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The part of <see cref="RejectionReason"/> that detects text left in the source language.</summary>
    public static string? UntranslatedReason(
        string sourceText,
        string translated,
        string targetLanguage,
        IReadOnlyCollection<string>? keptTerms = null)
    {
        if (!HasWords(sourceText, keptTerms))
        {
            return null;
        }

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
