namespace Tms.Api.Models.Projects;

public sealed class ProjectAutomationSettingsResponse
{
    public Guid ProjectId { get; set; }
    public bool AutoTranslateEnabled { get; set; }
    public int ScheduleMinutes { get; set; }
    public int MaxRequestsPerRun { get; set; }
    public DateTime? LastRunAtUtc { get; set; }
    public DateTime? NextRunAtUtc { get; set; }
}
