using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Tms.Api.Controllers;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;
using Tms.Infrastructure.Security;

namespace Tms.Api.Tests;

public sealed class TranslationsControllerTests : IDisposable
{
    private const string ApiKey = "test-key";

    private readonly Guid projectId = Guid.NewGuid();
    private readonly TmsDbContext db;
    private readonly ServiceProvider services;
    private readonly TranslationsController controller;

    public TranslationsControllerTests()
    {
        db = new TmsDbContext(new DbContextOptionsBuilder<TmsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

        db.Projects.Add(new Project
        {
            Id = projectId,
            Name = "Test",
            DefaultLanguageCode = "en",
            ApiKeyHash = BCrypt.Net.BCrypt.HashPassword(ApiKey, workFactor: 4)
        });
        db.SaveChanges();

        // Only the provider-facing services are absent: no endpoint tested here may call Gemini.
        services = new ServiceCollection()
            .AddSingleton(db)
            .AddMemoryCache()
            .AddSingleton<Tms.Api.Services.TranslationWriter>()
            .AddSingleton<IApiKeyValidator, ApiKeyValidator>()
            .AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(
                new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build())
            .AddSingleton<Tms.Api.Services.ITranslationUsageService, Tms.Api.Services.TranslationUsageService>()
            .AddSingleton<Tms.Api.Services.IGoogleTranslateService>(provider =>
                new Tms.Api.Services.GoogleTranslateService(
                    new HttpClient(new NoNetworkHandler()),
                    provider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(),
                    provider.GetRequiredService<IMemoryCache>()))
            .BuildServiceProvider();

        controller = ActivatorUtilities.CreateInstance<TranslationsController>(services);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
    }

    public void Dispose()
    {
        services.Dispose();
        db.Dispose();
    }

    [Fact]
    public async Task RetryFailed_QueuesOnlyTheChunksTheWorkerRecordedAsFailed()
    {
        var job = new TranslationJob
        {
            ProjectId = projectId,
            Status = TranslationJobStatus.Completed,
            TargetLanguagesJson = """["de","fr"]""",
            TextsJson = """{"home.title":"Home page","home.body":"Welcome back"}""",
            // Exactly what TranslationJobWorker writes: camelCase property names.
            FailedChunksJson = """[{"language":"fr","keyCount":1,"keys":["home.title"],"error":"timeout"}]"""
        };
        db.TranslationJobs.Add(job);
        await db.SaveChangesAsync();

        var response = await controller.RetryFailedChunks(job.Id, CancellationToken.None);

        Assert.IsType<AcceptedResult>(response.Result);
        var retry = await db.TranslationJobs.SingleAsync(x => x.Id != job.Id);
        Assert.Equal(TranslationJobStatus.Queued, retry.Status);
        Assert.Equal(["fr"], JsonSerializer.Deserialize<string[]>(retry.TargetLanguagesJson)!);
        Assert.Equal(
            new Dictionary<string, string> { ["home.title"] = "Home page" },
            JsonSerializer.Deserialize<Dictionary<string, string>>(retry.TextsJson)!);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GetTranslations_BlankCellFallsBackToDefaultLanguage(string blank)
    {
        AddTranslation("home.title", "en", "Home page");
        AddTranslation("home.title", "fr", blank);
        AddTranslation("home.body", "en", "Welcome back");
        AddTranslation("home.body", "fr", "Bon retour");

        var result = await GetTranslations("fr");

        Assert.Equal("Home page", result["home.title"]);
        Assert.Equal("Bon retour", result["home.body"]);
    }

    [Fact]
    public async Task GetTranslations_BlankCellWithNoDefaultValueKeepsTheKey()
    {
        AddTranslation("only.fr", "fr", "");

        var result = await GetTranslations("fr");

        Assert.Equal("", result["only.fr"]);
    }

    [Fact]
    public async Task ExportComplete_BlankCellFallsBackToBaseLanguage()
    {
        AddTranslation("home.title", "en", "Home page");
        AddTranslation("home.title", "fr", "");

        var response = await controller.ExportFlatJson(projectId, "complete", null, ApiKey);

        var body = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(response.Result).Value);
        Assert.Equal("Home page", body.GetProperty("files").GetProperty("fr").GetProperty("home.title").GetString());
    }

    [Fact]
    public async Task EnglishEdit_ReachesLanguagesThatFallBackToItAtOnce()
    {
        await Upsert("home.title", "en", "Home page");
        Assert.Equal("Home page", (await GetTranslations("fr"))["home.title"]);

        await Upsert("home.title", "en", "Start page");

        Assert.Equal("Start page", (await GetTranslations("fr"))["home.title"]);
    }

    [Fact]
    public async Task MissingSourceTexts_IncludesOutdatedMachineTextButNotHumanText()
    {
        AddOutdated("machine", TranslationOrigin.Machine);
        AddOutdated("human", TranslationOrigin.Human);
        AddOutdated("unknown", TranslationOrigin.Unknown);

        var body = Body(await controller.GetMissingSourceTexts(projectId, "en", ["fr"]));

        Assert.Equal(["machine"], body.GetProperty("texts").EnumerateObject().Select(x => x.Name));
    }

    [Fact]
    public async Task MissingStats_CountBlankCellsAsMissingAndReportOutdatedOnes()
    {
        AddTranslation("blank", "en", "Text");
        AddTranslation("blank", "fr", " ");
        AddOutdated("human", TranslationOrigin.Human);
        AddOutdated("unknown", TranslationOrigin.Unknown);

        var body = Body(await controller.GetMissingTranslationStats(projectId));

        var french = body.GetProperty("languages").EnumerateArray().Single(x => x.GetProperty("languageCode").GetString() == "fr");
        Assert.Equal(1, french.GetProperty("missingKeys").GetInt32());
        Assert.Equal(2, french.GetProperty("outdatedKeys").GetInt32());
        Assert.Equal(1, body.GetProperty("outdatedUnknownOrigin").GetInt32());
    }

    [Fact]
    public async Task GetAll_MarksOutdatedCells()
    {
        AddOutdated("k", TranslationOrigin.Human);

        var body = Body(await controller.GetAllTranslations(projectId));

        var outdated = body.GetProperty("items").EnumerateArray()
            .Where(x => x.GetProperty("IsOutdated").GetBoolean())
            .Select(x => x.GetProperty("LanguageCode").GetString());
        Assert.Equal(["fr"], outdated);
    }

    [Fact]
    public async Task RetranslateOutdated_ReleasesOnlyOutdatedTextOfUnknownOrigin()
    {
        AddOutdated("unknown", TranslationOrigin.Unknown);
        AddOutdated("human", TranslationOrigin.Human);
        AddTranslation("current", "en", "Text");
        AddTranslation("current", "fr", "Texte");

        var body = Body(await controller.AllowRetranslation(projectId));

        Assert.Equal(1, body.GetProperty("released").GetInt32());
        var texts = Body(await controller.GetMissingSourceTexts(projectId, "en", ["fr"])).GetProperty("texts");
        Assert.Equal(["unknown"], texts.EnumerateObject().Select(x => x.Name));
    }

    [Fact]
    public async Task History_ListsChangesTogetherAndUndoesThem()
    {
        await Upsert("k", "en", "First");
        await Upsert("k", "en", "Second");

        var changes = Body(await controller.GetHistory(projectId)).GetProperty("changes").EnumerateArray().ToList();
        Assert.Equal(2, changes.Count);
        Assert.Equal("Second", changes[0].GetProperty("newValue").GetString());
        Assert.Equal("First", changes[0].GetProperty("oldValue").GetString());

        await controller.UndoChange(changes[0].GetProperty("batchId").GetGuid(), projectId);

        Assert.Equal("First", (await GetTranslations("en"))["k"]);
        Assert.IsType<NotFoundObjectResult>((await controller.UndoChange(Guid.NewGuid(), projectId)).Result);
    }

    private static JsonElement Body(ActionResult<object> response) =>
        JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(response.Result).Value);

    private async Task Upsert(string key, string language, string value) =>
        Assert.IsType<OkResult>(await controller.UpsertTranslation(
            new Tms.Api.Models.Translations.UpsertTranslationRequest { ProjectId = projectId, Key = key, LanguageCode = language, Value = value },
            CancellationToken.None));

    private void AddOutdated(string key, TranslationOrigin origin)
    {
        AddTranslation(key, "en", "New text");
        AddTranslation(key, "fr", "ancien", origin, Tms.Api.Services.TranslationState.HashSource("Old text"));
    }

    private void AddTranslation(string key, string language, string value, TranslationOrigin origin = default, string? sourceHash = null)
    {
        db.Translations.Add(new Translation
        {
            ProjectId = projectId, Key = key, LanguageCode = language, Value = value, Origin = origin, SourceHash = sourceHash
        });
        db.SaveChanges();
    }

    private async Task<IDictionary<string, string>> GetTranslations(string language)
    {
        var response = await controller.GetTranslations(projectId, language, ApiKey, CancellationToken.None);
        return Assert.IsAssignableFrom<IDictionary<string, string>>(Assert.IsType<OkObjectResult>(response.Result).Value);
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Tests must not call the translation provider.");
    }
}
