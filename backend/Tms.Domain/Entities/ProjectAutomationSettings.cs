namespace Tms.Domain.Entities;

public sealed class ProjectAutomationSettings
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public bool AutoTranslateEnabled { get; set; }
    public int ScheduleMinutes { get; set; }
    public int MaxRequestsPerRun { get; set; }
    public DateTime? LastRunAtUtc { get; set; }
    public DateTime? NextRunAtUtc { get; set; }
}
