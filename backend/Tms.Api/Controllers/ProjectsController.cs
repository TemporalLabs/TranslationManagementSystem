using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tms.Api.Models.Projects;
using Tms.Api.Services;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;

namespace Tms.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = "AdminPolicy")]
public sealed class ProjectsController(TmsDbContext dbContext) : ControllerBase
{
    private const int DefaultScheduleMinutes = 60;
    private const int DefaultMaxRequestsPerRun = 300;

    [HttpGet]
    public async Task<ActionResult<object>> GetProjects(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 500);

        var query = dbContext.Projects.AsNoTracking();
        var total = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderBy(x => x.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                projectId = x.Id,
                name = x.Name,
                defaultLanguageCode = x.DefaultLanguageCode,
                createdAtUtc = x.CreatedAtUtc
            })
            .ToListAsync(cancellationToken);

        return Ok(new
        {
            total,
            page,
            pageSize,
            items
        });
    }

    [HttpPost]
    public async Task<ActionResult<CreateProjectResponse>> CreateProject(
        [FromBody] CreateProjectRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return BadRequest("Name is required.");
        }

        var normalizedName = request.Name.Trim();
        var normalizedDefaultLanguage = string.IsNullOrWhiteSpace(request.DefaultLanguageCode)
            ? "en"
            : request.DefaultLanguageCode.Trim().ToLowerInvariant();

        if (normalizedName.Length > 200 || normalizedDefaultLanguage.Length > 10)
        {
            return BadRequest("Name may have up to 200 characters and the base language code up to 10.");
        }

        Project? languageSource = null;
        if (request.CopyLanguagesFromProjectId is { } languageSourceId)
        {
            languageSource = await dbContext.Projects.AsNoTracking().SingleOrDefaultAsync(x => x.Id == languageSourceId, cancellationToken);
            if (languageSource is null)
            {
                return BadRequest("The project to copy languages from was not found.");
            }
        }

        var nameExists = await dbContext.Projects
            .AsNoTracking()
            .AnyAsync(x => x.Name == normalizedName, cancellationToken);

        if (nameExists)
        {
            return Conflict("A project with the same name already exists.");
        }

        var apiKey = string.IsNullOrWhiteSpace(request.ApiKey)
            ? GenerateSecureKey(Math.Clamp(request.ApiKeyLength, 24, 128))
            : request.ApiKey.Trim();

        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = normalizedName,
            DefaultLanguageCode = normalizedDefaultLanguage,
            ApiKeyHash = BCrypt.Net.BCrypt.HashPassword(apiKey),
            CreatedAtUtc = DateTime.UtcNow
        };

        dbContext.Projects.Add(project);
        if (languageSource is not null)
        {
            var languages = await ProjectLanguageSync.LanguagesOfAsync(dbContext, languageSource, cancellationToken);
            ProjectLanguageSync.Register(dbContext, project.Id, languages.Where(x => x != normalizedDefaultLanguage));
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        await EnsureAutomationSettingsAsync(project.Id, cancellationToken);

        return Created($"/api/projects/{project.Id}", new CreateProjectResponse
        {
            ProjectId = project.Id,
            Name = project.Name,
            DefaultLanguageCode = project.DefaultLanguageCode,
            ApiKey = apiKey
        });
    }

    /// <summary>
    /// Adds this project's languages to every other project. Nothing is removed. Without apply=true
    /// it only reports what would be added.
    /// </summary>
    [HttpPost("{projectId:guid}/languages/sync")]
    public async Task<ActionResult<object>> SyncLanguages(
        [FromRoute] Guid projectId,
        [FromQuery] bool apply = false,
        CancellationToken cancellationToken = default)
    {
        var source = await dbContext.Projects.AsNoTracking().SingleOrDefaultAsync(x => x.Id == projectId, cancellationToken);
        return source is null
            ? NotFound("Project not found.")
            : Ok(await ProjectLanguageSync.RunAsync(dbContext, source, apply, cancellationToken));
    }

    [HttpGet("{projectId:guid}/automation")]
    public async Task<ActionResult<ProjectAutomationSettingsResponse>> GetAutomationSettings(
        [FromRoute] Guid projectId,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
        {
            return BadRequest("ProjectId is required.");
        }

        var projectExists = await dbContext.Projects
            .AsNoTracking()
            .AnyAsync(x => x.Id == projectId, cancellationToken);

        if (!projectExists)
        {
            return NotFound("Project not found.");
        }

        var settings = await EnsureAutomationSettingsAsync(projectId, cancellationToken);
        return Ok(new ProjectAutomationSettingsResponse
        {
            ProjectId = settings.ProjectId,
            AutoTranslateEnabled = settings.AutoTranslateEnabled,
            ScheduleMinutes = settings.ScheduleMinutes,
            MaxRequestsPerRun = settings.MaxRequestsPerRun,
            LastRunAtUtc = settings.LastRunAtUtc,
            NextRunAtUtc = settings.NextRunAtUtc
        });
    }

    [HttpPut("{projectId:guid}/automation")]
    public async Task<ActionResult<ProjectAutomationSettingsResponse>> UpdateAutomationSettings(
        [FromRoute] Guid projectId,
        [FromBody] UpdateProjectAutomationSettingsRequest request,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
        {
            return BadRequest("ProjectId is required.");
        }

        var projectExists = await dbContext.Projects
            .AsNoTracking()
            .AnyAsync(x => x.Id == projectId, cancellationToken);

        if (!projectExists)
        {
            return NotFound("Project not found.");
        }

        var scheduleMinutes = Math.Clamp(request.ScheduleMinutes, 5, 1440);
        var maxRequestsPerRun = Math.Clamp(request.MaxRequestsPerRun, 1, 10_000);
        var settings = await EnsureAutomationSettingsAsync(projectId, cancellationToken);

        settings.AutoTranslateEnabled = request.AutoTranslateEnabled;
        settings.ScheduleMinutes = scheduleMinutes;
        settings.MaxRequestsPerRun = maxRequestsPerRun;
        if (settings.AutoTranslateEnabled)
        {
            settings.NextRunAtUtc = DateTime.UtcNow.AddMinutes(scheduleMinutes);
        }
        else
        {
            settings.NextRunAtUtc = null;
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return Ok(new ProjectAutomationSettingsResponse
        {
            ProjectId = settings.ProjectId,
            AutoTranslateEnabled = settings.AutoTranslateEnabled,
            ScheduleMinutes = settings.ScheduleMinutes,
            MaxRequestsPerRun = settings.MaxRequestsPerRun,
            LastRunAtUtc = settings.LastRunAtUtc,
            NextRunAtUtc = settings.NextRunAtUtc
        });
    }

    [HttpPost("set-api-key")]
    public async Task<ActionResult<ApiKeyResponse>> SetApiKey(
        [FromBody] SetApiKeyRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ProjectId == Guid.Empty)
        {
            return BadRequest("ProjectId is required.");
        }

        if (string.IsNullOrWhiteSpace(request.NewApiKey))
        {
            return BadRequest("NewApiKey is required.");
        }

        var project = await dbContext.Projects.SingleOrDefaultAsync(
            x => x.Id == request.ProjectId,
            cancellationToken);

        if (project is null)
        {
            return NotFound("Project not found.");
        }

        project.ApiKeyHash = BCrypt.Net.BCrypt.HashPassword(request.NewApiKey.Trim());
        await dbContext.SaveChangesAsync(cancellationToken);

        return Ok(new ApiKeyResponse
        {
            ProjectId = project.Id,
            ApiKey = request.NewApiKey.Trim()
        });
    }

    [HttpPost("rotate-api-key")]
    public async Task<ActionResult<ApiKeyResponse>> RotateApiKey(
        [FromBody] RotateApiKeyRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ProjectId == Guid.Empty)
        {
            return BadRequest("ProjectId is required.");
        }

        var keyLength = Math.Clamp(request.Length, 24, 128);

        var project = await dbContext.Projects.SingleOrDefaultAsync(
            x => x.Id == request.ProjectId,
            cancellationToken);

        if (project is null)
        {
            return NotFound("Project not found.");
        }

        var newApiKey = GenerateSecureKey(keyLength);
        project.ApiKeyHash = BCrypt.Net.BCrypt.HashPassword(newApiKey);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Ok(new ApiKeyResponse
        {
            ProjectId = project.Id,
            ApiKey = newApiKey
        });
    }

    private static string GenerateSecureKey(int length)
    {
        const string chars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_";
        var bytes = RandomNumberGenerator.GetBytes(length);
        var result = new char[length];

        for (var i = 0; i < length; i++)
        {
            result[i] = chars[bytes[i] % chars.Length];
        }

        return new string(result);
    }

    private async Task<ProjectAutomationSettings> EnsureAutomationSettingsAsync(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var existing = await dbContext.ProjectAutomationSettings
            .SingleOrDefaultAsync(x => x.ProjectId == projectId, cancellationToken);

        if (existing is not null)
        {
            return existing;
        }

        var settings = new ProjectAutomationSettings
        {
            ProjectId = projectId,
            AutoTranslateEnabled = false,
            ScheduleMinutes = DefaultScheduleMinutes,
            MaxRequestsPerRun = DefaultMaxRequestsPerRun,
            LastRunAtUtc = null,
            NextRunAtUtc = null
        };

        dbContext.ProjectAutomationSettings.Add(settings);
        await dbContext.SaveChangesAsync(cancellationToken);
        return settings;
    }
}
