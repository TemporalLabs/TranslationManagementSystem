using Tms.Api.Services;
using Tms.Domain.Entities;

namespace Tms.Api.Tests;

public sealed class TranslationQualityTests : IDisposable
{
    private readonly TestProject project = new();

    public void Dispose() => project.Dispose();

    [Theory]
    [InlineData("Hello {{name}}", "Bonjour", "placeholder")]
    [InlineData("Please save your work", "Please save your work", "untranslated")]
    [InlineData("Open the TMS panel", "Ouvrir le panneau", "glossary")]
    [InlineData("Save", "Enregistrer", null)]
    public async Task ReportsWhatACheckFinds(string english, string french, string? expected)
    {
        project.Db.GlossaryTerms.Add(new GlossaryTerm { ProjectId = project.Id, Term = "TMS" });
        await project.Db.SaveChangesAsync();
        await project.Add("k", english, french);

        Assert.Equal(expected, (await Find()).SingleOrDefault()?.Issue);
    }

    [Fact]
    public async Task ReportsOutdatedText()
    {
        await project.Add("k", "Save", "Enregistrer", TranslationOrigin.Human);
        await project.Writer.SaveAsync(project.Id, [new("k", "en", "Save changes")], TranslationOrigin.Human);

        Assert.Equal("outdated", Assert.Single(await Find()).Issue);
    }

    [Fact]
    public async Task ReportsTheRarerOfTwoTranslationsOfTheSameSentence()
    {
        await project.Add("a", "Save changes", "Enregistrer les modifications");
        await project.Add("b", "Save changes", "Enregistrer les modifications");
        await project.Add("c", "Save changes", "Sauver les changements");
        await project.Add("d", "Open", "Ouvrir");
        await project.Add("e", "Open", "Ouvert");

        var issue = Assert.Single(await Find());

        Assert.Equal(("c", "inconsistent"), (issue.Key, issue.Issue));
        Assert.Equal("Enregistrer les modifications", issue.Suggestion);
    }

    [Fact]
    public async Task AcceptingHidesTheIssueUntilTheTextChanges()
    {
        await project.Add("k", "Please save your work", "Please save your work", TranslationOrigin.Import);
        await project.Writer.SetChecksAsync(project.Id, [new("k", "fr")]);
        Assert.Empty(await Find());

        await project.Writer.SaveAsync(project.Id, [new("k", "en", "Please save your file")], TranslationOrigin.Human);

        Assert.Equal("outdated", Assert.Single(await Find()).Issue);
    }

    [Fact]
    public async Task AskingForANewTranslationQueuesEvenTextFromAPerson()
    {
        await project.Add("k", "Save", "Sauver", TranslationOrigin.Human);

        Assert.Equal(1, await project.Writer.RequestRetranslationAsync(project.Id, [new("k", "fr")]));

        var texts = await TranslationState.FindTextsToTranslateAsync(project.Db, project.Id, "en", ["fr"], default);
        Assert.Equal("Save", texts["k"]);
        Assert.Equal("Sauver", (await project.French("k")).Value);
        Assert.Equal("waiting", Assert.Single(await Find()).Issue);
    }

    private Task<List<QualityIssue>> Find() => TranslationQuality.FindAsync(project.Db, project.Id, null, default);
}
