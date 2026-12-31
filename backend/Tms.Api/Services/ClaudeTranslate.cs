using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Services;

/// <summary>The texts that need translating, each listed once for all languages and keys that need it.</summary>
public sealed record TranslatePack(
    string Format,
    Guid ProjectId,
    string SourceLanguage,
    IReadOnlyList<TranslateTerm> Glossary,
    IReadOnlyList<TranslateItem> Items);

/// <param name="Language">Empty: every language.</param>
/// <param name="Translation">Empty: keep the term as it is.</param>
public sealed record TranslateTerm(string Term, string Language, string Translation);

public sealed record TranslateItem(
    string Id,
    string Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Context,
    IReadOnlyList<string> Languages);

/// <param name="Filled">Cells the server filled itself, so nobody has to translate them.</param>
/// <param name="Pack">Null when nothing is left to translate.</param>
public sealed record TranslateExport(int Filled, Guid? BatchId, TranslatePack? Pack);

/// <summary>Claude's translations by language and item id. They come from outside, so nothing in them is trusted.</summary>
public sealed record TranslateResults(string? Format, Guid ProjectId, Dictionary<string, Dictionary<string, string?>?>? Translations);

/// <param name="Stale">Answers for texts that changed or were filled after the export.</param>
/// <param name="Kept">Accepted texts that stay in the source language on purpose.</param>
public sealed record TranslateOutcome(Guid? BatchId, int Accepted, int Stale, int Kept, int Rejected, IReadOnlyList<TranslateChange> Items);

/// <param name="Problem">Why the text was rejected, or null.</param>
public sealed record TranslateChange(string Key, string Language, string Source, string Text, string? Problem);

/// <summary>
/// Exports missing texts for a person to translate with their own Claude, and imports the answers.
/// The server itself never calls Claude.
/// </summary>
public sealed class ClaudeTranslate(TmsDbContext dbContext, TranslationWriter writer)
{
    public const string ResultsFormat = "tms-translate-results/1";

    private const int MaxTextLength = 4000;

    /// <summary>What Claude answers when a text, such as "SMS", stays as it is.</summary>
    private const string Keep = "=";

    /// <summary>
    /// First fills what needs no translator: sentences that are already translated under another key,
    /// and texts without words. Then lists the rest.
    /// </summary>
    /// <exception cref="ArgumentException">A language does not belong to the project.</exception>
    public async Task<TranslateExport> ExportAsync(Guid projectId, IReadOnlyCollection<string> languages, CancellationToken cancellationToken)
    {
        var (baseLanguage, cells) = await FindMissingAsync(projectId, languages, cancellationToken);
        var hints = await TranslationHints.LoadAsync(dbContext, projectId, cancellationToken);
        var known = await TranslationReuse.FindKnownAsync(
            dbContext,
            projectId,
            baseLanguage,
            cells.GroupBy(x => x.Language).ToDictionary(x => x.Key, x => x.ToDictionary(y => y.Key, y => y.Source, StringComparer.Ordinal), StringComparer.Ordinal),
            cancellationToken);

        var fills = new List<TranslationWrite>();
        var open = new List<Cell>();
        foreach (var cell in cells)
        {
            var text = cell.RequestedAgain ? null
                : TranslationSanity.HasWords(cell.Source, hints.KeptTermsIn(cell.Source, cell.Language)) ? known.GetValueOrDefault((cell.Language, cell.Source))
                : cell.Source;
            if (text is null)
            {
                open.Add(cell);
            }
            else
            {
                fills.Add(new TranslationWrite(cell.Key, cell.Language, text, cell.Source));
            }
        }

        var saved = fills.Count == 0 ? null : await writer.SaveAsync(projectId, fills, TranslationOrigin.Machine, cancellationToken: cancellationToken);
        var filled = saved is null ? 0 : saved.Inserted + saved.Updated;
        if (open.Count == 0)
        {
            return new TranslateExport(filled, saved?.BatchId, null);
        }

        var items = open
            .GroupBy(x => x.ItemId, StringComparer.Ordinal)
            .Select(x => new TranslateItem(
                x.Key,
                x.First().Source,
                ContextFor(x.Select(y => y.Key).Distinct(StringComparer.Ordinal), x.First().Source, hints),
                x.Select(y => y.Language).Distinct(StringComparer.Ordinal).ToList()))
            .ToList();
        var glossary = open
            .GroupBy(x => x.Language)
            .SelectMany(x => hints.TermsIn(x.Select(y => y.Source).Distinct(StringComparer.Ordinal).ToList(), x.Key))
            .Select(x => new TranslateTerm(x.Term, x.LanguageCode, x.Translation))
            .Distinct()
            .ToList();

        return new TranslateExport(filled, saved?.BatchId, new TranslatePack("tms-translate/1", projectId, baseLanguage, glossary, items));
    }

    /// <summary>Checks each translation and, when <paramref name="apply"/> is set, saves the good ones.</summary>
    /// <exception cref="ArgumentException">The file is not a translation of this project.</exception>
    public async Task<TranslateOutcome> ImportAsync(Guid projectId, TranslateResults results, bool apply, CancellationToken cancellationToken)
    {
        if (results.Format != ResultsFormat || results.Translations is null)
        {
            throw new ArgumentException("This is not a file with Claude's translations.");
        }

        if (results.ProjectId != projectId)
        {
            throw new ArgumentException("This file belongs to another project.");
        }

        var (_, cells) = await FindMissingAsync(projectId, results.Translations.Keys, cancellationToken);
        var hints = await TranslationHints.LoadAsync(dbContext, projectId, cancellationToken);
        var cellsByItem = cells.ToLookup(x => (x.Language, x.ItemId));
        var writes = new List<TranslationWrite>();
        var changes = new List<TranslateChange>();
        int stale = 0, kept = 0;

        foreach (var (rawLanguage, texts) in results.Translations)
        {
            var language = NormalizeLanguage(rawLanguage);
            foreach (var (itemId, answer) in texts ?? [])
            {
                var matches = cellsByItem[(language, itemId)].ToList();
                if (matches.Count == 0)
                {
                    stale++;
                    continue;
                }

                var source = matches[0].Source;
                var text = answer?.Trim() ?? string.Empty;
                var keep = text == Keep;
                text = keep ? source : text;
                var problem = text.Length == 0 ? "The translation is missing."
                    : text.Length > MaxTextLength ? $"The translation is longer than {MaxTextLength} characters."
                    : keep ? null
                    : TranslationSanity.RejectionReason(source, text, language, hints.KeptTermsIn(source, language));

                changes.AddRange(matches.Select(x => new TranslateChange(x.Key, language, source, text, problem)));
                if (problem is null)
                {
                    kept += keep ? matches.Count : 0;
                    writes.AddRange(matches.Select(x => new TranslationWrite(x.Key, language, text, source)));
                }
            }
        }

        Guid? batchId = apply && writes.Count > 0
            ? (await writer.SaveAsync(projectId, writes, TranslationOrigin.Claude, cancellationToken: cancellationToken)).BatchId
            : null;

        return new TranslateOutcome(batchId, writes.Count, stale, kept, changes.Count - writes.Count, changes);
    }

    private async Task<(string BaseLanguage, List<Cell> Cells)> FindMissingAsync(
        Guid projectId, IEnumerable<string> languages, CancellationToken cancellationToken)
    {
        var baseLanguage = NormalizeLanguage(await dbContext.Projects
            .AsNoTracking()
            .Where(x => x.Id == projectId)
            .Select(x => x.DefaultLanguageCode)
            .SingleAsync(cancellationToken));
        var projectLanguages = await dbContext.ProjectLanguages.Where(x => x.ProjectId == projectId).Select(x => x.LanguageCode)
            .Union(dbContext.Translations.Where(x => x.ProjectId == projectId).Select(x => x.LanguageCode))
            .ToListAsync(cancellationToken);
        var targets = languages.Select(NormalizeLanguage).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        // A typing mistake must not create a new language.
        if (targets.FirstOrDefault(x => x == baseLanguage || !projectLanguages.Contains(x)) is { } wrong)
        {
            throw new ArgumentException($"'{wrong}' is not a target language of this project.");
        }

        var rows = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && (x.LanguageCode == baseLanguage || targets.Contains(x.LanguageCode)))
            .Select(x => new { x.Key, x.LanguageCode, x.Value, x.Origin, x.SourceHash })
            .ToListAsync(cancellationToken);
        var existing = rows.ToDictionary(x => (x.Key, x.LanguageCode));

        var cells = new List<Cell>();
        foreach (var row in rows.Where(x => x.LanguageCode == baseLanguage && !string.IsNullOrWhiteSpace(x.Value)).OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var source = TranslationState.Normalize(row.Value).Trim();
            var itemId = ItemId(row.Key, source);
            foreach (var language in targets)
            {
                var target = existing.GetValueOrDefault((row.Key, language));
                if (target is null || TranslationState.NeedsTranslation(target.Value, target.Origin, target.SourceHash, source))
                {
                    cells.Add(new Cell(itemId, row.Key, language, source, target?.SourceHash == TranslationState.RetranslationRequested));
                }
            }
        }

        return (baseLanguage, cells);
    }

    /// <summary>
    /// Made from the source text, so an answer about a text that changed matches nothing. A single
    /// word also depends on its key, because "Open" is not translated the same everywhere.
    /// </summary>
    private static string ItemId(string key, string source) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(TranslationQuality.IsSentence(source) ? source : $"{key}\0{source}")))[..12].ToLowerInvariant();

    private static string? ContextFor(IEnumerable<string> keys, string source, TranslationHints hints)
    {
        var isSentence = TranslationQuality.IsSentence(source);
        var parts = keys
            .Select(x => (Key: x, Note: hints.NoteFor(x)))
            .Select(x => isSentence ? x.Note : x.Note is null ? x.Key : $"{x.Key}: {x.Note}")
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static string NormalizeLanguage(string language) => language.Trim().ToLowerInvariant();

    private sealed record Cell(string ItemId, string Key, string Language, string Source, bool RequestedAgain);
}
