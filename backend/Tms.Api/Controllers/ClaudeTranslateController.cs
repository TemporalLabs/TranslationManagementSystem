using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tms.Api.Services;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Controllers;

[ApiController]
[Route("api/translations/claude-translate")]
[Authorize(Policy = "AdminPolicy")]
public sealed class ClaudeTranslateController(TmsDbContext dbContext, ClaudeTranslate translate) : ControllerBase
{
    /// <summary>Fills repeated texts, then returns the rest for Claude. A POST, because it saves the fills.</summary>
    [HttpPost("export")]
    public Task<ActionResult<object>> Export([FromQuery] Guid projectId, [FromBody] string[] languages, CancellationToken cancellationToken) =>
        RunAsync(projectId, async () => await translate.ExportAsync(projectId, languages, cancellationToken), cancellationToken);

    /// <summary>Previews Claude's translations, or saves them when apply=true.</summary>
    [HttpPost("results")]
    public Task<ActionResult<object>> Import(
        [FromQuery] Guid projectId,
        [FromBody] TranslateResults results,
        [FromQuery] bool apply = false,
        CancellationToken cancellationToken = default) =>
        RunAsync(projectId, async () => await translate.ImportAsync(projectId, results, apply, cancellationToken), cancellationToken);

    private async Task<ActionResult<object>> RunAsync(Guid projectId, Func<Task<object>> action, CancellationToken cancellationToken)
    {
        if (!await dbContext.Projects.AnyAsync(x => x.Id == projectId, cancellationToken))
        {
            return NotFound("Project not found.");
        }

        try
        {
            return Ok(await action());
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}
