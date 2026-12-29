using Microsoft.EntityFrameworkCore;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Services;

public sealed class SchedulerHeartbeatWriter
{
    public const string SchedulerWorker = "scheduler";
    public const string JobWorker = "job-worker";

    private const int RetentionDays = 7;

    private readonly IConfiguration configuration;
    private readonly ILogger<SchedulerHeartbeatWriter> logger;
    private readonly Dictionary<string, DateTime> lastWriteByWorker = new(StringComparer.Ordinal);
    private readonly object sync = new();

    private DateTime lastCleanupUtc = DateTime.MinValue;

    public SchedulerHeartbeatWriter(IConfiguration configuration, ILogger<SchedulerHeartbeatWriter> logger)
    {
        this.configuration = configuration;
        this.logger = logger;

        InstanceId = Guid.NewGuid().ToString();
        ProcessStartedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Identifies this process. A change across a gap proves the host was restarted.</summary>
    public string InstanceId { get; }

    public DateTime ProcessStartedAtUtc { get; }

    /// <summary>
    /// Records a tick for <paramref name="worker"/>, throttled to Automation:HeartbeatIntervalMs.
    /// Never throws: a heartbeat failure must not take down the worker it is observing.
    /// </summary>
    public async Task BeatAsync(TmsDbContext dbContext, string worker, CancellationToken cancellationToken)
    {
        var intervalMs = int.TryParse(configuration["Automation:HeartbeatIntervalMs"], out var parsed)
            ? Math.Clamp(parsed, 5_000, 300_000)
            : 30_000;

        var now = DateTime.UtcNow;

        lock (sync)
        {
            if (lastWriteByWorker.TryGetValue(worker, out var lastWrite)
                && (now - lastWrite).TotalMilliseconds < intervalMs)
            {
                return;
            }

            lastWriteByWorker[worker] = now;
        }

        try
        {
            dbContext.SchedulerHeartbeats.Add(new SchedulerHeartbeat
            {
                Worker = worker,
                BeatAtUtc = now,
                ProcessStartedAtUtc = ProcessStartedAtUtc,
                InstanceId = InstanceId
            });

            await dbContext.SaveChangesAsync(cancellationToken);
            await CleanupAsync(dbContext, now, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to write a {Worker} heartbeat.", worker);
        }
    }

    private async Task CleanupAsync(TmsDbContext dbContext, DateTime now, CancellationToken cancellationToken)
    {
        lock (sync)
        {
            if ((now - lastCleanupUtc).TotalHours < 6)
            {
                return;
            }

            lastCleanupUtc = now;
        }

        var cutoff = now.AddDays(-RetentionDays);
        await dbContext.SchedulerHeartbeats
            .Where(x => x.BeatAtUtc < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
    }
}
