using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Tms.Api.Hosting;
using Tms.Api.Services;
using Tms.Infrastructure.Persistence;
using Tms.Infrastructure.Security;

var builder = WebApplication.CreateBuilder(args);

var allowedCorsOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>()
    ??
    [
        "http://localhost:5173",
        "https://localhost:5173",
        "http://127.0.0.1:5173",
        "https://127.0.0.1:5173"
    ];

builder.Services.AddCors(options =>
{
    options.AddPolicy("LocalFrontend", policy =>
    {
        policy.WithOrigins(allowedCorsOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddMemoryCache();

var useProductionConnection = builder.Configuration.GetValue<bool>("DatabaseSettings:UseProductionConnection");
var useEnvironmentVariable = builder.Configuration.GetValue<bool>("DatabaseSettings:UseEnvironmentVariable");

var selectedConnectionName = useProductionConnection ? "ProductionConnection" : "DefaultConnection";
var connectionString = builder.Configuration.GetConnectionString(selectedConnectionName)
    ?? throw new InvalidOperationException($"Missing ConnectionStrings:{selectedConnectionName} configuration.");

if (useProductionConnection)
{
    if (useEnvironmentVariable)
    {
        var dbPassword = Environment.GetEnvironmentVariable("DB_PASSWORD");
        if (string.IsNullOrWhiteSpace(dbPassword))
        {
            throw new InvalidOperationException(
                "DatabaseSettings:UseProductionConnection=true and DatabaseSettings:UseEnvironmentVariable=true, but DB_PASSWORD environment variable is missing.");
        }

        connectionString = connectionString.Replace("%DB_PASSWORD%", dbPassword, StringComparison.Ordinal);
    }
    else if (connectionString.Contains("%DB_PASSWORD%", StringComparison.Ordinal))
    {
        Console.WriteLine("[WARN] ProductionConnection still contains %DB_PASSWORD% placeholder while UseEnvironmentVariable=false.");
    }
}

builder.Services.AddDbContext<TmsDbContext>(options =>
    options.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)));

builder.Services.AddScoped<IApiKeyValidator, ApiKeyValidator>();
builder.Services.AddScoped<IJwtTokenService, JwtTokenService>();
builder.Services.AddScoped<TranslationWriter>();
builder.Services.AddScoped<ClaudeReview>();
builder.Services.AddScoped<ClaudeTranslate>();
builder.Services.AddScoped<ITranslationUsageService, TranslationUsageService>();
builder.Services.AddHttpClient<IGoogleTranslateService, GoogleTranslateService>();
builder.Services.AddSingleton<ProjectAutoTranslateSchedulerState>();
builder.Services.AddSingleton<SchedulerHeartbeatWriter>();
builder.Services.AddHostedService<TranslationJobWorker>();
builder.Services.AddHostedService<ProjectAutoTranslateScheduler>();

var signingKey = builder.Configuration["Jwt:SigningKey"]
    ?? throw new InvalidOperationException("Missing Jwt:SigningKey configuration.");

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey))
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AdminPolicy", policy => policy.RequireRole("Admin"));
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}

app.UseSwagger();
app.UseSwaggerUI();

using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<TmsDbContext>();
    await dbContext.Database.EnsureCreatedAsync();
    await DbSeeder.SeedAsync(dbContext);
}

app.UseHttpsRedirection();
app.UseCors("LocalFrontend");

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

// Anonymous warm-up/liveness target. IIS Application Initialization hits this to start the app pool
// (and therefore the hosted background services) without waiting for a user request, and the
// keep-alive scheduled task pings it. Every other endpoint requires auth and cannot serve that role.
app.MapGet("/api/health", () => Results.Ok(new
{
    status = "ok",
    utc = DateTime.UtcNow
})).AllowAnonymous();

app.MapAdminSpaFallback();

app.Run();
