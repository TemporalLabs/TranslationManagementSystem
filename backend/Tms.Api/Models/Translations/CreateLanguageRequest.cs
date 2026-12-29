namespace Tms.Api.Models.Translations;

public sealed class CreateLanguageRequest
{
    public Guid ProjectId { get; set; }
    public string LanguageCode { get; set; } = string.Empty;
}
