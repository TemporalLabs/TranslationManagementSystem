namespace Tms.Api.Models.Translations;

public sealed class AutoTranslateTextRequest
{
    public string Text { get; set; } = string.Empty;
    public List<string> TargetLanguages { get; set; } = [];
}
