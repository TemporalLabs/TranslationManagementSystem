using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Services;

public sealed class TranslationJobWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<TranslationJobWorker> logger,
    SchedulerHeartbeatWriter heartbeatWriter) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pollIntervalMs = int.TryParse(configuration["TranslationJobs:PollIntervalMs"], out var parsedPollInterval)
            ? Math.Clamp(parsedPollInterval, 500, 15000)
            : 2000;

        await RequeueOrphanedProcessingJobsAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await WriteHeartbeatAsync(stoppingToken);

                var processed = await ProcessNextQueuedJobAsync(stoppingToken);
                if (!processed)
                {
                    await Task.Delay(pollIntervalMs, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Translation job worker loop failed.");
                await Task.Delay(pollIntervalMs, stoppingToken);
            }
        }
    }

    private async Task WriteHeartbeatAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TmsDbContext>();
        await heartbeatWriter.BeatAsync(dbContext, SchedulerHeartbeatWriter.JobWorker, cancellationToken);
    }

    /// <summary>
    /// Returns jobs abandoned mid-run by a previous process to the queue.
    /// </summary>
    /// <remarks>
    /// This worker is the only thing that sets Processing, and IIS is configured with
    /// processModel.maxProcesses=1 (see scripts/configure-iis.ps1), so at the moment it starts up
    /// nothing can legitimately still be Processing. Anything in that state was interrupted by a
    /// crash or an app-pool recycle. Re-queueing costs nothing: already-translated cells are skipped
    /// on the next pass, so the job simply resumes where it stopped.
    /// </remarks>
    private async Task RequeueOrphanedProcessingJobsAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<TmsDbContext>();

            var orphaned = await dbContext.TranslationJobs
                .Where(x => x.Status == TranslationJobStatus.Processing)
                .ToListAsync(cancellationToken);

            if (orphaned.Count == 0)
            {
                return;
            }

            foreach (var job in orphaned)
            {
                job.Status = TranslationJobStatus.Queued;
                job.ErrorMessage = "Re-queued after the host restarted while the job was running.";
                job.UpdatedAtUtc = DateTime.UtcNow;

                logger.LogWarning(
                    "Re-queued translation job {JobId} for project {ProjectId}: it was left Processing by a previous process.",
                    job.Id,
                    job.ProjectId);
            }

            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never prevent the worker from starting.
            logger.LogError(ex, "Failed to re-queue orphaned Processing jobs at startup.");
        }
    }

    private async Task<bool> ProcessNextQueuedJobAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TmsDbContext>();
        var usageService = scope.ServiceProvider.GetRequiredService<ITranslationUsageService>();
        var translateService = scope.ServiceProvider.GetRequiredService<IGoogleTranslateService>();
        var cache = scope.ServiceProvider.GetRequiredService<IMemoryCache>();

        var job = await dbContext.TranslationJobs
            .OrderBy(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(x => x.Status == TranslationJobStatus.Queued, cancellationToken);

        if (job is null)
        {
            return false;
        }

        job.Status = TranslationJobStatus.Processing;
        job.StartedAtUtc ??= DateTime.UtcNow;
        job.UpdatedAtUtc = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        try
        {
            await ProcessJobAsync(dbContext, usageService, translateService, cache, job, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Translation job {JobId} failed unexpectedly.", job.Id);
            job.Status = TranslationJobStatus.Failed;
            job.ErrorMessage = Truncate(ex.Message, 1900);
            job.CompletedAtUtc = DateTime.UtcNow;
            job.UpdatedAtUtc = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    private async Task ProcessJobAsync(
        TmsDbContext dbContext,
        ITranslationUsageService usageService,
        IGoogleTranslateService translateService,
        IMemoryCache cache,
        TranslationJob job,
        CancellationToken cancellationToken)
    {
        var canceledByUser = false;
        var payload = DeserializePayload(job.TextsJson, job.TargetLanguagesJson);
        var texts = payload.Texts;
        var targetLanguages = payload.TargetLanguages;

        if (texts.Count == 0 || targetLanguages.Length == 0)
        {
            throw new InvalidOperationException("Queued translation job has an empty payload.");
        }

        var projectExists = await dbContext.Projects
            .AsNoTracking()
            .AnyAsync(x => x.Id == job.ProjectId, cancellationToken);

        if (!projectExists)
        {
            throw new InvalidOperationException("Project was not found for this translation job.");
        }

        var keysPerChunk = int.TryParse(configuration["Gemini:KeysPerChunk"], out var parsedKeysPerChunk)
            ? Math.Clamp(parsedKeysPerChunk, 1, 50)
            : 15;
        var maxChunkSourceChars = int.TryParse(configuration["Gemini:MaxChunkSourceChars"], out var parsedMaxChars)
            ? Math.Clamp(parsedMaxChars, 500, 20_000)
            : 4000;
        var minChunkKeys = int.TryParse(configuration["Gemini:MinChunkKeys"], out var parsedMinChunkKeys)
            ? Math.Clamp(parsedMinChunkKeys, 1, 10)
            : 1;
        var maxChunkSplits = int.TryParse(configuration["TranslationJobs:MaxChunkSplits"], out var parsedMaxSplits)
            ? Math.Clamp(parsedMaxSplits, 0, 2000)
            : 200;
        var delayMsBetweenCalls = int.TryParse(configuration["Gemini:DelayMsBetweenCalls"], out var parsedDelay)
            ? Math.Clamp(parsedDelay, 200, 5000)
            : 1200;
        var chunkRetries = int.TryParse(configuration["TranslationJobs:ChunkRetries"], out var parsedChunkRetries)
            ? Math.Clamp(parsedChunkRetries, 0, 5)
            : 2;

        var keys = texts.Keys.ToArray();
        var existingTranslations = await dbContext.Translations
            .Where(x => x.ProjectId == job.ProjectId && keys.Contains(x.Key) && targetLanguages.Contains(x.LanguageCode))
            .ToListAsync(cancellationToken);

        var existingMap = existingTranslations.ToDictionary(
            x => $"{x.Key}::{x.LanguageCode}",
            x => x,
            StringComparer.Ordinal);

        var failedChunks = DeserializeFailedChunks(job.FailedChunksJson);
        var missingByLanguage = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        foreach (var language in targetLanguages)
        {
            var missingForLanguage = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var key in keys)
            {
                var mapKey = $"{key}::{language}";
                var hasValue = existingMap.TryGetValue(mapKey, out var existing)
                    && !string.IsNullOrWhiteSpace(existing.Value);

                if (!hasValue)
                {
                    missingForLanguage[key] = texts[key];
                }
            }

            if (missingForLanguage.Count > 0)
            {
                missingByLanguage[language] = missingForLanguage;
            }
        }

        var workUnits = BuildWorkUnits(missingByLanguage, keysPerChunk, maxChunkSourceChars);
        // Track total translation cells (key x language) instead of unique source keys.
        job.TotalKeys = missingByLanguage.Values.Sum(x => x.Count);
        job.TotalChunks = Math.Max(workUnits.Count, 1);
        job.ProcessedChunks = 0;
        job.UpdatedAtUtc = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        // A stack rather than a flat list: when the provider signals that a chunk was too large to
        // answer in full, it is split in half and both halves are pushed back for another go.
        var pending = new Stack<WorkUnit>(Enumerable.Reverse(workUnits));
        var splitCount = 0;

        while (pending.Count > 0)
        {
            if (await IsCanceledAsync(dbContext, job.Id, cancellationToken))
            {
                canceledByUser = true;
                break;
            }

            var unit = pending.Pop();

            TranslateLanguageBatchResult? serviceResult = null;
            Exception? lastError = null;
            var splitRequested = false;

            for (var attempt = 0; attempt <= chunkRetries; attempt++)
            {
                try
                {
                    serviceResult = await translateService.TranslateBatchForLanguageWithUsageAsync(
                        unit.Texts,
                        unit.Language,
                        cancellationToken);
                    break;
                }
                catch (GeminiTruncatedResponseException ex) when (unit.Texts.Count > minChunkKeys && splitCount < maxChunkSplits)
                {
                    // Re-sending an oversized payload to the same model truncates identically. Split instead.
                    lastError = ex;
                    splitRequested = true;
                    break;
                }
                catch (GeminiContentBlockedException ex) when (unit.Texts.Count > 1 && splitCount < maxChunkSplits)
                {
                    // Split down towards a single key to isolate whichever string the model refuses.
                    lastError = ex;
                    splitRequested = true;
                    break;
                }
                catch (Exception ex) when (IsRetryableChunkError(ex, cancellationToken))
                {
                    lastError = ex;
                    if (attempt >= chunkRetries)
                    {
                        break;
                    }

                    var delayMs = GetRetryDelayMs(attempt);
                    await Task.Delay(delayMs, cancellationToken);
                }
            }

            if (splitRequested)
            {
                var (left, right) = SplitInHalf(unit);
                pending.Push(right);
                pending.Push(left);
                splitCount += 1;

                // One chunk became two; neither has been attempted yet, so ProcessedChunks stays put.
                job.TotalChunks += 1;
                job.UpdatedAtUtc = DateTime.UtcNow;
                await dbContext.SaveChangesAsync(cancellationToken);

                logger.LogWarning(
                    "Splitting a {Count}-key chunk for {Language} after the provider returned an incomplete response: {Message}",
                    unit.Texts.Count,
                    unit.Language,
                    lastError?.Message);

                await Task.Delay(delayMsBetweenCalls, cancellationToken);
                continue;
            }

            if (serviceResult is null)
            {
                failedChunks.Add(new FailedChunk(unit.Language, unit.Texts.Count, Keys: unit.Texts.Keys.ToArray(), Error: lastError?.Message ?? "Unknown provider error."));
                job.ProcessedChunks += 1;
                job.FailedChunksJson = JsonSerializer.Serialize(failedChunks, JsonOptions);
                job.UpdatedAtUtc = DateTime.UtcNow;
                await dbContext.SaveChangesAsync(cancellationToken);

                logger.LogWarning(
                    "Chunk of {Count} key(s) for {Language} failed after {Attempts} attempt(s): {Message}",
                    unit.Texts.Count,
                    unit.Language,
                    chunkRetries + 1,
                    lastError?.Message);

                await Task.Delay(delayMsBetweenCalls, cancellationToken);
                continue;
            }

            job.TokensUsed += Math.Max(0, serviceResult.TotalTokensUsed);
            job.RequestCount += 1;

            var rejectedKeys = new List<string>();

            foreach (var key in unit.Texts.Keys)
            {
                var translated = serviceResult.TranslationsByKey.TryGetValue(key, out var translatedValue)
                    ? translatedValue?.Trim() ?? string.Empty
                    : string.Empty;

                if (string.IsNullOrWhiteSpace(translated))
                {
                    job.Skipped += 1;
                    continue;
                }

                // Last line of defence. A value that is obviously not a translation must never be
                // written: the cell would then be non-empty, and every "missing translation" check
                // keys off emptiness, so nothing would ever revisit it.
                var rejection = TranslationSanity.RejectionReason(unit.Texts[key], translated, unit.Language);
                if (rejection is not null)
                {
                    rejectedKeys.Add(key);
                    job.Skipped += 1;
                    logger.LogWarning(
                        "Rejected translation for key '{Key}' ({Language}): {Reason}.",
                        key,
                        unit.Language,
                        rejection);
                    continue;
                }

                var mapKey = $"{key}::{unit.Language}";
                if (existingMap.TryGetValue(mapKey, out var existing))
                {
                    if (string.Equals(existing.Value, translated, StringComparison.Ordinal))
                    {
                        job.Skipped += 1;
                        continue;
                    }

                    existing.Value = translated;
                    existing.UpdatedAtUtc = DateTime.UtcNow;
                    job.Updated += 1;
                }
                else
                {
                    var row = new Translation
                    {
                        ProjectId = job.ProjectId,
                        Key = key,
                        LanguageCode = unit.Language,
                        Value = translated,
                        UpdatedAtUtc = DateTime.UtcNow
                    };

                    dbContext.Translations.Add(row);
                    existingMap[mapKey] = row;
                    job.Inserted += 1;
                }
            }

            if (rejectedKeys.Count > 0)
            {
                // Surface rejects the same way as provider failures so they are visible in job status
                // and remain eligible for a later run.
                failedChunks.Add(new FailedChunk(
                    unit.Language,
                    rejectedKeys.Count,
                    Keys: rejectedKeys,
                    Error: $"Rejected {rejectedKeys.Count} value(s) that did not look like translations."));
            }

            job.ProcessedChunks += 1;
            job.FailedChunksJson = JsonSerializer.Serialize(failedChunks, JsonOptions);
            job.UpdatedAtUtc = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);

            await usageService.RecordUsageAsync(serviceResult.TotalTokensUsed, 1, cancellationToken);
            await Task.Delay(delayMsBetweenCalls, cancellationToken);
        }

        if (canceledByUser)
        {
            job.Status = TranslationJobStatus.Canceled;
            job.ErrorMessage = "Canceled by user.";
            job.CompletedAtUtc = DateTime.UtcNow;
            job.UpdatedAtUtc = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        if (failedChunks.Count > 0 && (job.Inserted > 0 || job.Updated > 0))
        {
            var failedKeyCount = failedChunks.Sum(x => x.KeyCount);

            job.Status = TranslationJobStatus.Completed;
            job.ErrorMessage =
                $"Completed with {failedChunks.Count} failed chunk(s) covering {failedKeyCount} translation cell(s). " +
                "Retry them with POST /api/translations/auto-translate/jobs/{id}/retry-failed, " +
                "or leave them for the next scheduled auto-translate run.";
        }
        else if (failedChunks.Count > 0)
        {
            job.Status = TranslationJobStatus.Failed;
            job.ErrorMessage = "All chunks failed. Please retry the job later.";
        }
        else
        {
            job.Status = TranslationJobStatus.Completed;
            job.ErrorMessage = null;
        }

        job.CompletedAtUtc = DateTime.UtcNow;
        job.UpdatedAtUtc = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        foreach (var language in targetLanguages)
        {
            var cacheKey = $"translations:{job.ProjectId}:{language}";
            cache.Remove(cacheKey);
        }
    }

    private static async Task<bool> IsCanceledAsync(
        TmsDbContext dbContext,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var status = await dbContext.TranslationJobs
            .AsNoTracking()
            .Where(x => x.Id == jobId)
            .Select(x => x.Status)
            .SingleOrDefaultAsync(cancellationToken);

        return status == TranslationJobStatus.Canceled;
    }

    private static JobPayload DeserializePayload(string textsJson, string targetLanguagesJson)
    {
        var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(textsJson, JsonOptions)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);

        var normalizedTexts = texts
            .Where(x => !string.IsNullOrWhiteSpace(x.Key) && !string.IsNullOrWhiteSpace(x.Value))
            .ToDictionary(x => x.Key.Trim(), x => x.Value.Trim(), StringComparer.Ordinal);

        var targetLanguages = JsonSerializer.Deserialize<List<string>>(targetLanguagesJson, JsonOptions)
            ?? new List<string>();

        var normalizedTargets = targetLanguages
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return new JobPayload(normalizedTexts, normalizedTargets);
    }

    private static List<FailedChunk> DeserializeFailedChunks(string failedChunksJson)
    {
        return JsonSerializer.Deserialize<List<FailedChunk>>(failedChunksJson, JsonOptions) ?? [];
    }

    private static int GetRetryDelayMs(int attempt)
    {
        var baseDelay = 1000;
        var jitter = Random.Shared.Next(100, 450);
        var multiplier = (int)Math.Pow(2, Math.Clamp(attempt, 0, 5));
        return Math.Min(baseDelay * multiplier + jitter, 12000);
    }

    /// <summary>
    /// True when a chunk-level failure should be retried or recorded rather than aborting the job.
    /// </summary>
    /// <remarks>
    /// The batch provider call surfaces an internal timeout as <see cref="TimeoutException"/>, but a
    /// raw <see cref="OperationCanceledException"/> is accepted too: previously it escaped this filter
    /// and killed the entire job, discarding every remaining language. Genuine host shutdown still
    /// propagates, which is what the cancellation-token check distinguishes.
    /// </remarks>
    private static bool IsRetryableChunkError(Exception ex, CancellationToken cancellationToken)
    {
        if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        return ex is HttpRequestException
            or TimeoutException
            or JsonException
            or GeminiTruncatedResponseException
            or GeminiContentBlockedException
            or OperationCanceledException;
    }

    private static (WorkUnit Left, WorkUnit Right) SplitInHalf(WorkUnit unit)
    {
        var keys = unit.Texts.Keys.ToArray();
        var half = Math.Max(1, keys.Length / 2);

        var left = new Dictionary<string, string>(StringComparer.Ordinal);
        var right = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var i = 0; i < keys.Length; i++)
        {
            var target = i < half ? left : right;
            target[keys[i]] = unit.Texts[keys[i]];
        }

        return (new WorkUnit(unit.Language, left), new WorkUnit(unit.Language, right));
    }

    private static List<WorkUnit> BuildWorkUnits(
        IReadOnlyDictionary<string, Dictionary<string, string>> missingByLanguage,
        int keysPerChunk,
        int maxChunkSourceChars)
    {
        var units = new List<WorkUnit>();
        foreach (var language in missingByLanguage.Keys.OrderBy(x => x, StringComparer.Ordinal))
        {
            foreach (var chunk in ChunkDictionary(missingByLanguage[language], keysPerChunk, maxChunkSourceChars))
            {
                units.Add(new WorkUnit(language, chunk));
            }
        }

        return units;
    }

    /// <summary>
    /// Chunks by key count and by source size. Counting keys alone treats fifty short labels and
    /// fifty paragraphs as the same request, and the latter overruns the model's output allowance.
    /// </summary>
    private static IEnumerable<Dictionary<string, string>> ChunkDictionary(
        IReadOnlyDictionary<string, string> source,
        int chunkSize,
        int maxChars)
    {
        var chunk = new Dictionary<string, string>(StringComparer.Ordinal);
        var chars = 0;

        foreach (var pair in source)
        {
            // Key + value + roughly the JSON scaffolding each item costs.
            var cost = pair.Key.Length + pair.Value.Length + 24;

            if (chunk.Count > 0 && (chunk.Count >= chunkSize || chars + cost > maxChars))
            {
                yield return chunk;
                chunk = new Dictionary<string, string>(StringComparer.Ordinal);
                chars = 0;
            }

            chunk[pair.Key] = pair.Value;
            chars += cost;
        }

        if (chunk.Count > 0)
        {
            yield return chunk;
        }
    }

    private static string Truncate(string value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength];
    }

    private sealed record JobPayload(Dictionary<string, string> Texts, string[] TargetLanguages);

    private sealed record WorkUnit(string Language, Dictionary<string, string> Texts);
}

public sealed record FailedChunk(string Language, int KeyCount, IReadOnlyCollection<string> Keys, string Error);
