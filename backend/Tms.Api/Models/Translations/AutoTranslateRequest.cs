namespace Tms.Api.Models.Translations;

public sealed class AutoTranslateRequest
{
    public Guid ProjectId { get; set; }
    public string SourceLanguageCode { get; set; } = "en";
    public string TargetLanguageCode { get; set; } = string.Empty;
}
