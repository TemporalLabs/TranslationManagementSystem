using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;

namespace Tms.Api.Services;

/// <summary>
/// Texts served to client apps. A project's languages share one entry because each language contains
/// default-language fallbacks, so one edit can change them all.
/// </summary>
public static class TranslationCache
{
    /// <remarks>
    /// Get this before reading the database. If the texts change meanwhile, the entry is dropped and
    /// the reader fills a dictionary that nobody uses any more.
    /// </remarks>
    public static ConcurrentDictionary<string, Dictionary<string, string>> ForProject(IMemoryCache cache, Guid projectId) =>
        cache.GetOrCreate(Key(projectId), entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            return new ConcurrentDictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        })!;

    public static void Clear(IMemoryCache cache, Guid projectId) => cache.Remove(Key(projectId));

    private static string Key(Guid projectId) => $"translations:{projectId}";
}
