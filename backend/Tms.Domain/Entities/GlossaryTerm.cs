namespace Tms.Domain.Entities;

/// <summary>A word with a fixed translation, or one that is never translated.</summary>
public sealed class GlossaryTerm
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Term { get; set; } = string.Empty;

    /// <summary>Empty means every language. A term for one language wins over that.</summary>
    public string LanguageCode { get; set; } = string.Empty;

    /// <summary>Empty means: keep the term as it is.</summary>
    public string Translation { get; set; } = string.Empty;
}
