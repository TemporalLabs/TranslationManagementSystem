using System.Text.Json;
using Tms.Api.Services;
using Tms.Domain.Entities;

namespace Tms.Api.Tests;

public sealed class ClaudeReviewTests : IDisposable
{
    private readonly TestProject project = new();
    private readonly ClaudeReview review;

    public ClaudeReviewTests() => review = new ClaudeReview(project.Db, project.Writer);

    public void Dispose() => project.Dispose();

    [Fact]
    public async Task ExportsTextsWithTheContextAReviewerNeeds()
    {
        await project.Add("k", "Open TMS", "Ouvrir TMS");
        project.Db.GlossaryTerms.Add(new GlossaryTerm { ProjectId = project.Id, Term = "TMS" });
        project.Db.KeyNotes.Add(new KeyNote { ProjectId = project.Id, Key = "k", Note = "Button" });
        await project.Db.SaveChangesAsync();

        var pack = Assert.Single(await Export());
        var item = Assert.Single(pack.Items);

        Assert.Equal(("k", "Open TMS", "Ouvrir TMS", "Button"), (item.Key, item.Source, item.Translation, item.Note));
        Assert.Equal("TMS", Assert.Single(pack.Glossary).Term);
        Assert.NotEmpty(pack.Instructions);
    }

    [Fact]
    public async Task SplitsLargeExportsAndSkipsWhatWasAlreadyChecked()
    {
        for (var i = 0; i < 201; i++)
        {
            await project.Add($"k{i:000}", $"Text {i}", $"Texte {i}");
        }

        Assert.Equal([200, 1], (await Export()).Select(x => x.Items.Count));

        await project.Writer.SetChecksAsync(project.Id, [new("k000", "fr")]);
        Assert.Equal([200], (await Export()).Select(x => x.Items.Count));
        Assert.Equal(201, (await Export("all")).Sum(x => x.Items.Count));
    }

    [Fact]
    public async Task OkMarksTheTextAsCheckedAndUpToDate()
    {
        await project.Add("k", "Save", "Enregistrer", TranslationOrigin.Unknown);
        await project.Writer.SaveAsync(project.Id, [new("k", "en", "Save it")], TranslationOrigin.Human);

        await Import("ok");

        var french = await project.French("k");
        Assert.NotNull(french.CheckedAtUtc);
        Assert.False(TranslationState.IsOutdated(french.Value, french.SourceHash, "Save it"));
    }

    [Theory]
    [InlineData(TranslationOrigin.Machine, false, true)]
    [InlineData(TranslationOrigin.Human, true, false)]
    [InlineData(TranslationOrigin.Unknown, false, false)]
    [InlineData(TranslationOrigin.Unknown, true, true)]
    public async Task FixReplacesMachineTextAndIsOnlySuggestedForText_ThatAPersonMayHaveWritten(
        TranslationOrigin origin, bool replaceUnknown, bool replaced)
    {
        await project.Add("k", "Save", "Sauver", origin);

        await Import("fix", "Enregistrer", replaceUnknown: replaceUnknown);

        var french = await project.French("k");
        Assert.Equal(replaced ? "Enregistrer" : "Sauver", french.Value);
        Assert.Equal(replaced ? null : "Enregistrer", french.Suggestion);
        Assert.Equal(replaced ? null : "review", french.IssueCode);
        Assert.Equal(replaced, french.CheckedAtUtc is not null);
    }

    [Fact]
    public async Task UnsureFlagsTheTextAndKeepsItLive()
    {
        await project.Add("k", "Save", "Sauver");

        await Import("unsure");

        var french = await project.French("k");
        Assert.Equal(("Sauver", "review", "why"), (french.Value, french.IssueCode, french.IssueNote));
        Assert.Equal("k", Assert.Single((await Export("flagged"))[0].Items).Key);
    }

    [Fact]
    public async Task PreviewChangesNothing()
    {
        await project.Add("k", "Save", "Sauver");

        var outcome = await Import("fix", "Enregistrer", apply: false);

        Assert.Equal("replace", Assert.Single(outcome.Items).Action);
        Assert.Equal("Sauver", (await project.French("k")).Value);
    }

    [Theory]
    [InlineData("Bonjour")]
    [InlineData("")]
    [InlineData(null)]
    public async Task RejectsAFixThatIsBrokenOrEmpty(string? text)
    {
        await project.Add("k", "Hello {{name}}", "Salut {{name}}");

        var outcome = await Import("fix", text);

        Assert.Equal("rejected", Assert.Single(outcome.Items).Action);
        Assert.Equal("Salut {{name}}", (await project.French("k")).Value);
    }

    [Fact]
    public async Task RejectsAFixThatIsTooLongForTheDatabase()
    {
        await project.Add("k", "Save", "Sauver");

        Assert.Equal("rejected", Assert.Single((await Import("fix", new string('x', 4001))).Items).Action);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    public async Task SkipsAnAnswerWhenEitherTextChangedAfterTheExport(string language)
    {
        await project.Add("k", "Save", "Sauver");
        var id = (await Export())[0].Items[0].Id;
        await project.Writer.SaveAsync(project.Id, [new("k", language, "Changed")], TranslationOrigin.Human);

        var outcome = await review.ImportAsync(project.Id, Results(id, "fix", "Enregistrer"), true, true, default);

        Assert.Equal(1, outcome.Stale);
        Assert.NotEqual("Enregistrer", (await project.French("k")).Value);
    }

    [Theory]
    [InlineData("en", "tms-review-results/1")]
    [InlineData("fr", "something else")]
    public async Task RefusesFilesThatAreNotReviewResultsForATranslation(string language, string format)
    {
        await project.Add("k", "Save", "Sauver");
        var results = Results("x", "ok") with { Language = language, Format = format };

        await Assert.ThrowsAsync<ArgumentException>(() => review.ImportAsync(project.Id, results, true, false, default));
    }

    [Fact]
    public async Task ReadsTheFileThatTheInstructionsAskFor()
    {
        await project.Add("k", "Save", "Sauver");
        var id = (await Export())[0].Items[0].Id;
        var json = $$"""{"format":"tms-review-results/1","projectId":"{{project.Id}}","language":"fr","results":[{"id":"{{id}}","verdict":"fix","text":"Enregistrer","reason":"usual term"}]}""";

        var results = JsonSerializer.Deserialize<ReviewResults>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        await review.ImportAsync(project.Id, results, true, false, default);

        var french = await project.French("k");
        Assert.Equal(("Enregistrer", TranslationOrigin.Claude), (french.Value, french.Origin));
    }

    private Task<List<ReviewPack>> Export(string scope = "changed") => review.ExportAsync(project.Id, "fr", scope, default);

    private async Task<ReviewOutcome> Import(string verdict, string? text = null, bool apply = true, bool replaceUnknown = false) =>
        await review.ImportAsync(project.Id, Results((await Export("all"))[0].Items[0].Id, verdict, text), apply, replaceUnknown, default);

    private ReviewResults Results(string id, string verdict, string? text = null) =>
        new("tms-review-results/1", project.Id, "fr", [new ReviewResult(id, verdict, text, "why")]);
}
