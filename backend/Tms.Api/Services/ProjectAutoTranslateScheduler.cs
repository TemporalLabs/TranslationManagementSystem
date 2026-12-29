using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Services;

public sealed class ProjectAutoTranslateScheduler(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ProjectAutoTranslateScheduler> logger,
    ProjectAutoTranslateSchedulerState schedulerState,
    SchedulerHeartbeatWriter heartbeatWriter) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pollIntervalMs = int.TryParse(configuration["Automation:PollIntervalMs"], out var parsedPollInterval)
            ? Math.Clamp(parsedPollInterval, 15_000, 300_000)
            : 60_000;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessDueProjectsAsync(stoppingToken);
                await Task.Delay(pollIntervalMs, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                schedulerState.LastErrorUtc = DateTime.UtcNow;
                schedulerState.LastError = ex.Message;
                logger.LogError(ex, "Auto-translate scheduler loop failed.");
                await Task.Delay(pollIntervalMs, stoppingToken);
            }
        }
    }

    private async Task ProcessDueProjectsAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TmsDbContext>();

        var now = DateTime.UtcNow;

        // Durable proof that this tick happened. The in-memory state below is rebuilt on every
        // process start and therefore cannot show an overnight outage.
        await heartbeatWriter.BeatAsync(dbContext, SchedulerHeartbeatWriter.SchedulerWorker, cancellationToken);

        var stuckJobMinutes = int.TryParse(configuration["Automation:StuckJobMinutes"], out var parsedStuckMinutes)
            ? Math.Clamp(parsedStuckMinutes, 5, 1440)
            : 30;
        var stuckQueuedMinutes = int.TryParse(configuration["Automation:StuckQueuedMinutes"], out var parsedStuckQueued)
            ? Math.Clamp(parsedStuckQueued, 5, 1440)
            : 30;
        var recoveredJobs = await RecoverStuckJobsAsync(dbContext, now, stuckJobMinutes, stuckQueuedMinutes, logger, cancellationToken);
        var dueSettings = await dbContext.ProjectAutomationSettings
            .AsNoTracking()
            .Where(x => x.AutoTranslateEnabled && (x.NextRunAtUtc == null || x.NextRunAtUtc <= now))
            .ToListAsync(cancellationToken);

        schedulerState.LastTickUtc = now;
        schedulerState.LastDueProjects = dueSettings.Count;
        schedulerState.LastQueuedJobs = 0;
        schedulerState.LastRecoveredJobs = recoveredJobs;

        foreach (var settings in dueSettings)
        {
            try
            {
                var queued = await ProcessProjectAsync(dbContext, settings, now, cancellationToken);
                if (queued)
                {
                    schedulerState.LastQueuedJobs += 1;
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Auto-translate scheduler failed for project {ProjectId}.", settings.ProjectId);
            }
        }
    }

    /// <summary>
    /// Clears jobs that can no longer make progress.
    /// </summary>
    /// <remarks>
    /// Both states matter. A job stuck in Processing is a worker that died mid-run. A job stuck in
    /// Queued is worse: ProcessProjectAsync skips any project that has an active job, so a single
    /// abandoned Queued row starves that project permanently while NextRunAtUtc keeps advancing.
    /// That is exactly what an app-pool shutdown mid-enqueue leaves behind, which is why it survived
    /// every restart until now.
    /// </remarks>
    private static async Task<int> RecoverStuckJobsAsync(
        TmsDbContext dbContext,
        DateTime now,
        int stuckJobMinutes,
        int stuckQueuedMinutes,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var processingCutoff = now.AddMinutes(-stuckJobMinutes);
        var queuedCutoff = now.AddMinutes(-stuckQueuedMinutes);

        var stuckJobs = await dbContext.TranslationJobs
            .Where(x =>
                (x.Status == TranslationJobStatus.Processing && x.UpdatedAtUtc <= processingCutoff)
                || (x.Status == TranslationJobStatus.Queued && x.CreatedAtUtc <= queuedCutoff))
            .ToListAsync(cancellationToken);

        if (stuckJobs.Count == 0)
        {
            return 0;
        }

        foreach (var job in stuckJobs)
        {
            var wasQueued = job.Status == TranslationJobStatus.Queued;

            job.Status = TranslationJobStatus.Failed;
            job.ErrorMessage = wasQueued
                ? "Auto-recovery: job was never picked up (likely an app pool restart while queued)."
                : "Auto-recovery: job stuck in Processing.";
            job.CompletedAtUtc = now;
            job.UpdatedAtUtc = now;

            logger.LogWarning(
                "Recovered stuck translation job {JobId} for project {ProjectId} (was {Status}).",
                job.Id,
                job.ProjectId,
                wasQueued ? "Queued" : "Processing");
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        // The work itself is not lost: these projects still have missing translations, so the next
        // due run recomputes and re-queues them.
        return stuckJobs.Count;
    }

    private async Task<bool> ProcessProjectAsync(
        TmsDbContext dbContext,
        ProjectAutomationSettings settings,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var scheduleMinutes = Math.Clamp(settings.ScheduleMinutes, 5, 1440);
        var maxRequestsPerRun = Math.Clamp(settings.MaxRequestsPerRun, 1, 10_000);

        var project = await dbContext.Projects
            .AsNoTracking()
            .Where(x => x.Id == settings.ProjectId)
            .Select(x => new { x.Id, x.DefaultLanguageCode })
            .SingleOrDefaultAsync(cancellationToken);

        if (project is null)
        {
            await UpdateNextRunAsync(dbContext, settings.ProjectId, now, scheduleMinutes, cancellationToken);
            return false;
        }

        var hasActiveJob = await dbContext.TranslationJobs
            .AsNoTracking()
            .AnyAsync(
                x => x.ProjectId == settings.ProjectId
                    && (x.Status == TranslationJobStatus.Queued || x.Status == TranslationJobStatus.Processing),
                cancellationToken);

        if (hasActiveJob)
        {
            await UpdateNextRunAsync(dbContext, settings.ProjectId, now, scheduleMinutes, cancellationToken);
            return false;
        }

        var baseLanguage = project.DefaultLanguageCode.Trim().ToLowerInvariant();

        var translationLanguages = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == settings.ProjectId)
            .Select(x => x.LanguageCode)
            .Distinct()
            .ToListAsync(cancellationToken);

        var registeredLanguages = await dbContext.ProjectLanguages
            .AsNoTracking()
            .Where(x => x.ProjectId == settings.ProjectId)
            .Select(x => x.LanguageCode)
            .Distinct()
            .ToListAsync(cancellationToken);

        var targetLanguages = translationLanguages
            .Concat(registeredLanguages)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant())
            .Where(x => x != baseLanguage)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x)
            .ToArray();

        if (targetLanguages.Length == 0)
        {
            await UpdateNextRunAsync(dbContext, settings.ProjectId, now, scheduleMinutes, cancellationToken);
            return false;
        }

        var baseRows = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == settings.ProjectId && x.LanguageCode == baseLanguage)
            .Select(x => new { x.Key, x.Value })
            .ToListAsync(cancellationToken);

        var baseTexts = baseRows
            .Where(x => !string.IsNullOrWhiteSpace(x.Key) && !string.IsNullOrWhiteSpace(x.Value))
            .ToDictionary(x => x.Key.Trim(), x => x.Value.Trim(), StringComparer.Ordinal);

        if (baseTexts.Count == 0)
        {
            await UpdateNextRunAsync(dbContext, settings.ProjectId, now, scheduleMinutes, cancellationToken);
            return false;
        }

        var baseKeys = baseTexts.Keys.ToArray();
        var existingTranslations = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == settings.ProjectId
                && targetLanguages.Contains(x.LanguageCode)
                && baseKeys.Contains(x.Key))
            .Select(x => new { x.Key, x.LanguageCode, x.Value })
            .ToListAsync(cancellationToken);

        var existingMap = existingTranslations.ToDictionary(
            x => $"{x.Key}::{x.LanguageCode}",
            x => x.Value,
            StringComparer.Ordinal);

        var missingKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var language in targetLanguages)
        {
            foreach (var key in baseKeys)
            {
                var mapKey = $"{key}::{language}";
                if (!existingMap.TryGetValue(mapKey, out var value) || string.IsNullOrWhiteSpace(value))
                {
                    missingKeys.Add(key);
                }
            }
        }

        if (missingKeys.Count == 0)
        {
            await UpdateNextRunAsync(dbContext, settings.ProjectId, now, scheduleMinutes, cancellationToken);
            return false;
        }

        var keysPerChunk = int.TryParse(configuration["Gemini:KeysPerChunk"], out var parsedKeysPerChunk)
            ? Math.Clamp(parsedKeysPerChunk, 1, 50)
            : 15;

        // Integer division: when MaxRequestsPerRun is below the language count this floors to zero and
        // the project silently never translates anything. Take at least one chunk per run instead.
        var requestsPerLanguage = maxRequestsPerRun / targetLanguages.Length;
        if (requestsPerLanguage < 1)
        {
            logger.LogWarning(
                "Project {ProjectId} has MaxRequestsPerRun={MaxRequests} for {LanguageCount} target language(s); " +
                "that budgets less than one request per language. Using one chunk per language per run. " +
                "Raise MaxRequestsPerRun to at least the language count to clear the backlog faster.",
                settings.ProjectId,
                maxRequestsPerRun,
                targetLanguages.Length);

            requestsPerLanguage = 1;
        }

        var maxKeysByRequest = requestsPerLanguage * keysPerChunk;

        var selectedKeys = missingKeys
            .OrderBy(x => x, StringComparer.Ordinal)
            .Take(maxKeysByRequest)
            .ToArray();

        var texts = selectedKeys.ToDictionary(
            key => key,
            key => baseTexts[key],
            StringComparer.Ordinal);

        var totalChunks = Math.Max(1, targetLanguages.Length * (int)Math.Ceiling(texts.Count / (double)keysPerChunk));

        var job = new TranslationJob
        {
            Id = Guid.NewGuid(),
            ProjectId = settings.ProjectId,
            BaseLanguageCode = baseLanguage,
            TargetLanguagesJson = JsonSerializer.Serialize(targetLanguages, JsonOptions),
            TextsJson = JsonSerializer.Serialize(texts, JsonOptions),
            Status = TranslationJobStatus.Queued,
            TotalKeys = texts.Count,
            TotalChunks = totalChunks,
            ProcessedChunks = 0,
            Inserted = 0,
            Updated = 0,
            Skipped = 0,
            TokensUsed = 0,
            RequestCount = 0,
            FailedChunksJson = "[]",
            ErrorMessage = null,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            StartedAtUtc = null,
            CompletedAtUtc = null
        };

        dbContext.TranslationJobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken);

        await UpdateNextRunAsync(dbContext, settings.ProjectId, now, scheduleMinutes, cancellationToken, markRun: true);
        return true;
    }

    private static async Task UpdateNextRunAsync(
        TmsDbContext dbContext,
        Guid projectId,
        DateTime now,
        int scheduleMinutes,
        CancellationToken cancellationToken,
        bool markRun = false)
    {
        var settings = await dbContext.ProjectAutomationSettings
            .SingleOrDefaultAsync(x => x.ProjectId == projectId, cancellationToken);

        if (settings is null)
        {
            return;
        }

        if (markRun)
        {
            settings.LastRunAtUtc = now;
        }

        settings.NextRunAtUtc = now.AddMinutes(scheduleMinutes);
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
