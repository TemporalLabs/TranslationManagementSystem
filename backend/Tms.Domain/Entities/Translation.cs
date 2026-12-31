namespace Tms.Domain.Entities;

public sealed class Translation
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Key { get; set; } = string.Empty;
    public string LanguageCode { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public TranslationOrigin Origin { get; set; }

    /// <summary>
    /// Hash of the default-language text this value was made from. Null on default-language rows and
    /// where the source is not known.
    /// </summary>
    public string? SourceHash { get; set; }

    /// <summary>Set when a check doubts the value. Cleared whenever the value changes.</summary>
    public string? IssueCode { get; set; }
    public string? IssueNote { get; set; }

    /// <summary>A better text proposed for a value that must not be replaced automatically.</summary>
    public string? Suggestion { get; set; }

    /// <summary>When a person or Claude last approved this value.</summary>
    public DateTime? CheckedAtUtc { get; set; }

    public Project? Project { get; set; }
}
