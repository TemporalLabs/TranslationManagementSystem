using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Tms.Api.Services;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Tests;

/// <summary>An in-memory database holding one project whose default language is English.</summary>
public sealed class TestProject : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions());

    public TestProject()
    {
        Db = new TmsDbContext(new DbContextOptionsBuilder<TmsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        Db.Projects.Add(new Project { Id = Id, Name = "Test", DefaultLanguageCode = "en" });
        Db.SaveChanges();
        Writer = new TranslationWriter(Db, cache);
    }

    public Guid Id { get; } = Guid.NewGuid();
    public TmsDbContext Db { get; }
    public TranslationWriter Writer { get; }

    /// <summary>Adds a key with its English and French text, made from that English text.</summary>
    public async Task Add(string key, string english, string french, TranslationOrigin origin = TranslationOrigin.Machine)
    {
        await Writer.SaveAsync(Id, [new(key, "en", english)], TranslationOrigin.Human);
        await Writer.SaveAsync(Id, [new(key, "fr", french)], origin);
        if (origin == TranslationOrigin.Unknown)
        {
            (await Db.Translations.SingleAsync(x => x.Key == key && x.LanguageCode == "fr")).SourceHash = null;
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }
    }

    public Task<Translation> French(string key) =>
        Db.Translations.AsNoTracking().SingleAsync(x => x.Key == key && x.LanguageCode == "fr");

    public void Dispose()
    {
        cache.Dispose();
        Db.Dispose();
    }
}
