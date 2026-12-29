namespace Tms.Api.Models.Translations;

public sealed class AutoTranslateBatchRequest
{
    public Guid ProjectId { get; set; }
    public Dictionary<string, string> Texts { get; set; } = new(StringComparer.Ordinal);
    public List<string> TargetLanguages { get; set; } = [];
}
