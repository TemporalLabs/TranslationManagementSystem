using Microsoft.EntityFrameworkCore;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Services;

/// <param name="Suggestion">A better text, when one is known.</param>
public sealed record QualityIssue(
    string Key,
    string LanguageCode,
    string Issue,
    string Source,
    string Value,
    string Origin,
    string? Note,
    string? Suggestion);

/// <summary>Finds live translations that deserve a look. Reads only; reports at most one issue per cell.</summary>
public static class TranslationQuality
{
    public const string Review = "review";
    public const string Placeholder = "placeholder";
    public const string Untranslated = "untranslated";
    public const string Outdated = "outdated";
    public const string Glossary = "glossary";
    public const string Inconsistent = "inconsistent";

    /// <summary>Someone asked for a new translation and no job has delivered it yet.</summary>
    public const string Waiting = "waiting";

    /// <summary>Single words are left out: "Open" is a verb on one screen and an adjective on another.</summary>
    public static bool IsSentence(string text) => text.Trim().Any(char.IsWhiteSpace);

    public static async Task<List<QualityIssue>> FindAsync(
        TmsDbContext dbContext,
        Guid projectId,
        string? language,
        CancellationToken cancellationToken)
    {
        var baseLanguage = (await dbContext.Projects
            .AsNoTracking()
            .Where(x => x.Id == projectId)
            .Select(x => x.DefaultLanguageCode)
            .SingleAsync(cancellationToken)).Trim().ToLowerInvariant();

        var rows = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && (language == null || x.LanguageCode == language || x.LanguageCode == baseLanguage))
            .ToListAsync(cancellationToken);

        var sources = rows
            .Where(x => x.LanguageCode == baseLanguage && !string.IsNullOrWhiteSpace(x.Value))
            .ToDictionary(x => x.Key, x => TranslationState.Normalize(x.Value).Trim(), StringComparer.Ordinal);
        var cells = rows
            .Where(x => x.LanguageCode != baseLanguage && !string.IsNullOrWhiteSpace(x.Value) && sources.ContainsKey(x.Key))
            .ToList();

        var hints = await TranslationHints.LoadAsync(dbContext, projectId, cancellationToken);
        var usual = UsualTranslations(cells, sources);

        return cells
            .Select(x => Check(x, sources[x.Key], hints, usual))
            .OfType<QualityIssue>()
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .ThenBy(x => x.LanguageCode, StringComparer.Ordinal)
            .ToList();
    }

    private static QualityIssue? Check(
        Translation cell,
        string source,
        TranslationHints hints,
        Dictionary<(string Language, string Source), string> usual)
    {
        var value = TranslationState.Normalize(cell.Value).Trim();

        QualityIssue Issue(string issue, string? note = null, string? suggestion = null) =>
            new(cell.Key, cell.LanguageCode, issue, source, value, cell.Origin.ToString(), note, suggestion);

        if (cell.IssueCode is not null)
        {
            return Issue(cell.IssueCode, cell.IssueNote, cell.Suggestion);
        }

        if (cell.SourceHash == TranslationState.RetranslationRequested)
        {
            return Issue(Waiting);
        }

        if (TranslationState.IsOutdated(cell.Value, cell.SourceHash, source))
        {
            return Issue(Outdated);
        }

        if (cell.CheckedAtUtc is not null)
        {
            return null;
        }

        if (TranslationSanity.ChangesPlaceholders(source, value))
        {
            return Issue(Placeholder);
        }

        var keptTerms = hints.KeptTermsIn(source, cell.LanguageCode);
        if (TranslationSanity.UntranslatedReason(source, value, cell.LanguageCode, keptTerms) is not null)
        {
            return Issue(Untranslated);
        }

        var lostTerm = keptTerms.FirstOrDefault(x => !value.Contains(x, StringComparison.OrdinalIgnoreCase));
        if (lostTerm is not null)
        {
            return Issue(Glossary, $"\"{lostTerm}\" must stay as it is.");
        }

        return usual.TryGetValue((cell.LanguageCode, source), out var usualValue) && usualValue != value
            ? Issue(Inconsistent, "The same text is usually translated differently.", usualValue)
            : null;
    }

    /// <summary>For each repeated sentence, the translation that is approved or used most.</summary>
    private static Dictionary<(string Language, string Source), string> UsualTranslations(
        List<Translation> cells,
        Dictionary<string, string> sources) =>
        cells
            .Where(x => IsSentence(sources[x.Key]) && x.IssueCode is null && !TranslationState.IsOutdated(x.Value, x.SourceHash, sources[x.Key]))
            .GroupBy(x => (x.LanguageCode, sources[x.Key]))
            .ToDictionary(x => x.Key, MostTrusted);

    public static string MostTrusted(IEnumerable<Translation> candidates) =>
        candidates
            .GroupBy(x => TranslationState.Normalize(x.Value).Trim(), StringComparer.Ordinal)
            .OrderByDescending(x => x.Any(y => y.CheckedAtUtc is not null || y.Origin == TranslationOrigin.Human))
            .ThenByDescending(x => x.Count())
            .ThenBy(x => x.Key, StringComparer.Ordinal)
            .First()
            .Key;
}
