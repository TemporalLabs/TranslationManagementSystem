namespace Tms.Domain.Entities;

public sealed class ProjectLanguage
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public string LanguageCode { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
}
