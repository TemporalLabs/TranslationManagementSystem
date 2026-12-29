namespace Tms.Api.Services;

public sealed class ProjectAutoTranslateSchedulerState
{
    public DateTime? LastTickUtc { get; set; }
    public DateTime? LastErrorUtc { get; set; }
    public string? LastError { get; set; }
    public int LastDueProjects { get; set; }
    public int LastQueuedJobs { get; set; }
    public int LastRecoveredJobs { get; set; }
}
