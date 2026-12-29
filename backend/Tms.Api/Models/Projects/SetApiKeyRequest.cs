namespace Tms.Api.Models.Projects;

public sealed class SetApiKeyRequest
{
    public Guid ProjectId { get; set; }
    public string NewApiKey { get; set; } = string.Empty;
}
