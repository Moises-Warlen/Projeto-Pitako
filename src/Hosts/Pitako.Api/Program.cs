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

        var rateAuditCooldown = new System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (rejectedCtx, ct) =>
            {
                try
                {
                    var ip = rejectedCtx.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                    var path = rejectedCtx.HttpContext.Request.Path.ToString();
                    var sp = rejectedCtx.HttpContext.RequestServices;
                    var clock = sp.GetService<Pitako.SharedKernel.Time.IClock>();
                    var now = clock?.UtcNow ?? DateTimeOffset.UtcNow;
                    var cdKey = $"{ip}:{path}";
                    if (rateAuditCooldown.TryGetValue(cdKey, out var last) && (now - last).TotalSeconds < 30)
                        return;
                    if (rateAuditCooldown.Count > 5000)
                        rateAuditCooldown.Clear();
                    rateAuditCooldown[cdKey] = now;

                    var auditRepo = sp.GetService<Pitako.Modules.Security.Application.Abstractions.ISecurityAuditRepository>();
                    var secDb = sp.GetService<Pitako.Modules.Security.Infrastructure.Persistence.SecurityDbContext>();
                    if (auditRepo is not null && secDb is not null && clock is not null)
                    {
                        await auditRepo.AddAsync(new Pitako.Modules.Security.Domain.SecurityAuditLog(
                            Guid.NewGuid(),
                            Pitako.Modules.Security.Domain.SecurityEventType.LoginRateLimited,
                            null,
                            null,
                            null,
                            null,
                            null,
                            ip,
                            false,
                            $"RateLimit.Blocked (429): Muitas requisições bloqueadas em {path}",
                            clock.UtcNow), ct);
                        await secDb.SaveChangesAsync(ct);
                    }
                }
                catch
                {
                }
            };

            static string ResolvePartitionKey(HttpContext ctx, string policy)
            {
                var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return $"{policy}:{ip}";
            }

            options.AddPolicy("auth-login", httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ResolvePartitionKey(httpContext, "auth-login"),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 30,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));
            options.AddPolicy("public-order-tracking", httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ResolvePartitionKey(httpContext, "public-order-tracking"),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 45,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));
            options.AddPolicy("delivery-pin-verify", httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ResolvePartitionKey(httpContext, "delivery-pin-verify"),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 12,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));
            options.AddPolicy("auth-password-recovery", httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ResolvePartitionKey(httpContext, "auth-password-recovery"),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 10,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));
            options.AddPolicy("agent-poll", httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ResolvePartitionKey(httpContext, "agent-poll"),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 120,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));
            options.AddPolicy("public-checkout", httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ResolvePartitionKey(httpContext, "public-checkout"),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 60,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));
            options.AddPolicy("public-interactive", httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ResolvePartitionKey(httpContext, "public-interactive"),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 180,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));
            options.AddPolicy("webhook-ingress", httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ResolvePartitionKey(httpContext, "webhook-ingress"),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 120,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));
        });

        builder.Services.AddPitakoModularMonolith(builder.Configuration, builder.Environment, sharedSqliteConnection);
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<PitakoBridgeKeepAliveService>();
        overrideServices?.Invoke(builder.Services);

        var app = builder.Build();

        var forwardedOpts = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1
        };
        // Aceita cabeçalhos encaminhados apenas de proxies reversos privados/locais (Caddy, Docker, Render, localhost).
        forwardedOpts.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("10.0.0.0"), 8));
        forwardedOpts.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("172.16.0.0"), 12));
        forwardedOpts.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("192.168.0.0"), 16));
        forwardedOpts.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("127.0.0.0"), 8));
        forwardedOpts.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("fc00::"), 7));
        forwardedOpts.KnownProxies.Add(System.Net.IPAddress.IPv6Loopback);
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
