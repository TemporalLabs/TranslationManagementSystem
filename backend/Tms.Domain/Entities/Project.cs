namespace Tms.Domain.Entities;

public sealed class Project
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ApiKeyHash { get; set; } = string.Empty;
    public string DefaultLanguageCode { get; set; } = "en";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<Translation> Translations { get; set; } = new List<Translation>();
    public ICollection<TranslationJob> TranslationJobs { get; set; } = new List<TranslationJob>();
}
