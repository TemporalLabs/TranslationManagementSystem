namespace Tms.Api.Models.Projects;

public sealed class RotateApiKeyRequest
{
    public Guid ProjectId { get; set; }
    public int Length { get; set; } = 40;
}
