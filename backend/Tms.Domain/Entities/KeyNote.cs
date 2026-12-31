namespace Tms.Domain.Entities;

/// <summary>Explains where a text is used, for the translator.</summary>
public sealed class KeyNote
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
}
