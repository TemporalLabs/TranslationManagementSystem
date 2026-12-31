namespace Tms.Api.Hosting;

public static class AdminSpaExtensions
{
    /// <summary>
    /// Serves index.html for client-side routes such as /admin/translations, so refreshing or
    /// opening one directly works. Unknown /api paths and missing files still return 404.
    /// </summary>
    public static void MapAdminSpaFallback(this WebApplication app)
    {
        app.MapFallbackToFile("{*path:nonfile:regex(^(?!api(/|$)))}", "index.html");
    }
}
