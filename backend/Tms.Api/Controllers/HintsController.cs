using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Controllers;

/// <summary>The glossary and key notes that Gemini and Claude receive with the texts.</summary>
[ApiController]
[Route("api/projects/{projectId:guid}")]
[Authorize(Policy = "AdminPolicy")]
public sealed class HintsController(TmsDbContext dbContext) : ControllerBase
{
    public sealed record GlossaryRequest(
        [Required, StringLength(200)] string Term,
        [StringLength(10)] string? LanguageCode,
        [StringLength(200)] string? Translation);

    public sealed record NoteRequest([Required, StringLength(300)] string Key, [StringLength(500)] string? Note);

    [HttpGet("glossary")]
    public async Task<ActionResult<object>> GetGlossary([FromRoute] Guid projectId, CancellationToken cancellationToken) =>
        Ok(await dbContext.GlossaryTerms
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .OrderBy(x => x.Term)
            .ThenBy(x => x.LanguageCode)
            .Select(x => new { x.Id, x.Term, x.LanguageCode, x.Translation })
            .ToListAsync(cancellationToken));

    /// <summary>Adds a term, or changes its translation when it exists for that language.</summary>
    [HttpPut("glossary")]
    public async Task<ActionResult> SaveGlossaryTerm(
        [FromRoute] Guid projectId,
        [FromBody] GlossaryRequest request,
        CancellationToken cancellationToken)
    {
        if (!await dbContext.Projects.AnyAsync(x => x.Id == projectId, cancellationToken))
        {
            return NotFound("Project not found.");
        }

        var term = request.Term.Trim();
        var language = request.LanguageCode?.Trim().ToLowerInvariant() ?? string.Empty;
        var entry = await dbContext.GlossaryTerms
            .SingleOrDefaultAsync(x => x.ProjectId == projectId && x.Term == term && x.LanguageCode == language, cancellationToken);
        if (entry is null)
        {
            entry = new GlossaryTerm { ProjectId = projectId, LanguageCode = language };
            dbContext.GlossaryTerms.Add(entry);
        }

        entry.Term = term;
        entry.Translation = request.Translation?.Trim() ?? string.Empty;
        await dbContext.SaveChangesAsync(cancellationToken);
        return Ok();
    }

    [HttpDelete("glossary/{id:long}")]
    public async Task<ActionResult> DeleteGlossaryTerm([FromRoute] Guid projectId, [FromRoute] long id, CancellationToken cancellationToken)
    {
        var entry = await dbContext.GlossaryTerms.SingleOrDefaultAsync(x => x.ProjectId == projectId && x.Id == id, cancellationToken);
        if (entry is null)
        {
            return NotFound("Term not found.");
        }

        dbContext.GlossaryTerms.Remove(entry);
        await dbContext.SaveChangesAsync(cancellationToken);
        return Ok();
    }

    /// <summary>Sets the note of a key. An empty note removes it.</summary>
    [HttpPut("notes")]
    public async Task<ActionResult> SaveNote([FromRoute] Guid projectId, [FromBody] NoteRequest request, CancellationToken cancellationToken)
    {
        if (!await dbContext.Projects.AnyAsync(x => x.Id == projectId, cancellationToken))
        {
            return NotFound("Project not found.");
        }

        var key = request.Key.Trim();
        var note = request.Note?.Trim() ?? string.Empty;
        var entry = await dbContext.KeyNotes.SingleOrDefaultAsync(x => x.ProjectId == projectId && x.Key == key, cancellationToken);

        if (note.Length == 0)
        {
            if (entry is not null)
            {
                dbContext.KeyNotes.Remove(entry);
            }
        }
        else if (entry is null)
        {
            dbContext.KeyNotes.Add(new KeyNote { ProjectId = projectId, Key = key, Note = note });
        }
        else
        {
            entry.Note = note;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return Ok();
    }
}
