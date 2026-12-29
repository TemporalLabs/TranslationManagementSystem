namespace Tms.Api.Models.Translations;

public sealed class UpsertTranslationRequest
{
    public Guid ProjectId { get; set; }
    public string Key { get; set; } = string.Empty;
    public string LanguageCode { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}
