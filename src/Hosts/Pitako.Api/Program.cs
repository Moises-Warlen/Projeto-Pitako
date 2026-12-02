using System.Data.Common;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Pitako.Api.Bootstrap;
using Pitako.Api.Composition;
using Pitako.Api.Endpoints;
using Pitako.Api.Realtime;
using Pitako.Api.Security;
using Pitako.Api.Services;

namespace Pitako.Api;

public static class PitakoApiHostBuilder
{
    public static WebApplication BuildWebApplication(
        string[] args,
        Action<IServiceCollection>? overrideServices = null,
        DbConnection? sharedSqliteConnection = null,
        string? listenUrl = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        if (!string.IsNullOrWhiteSpace(listenUrl))
        {
            builder.WebHost.UseUrls(listenUrl);
        }
        else
        {
            var envPort = Environment.GetEnvironmentVariable("PORT");
            if (!string.IsNullOrWhiteSpace(envPort) && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
                builder.WebHost.UseUrls($"http://0.0.0.0:{envPort}");
        }

        builder.Services.AddProblemDetails();
        builder.Services.AddSignalR();

        var envCors = (Environment.GetEnvironmentVariable("CORS_ALLOWED_ORIGINS") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var configCors = builder.Configuration.GetSection("Security:AllowedCorsOrigins").Get<string[]>() ?? [];
        var allowedOrigins = envCors.Length > 0
            ? envCors
            : (configCors.Length > 0 ? configCors : ["http://localhost:3000"]);

        builder.Services.AddCors(options =>
        {
            options.AddPolicy("PitakoCors", policy =>
            {
                policy.WithOrigins(allowedOrigins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials();
            });
        });

        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddFixedWindowLimiter("auth-login", opt =>
            {
                opt.PermitLimit = 30;
                opt.Window = TimeSpan.FromMinutes(1);
                opt.QueueLimit = 0;
            });
            options.AddFixedWindowLimiter("public-order-tracking", opt =>
            {
                opt.PermitLimit = 45;
                opt.Window = TimeSpan.FromMinutes(1);
                opt.QueueLimit = 0;
            });
            options.AddFixedWindowLimiter("delivery-pin-verify", opt =>
            {
                opt.PermitLimit = 12;
                opt.Window = TimeSpan.FromMinutes(1);
                opt.QueueLimit = 0;
            });
            options.AddFixedWindowLimiter("auth-password-recovery", opt =>
            {
                opt.PermitLimit = 10;
                opt.Window = TimeSpan.FromMinutes(1);
                opt.QueueLimit = 0;
            });
        });

        builder.Services.AddPitakoModularMonolith(builder.Configuration, builder.Environment, sharedSqliteConnection);
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<PitakoBridgeKeepAliveService>();
        overrideServices?.Invoke(builder.Services);

        var app = builder.Build();

        var forwardedOpts = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
        };
        forwardedOpts.KnownNetworks.Clear();
        forwardedOpts.KnownProxies.Clear();
        app.UseForwardedHeaders(forwardedOpts);

        app.UseMiddleware<PitakoSecurityHeadersMiddleware>();
        app.UseMiddleware<PitakoExceptionHandlingMiddleware>();
        app.UseCors("PitakoCors");
        app.UseRateLimiter();

        app.MapPitakoV1Endpoints();
        app.MapHub<PitakoRealtimeHub>("/hubs/realtime");

        return app;
    }
}

public partial class Program
{
    public static async Task Main(string[] args)
    {
        var app = PitakoApiHostBuilder.BuildWebApplication(args);

        var provider = app.Configuration["DatabaseProvider"] ?? "PostgreSql";
        var useSqlite = string.Equals(provider, "Sqlite", StringComparison.OrdinalIgnoreCase);

        await app.Services.EnsureDatabaseInitializedAsync(useSqlite);

        using (var migScope = app.Services.CreateScope())
        {
            var emailSvc = migScope.ServiceProvider.GetRequiredService<PitakoEmailService>();
            await emailSvc.MigrateLegacyNotificationsAsync();
        }

        await PitakoDevDemoSeeder.BootstrapProductionMasterIfConfiguredAsync(app.Services, app.Configuration);

        if (app.Configuration.GetValue<bool>("SeedDemoData") &&
            (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing")))
            await PitakoDevDemoSeeder.SeedIfNeededAsync(app.Services);
        else
            await PitakoDevDemoSeeder.EnsureDefaultPlansForAnyMasterAsync(app.Services);

        await app.RunAsync();
    }
}
