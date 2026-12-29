using Microsoft.EntityFrameworkCore;
using Tms.Infrastructure.Persistence;

namespace Tms.Infrastructure.Security;

public interface IApiKeyValidator
{
    Task<bool> IsValidForProjectAsync(Guid projectId, string apiKey, CancellationToken cancellationToken);
}

public sealed class ApiKeyValidator(TmsDbContext dbContext) : IApiKeyValidator
{
    public async Task<bool> IsValidForProjectAsync(Guid projectId, string apiKey, CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects
            .AsNoTracking()
            .Where(x => x.Id == projectId)
            .Select(x => new { x.ApiKeyHash })
            .SingleOrDefaultAsync(cancellationToken);

        if (project is null)
        {
            return false;
        }

        return BCrypt.Net.BCrypt.Verify(apiKey, project.ApiKeyHash);
    }
}
