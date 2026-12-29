namespace Tms.Domain.Entities;

public enum TranslationJobStatus
{
    Queued = 0,
    Processing = 1,
    Completed = 2,
    Failed = 3,
    Canceled = 4
}

public sealed class TranslationJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public string BaseLanguageCode { get; set; } = "en";
    public string TargetLanguagesJson { get; set; } = "[]";
    public string TextsJson { get; set; } = "{}";
    public TranslationJobStatus Status { get; set; } = TranslationJobStatus.Queued;
    public int TotalKeys { get; set; }
    public int TotalChunks { get; set; }
    public int ProcessedChunks { get; set; }
    public int Inserted { get; set; }
    public int Updated { get; set; }
    public int Skipped { get; set; }
    public int TokensUsed { get; set; }
    public int RequestCount { get; set; }
    public string FailedChunksJson { get; set; } = "[]";
    public string? ErrorMessage { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }

    public Project? Project { get; set; }
}