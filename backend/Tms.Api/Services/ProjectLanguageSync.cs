using Microsoft.EntityFrameworkCore;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Services;

/// <param name="Languages">The languages of the source project.</param>
public sealed record LanguageSyncResult(IReadOnlyList<string> Languages, IReadOnlyList<LanguageSyncProject> Projects);

/// <param name="AutoTranslateEnabled">The schedule will send the new languages to the paid provider.</param>
public sealed record LanguageSyncProject(Guid ProjectId, string Name, IReadOnlyList<string> Added, bool AutoTranslateEnabled);

/// <summary>Copies the list of languages between projects. It only adds; texts are not copied.</summary>
public static class ProjectLanguageSync
{
    /// <summary>Works out, and with <paramref name="apply"/> also saves, what the other projects lack.</summary>
    public static async Task<LanguageSyncResult> RunAsync(TmsDbContext dbContext, Project source, bool apply, CancellationToken cancellationToken)
    {
        var languages = await LanguagesOfAsync(dbContext, source, cancellationToken);
        var scheduled = await dbContext.ProjectAutomationSettings
            .Where(x => x.AutoTranslateEnabled)
            .Select(x => x.ProjectId)
            .ToListAsync(cancellationToken);
        var others = await dbContext.Projects
            .AsNoTracking()
            .Where(x => x.Id != source.Id)
            .OrderBy(x => x.Name)
            .ToListAsync(cancellationToken);

        var projects = new List<LanguageSyncProject>();
        foreach (var other in others)
        {
            var added = languages.Except(await LanguagesOfAsync(dbContext, other, cancellationToken), StringComparer.Ordinal).ToList();
            projects.Add(new LanguageSyncProject(other.Id, other.Name, added, scheduled.Contains(other.Id)));
            if (apply)
            {
                Register(dbContext, other.Id, added);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return new LanguageSyncResult(languages, projects);
    }

    /// <summary>The base language, the registered languages and those that only have translations.</summary>
    public static async Task<List<string>> LanguagesOfAsync(TmsDbContext dbContext, Project project, CancellationToken cancellationToken)
    {
        var codes = await dbContext.ProjectLanguages.Where(x => x.ProjectId == project.Id).Select(x => x.LanguageCode)
            .Union(dbContext.Translations.Where(x => x.ProjectId == project.Id).Select(x => x.LanguageCode))
            .ToListAsync(cancellationToken);

        return codes
            .Append(project.DefaultLanguageCode)
            .Select(x => x.Trim().ToLowerInvariant())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    public static void Register(TmsDbContext dbContext, Guid projectId, IEnumerable<string> languages) =>
        dbContext.ProjectLanguages.AddRange(languages.Select(x => new ProjectLanguage
        {
            ProjectId = projectId,
            LanguageCode = x,
            CreatedAtUtc = DateTime.UtcNow
        }));
}
