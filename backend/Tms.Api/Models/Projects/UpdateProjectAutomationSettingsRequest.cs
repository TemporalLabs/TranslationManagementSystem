namespace Tms.Api.Models.Projects;

public sealed class UpdateProjectAutomationSettingsRequest
{
    public bool AutoTranslateEnabled { get; set; }
    public int ScheduleMinutes { get; set; }
    public int MaxRequestsPerRun { get; set; }
}
