namespace Tms.Domain.Entities;

/// <summary>Who wrote a translation. Stored by name, so members can be added but not renamed.</summary>
public enum TranslationOrigin
{
    /// <summary>Written before origins were recorded.</summary>
    Unknown,
    Human,
    Machine,
    Import,
    Claude
}
