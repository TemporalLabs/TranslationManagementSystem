using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Services;

/// <summary>A project's glossary and key notes, as context for whoever translates or reviews.</summary>
public sealed class TranslationHints(IReadOnlyCollection<GlossaryTerm> glossary, IReadOnlyDictionary<string, string> notes)
{
    private readonly List<(GlossaryTerm Term, Regex Pattern)> terms = glossary
        .Select(x => (x, new Regex($@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(x.Term)}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase)))
        .ToList();

    public static async Task<TranslationHints> LoadAsync(TmsDbContext dbContext, Guid projectId, CancellationToken cancellationToken)
    {
        var glossary = await dbContext.GlossaryTerms.AsNoTracking().Where(x => x.ProjectId == projectId).ToListAsync(cancellationToken);
        var notes = await dbContext.KeyNotes.AsNoTracking().Where(x => x.ProjectId == projectId).ToListAsync(cancellationToken);
        return new TranslationHints(glossary, notes.ToDictionary(x => x.Key, x => x.Note, StringComparer.Ordinal));
    }

    public string? NoteFor(string key) => notes.GetValueOrDefault(key);

    /// <summary>The glossary entries for a language that occur as whole words in any of the texts.</summary>
    public List<GlossaryTerm> TermsIn(IReadOnlyCollection<string> texts, string language) =>
        terms
            .Where(x => x.Term.LanguageCode is "" || x.Term.LanguageCode == language)
            .Where(x => texts.Any(x.Pattern.IsMatch))
            .GroupBy(x => x.Term.Term, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.OrderByDescending(y => y.Term.LanguageCode.Length).First().Term)
            .ToList();

    /// <summary>Terms in the text that must stay as they are in this language.</summary>
    public List<string> KeptTermsIn(string text, string language) =>
        TermsIn([text], language).Where(x => x.Translation.Length == 0).Select(x => x.Term).ToList();
}
