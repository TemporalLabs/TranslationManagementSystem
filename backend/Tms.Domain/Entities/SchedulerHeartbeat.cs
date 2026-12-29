namespace Tms.Domain.Entities;

/// <summary>
/// A tick recorded by a background worker.
/// </summary>
/// <remarks>
/// The in-memory <c>ProjectAutoTranslateSchedulerState</c> is rebuilt whenever the process starts, so
/// it can never reveal that the worker was dead overnight: after an IIS app-pool recycle the first
/// request reconstructs it and everything looks healthy. These rows are durable, so a gap in
/// <see cref="BeatAtUtc"/> is direct evidence the workers were not running.
///
/// <see cref="InstanceId"/> and <see cref="ProcessStartedAtUtc"/> are what distinguish "the process
/// was recycled" (new instance id either side of the gap) from "the worker ran but queued nothing"
/// (same instance id, unbroken beats).
/// </remarks>
public sealed class SchedulerHeartbeat
{
    public long Id { get; set; }

    /// <summary>Which worker emitted the tick, e.g. "scheduler" or "job-worker".</summary>
    public string Worker { get; set; } = string.Empty;

    public DateTime BeatAtUtc { get; set; }

    /// <summary>When the hosting process started. Constant for the life of one process.</summary>
    public DateTime ProcessStartedAtUtc { get; set; }

    /// <summary>Identifies the hosting process. Changes on every restart/recycle.</summary>
    public string InstanceId { get; set; } = string.Empty;
}
