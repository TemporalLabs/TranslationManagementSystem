using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tms.Api.Controllers;
using Tms.Api.Hosting;

namespace Tms.Api.Tests;

public sealed class HostingTests : IAsyncLifetime
{
    private const string IndexHtml = "<html>admin app</html>";

    private readonly string webRoot = Directory.CreateTempSubdirectory("tms-tests-").FullName;
    private WebApplication app = null!;
    private HttpClient client = null!;

    public async Task InitializeAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(webRoot, "index.html"), IndexHtml);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = webRoot });
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(TranslationsController).Assembly);
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen();
        builder.Services.AddAuthentication();
        builder.Services.AddAuthorization(o => o.AddPolicy("AdminPolicy", p => p.RequireRole("Admin")));

        app = builder.Build();
        app.UseSwagger();
        app.UseStaticFiles();
        app.UseAuthorization();
        app.MapControllers();
        app.MapGet("/api/health", () => "ok");
        app.MapAdminSpaFallback();
        await app.StartAsync();
        client = app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        await app.DisposeAsync();
        Directory.Delete(webRoot, recursive: true);
    }

    [Theory]
    [InlineData("/admin/translations")]
    [InlineData("/tms-login")]
    [InlineData("/apidocs")]
    public async Task ClientSideRoutesServeTheAdminApp(string path)
    {
        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(IndexHtml, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/api")]
    [InlineData("/api/does-not-exist")]
    [InlineData("/API/does-not-exist")]
    [InlineData("/assets/missing.js")]
    public async Task UnknownApiAndAssetPathsStay404(string path)
    {
        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task KnownApiRoutesAreUnaffected()
    {
        Assert.Equal("ok", await client.GetStringAsync("/api/health"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsync("/api/health", null)).StatusCode);
    }

    [Fact]
    public async Task SwaggerDocumentIsGenerated()
    {
        var json = await client.GetStringAsync("/swagger/v1/swagger.json");

        Assert.Contains("/api/Translations/auto-translate/batch", json);
    }
}
