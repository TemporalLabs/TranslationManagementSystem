namespace Tms.Domain.Entities;

public sealed class TranslationUsageEvent
{
    public long Id { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int TokensUsed { get; set; }
    public int RequestCount { get; set; }
}