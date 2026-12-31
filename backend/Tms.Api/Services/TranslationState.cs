using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Services;

/// <summary>The one definition of which cells are outdated and which ones need translating.</summary>
public static class TranslationState
{
    /// <summary>A source hash that matches no text: the cell is live, but someone asked for a new translation.</summary>
    public const string RetranslationRequested = "";

    public static string HashSource(string source) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(source).Trim())));

    /// <summary>True when the default-language text changed after this value was made from it.</summary>
    public static bool IsOutdated(string? value, string? sourceHash, string? source) =>
        !string.IsNullOrWhiteSpace(value)
        && !string.IsNullOrWhiteSpace(source)
        && sourceHash is not null
        && sourceHash != HashSource(source);

    /// <summary>
    /// True for a blank cell, and for an outdated one that a machine wrote. Outdated text from a
    /// person, an import or an unknown author is only reported, never replaced.
    /// </summary>
    public static bool NeedsTranslation(string? value, TranslationOrigin origin, string? sourceHash, string? source) =>
        string.IsNullOrWhiteSpace(value)
        || (origin is TranslationOrigin.Machine or TranslationOrigin.Claude && IsOutdated(value, sourceHash, source));

    /// <summary>Source texts, by key, that at least one of the target languages needs translated.</summary>
    public static async Task<Dictionary<string, string>> FindTextsToTranslateAsync(
        TmsDbContext dbContext,
        Guid projectId,
        string baseLanguage,
        IReadOnlyCollection<string> targetLanguages,
        CancellationToken cancellationToken)
    {
        var baseRows = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && x.LanguageCode == baseLanguage)
            .Select(x => new { x.Key, x.Value })
            .ToListAsync(cancellationToken);

        var targetRows = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && targetLanguages.Contains(x.LanguageCode))
            .Select(x => new { x.Key, x.LanguageCode, x.Value, x.Origin, x.SourceHash })
            .ToListAsync(cancellationToken);
        var targetsByKey = targetRows.ToLookup(x => x.Key, StringComparer.Ordinal);

        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in baseRows)
        {
            var source = Normalize(row.Value).Trim();
            if (source.Length == 0)
            {
                continue;
            }

            var targets = targetsByKey[row.Key].ToDictionary(x => x.LanguageCode, StringComparer.Ordinal);
            if (targetLanguages.Any(language =>
                !targets.TryGetValue(language, out var target)
                || NeedsTranslation(target.Value, target.Origin, target.SourceHash, source)))
            {
                texts[row.Key] = source;
            }
        }

        return texts;
    }

    /// <summary>Decodes escape sequences that older imports stored literally.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value ?? string.Empty;
        }

        if (!value.Contains("\\u", StringComparison.Ordinal)
            && !value.Contains("\\x", StringComparison.Ordinal)
            && !value.Contains("\\\"", StringComparison.Ordinal))
        {
            return value;
        }

        try
        {
            return Regex.Unescape(value);
        }
        catch
        {
            return value;
        }
    }
}
