using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Tms.Api.Services;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Tests;

public sealed class TranslationWriterTests : IDisposable
{
    private readonly Guid projectId = Guid.NewGuid();
    private readonly MemoryCache cache = new(new MemoryCacheOptions());
    private readonly TmsDbContext db;
    private readonly TranslationWriter writer;

    public TranslationWriterTests()
    {
        db = new TmsDbContext(new DbContextOptionsBuilder<TmsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        db.Projects.Add(new Project { Id = projectId, Name = "Test", DefaultLanguageCode = "en" });
        db.SaveChanges();
        writer = new TranslationWriter(db, cache);
    }

    public void Dispose()
    {
        cache.Dispose();
        db.Dispose();
    }

    [Theory]
    [InlineData(TranslationOrigin.Machine, true)]
    [InlineData(TranslationOrigin.Claude, true)]
    [InlineData(TranslationOrigin.Human, false)]
    [InlineData(TranslationOrigin.Import, false)]
    public async Task EnglishEditMakesTranslationsOutdated_AndOnlyMachineTextNeedsWork(TranslationOrigin origin, bool needsWork)
    {
        await Save("en", "Save");
        await Save("fr", "Enregistrer", origin);

        await Save("en", "Save changes");

        var french = await Cell("fr");
        Assert.Equal("Enregistrer", french.Value);
        Assert.True(TranslationState.IsOutdated(french.Value, french.SourceHash, "Save changes"));
        Assert.Equal(needsWork, TranslationState.NeedsTranslation(french.Value, french.Origin, french.SourceHash, "Save changes"));
    }

    [Fact]
    public async Task EnglishEditMarksOlderRowsOfUnknownOriginAsOutdatedWithoutQueueingThem()
    {
        AddExisting("en", "Save");
        AddExisting("fr", "Enregistrer");

        await Save("en", "Save changes");

        var french = await Cell("fr");
        Assert.True(TranslationState.IsOutdated(french.Value, french.SourceHash, "Save changes"));
        Assert.False(TranslationState.NeedsTranslation(french.Value, french.Origin, french.SourceHash, "Save changes"));
    }

    [Fact]
    public async Task RevertingTheEnglishTextMakesTheTranslationCurrentAgain()
    {
        await Save("en", "Save");
        await Save("fr", "Enregistrer", TranslationOrigin.Machine);
        await Save("en", "Save changes");
        await Save("en", "Save");

        var french = await Cell("fr");
        Assert.False(TranslationState.IsOutdated(french.Value, french.SourceHash, "Save"));
    }

    [Fact]
    public async Task MachineTextNeverReplacesTextThatAPersonWrote()
    {
        await Save("en", "Save");
        await Save("fr", "Sauver");

        var result = await writer.SaveAsync(projectId, [new("k", "fr", "Enregistrer", "Save")], TranslationOrigin.Machine);

        Assert.Equal(1, result.Skipped);
        Assert.Equal("Sauver", (await Cell("fr")).Value);
    }

    [Fact]
    public async Task MachineTextMadeFromAnOldEnglishTextIsNotSaved()
    {
        await Save("en", "Save changes");

        await writer.SaveAsync(projectId, [new("k", "fr", "Enregistrer", "Save")], TranslationOrigin.Machine);

        Assert.False(await db.Translations.AnyAsync(x => x.LanguageCode == "fr"));
    }

    [Fact]
    public async Task AnUnchangedMachineResultStillCountsAsUpToDate()
    {
        await Save("en", "Save");
        await Save("fr", "Enregistrer", TranslationOrigin.Machine);
        await Save("en", "Save it");

        await writer.SaveAsync(projectId, [new("k", "fr", "Enregistrer", "Save it")], TranslationOrigin.Machine);

        var french = await Cell("fr");
        Assert.False(TranslationState.IsOutdated(french.Value, french.SourceHash, "Save it"));
    }

    [Fact]
    public async Task SavingAnUnchangedValueDoesNotClaimItForAPerson()
    {
        await Save("en", "Save");
        await Save("fr", "Enregistrer", TranslationOrigin.Machine);

        await Save("fr", "Enregistrer");

        Assert.Equal(TranslationOrigin.Machine, (await Cell("fr")).Origin);
    }

    [Fact]
    public async Task ANewValueClearsTheOldCheckResult()
    {
        db.Translations.Add(new Translation
        {
            ProjectId = projectId, Key = "k", LanguageCode = "fr", Value = "Mal",
            IssueCode = "doubtful", IssueNote = "wrong word", CheckedAtUtc = DateTime.UtcNow
        });
        db.SaveChanges();
        db.ChangeTracker.Clear();

        await Save("fr", "Enregistrer");

        var french = await Cell("fr");
        Assert.Null(french.IssueCode);
        Assert.Null(french.IssueNote);
        Assert.Null(french.CheckedAtUtc);
    }

    [Fact]
    public async Task UndoRestoresOldValuesRemovesNewCellsAndLeavesLaterEditsAlone()
    {
        await Save("en", "Save");
        await writer.SaveAsync(projectId, [new("changed", "fr", "old"), new("edited", "fr", "old")], TranslationOrigin.Machine);
        var import = await writer.SaveAsync(
            projectId,
            [new("changed", "fr", "new"), new("edited", "fr", "new"), new("added", "fr", "new")],
            TranslationOrigin.Import);
        await writer.SaveAsync(projectId, [new("edited", "fr", "by hand")], TranslationOrigin.Human);

        var undo = await writer.UndoAsync(projectId, import.BatchId);

        Assert.Equal(2, undo!.Restored);
        Assert.Equal(1, undo.Skipped);
        var values = await db.Translations.AsNoTracking().Where(x => x.LanguageCode == "fr").ToDictionaryAsync(x => x.Key);
        Assert.Equal("old", values["changed"].Value);
        Assert.Equal(TranslationOrigin.Machine, values["changed"].Origin);
        Assert.Equal("by hand", values["edited"].Value);
        Assert.False(values.ContainsKey("added"));
    }

    [Fact]
    public async Task UndoBringsBackADeletedKeyAndCanItselfBeUndone()
    {
        await Save("en", "Save");
        await Save("fr", "Enregistrer", TranslationOrigin.Machine);
        var deleted = await writer.DeleteKeyAsync(projectId, "k");
        Assert.False(await db.Translations.AnyAsync());

        var undo = await writer.UndoAsync(projectId, deleted.BatchId);

        Assert.Equal("Enregistrer", (await Cell("fr")).Value);
        Assert.False(TranslationState.IsOutdated("x", (await Cell("fr")).SourceHash, "Save"));

        await writer.UndoAsync(projectId, undo!.BatchId);
        Assert.False(await db.Translations.AnyAsync());
    }

    [Fact]
    public async Task UndoingAMachineTranslationKeepsTheOldTextFromBeingReplacedAgain()
    {
        await Save("en", "Save");
        await Save("fr", "Enregistrer", TranslationOrigin.Machine);
        await Save("en", "Save changes");
        var job = await writer.SaveAsync(projectId, [new("k", "fr", "Mauvais", "Save changes")], TranslationOrigin.Machine);

        await writer.UndoAsync(projectId, job.BatchId);

        var french = await Cell("fr");
        Assert.Equal("Enregistrer", french.Value);
        Assert.False(TranslationState.NeedsTranslation(french.Value, french.Origin, french.SourceHash, "Save changes"));
    }

    [Fact]
    public async Task UndoIsRecordedAsAnUndo()
    {
        var saved = await Save("en", "Save");

        var undo = await writer.UndoAsync(projectId, saved.BatchId);

        Assert.False(await db.TranslationHistory.Where(x => x.BatchId == saved.BatchId).Select(x => x.IsUndo).SingleAsync());
        Assert.True(await db.TranslationHistory.Where(x => x.BatchId == undo!.BatchId).Select(x => x.IsUndo).SingleAsync());
    }

    [Fact]
    public async Task UndoOnlyWorksInsideItsOwnProject()
    {
        var saved = await Save("en", "Save");

        Assert.Null(await writer.UndoAsync(Guid.NewGuid(), saved.BatchId));
        Assert.Equal("Save", (await Cell("en")).Value);
    }

    private Task<WriteResult> Save(string language, string value, TranslationOrigin origin = TranslationOrigin.Human) =>
        writer.SaveAsync(projectId, [new("k", language, value)], origin);

    private void AddExisting(string language, string value)
    {
        db.Translations.Add(new Translation { ProjectId = projectId, Key = "k", LanguageCode = language, Value = value });
        db.SaveChanges();
        db.ChangeTracker.Clear();
    }

    private Task<Translation> Cell(string language) =>
        db.Translations.AsNoTracking().SingleAsync(x => x.LanguageCode == language);
}
