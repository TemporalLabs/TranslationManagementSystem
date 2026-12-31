using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tms.Api.Services;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Controllers;

[ApiController]
[Route("api/translations/quality")]
[Authorize(Policy = "AdminPolicy")]
public sealed class QualityController(TmsDbContext dbContext, TranslationWriter writer) : ControllerBase
{
    public sealed record CellsRequest(Guid ProjectId, List<CellRef> Cells);

    /// <summary>Live translations that deserve a look. Changes nothing.</summary>
    [HttpGet]
    public async Task<ActionResult<object>> Get(
        [FromQuery] Guid projectId,
        [FromQuery] string? language = null,
        [FromQuery] string? issue = null,
        [FromQuery] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (!await dbContext.Projects.AnyAsync(x => x.Id == projectId, cancellationToken))
        {
            return NotFound("Project not found.");
        }

        var normalizedLanguage = string.IsNullOrWhiteSpace(language) ? null : language.Trim().ToLowerInvariant();
        var issues = await TranslationQuality.FindAsync(dbContext, projectId, normalizedLanguage, cancellationToken);
        var selected = issues.Where(x => string.IsNullOrWhiteSpace(issue) || x.Issue == issue).ToList();

        return Ok(new
        {
            projectId,
            counts = issues.GroupBy(x => x.Issue).ToDictionary(x => x.Key, x => x.Count()),
            total = selected.Count,
            items = selected.Take(Math.Clamp(limit, 1, 500))
        });
    }

    /// <summary>Approves the current values.</summary>
    [HttpPost("accept")]
    public async Task<ActionResult<object>> Accept([FromBody] CellsRequest request, CancellationToken cancellationToken)
    {
        var checks = request.Cells.Select(x => new CellCheck(x.Key, x.LanguageCode)).ToList();
        return Ok(new { changed = await writer.SetChecksAsync(request.ProjectId, checks, cancellationToken) });
    }

    /// <summary>Marks cells for a new machine translation. The next job for those keys does the work.</summary>
    [HttpPost("retranslate")]
    public async Task<ActionResult<object>> Retranslate([FromBody] CellsRequest request, CancellationToken cancellationToken) =>
        Ok(new { changed = await writer.RequestRetranslationAsync(request.ProjectId, request.Cells, cancellationToken) });
}
