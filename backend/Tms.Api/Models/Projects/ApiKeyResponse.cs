namespace Tms.Api.Models.Projects;

public sealed class ApiKeyResponse
{
    public Guid ProjectId { get; set; }
    public string ApiKey { get; set; } = string.Empty;
}
