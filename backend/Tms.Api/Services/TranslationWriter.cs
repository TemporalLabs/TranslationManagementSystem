using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Services;

/// <param name="SourceText">The text a machine translated, so a result made from an old text is dropped.</param>
public sealed record TranslationWrite(string Key, string Language, string Value, string? SourceText = null);

public sealed record WriteResult(Guid BatchId, int Inserted, int Updated, int Skipped);

public sealed record CellRef(string Key, string LanguageCode);

/// <summary>The outcome of checking one cell. Without an issue, the current value is approved.</summary>
public sealed record CellCheck(string Key, string LanguageCode, string? IssueCode = null, string? IssueNote = null, string? Suggestion = null);

public sealed record DeleteResult(Guid BatchId, int Deleted);

/// <param name="Skipped">Cells left alone because they changed again after the batch.</param>
public sealed record UndoResult(Guid BatchId, int Restored, int Skipped);

/// <summary>
/// The only code that changes translations. It keeps the value, its origin and source, the history
/// and the client cache consistent.
/// </summary>
public sealed class TranslationWriter(TmsDbContext dbContext, IMemoryCache cache)
{
    public async Task<WriteResult> SaveAsync(
        Guid projectId,
        IReadOnlyCollection<TranslationWrite> writes,
        TranslationOrigin origin,
        Guid? batchId = null,
        CancellationToken cancellationToken = default)
    {
        var batch = await LoadAsync(projectId, batchId, writes.Select(x => x.Key), cancellationToken);
        int inserted = 0, updated = 0, skipped = 0;

        // Default-language texts first: the other languages are compared with the new text.
        foreach (var write in writes.OrderBy(x => x.Language == batch.BaseLanguage ? 0 : 1))
        {
            var row = batch.Find(write.Key, write.Language);
            var isBase = write.Language == batch.BaseLanguage;
            var source = isBase ? null : batch.SourceFor(write.Key) ?? write.SourceText;
            var sourceHash = string.IsNullOrWhiteSpace(source) ? null : TranslationState.HashSource(source);

            if (origin == TranslationOrigin.Machine && !isBase)
            {
                var sourceChanged = write.SourceText is not null && sourceHash != TranslationState.HashSource(write.SourceText);
                var stillNeeded = row is null
                    || TranslationState.NeedsTranslation(row.Value, row.Origin, row.SourceHash, source);
                if (sourceChanged || !stillNeeded)
                {
                    skipped++;
                    continue;
                }
            }

            if (row is not null && row.Value == write.Value)
            {
                if (origin is TranslationOrigin.Machine or TranslationOrigin.Claude)
                {
                    // The provider confirmed the text, so it is no longer outdated.
                    row.SourceHash = sourceHash;
                }

                skipped++;
                continue;
            }

            if (row is null)
            {
                inserted++;
            }
            else
            {
                updated++;
            }

            batch.Set(write.Key, write.Language, write.Value, origin, sourceHash, changedBy: origin);
        }

        await CommitAsync(projectId, cancellationToken);
        return new WriteResult(batch.Id, inserted, updated, skipped);
    }

    public Task<DeleteResult> DeleteKeyAsync(Guid projectId, string key, CancellationToken cancellationToken = default) =>
        DeleteAsync(projectId, dbContext.Translations.Where(x => x.ProjectId == projectId && x.Key == key), cancellationToken);

    public Task<DeleteResult> DeleteLanguageAsync(Guid projectId, string language, CancellationToken cancellationToken = default) =>
        DeleteAsync(projectId, dbContext.Translations.Where(x => x.ProjectId == projectId && x.LanguageCode == language), cancellationToken);

    /// <summary>
    /// Puts every cell of a batch back to its value before the batch. The undo is a batch of its own,
    /// so it can be undone too. Returns null when the project has no such batch.
    /// </summary>
    public async Task<UndoResult?> UndoAsync(Guid projectId, Guid batchId, CancellationToken cancellationToken = default)
    {
        var changes = await dbContext.TranslationHistory
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && x.BatchId == batchId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

        if (changes.Count == 0)
        {
            return null;
        }

        var batch = await LoadAsync(projectId, null, changes.Select(x => x.Key), cancellationToken);
        int restored = 0, skipped = 0;

        foreach (var cell in changes.GroupBy(x => CellId(x.Key, x.LanguageCode), StringComparer.OrdinalIgnoreCase))
        {
            var before = cell.First();
            if (batch.Find(before.Key, before.LanguageCode)?.Value != cell.Last().NewValue)
            {
                skipped++;
                continue;
            }

            var origin = before.OldOrigin;
            var sourceHash = before.OldSourceHash;
            if (before.Origin is TranslationOrigin.Machine or TranslationOrigin.Claude && !string.IsNullOrWhiteSpace(before.OldValue))
            {
                // Someone preferred the old text to the machine's. As machine text it would be
                // outdated, and the next run would replace it again.
                origin = TranslationOrigin.Human;
                if (sourceHash == TranslationState.RetranslationRequested)
                {
                    sourceHash = null;
                }
            }

            batch.Set(before.Key, before.LanguageCode, before.OldValue, origin, sourceHash, TranslationOrigin.Human, isUndo: true);
            restored++;
        }

        await CommitAsync(projectId, cancellationToken);
        return new UndoResult(batch.Id, restored, skipped);
    }

    /// <summary>
    /// Hands outdated texts of unknown origin to the translation pipeline, which otherwise keeps them.
    /// Their values stay live until a new translation replaces them.
    /// </summary>
    public async Task<int> ReleaseOutdatedUnknownAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var baseLanguage = await GetBaseLanguageAsync(projectId, cancellationToken);
        var sources = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && x.LanguageCode == baseLanguage)
            .ToDictionaryAsync(x => x.Key, x => x.Value, cancellationToken);
        var candidates = await dbContext.Translations
            .Where(x => x.ProjectId == projectId && x.Origin == TranslationOrigin.Unknown && x.SourceHash != null)
            .ToListAsync(cancellationToken);

        var outdated = candidates
            .Where(x => TranslationState.IsOutdated(x.Value, x.SourceHash, sources.GetValueOrDefault(x.Key)))
            .ToList();
        outdated.ForEach(x => x.Origin = TranslationOrigin.Machine);

        await CommitAsync(projectId, cancellationToken);
        return outdated.Count;
    }

    /// <summary>Records check results. An approved value also counts as up to date with the source text.</summary>
    public async Task<int> SetChecksAsync(Guid projectId, IReadOnlyCollection<CellCheck> checks, CancellationToken cancellationToken = default)
    {
        var batch = await LoadAsync(projectId, null, checks.Select(x => x.Key), cancellationToken);
        var changed = 0;

        foreach (var check in checks)
        {
            if (check.LanguageCode == batch.BaseLanguage
                || batch.Find(check.Key, check.LanguageCode) is not { } row
                || string.IsNullOrWhiteSpace(row.Value))
            {
                continue;
            }

            row.IssueCode = check.IssueCode;
            row.IssueNote = check.IssueNote;
            row.Suggestion = check.Suggestion;
            row.CheckedAtUtc = check.IssueCode is null ? DateTime.UtcNow : null;
            if (check.IssueCode is null && batch.SourceFor(check.Key) is { } source)
            {
                row.SourceHash = TranslationState.HashSource(source);
            }

            changed++;
        }

        await CommitAsync(projectId, cancellationToken);
        return changed;
    }

    /// <summary>Queues live cells for a new machine translation, whoever wrote them.</summary>
    public async Task<int> RequestRetranslationAsync(Guid projectId, IReadOnlyCollection<CellRef> cells, CancellationToken cancellationToken = default)
    {
        var batch = await LoadAsync(projectId, null, cells.Select(x => x.Key), cancellationToken);
        var changed = 0;

        foreach (var cell in cells)
        {
            if (cell.LanguageCode == batch.BaseLanguage
                || batch.SourceFor(cell.Key) is null
                || batch.Find(cell.Key, cell.LanguageCode) is not { } row)
            {
                continue;
            }

            row.Origin = TranslationOrigin.Machine;
            row.SourceHash = TranslationState.RetranslationRequested;
            row.CheckedAtUtc = null;
            changed++;
        }

        await CommitAsync(projectId, cancellationToken);
        return changed;
    }

    private async Task<DeleteResult> DeleteAsync(Guid projectId, IQueryable<Translation> which, CancellationToken cancellationToken)
    {
        var batchId = Guid.NewGuid();
        var rows = await which.ToListAsync(cancellationToken);

        foreach (var row in rows)
        {
            AddHistory(dbContext, projectId, batchId, row.Key, row.LanguageCode, row, newValue: null, TranslationOrigin.Human);
        }

        dbContext.Translations.RemoveRange(rows);
        await CommitAsync(projectId, cancellationToken);
        return new DeleteResult(batchId, rows.Count);
    }

    private async Task<Batch> LoadAsync(Guid projectId, Guid? batchId, IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        var distinctKeys = keys.Distinct(StringComparer.Ordinal).ToArray();
        var baseLanguage = await GetBaseLanguageAsync(projectId, cancellationToken);
        var rows = await dbContext.Translations
            .Where(x => x.ProjectId == projectId && distinctKeys.Contains(x.Key))
            .ToListAsync(cancellationToken);

        return new Batch(dbContext, projectId, batchId ?? Guid.NewGuid(), baseLanguage, rows);
    }

    private async Task<string> GetBaseLanguageAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var language = await dbContext.Projects
            .AsNoTracking()
            .Where(x => x.Id == projectId)
            .Select(x => x.DefaultLanguageCode)
            .SingleOrDefaultAsync(cancellationToken);

        return (language ?? string.Empty).Trim().ToLowerInvariant();
    }

    private async Task CommitAsync(Guid projectId, CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            // A job uses one context for a long time. Forgetting the rows makes the next batch read
            // them again, and stops a rejected row from failing every later save.
            foreach (var entry in dbContext.ChangeTracker.Entries().ToList())
            {
                if (entry.Entity is Translation or TranslationHistory)
                {
                    entry.State = EntityState.Detached;
                }
            }

            TranslationCache.Clear(cache, projectId);
        }
    }

    private static void AddHistory(
        TmsDbContext dbContext, Guid projectId, Guid batchId, string key, string language, Translation? before, string? newValue, TranslationOrigin changedBy, bool isUndo = false) =>
        dbContext.TranslationHistory.Add(new TranslationHistory
        {
            ProjectId = projectId,
            BatchId = batchId,
            Key = key,
            LanguageCode = language,
            OldValue = before?.Value,
            OldOrigin = before?.Origin ?? TranslationOrigin.Unknown,
            OldSourceHash = before?.SourceHash,
            NewValue = newValue,
            Origin = changedBy,
            IsUndo = isUndo,
            CreatedAtUtc = DateTime.UtcNow
        });

    // MySQL compares keys without case, so "Home" and "home" are the same cell.
    private static string CellId(string key, string language) => $"{key}::{language}";

    private sealed class Batch(TmsDbContext dbContext, Guid projectId, Guid id, string baseLanguage, List<Translation> loaded)
    {
        private readonly Dictionary<string, Translation> cells =
            loaded.ToDictionary(x => CellId(x.Key, x.LanguageCode), StringComparer.OrdinalIgnoreCase);

        private readonly ILookup<string, Translation> loadedByKey = loaded.ToLookup(x => x.Key, StringComparer.OrdinalIgnoreCase);

        public Guid Id => id;

        public string BaseLanguage => baseLanguage;

        public Translation? Find(string key, string language) => cells.GetValueOrDefault(CellId(key, language));

        /// <summary>The current default-language text, or null when there is none.</summary>
        public string? SourceFor(string key) =>
            Find(key, baseLanguage) is { } row && !string.IsNullOrWhiteSpace(row.Value) ? row.Value : null;

        /// <summary>Creates, changes or (for a null value) deletes one cell and records it.</summary>
        public void Set(string key, string language, string? value, TranslationOrigin origin, string? sourceHash, TranslationOrigin changedBy, bool isUndo = false)
        {
            var row = Find(key, language);
            AddHistory(dbContext, projectId, id, key, language, row, value, changedBy, isUndo);

            if (language == baseLanguage && !string.IsNullOrWhiteSpace(row?.Value))
            {
                SourceIsChanging(key, row.Value, value);
            }

            if (value is null)
            {
                if (row is not null)
                {
                    dbContext.Translations.Remove(row);
                    cells.Remove(CellId(key, language));
                }

                return;
            }

            if (row is null)
            {
                row = new Translation { ProjectId = projectId, Key = key, LanguageCode = language };
                dbContext.Translations.Add(row);
                cells[CellId(key, language)] = row;
            }

            row.Value = value;
            row.Origin = origin;
            row.SourceHash = sourceHash;
            row.IssueCode = null;
            row.IssueNote = null;
            row.Suggestion = null;
            row.CheckedAtUtc = null;
            row.UpdatedAtUtc = DateTime.UtcNow;
        }

        /// <summary>
        /// Check results are about the old text, so they go. Rows from before sources were recorded were
        /// made from the old text too; without its hash they would never be reported as outdated.
        /// </summary>
        private void SourceIsChanging(string key, string oldSource, string? newSource)
        {
            var oldHash = TranslationState.HashSource(oldSource);
            if (newSource is not null && oldHash == TranslationState.HashSource(newSource))
            {
                return;
            }

            foreach (var row in loadedByKey[key].Where(x => x.LanguageCode != baseLanguage && !string.IsNullOrWhiteSpace(x.Value)))
            {
                row.SourceHash ??= oldHash;
                row.IssueCode = null;
                row.IssueNote = null;
                row.Suggestion = null;
                row.CheckedAtUtc = null;
            }
        }
    }
}
