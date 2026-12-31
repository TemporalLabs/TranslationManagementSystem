namespace Tms.Api.Models.Projects;

public sealed class CreateProjectRequest
{
    public string Name { get; set; } = string.Empty;
    public string DefaultLanguageCode { get; set; } = "en";
    public string? ApiKey { get; set; }
    public int ApiKeyLength { get; set; } = 40;

    /// <summary>Start with the languages of this project. Its texts are not copied.</summary>
    public Guid? CopyLanguagesFromProjectId { get; set; }
}
