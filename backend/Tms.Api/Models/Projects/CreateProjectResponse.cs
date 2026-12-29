namespace Tms.Api.Models.Projects;

public sealed class CreateProjectResponse
{
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string DefaultLanguageCode { get; set; } = "en";
    public string ApiKey { get; set; } = string.Empty;
}
