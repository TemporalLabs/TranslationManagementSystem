using Microsoft.EntityFrameworkCore;
using Tms.Infrastructure.Persistence;
using Tms.Domain.Entities;

namespace Tms.Api.Services;

public sealed record TranslationUsageSnapshot(
    int RpmLimit,
    int CurrentRpmUsage,
    int RpmUsagePercent,
    int TpmLimit,
    int CurrentTpmUsage,
    int TpmUsagePercent,
    int RpdLimit,
    int CurrentRpdUsage,
    int RpdUsagePercent,
    int TotalTokensUsed,
    int TotalRequestCount,
    bool IsLimitReached);

public interface ITranslationUsageService
{
    Task<TranslationUsageSnapshot> GetUsageAsync(CancellationToken cancellationToken);
    Task<bool> IsLimitReachedAsync(CancellationToken cancellationToken);
    Task<TranslationUsageSnapshot> RecordUsageAsync(int tokensUsed, int requestCount, CancellationToken cancellationToken);
}

public sealed class TranslationUsageService(TmsDbContext dbContext, IConfiguration configuration) : ITranslationUsageService
{
    public async Task<TranslationUsageSnapshot> GetUsageAsync(CancellationToken cancellationToken)
    {
        var rpmLimit = GetRpmLimit();
        var tpmLimit = GetTpmLimit();
        var rpdLimit = GetRpdLimit();

        var now = DateTime.UtcNow;
        var minuteAgo = now.AddMinutes(-1);
        var dayStart = now.Date;

        var totals = await dbContext.TranslationUsages
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new
            {
                TotalTokensUsed = group.Sum(x => x.TokensUsed),
                TotalRequestCount = group.Sum(x => x.RequestCount)
            })
            .FirstOrDefaultAsync(cancellationToken);

        var windowUsage = await dbContext.TranslationUsageEvents
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new
            {
                CurrentRpmUsage = group.Sum(x => x.CreatedAtUtc >= minuteAgo ? x.RequestCount : 0),
                CurrentTpmUsage = group.Sum(x => x.CreatedAtUtc >= minuteAgo ? x.TokensUsed : 0),
                CurrentRpdUsage = group.Sum(x => x.CreatedAtUtc >= dayStart ? x.RequestCount : 0)
            })
            .FirstOrDefaultAsync(cancellationToken);

        var totalTokensUsed = totals?.TotalTokensUsed ?? 0;
        var totalRequestCount = totals?.TotalRequestCount ?? 0;
        var currentRpmUsage = windowUsage?.CurrentRpmUsage ?? 0;
        var currentTpmUsage = windowUsage?.CurrentTpmUsage ?? 0;
        var currentRpdUsage = windowUsage?.CurrentRpdUsage ?? 0;

        var rpmUsagePercent = rpmLimit <= 0
            ? 0
            : (int)Math.Min(100, Math.Round((double)currentRpmUsage / rpmLimit * 100, MidpointRounding.AwayFromZero));
        var tpmUsagePercent = tpmLimit <= 0
            ? 0
            : (int)Math.Min(100, Math.Round((double)currentTpmUsage / tpmLimit * 100, MidpointRounding.AwayFromZero));
        var rpdUsagePercent = rpdLimit <= 0
            ? 0
            : (int)Math.Min(100, Math.Round((double)currentRpdUsage / rpdLimit * 100, MidpointRounding.AwayFromZero));

        var isLimitReached = currentRpmUsage >= rpmLimit || currentTpmUsage >= tpmLimit || currentRpdUsage >= rpdLimit;

        return new TranslationUsageSnapshot(
            rpmLimit,
            currentRpmUsage,
            rpmUsagePercent,
            tpmLimit,
            currentTpmUsage,
            tpmUsagePercent,
            rpdLimit,
            currentRpdUsage,
            rpdUsagePercent,
            totalTokensUsed,
            totalRequestCount,
            isLimitReached);
    }

    public async Task<bool> IsLimitReachedAsync(CancellationToken cancellationToken)
    {
        var usage = await GetUsageAsync(cancellationToken);
        return usage.IsLimitReached;
    }

    public async Task<TranslationUsageSnapshot> RecordUsageAsync(int tokensUsed, int requestCount, CancellationToken cancellationToken)
    {
        var utcDate = DateTime.UtcNow.Date;
        var utcNow = DateTime.UtcNow;
        var usageRow = await dbContext.TranslationUsages
            .FirstOrDefaultAsync(x => x.DateUtc == utcDate, cancellationToken);

        if (usageRow is null)
        {
            usageRow = new TranslationUsage
            {
                DateUtc = utcDate,
                TokensUsed = 0,
                RequestCount = 0
            };

            dbContext.TranslationUsages.Add(usageRow);
        }

        usageRow.TokensUsed += Math.Max(0, tokensUsed);
        usageRow.RequestCount += Math.Max(0, requestCount);

        dbContext.TranslationUsageEvents.Add(new TranslationUsageEvent
        {
            CreatedAtUtc = utcNow,
            TokensUsed = Math.Max(0, tokensUsed),
            RequestCount = Math.Max(0, requestCount)
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return await GetUsageAsync(cancellationToken);
    }

    private int GetRpmLimit()
    {
        var configured = configuration["Gemini:FreeTierRpmLimit"];
        if (int.TryParse(configured, out var parsed) && parsed > 0)
        {
            return parsed;
        }

        return 5;
    }

    private int GetTpmLimit()
    {
        var configured = configuration["Gemini:FreeTierTpmLimit"];
        if (int.TryParse(configured, out var parsed) && parsed > 0)
        {
            return parsed;
        }

        return 250000;
    }

    private int GetRpdLimit()
    {
        var configured = configuration["Gemini:FreeTierRpdLimit"];
        if (int.TryParse(configured, out var parsed) && parsed > 0)
        {
            return parsed;
        }

        return 20;
    }
}
