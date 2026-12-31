using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tms.Api.Services;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Controllers;

[ApiController]
[Route("api/translations/review")]
[Authorize(Policy = "AdminPolicy")]
public sealed class ClaudeReviewController(TmsDbContext dbContext, ClaudeReview review) : ControllerBase
{
    /// <summary>Files for Claude to check, about 200 texts each.</summary>
    [HttpGet("packs")]
    public async Task<ActionResult<object>> Export(
        [FromQuery] Guid projectId,
        [FromQuery] string language,
        [FromQuery] string scope = "changed",
        CancellationToken cancellationToken = default)
    {
        if (scope is not ("changed" or "flagged" or "all"))
        {
            return BadRequest("scope must be changed, flagged or all.");
        }

        if (!await dbContext.Projects.AnyAsync(x => x.Id == projectId, cancellationToken))
        {
            return NotFound("Project not found.");
        }

        return Ok(await review.ExportAsync(projectId, language.Trim().ToLowerInvariant(), scope, cancellationToken));
    }

    /// <summary>Previews Claude's answers, or applies them when apply=true.</summary>
    [HttpPost("results")]
    public async Task<ActionResult<object>> Import(
        [FromQuery] Guid projectId,
        [FromBody] ReviewResults results,
        [FromQuery] bool apply = false,
        [FromQuery] bool replaceUnknown = false,
        CancellationToken cancellationToken = default)
    {
        if (!await dbContext.Projects.AnyAsync(x => x.Id == projectId, cancellationToken))
        {
            return NotFound("Project not found.");
        }

        try
        {
            return Ok(await review.ImportAsync(projectId, results, apply, replaceUnknown, cancellationToken));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}
