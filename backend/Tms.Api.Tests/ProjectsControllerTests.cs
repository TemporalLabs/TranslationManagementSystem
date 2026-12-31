using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tms.Api.Controllers;
using Tms.Api.Models.Projects;
using Tms.Api.Services;
using Tms.Domain.Entities;

namespace Tms.Api.Tests;

public sealed class ProjectsControllerTests : IDisposable
{
    private readonly TestProject source = new();
    private readonly ProjectsController controller;

    public ProjectsControllerTests()
    {
        controller = new ProjectsController(source.Db);
        Register(source.Id, "hi", "de");
    }

    public void Dispose() => source.Dispose();

    [Fact]
    public async Task SyncAddsEveryLanguageOfTheSourceToTheOtherProjects()
    {
        // French is not registered. The source has it only through a translation.
        await source.Add("k", "Save", "Enregistrer");
        var other = AddProject("Other", "en", "hi", "ja");
        var empty = AddProject("Empty", "en");

        var result = await Sync(source.Id, apply: true);

        Assert.Equal(["de", "en", "fr", "hi"], result.Languages);
        Assert.Equal(["de", "fr"], result.Projects.Single(x => x.ProjectId == other).Added);
        Assert.Equal(["de", "fr", "hi", "ja"], await Registered(other));
        Assert.Equal(["de", "fr", "hi"], await Registered(empty));
        Assert.DoesNotContain(result.Projects, x => x.ProjectId == source.Id);
        Assert.Equal(["de", "hi"], await Registered(source.Id));
    }

    [Fact]
    public async Task SyncPreviewChangesNothing()
    {
        var other = AddProject("Other", "en");

        var result = await Sync(source.Id, apply: false);

        Assert.Equal(["de", "hi"], result.Projects.Single().Added);
        Assert.Empty(await Registered(other));
    }

    [Fact]
    public async Task SyncWarnsWhereAScheduleWouldTranslateTheNewLanguages()
    {
        var other = AddProject("Other", "en");
        AddProject("Quiet", "en");
        source.Db.ProjectAutomationSettings.Add(new ProjectAutomationSettings { ProjectId = other, AutoTranslateEnabled = true });
        await source.Db.SaveChangesAsync();

        Assert.Equal([true, false], (await Sync(source.Id, apply: false)).Projects.Select(x => x.AutoTranslateEnabled));
    }

    [Fact]
    public async Task SyncingTwiceAddsNothingMore()
    {
        AddProject("Other", "en");
        await Sync(source.Id, apply: true);

        Assert.Empty((await Sync(source.Id, apply: true)).Projects.Single().Added);
    }

    [Fact]
    public async Task ALanguageThatOnlyHasTranslationsInTheOtherProjectIsNotAddedAgain()
    {
        var other = AddProject("Other", "fr");
        source.Db.Translations.Add(new Translation { ProjectId = other, Key = "k", LanguageCode = "hi", Value = "x" });
        await source.Db.SaveChangesAsync();

        // The source's own base language is one more target language where the base is French.
        Assert.Equal(["de", "en"], (await Sync(source.Id, apply: true)).Projects.Single().Added);
    }

    [Fact]
    public async Task SyncFromAnUnknownProjectIsRefused() =>
        Assert.IsType<NotFoundObjectResult>((await controller.SyncLanguages(Guid.NewGuid(), true, default)).Result);

    [Fact]
    public async Task ANewProjectCanStartWithTheLanguagesOfAnother()
    {
        var created = await Create(new CreateProjectRequest { Name = "New", CopyLanguagesFromProjectId = source.Id });

        Assert.Equal(["de", "hi"], await Registered(created.ProjectId));
        Assert.NotEmpty(created.ApiKey);
    }

    [Fact]
    public async Task ANewProjectWithoutASourceStartsWithoutLanguages() =>
        Assert.Empty(await Registered((await Create(new CreateProjectRequest { Name = "New" })).ProjectId));

    [Theory]
    [InlineData("New", "en", true)]
    [InlineData("New", "far-too-long-code", false)]
    public async Task AWrongRequestCreatesNoProject(string name, string language, bool unknownSource)
    {
        var request = new CreateProjectRequest
        {
            Name = name,
            DefaultLanguageCode = language,
            CopyLanguagesFromProjectId = unknownSource ? Guid.NewGuid() : null
        };

        Assert.IsType<BadRequestObjectResult>((await controller.CreateProject(request, default)).Result);
        Assert.Equal(1, await source.Db.Projects.CountAsync());
    }

    [Fact]
    public async Task ANameThatIsTooLongIsRefused() =>
        Assert.IsType<BadRequestObjectResult>(
            (await controller.CreateProject(new CreateProjectRequest { Name = new string('x', 201) }, default)).Result);

    private async Task<LanguageSyncResult> Sync(Guid projectId, bool apply) =>
        Assert.IsType<LanguageSyncResult>(Assert.IsType<OkObjectResult>((await controller.SyncLanguages(projectId, apply, default)).Result).Value);

    private async Task<CreateProjectResponse> Create(CreateProjectRequest request) =>
        Assert.IsType<CreateProjectResponse>(Assert.IsType<CreatedResult>((await controller.CreateProject(request, default)).Result).Value);

    private Guid AddProject(string name, string defaultLanguage, params string[] languages)
    {
        var id = Guid.NewGuid();
        source.Db.Projects.Add(new Project { Id = id, Name = name, DefaultLanguageCode = defaultLanguage });
        source.Db.SaveChanges();
        Register(id, languages);
        return id;
    }

    private void Register(Guid projectId, params string[] languages)
    {
        source.Db.ProjectLanguages.AddRange(languages.Select(x => new ProjectLanguage { ProjectId = projectId, LanguageCode = x }));
        source.Db.SaveChanges();
    }

    private Task<List<string>> Registered(Guid projectId) =>
        source.Db.ProjectLanguages.Where(x => x.ProjectId == projectId).Select(x => x.LanguageCode).OrderBy(x => x).ToListAsync();
}
