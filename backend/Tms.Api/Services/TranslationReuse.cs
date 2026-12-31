using Microsoft.EntityFrameworkCore;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Services;

/// <summary>Finds translations that already exist, so nobody is asked, or paid, for them twice.</summary>
public static class TranslationReuse
{
    /// <summary>
    /// Existing translations of the same sentences elsewhere in the project. Reusing them saves
    /// requests and keeps the wording consistent.
    /// </summary>
    public static async Task<Dictionary<(string Language, string Source), string>> FindKnownAsync(
        TmsDbContext dbContext,
        Guid projectId,
        string baseLanguage,
        Dictionary<string, Dictionary<string, string>> missingByLanguage,
        CancellationToken cancellationToken)
    {
        var sentences = missingByLanguage.Values
            .SelectMany(x => x.Values)
            .Where(TranslationQuality.IsSentence)
            .ToHashSet(StringComparer.Ordinal);
        if (sentences.Count == 0)
        {
            return [];
        }

        var sources = (await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && x.LanguageCode == baseLanguage)
            .Select(x => new { x.Key, x.Value })
            .ToListAsync(cancellationToken))
            .Select(x => new { x.Key, Text = TranslationState.Normalize(x.Value).Trim() })
            .Where(x => sentences.Contains(x.Text))
            .ToDictionary(x => x.Key, x => x.Text, StringComparer.Ordinal);

        var keys = sources.Keys.ToArray();
        var languages = missingByLanguage.Keys.ToArray();
        var candidates = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && languages.Contains(x.LanguageCode) && keys.Contains(x.Key) && x.IssueCode == null)
            .ToListAsync(cancellationToken);

        return candidates
            .Where(x => !string.IsNullOrWhiteSpace(x.Value)
                && !TranslationState.IsOutdated(x.Value, x.SourceHash, sources[x.Key])
                && TranslationSanity.RejectionReason(sources[x.Key], x.Value, x.LanguageCode) is null)
            .GroupBy(x => (x.LanguageCode, sources[x.Key]))
            .ToDictionary(x => x.Key, TranslationQuality.MostTrusted);
    }
}
