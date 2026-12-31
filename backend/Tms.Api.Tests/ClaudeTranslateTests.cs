using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tms.Api.Services;
using Tms.Domain.Entities;

namespace Tms.Api.Tests;

public sealed class ClaudeTranslateTests : IDisposable
{
    private readonly TestProject project = new();
    private readonly ClaudeTranslate translate;

    public ClaudeTranslateTests()
    {
        translate = new ClaudeTranslate(project.Db, project.Writer);
        project.Db.ProjectLanguages.AddRange(
            new ProjectLanguage { ProjectId = project.Id, LanguageCode = "fr" },
            new ProjectLanguage { ProjectId = project.Id, LanguageCode = "hi" });
        project.Db.SaveChanges();
    }

    public void Dispose() => project.Dispose();

    [Fact]
    public async Task ListsARepeatedSentenceOnceForAllKeysAndLanguages()
    {
        await English(("a", "Save changes"), ("b", "Save changes"));

        var item = Assert.Single((await Export()).Pack!.Items);

        Assert.Equal("Save changes", item.Text);
        Assert.Equal(["fr", "hi"], item.Languages);
        Assert.Null(item.Context);
    }

    [Fact]
    public async Task ListsASingleWordPerKeyBecauseItsMeaningDependsOnThePlace()
    {
        await English(("door.open", "Open"), ("status.open", "Open"));
        project.Db.KeyNotes.Add(new KeyNote { ProjectId = project.Id, Key = "door.open", Note = "Button" });
        await project.Db.SaveChangesAsync();

        Assert.Equal(["door.open: Button", "status.open"], (await Export()).Pack!.Items.Select(x => x.Context));
    }

    [Fact]
    public async Task ExportsOnlyWhatTheSharedRuleSaysNeedsTranslating()
    {
        await project.Add("machine", "Old text", "Ancien texte", TranslationOrigin.Claude);
        await project.Add("human", "Old words", "Anciens mots", TranslationOrigin.Human);
        await project.Add("current", "Same text", "Même texte");
        await English(("machine", "New text"), ("human", "New words"));

        var pack = (await Export("fr")).Pack!;

        Assert.Equal("New text", Assert.Single(pack.Items).Text);
    }

    [Fact]
    public async Task FillsKnownSentencesAndTextsWithoutWordsItself()
    {
        await project.Add("known", "Save changes", "Enregistrer les modifications");
        await English(("again", "Save changes"), ("count", "{{count}} / 10"));

        var export = await Export("fr");

        Assert.Equal((2, null), (export.Filled, export.Pack));
        Assert.Equal("Enregistrer les modifications", (await project.French("again")).Value);
        Assert.Equal("{{count}} / 10", (await project.French("count")).Value);
    }

    [Fact]
    public async Task DoesNotFillACellThatSomeoneWantsTranslatedAgain()
    {
        await project.Add("a", "Save changes", "Sauver");
        await project.Add("b", "Save changes", "Sauver");
        await project.Writer.RequestRetranslationAsync(project.Id, [new("a", "fr")]);

        var export = await Export("fr");

        Assert.Equal(0, export.Filled);
        Assert.Equal("Save changes", Assert.Single(export.Pack!.Items).Text);
    }

    [Fact]
    public async Task ImportWritesEveryKeyThatSharesTheText()
    {
        await English(("a", "Save changes"), ("b", "Save changes"));

        var outcome = await Import("Enregistrer les modifications");

        Assert.Equal(2, outcome.Accepted);
        foreach (var key in new[] { "a", "b" })
        {
            var french = await project.French(key);
            Assert.Equal(("Enregistrer les modifications", TranslationOrigin.Claude), (french.Value, french.Origin));
            Assert.False(TranslationState.IsOutdated(french.Value, french.SourceHash, "Save changes"));
        }

        Assert.Null((await Export("fr")).Pack);
        Assert.Equal(2, (await project.Writer.UndoAsync(project.Id, outcome.BatchId!.Value))!.Restored);
    }

    [Fact]
    public async Task PreviewChangesNothing()
    {
        await English(("a", "Save changes"));

        var outcome = await Import("Enregistrer", apply: false);

        Assert.Equal((1, null), (outcome.Accepted, outcome.BatchId));
        Assert.False(await project.Db.Translations.AnyAsync(x => x.LanguageCode == "fr"));
    }

    [Theory]
    [InlineData("Bonjour")]
    [InlineData("Hello {{name}}")]
    [InlineData("  ")]
    [InlineData(null)]
    public async Task RejectsABrokenOrUntranslatedText(string? text)
    {
        await English(("a", "Hello {{name}}"));

        var outcome = await Import(text);

        Assert.Equal((0, 1), (outcome.Accepted, outcome.Rejected));
        Assert.NotNull(Assert.Single(outcome.Items).Problem);
        Assert.False(await project.Db.Translations.AnyAsync(x => x.LanguageCode == "fr"));
    }

    [Fact]
    public async Task AnEqualsSignKeepsTheSourceTextSoItIsNotExportedForever()
    {
        await English(("a", "SMS"));

        var outcome = await Import("=", language: "hi");

        Assert.Equal((1, 1), (outcome.Accepted, outcome.Kept));
        Assert.Equal("SMS", (await project.Db.Translations.AsNoTracking().SingleAsync(x => x.LanguageCode == "hi")).Value);
        Assert.Null((await Export("hi")).Pack);
    }

    [Fact]
    public async Task TheSameTextAgainSettlesARequestForANewTranslation()
    {
        await project.Add("a", "Save changes", "Enregistrer");
        await project.Writer.RequestRetranslationAsync(project.Id, [new("a", "fr")]);

        await Import("Enregistrer");

        Assert.Null((await Export("fr")).Pack);
    }

    [Theory]
    [InlineData("en", "Save it")]
    [InlineData("fr", "Sauvegarder")]
    public async Task SkipsAnAnswerWhenTheSourceChangedOrSomeoneFilledTheCell(string language, string text)
    {
        await English(("a", "Save changes"));
        var id = (await Export("fr")).Pack!.Items[0].Id;
        await project.Writer.SaveAsync(project.Id, [new("a", language, text)], TranslationOrigin.Human);

        var outcome = await translate.ImportAsync(project.Id, Results(id, "Enregistrer"), true, default);

        Assert.Equal((0, 1), (outcome.Accepted, outcome.Stale));
        Assert.False(await project.Db.Translations.AnyAsync(x => x.Value == "Enregistrer"));
    }

    [Fact]
    public async Task RefusesFilesThatDoNotBelongHere()
    {
        await English(("a", "Save changes"));
        var good = Results("x", "y");

        foreach (var bad in new[]
        {
            good with { Format = "other" },
            good with { ProjectId = Guid.NewGuid() },
            good with { Translations = null },
            Results("x", "y", "zz"),
            Results("x", "y", "en"),
        })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => translate.ImportAsync(project.Id, bad, true, default));
        }

        await Assert.ThrowsAsync<ArgumentException>(() => Export("zz"));
    }

    [Fact]
    public async Task SendsOnlyGlossaryTermsThatOccur()
    {
        await English(("a", "Open the Vault"));
        project.Db.GlossaryTerms.AddRange(
            new GlossaryTerm { ProjectId = project.Id, Term = "Vault", LanguageCode = "fr", Translation = "Coffre" },
            new GlossaryTerm { ProjectId = project.Id, Term = "TMS" });
        await project.Db.SaveChangesAsync();

        Assert.Equal(new TranslateTerm("Vault", "fr", "Coffre"), Assert.Single((await Export()).Pack!.Glossary));
    }

    [Fact]
    public async Task ReadsTheFileThatTheSkillWrites()
    {
        await English(("a", "Save changes"));
        var id = (await Export("fr")).Pack!.Items[0].Id;
        var json = $$$$"""{"format":"tms-translate-results/1","projectId":"{{{{project.Id}}}}","translations":{"fr":{"{{{{id}}}}":"Enregistrer"}}}""";

        var results = JsonSerializer.Deserialize<TranslateResults>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        Assert.Equal(1, (await translate.ImportAsync(project.Id, results, true, default)).Accepted);
    }

    private async Task English(params (string Key, string Text)[] texts) =>
        await project.Writer.SaveAsync(project.Id, texts.Select(x => new TranslationWrite(x.Key, "en", x.Text)).ToList(), TranslationOrigin.Human);

    private Task<TranslateExport> Export(params string[] languages) =>
        translate.ExportAsync(project.Id, languages.Length == 0 ? ["fr", "hi"] : languages, default);

    private async Task<TranslateOutcome> Import(string? text, bool apply = true, string language = "fr") =>
        await translate.ImportAsync(project.Id, Results((await Export(language)).Pack!.Items[0].Id, text, language), apply, default);

    private TranslateResults Results(string id, string? text, string language = "fr") =>
        new("tms-translate-results/1", project.Id, new() { [language] = new() { [id] = text } });
}
