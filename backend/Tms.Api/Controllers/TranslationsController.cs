using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Net;
using System.Text.Json;
using Tms.Api.Models.Translations;
using Tms.Api.Services;
using Tms.Domain.Entities;
using Tms.Infrastructure.Persistence;
using Tms.Infrastructure.Security;

namespace Tms.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class TranslationsController(
    TmsDbContext dbContext,
    IApiKeyValidator apiKeyValidator,
    IGoogleTranslateService googleTranslateService,
    ITranslationUsageService translationUsageService,
    TranslationWriter translationWriter,
    IMemoryCache cache,
    IConfiguration configuration) : ControllerBase
{
    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<IDictionary<string, string>>> GetTranslations(
        [FromQuery] Guid projectId,
        [FromQuery] string lang,
        [FromHeader(Name = "x-api-key")] string? apiKey,
        CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty || string.IsNullOrWhiteSpace(lang))
        {
            return BadRequest("projectId and lang are required.");
        }

        var normalizedLanguage = lang.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Unauthorized("Missing x-api-key header.");
        }

        var isApiKeyValid = await apiKeyValidator.IsValidForProjectAsync(projectId, apiKey, cancellationToken);
        if (!isApiKeyValid)
        {
            return Unauthorized("Invalid API key.");
        }

        var cachedLanguages = TranslationCache.ForProject(cache, projectId);
        if (cachedLanguages.TryGetValue(normalizedLanguage, out var cached))
        {
            return Ok(cached);
        }

        var defaultLanguage = await dbContext.Projects
            .AsNoTracking()
            .Where(x => x.Id == projectId)
            .Select(x => x.DefaultLanguageCode)
            .SingleOrDefaultAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(defaultLanguage))
        {
            return NotFound("Project not found.");
        }

        var normalizedDefaultLanguage = defaultLanguage.Trim().ToLowerInvariant();

        var defaultTranslationRows = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && x.LanguageCode == normalizedDefaultLanguage)
            .Select(x => new { x.Key, x.Value })
            .ToListAsync(cancellationToken);

        var defaultTranslations = defaultTranslationRows
            .ToDictionary(x => x.Key, x => TranslationState.Normalize(x.Value), StringComparer.Ordinal);

        var requestedTranslationRows = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && x.LanguageCode == normalizedLanguage)
            .Select(x => new { x.Key, x.Value })
            .ToListAsync(cancellationToken);

        var requestedTranslations = requestedTranslationRows
            .ToDictionary(x => x.Key, x => TranslationState.Normalize(x.Value), StringComparer.Ordinal);

        Dictionary<string, string> responseTranslations;

        if (normalizedLanguage == normalizedDefaultLanguage)
        {
            responseTranslations = requestedTranslations;
        }
        else
        {
            responseTranslations = MergeOverDefaults(defaultTranslations, requestedTranslations);
        }

        cachedLanguages[normalizedLanguage] = responseTranslations;
        return Ok(responseTranslations);
    }

    [HttpGet("all")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> GetAllTranslations(
        [FromQuery] Guid? projectId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100,
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 500);

        var query = dbContext.Translations.AsNoTracking();

        if (projectId.HasValue)
        {
            query = query.Where(x => x.ProjectId == projectId.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var normalizedSearch = search.Trim();
            query = query.Where(x => EF.Functions.Like(x.Key, $"%{normalizedSearch}%"));
        }

        int total;
        List<object> data;
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);

        if (projectId.HasValue)
        {
            total = await query
                .Select(x => x.Key)
                .Distinct()
                .CountAsync(cancellationToken);

            var pagedKeys = await query
                .Select(x => x.Key)
                .Distinct()
                .OrderBy(x => x)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(cancellationToken);

            var rawData = await query
                .Where(x => pagedKeys.Contains(x.Key))
                .OrderBy(x => x.Key)
                .ThenBy(x => x.LanguageCode)
                .Select(x => new
                {
                    x.Id,
                    x.ProjectId,
                    x.Key,
                    x.LanguageCode,
                    x.Value,
                    x.UpdatedAtUtc,
                    x.Origin,
                    x.SourceHash
                })
                .ToListAsync(cancellationToken);

            notes = await dbContext.KeyNotes
                .AsNoTracking()
                .Where(x => x.ProjectId == projectId.Value && pagedKeys.Contains(x.Key))
                .ToDictionaryAsync(x => x.Key, x => x.Note, cancellationToken);

            var defaultLanguage = await dbContext.Projects
                .AsNoTracking()
                .Where(x => x.Id == projectId.Value)
                .Select(x => x.DefaultLanguageCode)
                .SingleOrDefaultAsync(cancellationToken);
            var sources = rawData
                .Where(x => string.Equals(x.LanguageCode, defaultLanguage?.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);

            data = rawData
                .Select(x => (object)new
                {
                    x.Id,
                    x.ProjectId,
                    x.Key,
                    x.LanguageCode,
                    Value = TranslationState.Normalize(x.Value),
                    x.UpdatedAtUtc,
                    Origin = x.Origin.ToString(),
                    IsOutdated = TranslationState.IsOutdated(x.Value, x.SourceHash, sources.GetValueOrDefault(x.Key))
                })
                .ToList();
        }
        else
        {
            total = await query.CountAsync(cancellationToken);

            var rawData = await query
                .OrderBy(x => x.ProjectId)
                .ThenBy(x => x.Key)
                .ThenBy(x => x.LanguageCode)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(x => new
                {
                    x.Id,
                    x.ProjectId,
                    x.Key,
                    x.LanguageCode,
                    x.Value,
                    x.UpdatedAtUtc
                })
                .ToListAsync(cancellationToken);

            data = rawData
                .Select(x => (object)new
                {
                    x.Id,
                    x.ProjectId,
                    x.Key,
                    x.LanguageCode,
                    Value = TranslationState.Normalize(x.Value),
                    x.UpdatedAtUtc
                })
                .ToList();
        }

        return Ok(new
        {
            total,
            page,
            pageSize,
            items = data,
            notes
        });
    }

    [HttpGet("languages")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> GetProjectLanguages(
        [FromQuery] Guid projectId,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
        {
            return BadRequest("projectId is required.");
        }

        var translationLanguages = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .Select(x => x.LanguageCode)
            .Distinct()
            .ToListAsync(cancellationToken);

        var registeredLanguages = await dbContext.ProjectLanguages
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .Select(x => x.LanguageCode)
            .Distinct()
            .ToListAsync(cancellationToken);

        var languages = translationLanguages
            .Concat(registeredLanguages)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x)
            .ToList();

        var defaultLanguage = await dbContext.Projects
            .AsNoTracking()
            .Where(x => x.Id == projectId)
            .Select(x => x.DefaultLanguageCode)
            .SingleOrDefaultAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(defaultLanguage))
        {
            var normalizedDefault = defaultLanguage.Trim().ToLowerInvariant();
            if (!languages.Contains(normalizedDefault))
            {
                languages.Insert(0, normalizedDefault);
            }
        }

        return Ok(new
        {
            projectId,
            languages
        });
    }

    [HttpDelete("languages")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> DeleteProjectLanguage(
        [FromQuery] Guid projectId,
        [FromQuery] string languageCode,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
        {
            return BadRequest("projectId is required.");
        }

        if (string.IsNullOrWhiteSpace(languageCode))
        {
            return BadRequest("languageCode is required.");
        }

        var normalizedLanguage = languageCode.Trim().ToLowerInvariant();

        var project = await dbContext.Projects
            .AsNoTracking()
            .Where(x => x.Id == projectId)
            .Select(x => new { x.Id, x.DefaultLanguageCode })
            .SingleOrDefaultAsync(cancellationToken);

        if (project is null)
        {
            return NotFound("Project not found.");
        }

        var defaultLanguage = project.DefaultLanguageCode?.Trim().ToLowerInvariant();
        if (string.Equals(normalizedLanguage, defaultLanguage, StringComparison.Ordinal))
        {
            return BadRequest("Cannot delete the project's base language.");
        }

        var registrations = await dbContext.ProjectLanguages
            .Where(x => x.ProjectId == projectId && x.LanguageCode == normalizedLanguage)
            .ToListAsync(cancellationToken);

        if (registrations.Count > 0)
        {
            dbContext.ProjectLanguages.RemoveRange(registrations);
        }

        // Saves the removed registrations as well.
        var deleted = await translationWriter.DeleteLanguageAsync(projectId, normalizedLanguage, cancellationToken);

        return Ok(new
        {
            projectId,
            languageCode = normalizedLanguage,
            batchId = deleted.BatchId,
            deletedTranslations = deleted.Deleted,
            deletedRegistrations = registrations.Count
        });
    }

    [HttpPost("languages")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> RegisterProjectLanguage(
        [FromBody] CreateLanguageRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ProjectId == Guid.Empty)
        {
            return BadRequest("ProjectId is required.");
        }

        var normalizedLanguage = request.LanguageCode?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalizedLanguage))
        {
            return BadRequest("LanguageCode is required.");
        }

        if (normalizedLanguage.Length > 10)
        {
            return BadRequest("LanguageCode must be 10 characters or fewer.");
        }

        var projectExists = await dbContext.Projects
            .AsNoTracking()
            .AnyAsync(x => x.Id == request.ProjectId, cancellationToken);

        if (!projectExists)
        {
            return NotFound("Project not found.");
        }

        var alreadyRegistered = await dbContext.ProjectLanguages
            .AsNoTracking()
            .AnyAsync(
                x => x.ProjectId == request.ProjectId && x.LanguageCode == normalizedLanguage,
                cancellationToken);

        if (!alreadyRegistered)
        {
            dbContext.ProjectLanguages.Add(new ProjectLanguage
            {
                ProjectId = request.ProjectId,
                LanguageCode = normalizedLanguage,
                CreatedAtUtc = DateTime.UtcNow
            });

            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return Ok(new
        {
            projectId = request.ProjectId,
            languageCode = normalizedLanguage,
            status = alreadyRegistered ? "exists" : "created"
        });
    }

    [HttpGet("stats/missing")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> GetMissingTranslationStats(
        [FromQuery] Guid projectId,
        [FromQuery] string baseLanguageCode = "en",
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
        {
            return BadRequest("projectId is required.");
        }

        if (string.IsNullOrWhiteSpace(baseLanguageCode))
        {
            return BadRequest("baseLanguageCode is required.");
        }

        var normalizedBaseLanguage = baseLanguageCode.Trim().ToLowerInvariant();

        var baseTexts = (await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && x.LanguageCode == normalizedBaseLanguage)
            .Select(x => new { x.Key, x.Value })
            .ToListAsync(cancellationToken))
            .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);

        var totalBaseKeys = baseTexts.Count;

        var translationLanguages = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .Select(x => x.LanguageCode)
            .Distinct()
            .ToListAsync(cancellationToken);

        var registeredLanguages = await dbContext.ProjectLanguages
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .Select(x => x.LanguageCode)
            .Distinct()
            .ToListAsync(cancellationToken);

        var languages = translationLanguages
            .Concat(registeredLanguages)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x)
            .ToList();

        if (!languages.Contains(normalizedBaseLanguage))
        {
            languages.Insert(0, normalizedBaseLanguage);
        }

        // Only cells of existing base keys count, and a blank cell is a missing one.
        var cells = (await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .Select(x => new { x.Key, x.LanguageCode, x.Value, x.Origin, x.SourceHash })
            .ToListAsync(cancellationToken))
            .Where(x => baseTexts.ContainsKey(x.Key) && !string.IsNullOrWhiteSpace(x.Value))
            .Select(x => new
            {
                x.LanguageCode,
                x.Origin,
                IsOutdated = TranslationState.IsOutdated(x.Value, x.SourceHash, baseTexts[x.Key])
            })
            .ToList();
        var cellsByLanguage = cells.ToLookup(x => x.LanguageCode, StringComparer.Ordinal);

        var items = languages
            .Select(language =>
            {
                var present = cellsByLanguage[language].Count();
                var missing = Math.Max(totalBaseKeys - present, 0);
                var completionPercent = totalBaseKeys == 0
                    ? 0
                    : Math.Round((double)present * 100 / totalBaseKeys, 2);

                return new
                {
                    languageCode = language,
                    presentKeys = present,
                    missingKeys = missing,
                    outdatedKeys = cellsByLanguage[language].Count(x => x.IsOutdated),
                    completionPercent
                };
            })
            .OrderByDescending(x => x.languageCode == normalizedBaseLanguage)
            .ThenBy(x => x.languageCode)
            .ToList();

        return Ok(new
        {
            projectId,
            baseLanguageCode = normalizedBaseLanguage,
            totalBaseKeys,
            outdatedUnknownOrigin = cells.Count(x => x.IsOutdated && x.Origin == TranslationOrigin.Unknown),
            languages = items
        });
    }

    [HttpGet("missing-source-texts")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> GetMissingSourceTexts(
        [FromQuery] Guid projectId,
        [FromQuery] string baseLanguageCode = "en",
        [FromQuery] List<string>? targetLanguages = null,
        [FromQuery(Name = "targetLanguages[]")] List<string>? targetLanguagesBracketed = null,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
        {
            return BadRequest("projectId is required.");
        }

        if (string.IsNullOrWhiteSpace(baseLanguageCode))
        {
            return BadRequest("baseLanguageCode is required.");
        }

        var allTargetLanguages = (targetLanguages ?? new List<string>())
            .Concat(targetLanguagesBracketed ?? new List<string>())
            .ToList();

        if (allTargetLanguages.Count == 0)
        {
            return BadRequest("At least one target language is required.");
        }

        var normalizedBaseLanguage = baseLanguageCode.Trim().ToLowerInvariant();
        var normalizedTargets = allTargetLanguages
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant())
            .Where(x => !string.Equals(x, normalizedBaseLanguage, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (normalizedTargets.Length == 0)
        {
            return BadRequest("At least one valid target language is required.");
        }

        if (normalizedTargets.Length > 25)
        {
            return BadRequest("A maximum of 25 target languages is allowed per request.");
        }

        var texts = await TranslationState.FindTextsToTranslateAsync(
            dbContext,
            projectId,
            normalizedBaseLanguage,
            normalizedTargets,
            cancellationToken);

        return Ok(new
        {
            projectId,
            baseLanguageCode = normalizedBaseLanguage,
            targetLanguages = normalizedTargets,
            totalKeys = texts.Count,
            texts
        });
    }

    [HttpGet("export-flat-json")]
    [AllowAnonymous]
    public async Task<ActionResult<object>> ExportFlatJson(
        [FromQuery] Guid projectId,
        [FromQuery] string mode = "complete",
        [FromQuery] string? baseLanguageCode = null,
        [FromHeader(Name = "x-api-key")] string? apiKey = null,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
        {
            return BadRequest("projectId is required.");
        }

        var isAdmin = User?.Identity?.IsAuthenticated == true && User.IsInRole("Admin");
        if (!isAdmin)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return Unauthorized("Missing x-api-key header.");
            }

            var isApiKeyValid = await apiKeyValidator.IsValidForProjectAsync(projectId, apiKey, cancellationToken);
            if (!isApiKeyValid)
            {
                return Unauthorized("Invalid API key.");
            }
        }

        var normalizedMode = (mode ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedMode is not ("complete" or "missing"))
        {
            return BadRequest("mode must be either 'complete' or 'missing'.");
        }

        var project = await dbContext.Projects
            .AsNoTracking()
            .Where(x => x.Id == projectId)
            .Select(x => new { x.Id, x.Name, x.DefaultLanguageCode })
            .SingleOrDefaultAsync(cancellationToken);

        if (project is null)
        {
            return NotFound("Project not found.");
        }

        var normalizedBaseLanguage = string.IsNullOrWhiteSpace(baseLanguageCode)
            ? (project.DefaultLanguageCode?.Trim().ToLowerInvariant() ?? "en")
            : baseLanguageCode.Trim().ToLowerInvariant();

        var rows = await dbContext.Translations
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .Select(x => new { x.Key, x.LanguageCode, x.Value })
            .ToListAsync(cancellationToken);

        var groupedByLanguage = rows
            .GroupBy(x => x.LanguageCode)
            .ToDictionary(
                g => g.Key,
                g => g.ToDictionary(x => x.Key, x => TranslationState.Normalize(x.Value), StringComparer.Ordinal),
                StringComparer.Ordinal);

        groupedByLanguage.TryGetValue(normalizedBaseLanguage, out var baseMap);
        baseMap ??= new Dictionary<string, string>(StringComparer.Ordinal);

        var registeredLanguages = await dbContext.ProjectLanguages
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .Select(x => x.LanguageCode)
            .ToListAsync(cancellationToken);

        var languageCodes = groupedByLanguage.Keys
            .Union(registeredLanguages.Select(x => x.Trim().ToLowerInvariant()), StringComparer.Ordinal)
            .Union(new[] { normalizedBaseLanguage }, StringComparer.Ordinal)
            .OrderBy(x => x)
            .ToArray();

        var allKeys = rows
            .Select(x => x.Key)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x)
            .ToArray();

        var files = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var languageCode in languageCodes)
        {
            groupedByLanguage.TryGetValue(languageCode, out var languageMap);
            languageMap ??= new Dictionary<string, string>(StringComparer.Ordinal);

            Dictionary<string, string> exportMap;
            if (normalizedMode == "complete")
            {
                if (string.Equals(languageCode, normalizedBaseLanguage, StringComparison.Ordinal))
                {
                    // Base export should include all keys so missing base entries are explicit.
                    exportMap = allKeys.ToDictionary(
                        key => key,
                        key => baseMap.TryGetValue(key, out var baseValue) ? baseValue : string.Empty,
                        StringComparer.Ordinal);
                }
                else
                {
                    exportMap = MergeOverDefaults(baseMap, languageMap);
                }
            }
            else
            {
                exportMap = baseMap
                    .Where(baseEntry => !languageMap.TryGetValue(baseEntry.Key, out var translated) || string.IsNullOrWhiteSpace(translated))
                    .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
            }

            files[languageCode] = exportMap;
        }

        return Ok(new
        {
            projectId,
            projectName = project.Name,
            baseLanguageCode = normalizedBaseLanguage,
            mode = normalizedMode,
            files
        });
    }

    [HttpPost("import-flat-json")]
    [Authorize(Policy = "AdminPolicy")]
    [ApiExplorerSettings(IgnoreApi = true)]
    [RequestFormLimits(ValueLengthLimit = 10_000_000, MultipartBodyLengthLimit = 20_000_000)]
    public async Task<ActionResult<object>> ImportFlatJson(
        [FromForm] Guid projectId,
        [FromForm] string languageCode,
        [FromForm] IFormFile file,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
        {
            return BadRequest("projectId is required.");
        }

        if (string.IsNullOrWhiteSpace(languageCode))
        {
            return BadRequest("languageCode is required.");
        }

        if (file is null || file.Length == 0)
        {
            return BadRequest("A flattened JSON file is required.");
        }

        var normalizedLanguage = languageCode.Trim().ToLowerInvariant();

        Dictionary<string, JsonElement>? payload;
        await using (var stream = file.OpenReadStream())
        {
            payload = await JsonSerializer.DeserializeAsync<Dictionary<string, JsonElement>>(stream, cancellationToken: cancellationToken);
        }

        if (payload is null || payload.Count == 0)
        {
            return BadRequest("Uploaded file is empty or invalid JSON.");
        }

        var normalizedEntries = payload
            .Where(x => !string.IsNullOrWhiteSpace(x.Key))
            .Select(x => new
            {
                Key = x.Key.Trim(),
                Value = TranslationState.Normalize(ConvertJsonElementToString(x.Value))
            })
            .ToList();

        var writes = normalizedEntries
            .Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .Select(x => new TranslationWrite(x.Key, normalizedLanguage, x.Value))
            .ToList();
        var result = await translationWriter.SaveAsync(
            projectId,
            writes,
            TranslationOrigin.Import,
            cancellationToken: cancellationToken);

        return Ok(new
        {
            projectId,
            languageCode = normalizedLanguage,
            fileName = file.FileName,
            batchId = result.BatchId,
            inserted = result.Inserted,
            updated = result.Updated,
            skipped = result.Skipped + normalizedEntries.Count - writes.Count,
            total = normalizedEntries.Count
        });
    }

    [HttpPost]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult> UpsertTranslation([FromBody] UpsertTranslationRequest request, CancellationToken cancellationToken)
    {
        if (request.ProjectId == Guid.Empty || string.IsNullOrWhiteSpace(request.Key) || string.IsNullOrWhiteSpace(request.LanguageCode))
        {
            return BadRequest("ProjectId, Key, and LanguageCode are required.");
        }

        var normalizedLanguage = request.LanguageCode.Trim().ToLowerInvariant();
        var normalizedKey = request.Key.Trim();
        var normalizedValue = TranslationState.Normalize(request.Value);

        try
        {
            await translationWriter.SaveAsync(
                request.ProjectId,
                [new TranslationWrite(normalizedKey, normalizedLanguage, normalizedValue)],
                TranslationOrigin.Human,
                cancellationToken: cancellationToken);
        }
        catch (DbUpdateException)
        {
            return Conflict("Duplicate translation detected for ProjectId + Key + LanguageCode.");
        }

        return Ok();
    }

    [HttpDelete("keys")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> DeleteTranslationKey(
        [FromQuery] Guid projectId,
        [FromQuery] string key,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
        {
            return BadRequest("projectId is required.");
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return BadRequest("key is required.");
        }

        var normalizedKey = key.Trim();

        var deleted = await translationWriter.DeleteKeyAsync(projectId, normalizedKey, cancellationToken);
        if (deleted.Deleted == 0)
        {
            return NotFound("Key not found.");
        }

        return Ok(new
        {
            projectId,
            key = normalizedKey,
            batchId = deleted.BatchId,
            deletedRows = deleted.Deleted
        });
    }

    [HttpPost("auto-translate")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> AutoTranslate([FromBody] AutoTranslateRequest request, CancellationToken cancellationToken)
    {
        if (request.ProjectId == Guid.Empty || string.IsNullOrWhiteSpace(request.TargetLanguageCode))
        {
            return BadRequest("ProjectId and TargetLanguageCode are required.");
        }

        var sourceLanguageCode = request.SourceLanguageCode.Trim().ToLowerInvariant();
        var targetLanguageCode = request.TargetLanguageCode.Trim().ToLowerInvariant();

        var texts = await TranslationState.FindTextsToTranslateAsync(
            dbContext,
            request.ProjectId,
            sourceLanguageCode,
            [targetLanguageCode],
            cancellationToken);

        var writes = new List<TranslationWrite>();
        var rejected = 0;
        try
        {
            foreach (var (key, text) in texts)
            {
                var translated = await googleTranslateService.TranslateAsync(
                    text,
                    sourceLanguageCode,
                    targetLanguageCode,
                    cancellationToken);

                if (TranslationSanity.RejectionReason(text, translated, targetLanguageCode) is not null)
                {
                    rejected++;
                    continue;
                }

                writes.Add(new TranslationWrite(key, targetLanguageCode, translated, text));
            }
        }
        catch (TimeoutException ex)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout, new { message = "Translation request timed out.", detail = ex.Message });
        }
        catch (HttpRequestException ex)
        {
            return BuildTranslationProviderErrorResponse(ex);
        }
        catch (JsonException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "Translation provider returned invalid JSON.", detail = ex.Message });
        }

        var result = await translationWriter.SaveAsync(
            request.ProjectId,
            writes,
            TranslationOrigin.Machine,
            cancellationToken: cancellationToken);

        return Ok(new { inserted = result.Inserted, updated = result.Updated, rejected });
    }

    [HttpPost("auto-translate/text")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<IDictionary<string, string>>> AutoTranslateText(
        [FromBody] AutoTranslateTextRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return BadRequest("Text is required.");
        }

        if (request.TargetLanguages is null || request.TargetLanguages.Count == 0)
        {
            return BadRequest("At least one target language is required.");
        }

        var normalizedTargets = request.TargetLanguages
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (normalizedTargets.Length == 0)
        {
            return BadRequest("At least one valid target language is required.");
        }

        if (normalizedTargets.Length > 25)
        {
            return BadRequest("A maximum of 25 target languages is allowed per request.");
        }

        if (await translationUsageService.IsLimitReachedAsync(cancellationToken))
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = "Free tier usage limit reached", action = "Disable auto-translate feature" });
        }

        try
        {
            var translated = await googleTranslateService.TranslateManyWithUsageAsync(
                request.Text,
                normalizedTargets,
                cancellationToken);

            await translationUsageService.RecordUsageAsync(translated.TotalTokensUsed, 1, cancellationToken);

            return Ok(translated.Translations);
        }
        catch (TimeoutException ex)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout, new { message = "Translation request timed out.", detail = ex.Message });
        }
        catch (HttpRequestException ex)
        {
            return BuildTranslationProviderErrorResponse(ex);
        }
        catch (JsonException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "Translation provider returned invalid JSON.", detail = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Translation provider is not configured.", detail = ex.Message });
        }
    }

    [HttpPost("auto-translate/batch")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> AutoTranslateBatch(
        [FromBody] AutoTranslateBatchRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ProjectId == Guid.Empty)
        {
            return BadRequest("ProjectId is required.");
        }

        if (request.Texts is null || request.Texts.Count == 0)
        {
            return BadRequest("At least one key/text pair is required.");
        }

        if (request.TargetLanguages is null || request.TargetLanguages.Count == 0)
        {
            return BadRequest("At least one target language is required.");
        }

        var normalizedTexts = request.Texts
            .Where(x => !string.IsNullOrWhiteSpace(x.Key) && !string.IsNullOrWhiteSpace(x.Value))
            .ToDictionary(x => x.Key.Trim(), x => x.Value.Trim(), StringComparer.Ordinal);

        if (normalizedTexts.Count == 0)
        {
            return BadRequest("At least one valid key/text pair is required.");
        }

        var normalizedTargets = request.TargetLanguages
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (normalizedTargets.Length == 0)
        {
            return BadRequest("At least one valid target language is required.");
        }

        if (normalizedTargets.Length > 25)
        {
            return BadRequest("A maximum of 25 target languages is allowed per request.");
        }

        var projectExists = await dbContext.Projects.AnyAsync(x => x.Id == request.ProjectId, cancellationToken);
        if (!projectExists)
        {
            return NotFound("Project not found.");
        }

        if (await translationUsageService.IsLimitReachedAsync(cancellationToken))
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = "Free tier usage limit reached", action = "Disable auto-translate feature" });
        }

        var keysPerChunk = int.TryParse(configuration["Gemini:KeysPerChunk"], out var parsedKeysPerChunk)
            ? Math.Clamp(parsedKeysPerChunk, 5, 50)
            : 12;

        var totalChunks = Math.Max(1, normalizedTargets.Length * (int)Math.Ceiling(normalizedTexts.Count / (double)keysPerChunk));
        var now = DateTime.UtcNow;

        var job = new TranslationJob
        {
            Id = Guid.NewGuid(),
            ProjectId = request.ProjectId,
            BaseLanguageCode = "en",
            TargetLanguagesJson = JsonSerializer.Serialize(normalizedTargets),
            TextsJson = JsonSerializer.Serialize(normalizedTexts),
            Status = TranslationJobStatus.Queued,
            TotalKeys = normalizedTexts.Count,
            TotalChunks = totalChunks,
            ProcessedChunks = 0,
            Inserted = 0,
            Updated = 0,
            Skipped = 0,
            TokensUsed = 0,
            RequestCount = 0,
            FailedChunksJson = "[]",
            ErrorMessage = null,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            StartedAtUtc = null,
            CompletedAtUtc = null
        };

        dbContext.TranslationJobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Accepted(new
        {
            jobId = job.Id,
            status = job.Status.ToString(),
            totalKeys = job.TotalKeys,
            totalChunks = job.TotalChunks,
            processedChunks = job.ProcessedChunks,
            message = "Translation job queued."
        });
    }

    [HttpGet("auto-translate/jobs/{jobId:guid}")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> GetAutoTranslateJobStatus(
        [FromRoute] Guid jobId,
        CancellationToken cancellationToken)
    {
        var job = await dbContext.TranslationJobs
            .AsNoTracking()
            .Where(x => x.Id == jobId)
            .Select(x => new
            {
                x.Id,
                x.ProjectId,
                x.Status,
                x.TotalKeys,
                x.TotalChunks,
                x.ProcessedChunks,
                x.Inserted,
                x.Updated,
                x.Skipped,
                x.TokensUsed,
                x.RequestCount,
                x.ErrorMessage,
                x.CreatedAtUtc,
                x.StartedAtUtc,
                x.CompletedAtUtc,
                x.FailedChunksJson
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (job is null)
        {
            return NotFound("Translation job not found.");
        }

        var failedChunks = JsonSerializer.Deserialize<object[]>(job.FailedChunksJson) ?? [];
        var progressPercent = job.TotalChunks <= 0
            ? 0
            : Math.Min(100, (int)Math.Round(job.ProcessedChunks * 100.0 / job.TotalChunks, MidpointRounding.AwayFromZero));

        return Ok(new
        {
            jobId = job.Id,
            projectId = job.ProjectId,
            status = job.Status.ToString(),
            totalKeys = job.TotalKeys,
            totalChunks = job.TotalChunks,
            processedChunks = job.ProcessedChunks,
            progressPercent,
            inserted = job.Inserted,
            updated = job.Updated,
            skipped = job.Skipped,
            tokensUsed = job.TokensUsed,
            requestCount = job.RequestCount,
            failedChunks,
            partialSuccess = failedChunks.Length > 0,
            error = job.ErrorMessage,
            createdAtUtc = job.CreatedAtUtc,
            startedAtUtc = job.StartedAtUtc,
            completedAtUtc = job.CompletedAtUtc
        });
    }

    [HttpPost("auto-translate/jobs/{jobId:guid}/cancel")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> CancelAutoTranslateJob(
        [FromRoute] Guid jobId,
        CancellationToken cancellationToken)
    {
        var job = await dbContext.TranslationJobs
            .SingleOrDefaultAsync(x => x.Id == jobId, cancellationToken);

        if (job is null)
        {
            return NotFound("Translation job not found.");
        }

        if (job.Status == TranslationJobStatus.Completed || job.Status == TranslationJobStatus.Failed)
        {
            return Conflict(new
            {
                message = "Job can no longer be canceled because it has already finished.",
                jobId = job.Id,
                status = job.Status.ToString()
            });
        }

        if (job.Status == TranslationJobStatus.Canceled)
        {
            return Ok(new
            {
                message = "Job is already canceled.",
                jobId = job.Id,
                status = job.Status.ToString()
            });
        }

        job.Status = TranslationJobStatus.Canceled;
        job.ErrorMessage = "Canceled by user.";
        job.CompletedAtUtc = DateTime.UtcNow;
        job.UpdatedAtUtc = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        return Ok(new
        {
            message = "Translation job canceled.",
            jobId = job.Id,
            status = job.Status.ToString()
        });
    }

    /// <summary>
    /// Queues a new job containing only the chunks that failed in <paramref name="jobId"/>.
    /// </summary>
    /// <remarks>
    /// FailedChunksJson previously had no consumer other than the status view: the keys were recorded
    /// and then forgotten, which is why admins had to re-run "Auto fill missing" by hand. Projects
    /// with automation enabled also recover on their next scheduled run, since the failed cells are
    /// genuinely empty; this endpoint is for recovering immediately.
    /// </remarks>
    [HttpPost("auto-translate/jobs/{jobId:guid}/retry-failed")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> RetryFailedChunks(
        [FromRoute] Guid jobId,
        CancellationToken cancellationToken)
    {
        var job = await dbContext.TranslationJobs
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == jobId, cancellationToken);

        if (job is null)
        {
            return NotFound("Translation job not found.");
        }

        if (job.Status is TranslationJobStatus.Queued or TranslationJobStatus.Processing)
        {
            return Conflict(new
            {
                message = "Job is still running. Wait for it to finish before retrying its failed chunks.",
                jobId = job.Id,
                status = job.Status.ToString()
            });
        }

        List<FailedChunk> failedChunks;
        try
        {
            failedChunks = FailedChunk.DeserializeList(job.FailedChunksJson);
        }
        catch (JsonException)
        {
            failedChunks = [];
        }

        if (failedChunks.Count == 0)
        {
            return Ok(new
            {
                message = "This job has no failed chunks to retry.",
                jobId = job.Id,
                status = job.Status.ToString()
            });
        }

        var originalTexts = JsonSerializer.Deserialize<Dictionary<string, string>>(job.TextsJson)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);

        var retryLanguages = failedChunks
            .Select(x => x.Language)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var retryKeys = failedChunks
            .SelectMany(x => x.Keys ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var retryTexts = retryKeys
            .Where(originalTexts.ContainsKey)
            .ToDictionary(key => key, key => originalTexts[key], StringComparer.Ordinal);

        if (retryTexts.Count == 0 || retryLanguages.Length == 0)
        {
            return Conflict(new
            {
                message = "The failed chunks no longer map to any source text in the original job.",
                jobId = job.Id
            });
        }

        // The worker re-checks what is actually missing before calling the provider, so any cell that
        // has since been filled is skipped rather than re-translated.
        var retryJob = new TranslationJob
        {
            Id = Guid.NewGuid(),
            ProjectId = job.ProjectId,
            BaseLanguageCode = job.BaseLanguageCode,
            TargetLanguagesJson = JsonSerializer.Serialize(retryLanguages),
            TextsJson = JsonSerializer.Serialize(retryTexts),
            Status = TranslationJobStatus.Queued,
            TotalKeys = retryTexts.Count,
            TotalChunks = 0,
            ProcessedChunks = 0,
            FailedChunksJson = "[]",
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        };

        dbContext.TranslationJobs.Add(retryJob);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Accepted(new
        {
            message = "Queued a retry job for the failed chunks.",
            jobId = retryJob.Id,
            retriedFromJobId = job.Id,
            status = retryJob.Status.ToString(),
            totalKeys = retryJob.TotalKeys,
            targetLanguages = retryLanguages
        });
    }

    [HttpGet("usage")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<TranslationUsageSnapshot>> GetUsage(CancellationToken cancellationToken)
    {
        var usage = await translationUsageService.GetUsageAsync(cancellationToken);
        return Ok(usage);
    }

    /// <summary>
    /// Lets auto-translate replace outdated texts whose author was never recorded. Queues nothing.
    /// </summary>
    [HttpPost("outdated/allow-retranslation")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> AllowRetranslation(
        [FromQuery] Guid projectId,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
        {
            return BadRequest("projectId is required.");
        }

        var released = await translationWriter.ReleaseOutdatedUnknownAsync(projectId, cancellationToken);
        return Ok(new { projectId, released });
    }

    /// <summary>The most recent changes, newest first. An import or a job is one change.</summary>
    [HttpGet("history")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> GetHistory(
        [FromQuery] Guid projectId,
        [FromQuery] int limit = 30,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
        {
            return BadRequest("projectId is required.");
        }

        var batches = await dbContext.TranslationHistory
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .GroupBy(x => x.BatchId)
            .Select(x => new { LastId = x.Max(y => y.Id), Cells = x.Count() })
            .OrderByDescending(x => x.LastId)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(cancellationToken);

        var lastIds = batches.Select(x => x.LastId).ToArray();
        var lastRows = await dbContext.TranslationHistory
            .AsNoTracking()
            .Where(x => lastIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        return Ok(new
        {
            projectId,
            changes = batches.Select(batch =>
            {
                var last = lastRows[batch.LastId];
                return new
                {
                    batchId = last.BatchId,
                    origin = last.Origin.ToString(),
                    isUndo = last.IsUndo,
                    createdAtUtc = last.CreatedAtUtc,
                    cells = batch.Cells,
                    key = last.Key,
                    languageCode = last.LanguageCode,
                    oldValue = last.OldValue,
                    newValue = last.NewValue
                };
            })
        });
    }

    [HttpPost("history/{batchId:guid}/undo")]
    [Authorize(Policy = "AdminPolicy")]
    public async Task<ActionResult<object>> UndoChange(
        [FromRoute] Guid batchId,
        [FromQuery] Guid projectId,
        CancellationToken cancellationToken = default)
    {
        var result = await translationWriter.UndoAsync(projectId, batchId, cancellationToken);
        if (result is null)
        {
            return NotFound("Change not found.");
        }

        return Ok(new { projectId, batchId = result.BatchId, restored = result.Restored, skipped = result.Skipped });
    }

    private ObjectResult BuildTranslationProviderErrorResponse(HttpRequestException ex)
    {
        if (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return new ObjectResult(new
            {
                message = "Gemini free quota was exceeded.",
                detail = ex.Message,
                action = "Translate one language at a time or export the missing keys and translate externally.",
                errorCode = "GEMINI_QUOTA_EXCEEDED"
            }) { StatusCode = StatusCodes.Status429TooManyRequests };
        }

        if (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            return new ObjectResult(new
            {
                message = "Translation provider is temporarily unavailable due to high demand.",
                detail = ex.Message,
                action = "Please try again in a few moments.",
                retryable = true,
                errorCode = "GEMINI_UNAVAILABLE"
            }) { StatusCode = StatusCodes.Status503ServiceUnavailable };
        }

        return new ObjectResult(new
        {
            message = "Translation provider request failed.",
            detail = ex.Message
        }) { StatusCode = StatusCodes.Status502BadGateway };
    }

    /// <summary>
    /// Overlays translations on the default language. A blank value means "missing", so it does not
    /// hide the default text; keys absent from the default language are kept as they are.
    /// </summary>
    private static Dictionary<string, string> MergeOverDefaults(
        IReadOnlyDictionary<string, string> defaults,
        IReadOnlyDictionary<string, string> translations)
    {
        var merged = new Dictionary<string, string>(defaults, StringComparer.Ordinal);
        foreach (var (key, value) in translations)
        {
            if (!string.IsNullOrWhiteSpace(value) || !merged.ContainsKey(key))
            {
                merged[key] = value;
            }
        }

        return merged;
    }

    private static string ConvertJsonElementToString(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
            _ => element.ToString()
        };
    }

}
