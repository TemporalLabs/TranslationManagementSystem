using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tms.Api.Services;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Controllers;

[ApiController]
[Route("api/automation")]
[Authorize(Policy = "AdminPolicy")]
public sealed class AutomationController(
    TmsDbContext dbContext,
    ProjectAutoTranslateSchedulerState schedulerState,
    SchedulerHeartbeatWriter heartbeatWriter) : ControllerBase
{
    [HttpGet("status")]
    public async Task<ActionResult<object>> GetStatus(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var enabledCount = await dbContext.ProjectAutomationSettings
            .AsNoTracking()
            .CountAsync(x => x.AutoTranslateEnabled, cancellationToken);

        var dueCount = await dbContext.ProjectAutomationSettings
            .AsNoTracking()
            .CountAsync(
                x => x.AutoTranslateEnabled && (x.NextRunAtUtc == null || x.NextRunAtUtc <= now),
                cancellationToken);

        var activeJobs = await dbContext.TranslationJobs
            .AsNoTracking()
            .CountAsync(
                x => x.Status == TranslationJobStatus.Queued || x.Status == TranslationJobStatus.Processing,
                cancellationToken);

        var health = await BuildHeartbeatHealthAsync(now, cancellationToken);

        return Ok(new
        {
            nowUtc = now,
            enabledProjects = enabledCount,
            dueProjects = dueCount,
            activeJobs,

            // In-memory: only ever describes the CURRENT process. Rebuilt on every restart, so it can
            // never show that the workers were down. Use `health` below to judge uptime.
            scheduler = new
            {
                lastTickUtc = schedulerState.LastTickUtc,
                lastErrorUtc = schedulerState.LastErrorUtc,
                lastError = schedulerState.LastError,
                lastDueProjects = schedulerState.LastDueProjects,
                lastQueuedJobs = schedulerState.LastQueuedJobs,
                lastRecoveredJobs = schedulerState.LastRecoveredJobs
            },

            health
        });
    }

    /// <summary>
    /// Durable evidence of whether the background workers actually ran, from the heartbeat table.
    /// </summary>
    private async Task<object> BuildHeartbeatHealthAsync(DateTime now, CancellationToken cancellationToken)
    {
        var since = now.AddHours(-24);

        var beats = await dbContext.SchedulerHeartbeats
            .AsNoTracking()
            .Where(x => x.BeatAtUtc >= since)
            .OrderBy(x => x.BeatAtUtc)
            .Select(x => new { x.Worker, x.BeatAtUtc, x.InstanceId, x.ProcessStartedAtUtc })
            .ToListAsync(cancellationToken);

        var workers = new[] { SchedulerHeartbeatWriter.SchedulerWorker, SchedulerHeartbeatWriter.JobWorker }
            .Select(worker =>
            {
                var workerBeats = beats.Where(x => x.Worker == worker).ToList();
                if (workerBeats.Count == 0)
                {
                    return new
                    {
                        worker,
                        lastBeatUtc = (DateTime?)null,
                        ageSeconds = (double?)null,
                        beatsLast24h = 0,
                        largestGapMinutes = (double?)null,
                        largestGapStartUtc = (DateTime?)null,
                        largestGapEndUtc = (DateTime?)null,
                        restartsLast24h = 0,
                        diagnosis = "No heartbeats in the last 24h. The worker has not run since this table was introduced, or the host has been down."
                    };
                }

                double largestGap = 0;
                DateTime? gapStart = null;
                DateTime? gapEnd = null;

                for (var i = 1; i < workerBeats.Count; i++)
                {
                    var gap = (workerBeats[i].BeatAtUtc - workerBeats[i - 1].BeatAtUtc).TotalMinutes;
                    if (gap > largestGap)
                    {
                        largestGap = gap;
                        gapStart = workerBeats[i - 1].BeatAtUtc;
                        gapEnd = workerBeats[i].BeatAtUtc;
                    }
                }

                var last = workerBeats[^1];
                var age = (now - last.BeatAtUtc).TotalSeconds;
                var restarts = workerBeats.Select(x => x.InstanceId).Distinct(StringComparer.Ordinal).Count() - 1;

                // A gap plus a new InstanceId either side means the process died (IIS app pool idle
                // timeout or recycle). A gap within one InstanceId means the worker itself stalled.
                var gapCrossedRestart = gapStart is not null
                    && workerBeats.Any(x => x.BeatAtUtc == gapStart && x.InstanceId != last.InstanceId);

                var diagnosis = largestGap > 5
                    ? gapCrossedRestart || restarts > 0
                        ? "Gaps coincide with a process restart: the host was stopped (check the IIS app pool idle timeout and recycling - see scripts/configure-iis.ps1)."
                        : "Gaps within a single process instance: the worker was alive but stalled. Check the logs for long-running jobs or provider timeouts."
                    : "Healthy: heartbeats are continuous.";

                return new
                {
                    worker,
                    lastBeatUtc = (DateTime?)last.BeatAtUtc,
                    ageSeconds = (double?)Math.Round(age, 1),
                    beatsLast24h = workerBeats.Count,
                    largestGapMinutes = (double?)Math.Round(largestGap, 1),
                    largestGapStartUtc = gapStart,
                    largestGapEndUtc = gapEnd,
                    restartsLast24h = Math.Max(0, restarts),
                    diagnosis
                };
            })
            .ToArray();

        return new
        {
            instanceId = heartbeatWriter.InstanceId,
            processStartedAtUtc = heartbeatWriter.ProcessStartedAtUtc,
            processUptimeMinutes = Math.Round((now - heartbeatWriter.ProcessStartedAtUtc).TotalMinutes, 1),
            workers
        };
    }
}
