namespace Tms.Domain.Entities;

public sealed class TranslationUsage
{
    public long Id { get; set; }
    public DateTime DateUtc { get; set; }
    public int TokensUsed { get; set; }
    public int RequestCount { get; set; }
}
