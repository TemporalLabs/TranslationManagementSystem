namespace Tms.Domain.Entities;

/// <summary>One change to one cell. Rows sharing a <see cref="BatchId"/> are undone together.</summary>
public sealed class TranslationHistory
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid BatchId { get; set; }
    public string Key { get; set; } = string.Empty;
    public string LanguageCode { get; set; } = string.Empty;

    /// <summary>Null when the change created the cell.</summary>
    public string? OldValue { get; set; }
    public TranslationOrigin OldOrigin { get; set; }
    public string? OldSourceHash { get; set; }

    /// <summary>Null when the change deleted the cell.</summary>
    public string? NewValue { get; set; }

    /// <summary>Who made the change.</summary>
    public TranslationOrigin Origin { get; set; }
    public bool IsUndo { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
