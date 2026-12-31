using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Tms.Api.Services;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Tests;

public sealed class TranslationJobWorkerTests : IDisposable
{
    private readonly Guid projectId = Guid.NewGuid();
    private readonly FakeTranslator translator = new();
    private readonly ServiceProvider services;

    public TranslationJobWorkerTests()
    {
        var databaseName = Guid.NewGuid().ToString();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Gemini:DelayMsBetweenCalls"] = "200" })
            .Build();
        services = new ServiceCollection()
            .AddLogging()
            .AddMemoryCache()
            .AddSingleton<IConfiguration>(configuration)
            .AddDbContext<TmsDbContext>(options => options.UseInMemoryDatabase(databaseName))
            .AddScoped<TranslationWriter>()
            .AddScoped<ITranslationUsageService, TranslationUsageService>()
            .AddSingleton<IGoogleTranslateService>(translator)
            .AddSingleton<SchedulerHeartbeatWriter>()
            .BuildServiceProvider();

        InDatabase(db => db.Projects.Add(new Project { Id = projectId, Name = "Test", DefaultLanguageCode = "en" }));
    }

    public void Dispose() => services.Dispose();

    [Fact]
    public async Task TranslatesBlankAndOutdatedMachineCellsButKeepsOutdatedHumanText()
    {
        var oldHash = TranslationState.HashSource("Old text");
        InDatabase(db =>
        {
            Add(db, "blank", "en", "Blank text");
            Add(db, "machine", "en", "New text");
            Add(db, "machine", "fr", "ancien", TranslationOrigin.Machine, oldHash);
            Add(db, "human", "en", "New text");
            Add(db, "human", "fr", "ancien", TranslationOrigin.Human, oldHash);
        });

        await RunJob(("blank", "Blank text"), ("machine", "New text"), ("human", "New text"));

        var french = French();
        Assert.Equal("fr:Blank text", french["blank"].Value);
        Assert.Equal(TranslationOrigin.Machine, french["blank"].Origin);
        Assert.Equal("fr:New text", french["machine"].Value);
        Assert.Equal("ancien", french["human"].Value);
    }

    [Fact]
    public async Task TranslatesTheCurrentEnglishTextWhenItChangedWhileTheJobWasQueued()
    {
        InDatabase(db => Add(db, "k", "en", "Current text"));

        await RunJob(("k", "Text when queued"));

        Assert.Equal("fr:Current text", French()["k"].Value);
    }

    [Fact]
    public async Task KeepsATranslationThatAPersonTypedWhileTheProviderWasWorking()
    {
        InDatabase(db => Add(db, "k", "en", "Some text"));
        translator.BeforeAnswer = () => InDatabase(db => Add(db, "k", "fr", "tapé à la main", TranslationOrigin.Human));

        await RunJob(("k", "Some text"));

        Assert.Equal("tapé à la main", French()["k"].Value);
    }

    [Fact]
    public async Task DropsAResultWhenTheEnglishTextChangedWhileTheProviderWasWorking()
    {
        InDatabase(db => Add(db, "k", "en", "Some text"));
        translator.BeforeAnswer = () => InDatabase(db => db.Translations.Single(x => x.LanguageCode == "en").Value = "Edited text");

        await RunJob(("k", "Some text"));

        Assert.Empty(French());
    }

    [Fact]
    public async Task ReusesTheTranslationOfTheSameSentenceButAsksAgainForSingleWords()
    {
        InDatabase(db =>
        {
            Add(db, "old.sentence", "en", "Save changes");
            Add(db, "old.sentence", "fr", "Enregistrer les modifications");
            Add(db, "new.sentence", "en", "Save changes");
            Add(db, "old.word", "en", "Open");
            Add(db, "old.word", "fr", "Ouvert");
            Add(db, "new.word", "en", "Open");
        });

        await RunJob(("new.sentence", "Save changes"), ("new.word", "Open"));

        Assert.Equal("Enregistrer les modifications", French()["new.sentence"].Value);
        Assert.Equal(["new.word"], translator.Requested);
    }

    [Fact]
    public async Task GivesTheSameSentenceOneTranslationWithinAJob()
    {
        InDatabase(db =>
        {
            Add(db, "a", "en", "Save changes");
            Add(db, "b", "en", "Save changes");
        });
        translator.AddKey = true;

        await RunJob(("a", "Save changes"), ("b", "Save changes"));

        Assert.Equal(French()["a"].Value, French()["b"].Value);
    }

    [Fact]
    public async Task DoesNotReuseATranslationThatIsOutdatedOrDoubted()
    {
        InDatabase(db =>
        {
            Add(db, "outdated", "en", "Save changes");
            Add(db, "outdated", "fr", "vieux texte", TranslationOrigin.Human, TranslationState.HashSource("Other text"));
            Add(db, "doubted", "en", "Save changes");
            Add(db, "doubted", "fr", "mauvais texte");
            Add(db, "k", "en", "Save changes");
        });
        InDatabase(db => db.Translations.Single(x => x.Key == "doubted" && x.LanguageCode == "fr").IssueCode = "review");

        await RunJob(("k", "Save changes"));

        Assert.Equal("fr:Save changes", French()["k"].Value);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.PaymentRequired, "credit")]
    [InlineData(System.Net.HttpStatusCode.Forbidden, "API key")]
    public async Task StopsAtOnceAndSaysWhyWhenTheAccountCannotBeUsed(System.Net.HttpStatusCode status, string reason)
    {
        InDatabase(db => Add(db, "a", "en", "Some text"));
        translator.BeforeAnswer = () => throw new HttpRequestException("raw provider error", null, status);

        var job = await RunJob(TranslationJobStatus.Failed, ("a", "Some text"));

        Assert.Contains(reason, job.ErrorMessage);
        Assert.Single(translator.Requested);
    }

    private Task<TranslationJob> RunJob(params (string Key, string Text)[] texts) => RunJob(TranslationJobStatus.Completed, texts);

    private async Task<TranslationJob> RunJob(TranslationJobStatus expected, params (string Key, string Text)[] texts)
    {
        var jobId = Guid.NewGuid();
        InDatabase(db => db.TranslationJobs.Add(new TranslationJob
        {
            Id = jobId,
            ProjectId = projectId,
            BaseLanguageCode = "en",
            Status = TranslationJobStatus.Queued,
            TargetLanguagesJson = """["fr"]""",
            TextsJson = JsonSerializer.Serialize(texts.ToDictionary(x => x.Key, x => x.Text)),
            FailedChunksJson = "[]"
        }));

        using var worker = new TranslationJobWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<IConfiguration>(),
            NullLogger<TranslationJobWorker>.Instance,
            services.GetRequiredService<SchedulerHeartbeatWriter>());
        await worker.StartAsync(CancellationToken.None);
        try
        {
            for (var i = 0; i < 100; i++)
            {
                await Task.Delay(50);
                TranslationJob? job = null;
                InDatabase(db => job = db.TranslationJobs.AsNoTracking().Single(x => x.Id == jobId));
                if (job!.CompletedAtUtc is not null)
                {
                    Assert.True(job.Status == expected, job.ErrorMessage);
                    return job;
                }
            }

            throw new TimeoutException("The job did not finish.");
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private void InDatabase(Action<TmsDbContext> action)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TmsDbContext>();
        action(db);
        db.SaveChanges();
    }

    private void Add(TmsDbContext db, string key, string language, string value, TranslationOrigin origin = default, string? sourceHash = null) =>
        db.Translations.Add(new Translation
        {
            ProjectId = projectId, Key = key, LanguageCode = language, Value = value, Origin = origin, SourceHash = sourceHash
        });

    private Dictionary<string, Translation> French()
    {
        Dictionary<string, Translation> rows = [];
        InDatabase(db => rows = db.Translations.AsNoTracking().Where(x => x.LanguageCode == "fr").ToDictionary(x => x.Key));
        return rows;
    }

    /// <summary>Stands in for Gemini: answers "fr:&lt;source&gt;".</summary>
    private sealed class FakeTranslator : IGoogleTranslateService
    {
        public Action? BeforeAnswer { get; set; }

        /// <summary>Makes repeated texts come back different, as a real model can.</summary>
        public bool AddKey { get; set; }

        public List<string> Requested { get; } = [];

        public Task<TranslateLanguageBatchResult> TranslateBatchForLanguageWithUsageAsync(
            IReadOnlyDictionary<string, string> textsByKey, string targetLanguageCode, TranslationHints? hints, CancellationToken cancellationToken)
        {
            Requested.AddRange(textsByKey.Keys);
            BeforeAnswer?.Invoke();
            return Task.FromResult(new TranslateLanguageBatchResult(
                textsByKey.ToDictionary(x => x.Key, x => $"{targetLanguageCode}:{x.Value}" + (AddKey ? $" ({x.Key})" : "")), 10));
        }

        public Task<string> TranslateAsync(string text, string sourceLanguageCode, string targetLanguageCode, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string>> TranslateManyAsync(string sourceText, IReadOnlyCollection<string> targetLanguages, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TranslateManyResult> TranslateManyWithUsageAsync(string sourceText, IReadOnlyCollection<string> targetLanguages, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
