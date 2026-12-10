using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pitako.Api.Bootstrap;
using Pitako.Api.Security;
using Pitako.Api.Services;
using Pitako.Modules.AcaiBuilder.Application.Services;
using Pitako.Modules.AcaiBuilder.Domain;
using Pitako.Modules.Catalog.Application.Abstractions;
using Pitako.Modules.Catalog.Application.Services;
using Pitako.Modules.Catalog.Domain;
using Pitako.Modules.Coupons.Application.Abstractions;
using Pitako.Modules.Coupons.Application.Services;
using Pitako.Modules.Coupons.Domain;
using Pitako.Modules.DataLifecycle.Application.Services;
using Pitako.Modules.DataLifecycle.Domain;
using Pitako.Modules.DeliveryLogistics.Application.Abstractions;
using Pitako.Modules.DeliveryLogistics.Application.Services;
using Pitako.Modules.DeliveryLogistics.Domain;
using Pitako.Modules.DiningHall.Application.Abstractions;
using Pitako.Modules.DiningHall.Application.Services;
using Pitako.Modules.DiningHall.Domain;
using Pitako.Modules.Finance.Application.Abstractions;
using Pitako.Modules.Finance.Application.Services;
using Pitako.Modules.Finance.Domain;
using Pitako.Modules.Inventory.Application.Abstractions;
using Pitako.Modules.Inventory.Application.Services;
using Pitako.Modules.Inventory.Domain;
using Pitako.Modules.Marketplaces.Application.Abstractions;
using Pitako.Modules.Marketplaces.Application.Services;
using Pitako.Modules.Marketplaces.Domain;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Application.Services;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.OfflineSync.Application.Abstractions;
using Pitako.Modules.OfflineSync.Application.Services;
using Pitako.Modules.Orders.Application.Abstractions;
using Pitako.Modules.Orders.Application.Services;
using Pitako.Modules.Orders.Domain;
using Pitako.Modules.PdvCashier.Application.Abstractions;
using Pitako.Modules.PdvCashier.Application.Services;
using Pitako.Modules.PdvCashier.Domain;
using Pitako.Modules.Printing.Application.Abstractions;
using Pitako.Modules.Printing.Application.Services;
using Pitako.Modules.Printing.Domain;
using Pitako.Modules.Reports.Application.Services;
using Pitako.Modules.Reports.Domain;
using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Application.Services;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Security.Infrastructure.Persistence;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Application.Services;
using Pitako.Modules.Tenants.Domain;
using Pitako.Modules.Weighing.Application.Abstractions;
using Pitako.Modules.Weighing.Application.Services;
using Pitako.Modules.Weighing.Domain;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Application.Services;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Api.Endpoints;

public static class PitakoV1Endpoints
{
    private static readonly SemaphoreSlim PlanCreateGate = new(1, 1);
    private static readonly SemaphoreSlim CustomerCreateGate = new(1, 1);
    private static readonly SemaphoreSlim StoreCreateGate = new(1, 1);

    public static IEndpointRouteBuilder MapPitakoV1Endpoints(this IEndpointRouteBuilder app)
    {
        MapHealthAndOpenApi(app);

        var v1 = app.MapGroup("/api/v1");
        MapAuthEndpoints(v1);
        MapMasterEndpoints(v1);
        PitakoMasterEvolutionEndpoints.MapMasterAndWebhookEvolutionEndpoints(v1);
        MapStoreAndPublicEndpoints(v1);
        MapCatalogAndAcaiEndpoints(v1);
        MapInventoryAndWeighingEndpoints(v1);
        MapOrdersAndPdvEndpoints(v1);
        MapDiningAndSelfServiceEndpoints(v1);
        MapPrintingMarketplaceWhatsAppEndpoints(v1);
        MapFinanceReportsLifecycleOfflineEndpoints(v1);
        PitakoUniversalMenuEndpoints.MapUniversalMenuAndAdminExtensions(v1);
        PitakoOperationsEndpoints.MapOperationalExtensions(v1);
        PitakoStoreSuiteEndpoints.MapStoreSuiteExtensions(v1);
        PitakoIFoodEndpoints.MapIFoodEndpoints(v1);

        return app;
    }

    private static void MapHealthAndOpenApi(IEndpointRouteBuilder app)
    {
        app.MapMethods("/health", ["GET", "HEAD"], async (SecurityDbContext secDb, IConfiguration config, CancellationToken ct) =>
        {
            var canConnectDb = await secDb.Database.CanConnectAsync(ct);
            var redisConn = config.GetConnectionString("Redis");
            var redisStatus = string.IsNullOrWhiteSpace(redisConn) ? "not_configured" : "configured_pending_probe";

            return Results.Ok(new
            {
                service = "Pitako.Api",
                status = canConnectDb ? "Healthy" : "Unhealthy",
                database = canConnectDb ? "reachable" : "unreachable",
                redis = redisStatus,
                timestampUtc = DateTimeOffset.UtcNow
            });
        });

        app.MapGet("/openapi/v1.json", (IHostEnvironment env) =>
        {
            if (!env.IsDevelopment() && !env.IsEnvironment("Testing"))
                return Results.NotFound();

            return Results.Ok(new
            {
                openapi = "3.0.3",
                info = new { title = "PITAKO SaaS Modular Monolith API", version = "1.0.0" },
                servers = new[] { new { url = "/api/v1" } },
                paths = new Dictionary<string, object>
                {
                    ["/api/v1/auth/login-saas"] = new { post = new { summary = "Autenticação SaaS Painel Master" } },
                    ["/api/v1/auth/login-store"] = new { post = new { summary = "Autenticação de Usuário do Estabelecimento" } },
                    ["/api/v1/master/dashboard"] = new { get = new { summary = "Indicadores executivos SaaS" } },
                    ["/api/v1/public/store/{slug}"] = new { get = new { summary = "Identidade visual exclusiva da loja" } },
                    ["/api/v1/public/store/{slug}/menu"] = new { get = new { summary = "Cardápio digital e Açaíteria da loja" } },
                    ["/api/v1/orders/kanban"] = new { get = new { summary = "Painel Kanban em tempo real" } },
                    ["/api/v1/finance/dre"] = new { get = new { summary = "Demonstrativo DRE Gerencial" } },
                    ["/api/v1/reports/export"] = new { post = new { summary = "Exportação auditada PDF/XLSX/CSV" } },
                    ["/api/v1/offline/sync"] = new { post = new { summary = "Sincronização idempotente offline" } }
                }
            });
        });
    }

    private static void MapAuthEndpoints(RouteGroupBuilder v1)
    {
        var auth = v1.MapGroup("/auth");

        auth.MapPost("/login-saas", async (
            SaasLoginReq req,
            AuthenticationService authSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var res = await authSvc.LoginSaasAsync(
                req.Email,
                req.Password,
                http.Connection.RemoteIpAddress?.ToString(),
                http.Request.Headers.UserAgent.ToString(),
                null,
                ct);
            if (res.IsSuccess)
                AppendRefreshTokenCookie(http, res.Value.RefreshToken, res.Value.SessionExpiresAtUtc);
            return ToHttp(res);
        }).RequireRateLimiting("auth-login");

        auth.MapPost("/login-store", async (
            StoreLoginReq req,
            AuthenticationService authSvc,
            ITenantRepository tenantRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(req.StoreSlug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Tenant.NotFound", "Estabelecimento não encontrado."));

            var res = await authSvc.LoginEstablishmentAsync(
                tenant.Id,
                req.Email,
                req.Password,
                http.Connection.RemoteIpAddress?.ToString(),
                http.Request.Headers.UserAgent.ToString(),
                null,
                ct);
            if (res.IsSuccess)
                AppendRefreshTokenCookie(http, res.Value.RefreshToken, res.Value.SessionExpiresAtUtc);
            return ToHttp(res);
        }).RequireRateLimiting("auth-login");

        auth.MapPost("/refresh", async (
            RefreshSessionReq? req,
            AuthenticationService authSvc,
            ITenantRepository tenantRepo,
            PlanEntitlementEnforcementService planEnforcement,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var rawRefresh = !string.IsNullOrWhiteSpace(req?.RefreshToken)
                ? req!.RefreshToken!
                : http.Request.Cookies["pitako_refresh_token"] ?? string.Empty;

            if (string.IsNullOrWhiteSpace(req?.RefreshToken) &&
                http.Request.Cookies.ContainsKey("pitako_refresh_token") &&
                !IsAllowedBrowserOrigin(http, configuration))
            {
                return Results.Forbid();
            }

            var res = await authSvc.RefreshSessionAsync(
                rawRefresh,
                http.Connection.RemoteIpAddress?.ToString(),
                http.Request.Headers.UserAgent.ToString(),
                null,
                async (user, cancel) =>
                {
                    if (user.Scope == UserScope.Establishment && user.TenantId.HasValue)
                    {
                        var t = await tenantRepo.FindByIdAsync(user.TenantId.Value, cancel);
                        if (t is null || t.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                        {
                            return Result.Failure(Error.Forbidden("Tenant.Suspended", "Estabelecimento suspenso ou bloqueado. Regularize a assinatura."));
                        }

                        if (t.CustomerAccountId.HasValue)
                        {
                            var op = await planEnforcement.EnsureSubscriptionOperationalAsync(t.CustomerAccountId.Value, cancel);
                            if (op.IsFailure)
                                return op;
                        }
                    }
                    return Result.Success();
                },
                ct);

            if (res.IsSuccess)
            {
                AppendRefreshTokenCookie(http, res.Value.RefreshToken, res.Value.SessionExpiresAtUtc);
                return ToHttp(res);
            }

            ClearRefreshTokenCookie(http);
            return ToHttp(res);
        }).RequireRateLimiting("auth-login");

        auth.MapPost("/logout", async (
            LogoutSessionReq? req,
            AuthenticationService authSvc,
            Pitako.Api.Realtime.PitakoRealtimeConnectionRegistry realtimeRegistry,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var authHeader = http.Request.Headers.Authorization.ToString();
            var rawAccess = authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? authHeader["Bearer ".Length..].Trim()
                : null;
            var rawRefresh = !string.IsNullOrWhiteSpace(req?.RefreshToken)
                ? req!.RefreshToken
                : http.Request.Cookies["pitako_refresh_token"];

            if (string.IsNullOrWhiteSpace(rawAccess) && string.IsNullOrWhiteSpace(req?.RefreshToken) &&
                !IsAllowedBrowserOrigin(http, configuration))
            {
                return Results.Forbid();
            }

            var (revoked, sessionId, _, _) = await authSvc.LogoutSessionAsync(
                rawAccess,
                rawRefresh,
                http.Connection.RemoteIpAddress?.ToString(),
                ct);

            if (sessionId.HasValue)
                await realtimeRegistry.DisconnectSessionAsync(sessionId.Value, "Logoff realizado pelo usuário.", ct);

            ClearRefreshTokenCookie(http);
            return Results.Ok(new { loggedOut = true, revoked });
        }).RequireRateLimiting("auth-login");

        auth.MapGet("/me", async (
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            PlanEntitlementEnforcementService planEnforcement,
            IGlobalSettingRepository settingRepo,
            StoreBrandingService brandingSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, ct: ct);
            if (err is not null)
                return err;

            var tenant = user!.TenantId.HasValue
                ? await tenantRepo.FindByIdAsync(user.TenantId.Value, ct)
                : null;

            IReadOnlySet<string>? planEnabledModules = null;
            if (user.Scope == UserScope.Establishment && tenant?.CustomerAccountId.HasValue == true)
            {
                planEnabledModules = await planEnforcement.GetEnabledModulesAsync(tenant.CustomerAccountId.Value, ct);
            }

            var candidateModules = user.Scope == UserScope.Saas
                ? SystemModules.SaasSelectableModules
                : SystemModules.EstablishmentModules;

            var effectiveModules = candidateModules
                .Where(m => user.HasPermission(m, PermissionAction.View) &&
                            (planEnabledModules is null || planEnabledModules.Contains(m)))
                .ToArray();

            var effectiveFeatures = user.Scope == UserScope.Establishment && user.TenantId.HasValue
                ? await StoreSpecialPermissionsHelper.GetEffectiveFeaturesAsync(settingRepo, user, effectiveModules, ct)
                : [];

            string? storeStatusMode = null;
            if (user.Scope == UserScope.Establishment &&
                user.TenantId.HasValue &&
                (user.EstablishmentRole == EstablishmentRole.Administrator ||
                 effectiveFeatures.Contains("header:store_status", StringComparer.OrdinalIgnoreCase)))
            {
                var statusReadActor = user.HasPermission(SystemModules.Tenants, PermissionAction.View)
                    ? user
                    : Pitako.Modules.Security.Domain.User.CreateEstablishmentUser(
                        user.TenantId.Value,
                        user.FullName,
                        $"me-status-{user.Id:N}@pitako.local",
                        "MeStatus!2026",
                        EstablishmentRole.Manager).Value;
                var preview = await brandingSvc.GetDraftPreviewAsync(statusReadActor, user.TenantId.Value, ct);
                if (preview.IsSuccess)
                {
                    var statusSetting = await settingRepo.FindByKeyAsync($"store_status_mode:{user.TenantId.Value:N}", ct);
                    storeStatusMode = !preview.Value.IsTemporarilyPaused
                        ? "open"
                        : statusSetting?.Value is "closed" or "paused"
                            ? statusSetting.Value
                            : (preview.Value.PauseReason?.Contains("fechad", StringComparison.OrdinalIgnoreCase) == true
                                ? "closed"
                                : "paused");
                }
            }

            return Results.Ok(new
            {
                user.Id,
                user.FullName,
                user.NormalizedEmail,
                scope = user.Scope.ToString(),
                user.TenantId,
                storeSlug = tenant?.Slug ?? string.Empty,
                storeTradeName = tenant?.TradeName ?? string.Empty,
                user.SaasRole,
                user.EstablishmentRole,
                hasCustomPermissions = user.ModulePermissions.Any(),
                planModules = planEnabledModules?.OrderBy(m => m).ToArray(),
                effectiveModules,
                effectiveFeatures,
                storeStatusMode
            });
        });

        auth.MapGet("/public/plans", async (ICommercialPlanRepository planRepo, CancellationToken ct) =>
        {
            var plans = await planRepo.ListAllAsync(onlyActive: true, ct);
            return Results.Ok(plans.Select(p => new
            {
                p.Id,
                p.Code,
                p.Name,
                p.Description,
                price = p.Price.Amount,
                billingCycle = p.BillingCycle.ToString(),
                billingCycleCode = (int)p.BillingCycle,
                p.TrialDays,
                unlimitedEstablishments = p.EstablishmentsLimit.IsUnlimited,
                maxEstablishments = p.EstablishmentsLimit.MaxAllowed,
                modules = p.Modules.Select(m => m.ModuleCode).ToArray()
            }));
        }).RequireRateLimiting("public-interactive");

        auth.MapPost("/password-recovery", async (
            PasswordRecoveryReq req,
            PasswordRecoveryService recoverySvc,
            ITenantRepository tenantRepo,
            SecurityDbContext secDb,
            PitakoEmailService emailSvc,
            IConfiguration configuration,
            IHostEnvironment env,
            HttpContext http,
            CancellationToken ct) =>
        {
            const string uniformRecoveryMessage = "Se o e-mail existir, enviamos as instruções de redefinição.";
            var exposeOutboxInResponse = env.IsDevelopment() || env.IsEnvironment("Testing");

            var smtpCfg = await emailSvc.GetSettingsAsync(ct);
            var safeRequestedBase = PitakoUriSafetyValidator.ValidateAllowedWebOriginOrNull(
                req.WebBaseUrl,
                configuration,
                smtpCfg.PublicWebBaseUrl,
                exposeOutboxInResponse);
            var webBase = !string.IsNullOrWhiteSpace(safeRequestedBase)
                ? safeRequestedBase
                : emailSvc.ResolveWebBaseUrl(smtpCfg, http.Request);
            var resetBase = $"{webBase}/reset-password";
            var ip = http.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var cleanEmail = (req.Email ?? string.Empty).Trim();
            string? devLinkPreview = null;

            if (!string.IsNullOrWhiteSpace(req.StoreSlug))
            {
                var tenant = await tenantRepo.FindBySlugAsync(req.StoreSlug.Trim().ToLowerInvariant(), ct);
                if (tenant is not null)
                {
                    var storeResetBase = $"{resetBase}?loja={Uri.EscapeDataString(tenant.Slug)}";
                    var estRes = await recoverySvc.RequestEstablishmentPasswordResetAsync(tenant.Id, cleanEmail, storeResetBase, ip, ct);
                    if (!string.IsNullOrWhiteSpace(estRes.GeneratedSecureLink))
                    {
                        devLinkPreview = estRes.GeneratedSecureLink;
                        await emailSvc.SendAsync(
                            cleanEmail,
                            $"Redefinição de senha — {tenant.TradeName}",
                            $"Olá!\n\nRecebemos uma solicitação para redefinir sua senha da loja {tenant.TradeName} ({tenant.Slug}).\n\nAcesse o link abaixo para criar uma nova senha:\n{estRes.GeneratedSecureLink}\n\nValidade: 30 minutos.",
                            kind: "PasswordReset",
                            ct: ct);
                        return Results.Ok(new
                        {
                            accepted = true,
                            message = uniformRecoveryMessage,
                            resetLinkOutbox = exposeOutboxInResponse ? devLinkPreview : null
                        });
                    }
                }
            }

            var saasRes = await recoverySvc.RequestSaasPasswordResetAsync(cleanEmail, resetBase, ip, ct);
            if (!string.IsNullOrWhiteSpace(saasRes.GeneratedSecureLink))
            {
                devLinkPreview = saasRes.GeneratedSecureLink;
                await emailSvc.SendAsync(
                    cleanEmail,
                    "Redefinição de senha — Acesso Master",
                    $"Olá!\n\nAcesse o link abaixo para redefinir sua senha:\n{saasRes.GeneratedSecureLink}\n\nValidade: 30 minutos.",
                    kind: "PasswordReset",
                    ct: ct);
                return Results.Ok(new
                {
                    accepted = true,
                    message = uniformRecoveryMessage,
                    resetLinkOutbox = exposeOutboxInResponse ? devLinkPreview : null
                });
            }

            var normalized = User.NormalizeEmail(cleanEmail);
            var matchedEstUsers = await secDb.Users
                .AsNoTracking()
                .Where(u => u.Scope == UserScope.Establishment && u.TenantId != null && u.IsActive && u.NormalizedEmail == normalized)
                .ToListAsync(ct);

            foreach (var eu in matchedEstUsers)
            {
                var t = await tenantRepo.FindByIdAsync(eu.TenantId!.Value, ct);
                var estRes = await recoverySvc.RequestEstablishmentPasswordResetAsync(eu.TenantId!.Value, cleanEmail, resetBase, ip, ct);
                if (!string.IsNullOrWhiteSpace(estRes.GeneratedSecureLink))
                {
                    devLinkPreview ??= estRes.GeneratedSecureLink;
                    await emailSvc.SendAsync(
                        cleanEmail,
                        $"Redefinição de senha — {t?.TradeName ?? "Sua Loja"}",
                        $"Olá {eu.FullName}!\n\nRecebemos uma solicitação de nova senha para o painel da loja {t?.TradeName ?? ""} (slug: {t?.Slug ?? ""}).\n\nAcesse o link abaixo para definir sua nova senha:\n{estRes.GeneratedSecureLink}\n\nLogin do painel: {webBase}/login?loja={t?.Slug}\nValidade: 30 minutos.",
                        kind: "PasswordReset",
                        ct: ct);
                }
            }

            return Results.Ok(new
            {
                accepted = true,
                message = uniformRecoveryMessage,
                resetLinkOutbox = exposeOutboxInResponse ? devLinkPreview : null
            });
        }).RequireRateLimiting("auth-password-recovery");

        auth.MapPost("/password-reset/complete", async (
            CompletePasswordResetReq req,
            PasswordRecoveryService recoverySvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var res = await recoverySvc.CompletePasswordResetAsync(
                req.Token,
                req.NewPassword,
                http.Connection.RemoteIpAddress?.ToString(),
                ct);
            return ToHttp(res);
        }).RequireRateLimiting("auth-password-recovery");
    }

    private static void MapMasterEndpoints(RouteGroupBuilder v1)
    {
        var master = v1.MapGroup("/master");

        master.MapGet("/dashboard", async (
            ApiSecurityGuard guard,
            MasterOperationsAndDashboardService ops,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null)
                return err;

            return ToHttp(await ops.GetOverviewIndicatorsAsync(user!, ct));
        });

        master.MapGet("/plans", async (
            ApiSecurityGuard guard,
            ICommercialPlanRepository planRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null)
                return err;

            var plans = await planRepo.ListAllAsync(onlyActive: false, ct);
            return Results.Ok(plans.Select(p => new
            {
                p.Id,
                p.Code,
                p.Name,
                price = p.Price.Amount,
                currency = p.Price.Currency,
                p.BillingCycle,
                p.IsActive,
                unlimitedEstablishments = p.EstablishmentsLimit.IsUnlimited,
                maxEstablishments = p.EstablishmentsLimit.MaxAllowed,
                unlimitedUnits = p.UnitsLimit.IsUnlimited,
                unlimitedUsers = p.UsersLimit.IsUnlimited,
                modules = p.Modules.Select(m => m.ModuleCode).ToList()
            }));
        });

        master.MapPost("/plans/seed-defaults", async (
            ApiSecurityGuard guard,
            ICommercialPlanRepository planRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Create, ct);
            if (err is not null)
                return err;

            await PlanCreateGate.WaitAsync(ct);
            try
            {
                await PitakoDevDemoSeeder.EnsureFoodDeliveryPlansAsync(http.RequestServices, user!, ct);
            }
            finally
            {
                PlanCreateGate.Release();
            }

            var plans = await planRepo.ListAllAsync(onlyActive: false, ct);
            return Results.Ok(plans.Select(p => new
            {
                p.Id,
                p.Code,
                p.Name,
                price = p.Price.Amount,
                currency = p.Price.Currency,
                p.BillingCycle,
                p.TrialDays,
                p.IsActive,
                unlimitedEstablishments = p.EstablishmentsLimit.IsUnlimited,
                maxEstablishments = p.EstablishmentsLimit.MaxAllowed,
                unlimitedUnits = p.UnitsLimit.IsUnlimited,
                unlimitedUsers = p.UsersLimit.IsUnlimited,
                modules = p.Modules.Select(m => m.ModuleCode).ToList()
            }));
        });

        master.MapPost("/plans", async (
            CreateMasterPlanReq req,
            ApiSecurityGuard guard,
            MasterPlanAndSubscriptionService planSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null)
                return err;

            var quotas = new PlanQuotaConfiguration(
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxEstablishments ?? 1).Value,
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxUnits ?? 1).Value,
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxMarketplaces ?? 2).Value,
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxUsers ?? 10).Value,
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxDevices ?? 5).Value,
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxSessions ?? 5).Value,
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxMonthlyOrders ?? 2000).Value);

            var billingCycle = Enum.IsDefined(typeof(BillingCycle), req.BillingCycle ?? 1)
                ? (BillingCycle)(req.BillingCycle ?? 1)
                : BillingCycle.Monthly;

            await PlanCreateGate.WaitAsync(ct);
            try
            {
                var res = await planSvc.CreatePlanAsync(
                    user!,
                    new CreatePlanCommand(
                        req.Code,
                        req.Name,
                        req.Description ?? req.Name,
                        req.PriceAmount,
                        "BRL",
                        billingCycle,
                        req.TrialDays,
                        quotas,
                        req.EnabledModules ?? SystemModules.EstablishmentModules),
                    ct);
                return ToHttp(res, StatusCodes.Status201Created);
            }
            finally
            {
                PlanCreateGate.Release();
            }
        });

        master.MapPut("/plans/{id:guid}", async (
            Guid id,
            CreateMasterPlanReq req,
            ApiSecurityGuard guard,
            MasterPlanAndSubscriptionService planSvc,
            ICommercialPlanRepository planRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null)
                return err;

            var quotas = new PlanQuotaConfiguration(
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxEstablishments ?? 1).Value,
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxUnits ?? 1).Value,
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxMarketplaces ?? 2).Value,
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxUsers ?? 10).Value,
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxDevices ?? 5).Value,
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxSessions ?? 5).Value,
                req.IsUnlimited ? QuotaLimit.Unlimited() : QuotaLimit.Limited(req.MaxMonthlyOrders ?? 2000).Value);

            var billingCycle = Enum.IsDefined(typeof(BillingCycle), req.BillingCycle ?? 1)
                ? (BillingCycle)(req.BillingCycle ?? 1)
                : BillingCycle.Monthly;

            var res = await planSvc.UpdatePlanAsync(
                user!,
                id,
                new CreatePlanCommand(
                    req.Code,
                    req.Name,
                    req.Description ?? req.Name,
                    req.PriceAmount,
                    "BRL",
                    billingCycle,
                    req.TrialDays,
                    quotas,
                    req.EnabledModules ?? SystemModules.EstablishmentModules),
                ct);

            if (res.IsSuccess && req.IsActive.HasValue)
            {
                if (req.IsActive.Value) res.Value.Activate();
                else res.Value.Deactivate();
                await planRepo.SaveChangesAsync(ct);
            }
            return ToHttp(res);
        });

        master.MapDelete("/plans/{id:guid}", async (
            Guid id,
            ApiSecurityGuard guard,
            ICommercialPlanRepository planRepo,
            ISubscriptionRepository subRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null)
                return err;

            var actorGuard = MasterActorGuard.EnsureMasterPermission(user!, PermissionAction.Delete);
            if (actorGuard.IsFailure)
                return ApiSecurityGuard.ProblemFromError(actorGuard.Error);

            var plan = await planRepo.FindByIdAsync(id, ct);
            if (plan is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Plan.NotFound", "Plano não encontrado."));

            var subs = await subRepo.ListAllAsync(ct);
            if (subs.Any(s => s.PlanId == id))
            {
                return ApiSecurityGuard.ProblemFromError(Error.Conflict(
                    "Plan.InUse",
                    "Existem clientes/assinaturas vinculados a este plano. Altere o plano dos clientes antes de excluir."));
            }

            planRepo.Remove(plan);
            await planRepo.SaveChangesAsync(ct);
            return Results.Ok(new { success = true });
        });

        master.MapPost("/customers-subscriptions", async (
            CreateCustomerSubReq req,
            ApiSecurityGuard guard,
            MasterPlanAndSubscriptionService planSvc,
            ICommercialPlanRepository planRepo,
            PitakoEmailService emailSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null)
                return err;

            await CustomerCreateGate.WaitAsync(ct);
            try
            {
                var res = await planSvc.CreateCustomerSubscriptionAsync(
                    user!,
                    req.CustomerName,
                    req.DocumentNumber,
                    req.BillingEmail,
                    req.Phone,
                    req.PlanId,
                    req.StartWithTrial,
                    ct);

                if (res.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(res.Error);

                var plan = await planRepo.FindByIdAsync(req.PlanId, ct);
                EmailOutboxEntry? mailEntry = null;
                try
                {
                    var smtpCfg = await emailSvc.GetSettingsAsync(ct);
                    var webBase = emailSvc.ResolveWebBaseUrl(smtpCfg, http.Request);
                    mailEntry = await emailSvc.SendAsync(
                        req.BillingEmail,
                        "Boas-vindas — Seu cadastro na plataforma foi criado!",
                        $"Olá {req.CustomerName}!\n\nSeja bem-vindo(a)! Seu cadastro foi criado com sucesso no plano {plan?.Name ?? "Selecionado"}.\n\nAssim que sua loja for ativada, acesse seu painel em: {webBase}/login\nQualquer dúvida, use a opção \"Esqueci minha senha\" na tela de login informando este e-mail cadastrado ({req.BillingEmail}).",
                        kind: "WelcomeCustomer",
                        ct: ct);
                }
                catch
                {
                    // Falha de e-mail não pode anular o cadastro já confirmado no banco
                }

                return Results.Created($"/api/v1/master/customers/{res.Value.Customer.Id}", new
                {
                    customerId = res.Value.Customer.Id,
                    subscriptionId = res.Value.Subscription.Id,
                    status = res.Value.Subscription.Status,
                    welcomeEmailSent = PitakoEmailService.IsSentStatus(mailEntry?.DeliveryStatus),
                    welcomeEmailStatus = mailEntry?.DeliveryStatus ?? "QueuedOutboxFallback",
                    welcomeEmailError = mailEntry?.ErrorDetail
                });
            }
            finally
            {
                CustomerCreateGate.Release();
            }
        });

        master.MapGet("/email-settings", async (ApiSecurityGuard guard, PitakoEmailService emailSvc, HttpContext http, CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;
            var cfg = await emailSvc.GetSettingsAsync(ct);
            var cred = (cfg.HttpApiKeyOrUrl ?? string.Empty).Trim();
            var maskedCred = string.IsNullOrWhiteSpace(cred)
                ? null
                : cred.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? cred
                    : cred.Length <= 8 ? "****" : $"{cred[..4]}****{cred[^4..]}";
            return Results.Ok(new
            {
                cfg.Host,
                cfg.Port,
                cfg.UseSsl,
                cfg.Username,
                hasPassword = !string.IsNullOrWhiteSpace(cfg.Password),
                cfg.FromEmail,
                cfg.FromName,
                cfg.PublicWebBaseUrl,
                providerMode = PitakoEmailService.ResolveEffectiveProviderMode(cfg),
                hasHttpApiKeyOrUrl = !string.IsNullOrWhiteSpace(cred),
                maskedHttpApiKeyOrUrl = maskedCred
            });
        });

        master.MapPut("/email-settings", async (SaveEmailSmtpReq req, ApiSecurityGuard guard, PitakoEmailService emailSvc, ISecurityAuditRepository auditRepo, SecurityDbContext secDb, IClock clock, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Administer, ct);
            if (err is not null) return err;
            var current = await emailSvc.GetSettingsAsync(ct);
            var cleanPassword = string.IsNullOrWhiteSpace(req.Password)
                ? current.Password
                : PitakoEmailService.NormalizeSmtpPassword(req.Host, req.Password);
            var rawHttp = (req.HttpApiKeyOrUrl ?? string.Empty).Trim();
            var nextHttp = string.IsNullOrWhiteSpace(rawHttp)
                ? ((req.ProviderMode ?? "Smtp").Equals("Smtp", StringComparison.OrdinalIgnoreCase) ? string.Empty : (current.HttpApiKeyOrUrl ?? string.Empty))
                : rawHttp;
            var next = new EmailSmtpSettingsDto(
                req.Host,
                req.Port,
                req.UseSsl,
                req.Username,
                cleanPassword,
                req.FromEmail,
                req.FromName,
                req.PublicWebBaseUrl,
                req.ProviderMode ?? "Smtp",
                nextHttp);
            await emailSvc.SaveSettingsAsync(next, user!.Id, ct);
            var saved = await emailSvc.GetSettingsAsync(ct);
            await PitakoSecurityAlertService.RecordAdminChangeAsync(
                auditRepo,
                secDb,
                user,
                null,
                http,
                $"Master.EmailSettingsUpdated: Modo={PitakoEmailService.ResolveEffectiveProviderMode(saved)}, Remetente={PitakoEmailService.ResolveEffectiveFromEmail(saved)}",
                clock.UtcNow,
                ct);
            return Results.Ok(new
            {
                saved = true,
                providerMode = PitakoEmailService.ResolveEffectiveProviderMode(saved),
                effectiveFromEmail = PitakoEmailService.ResolveEffectiveFromEmail(saved)
            });
        });

        master.MapPost("/email-test", async (
            TestSmtpEmailReq req,
            ApiSecurityGuard guard,
            PitakoEmailService emailSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Administer, ct);
            if (err is not null) return err;

            if (string.IsNullOrWhiteSpace(req.ToEmail) || !req.ToEmail.Contains('@'))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Email.Invalid", "Informe um e-mail de destino válido para testar o envio."));

            var cfg = await emailSvc.GetSettingsAsync(ct);
            var mode = PitakoEmailService.ResolveEffectiveProviderMode(cfg);
            var entry = await emailSvc.SendAsync(
                req.ToEmail.Trim(),
                "Teste de Envio — Plataforma PITAKO",
                $"Este é um e-mail de teste real enviado pela Plataforma PITAKO (modo {mode}).\nSe você recebeu esta mensagem, o envio automático de boas-vindas, reset de senha e alertas de vencimento está 100% operacional!",
                kind: "SmtpConnectionTest",
                ct: ct);

            return Results.Ok(new
            {
                deliveryStatus = entry.DeliveryStatus,
                errorDetail = entry.ErrorDetail,
                effectiveFromEmail = PitakoEmailService.ResolveEffectiveFromEmail(cfg),
                sentSmtp = PitakoEmailService.IsSentStatus(entry.DeliveryStatus)
            });
        });

        master.MapGet("/email-outbox", async (ApiSecurityGuard guard, PitakoEmailService emailSvc, HttpContext http, CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;
            return Results.Ok(await emailSvc.ListOutboxAsync(ct));
        });

        master.MapGet("/customers", async (
            ApiSecurityGuard guard,
            IMasterCustomerRepository customerRepo,
            ISubscriptionRepository subRepo,
            ICommercialPlanRepository planRepo,
            ITenantRepository tenantRepo,
            IStoreVisualIdentityRepository visualRepo,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct,
            int? page = null,
            int? pageSize = null,
            string? search = null,
            CustomerAccountStatus? status = null,
            Guid? planId = null,
            string? delinquencyStatus = null) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null)
                return err;

            var utcNow = clock.UtcNow;
            var subs = await subRepo.ListAllAsync(ct);
            var latestSubByCustomer = subs
                .GroupBy(s => s.CustomerAccountId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.StartedAtUtc).First());
            var plans = (await planRepo.ListAllAsync(false, ct)).ToDictionary(p => p.Id, p => p);

            if (page.HasValue)
            {
                var safePage = Math.Max(1, page.Value);
                var safeSize = Math.Clamp(pageSize ?? 20, 1, 100);
                var cleanDelinq = delinquencyStatus?.Trim().ToLowerInvariant();
                var applySubFilter = planId.HasValue || !string.IsNullOrWhiteSpace(cleanDelinq);

                List<Guid>? matchedIds = null;
                if (applySubFilter)
                {
                    matchedIds = [];
                    foreach (var kv in latestSubByCustomer)
                    {
                        var sub = kv.Value;
                        var plan = plans.TryGetValue(sub.PlanId, out var pl) ? pl : null;
                        if (planId.HasValue && sub.PlanId != planId.Value)
                            continue;

                        if (!string.IsNullOrWhiteSpace(cleanDelinq) &&
                            !MatchesDelinquencyFilter(sub, plan, cleanDelinq, utcNow))
                            continue;

                        matchedIds.Add(kv.Key);
                    }
                }

                var (pagedCustomers, totalCount) = await customerRepo.SearchPagedAsync(
                    search,
                    status,
                    matchedIds,
                    applySubFilter,
                    safePage,
                    safeSize,
                    ct);
                var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)safeSize));

                return Results.Ok(new
                {
                    items = pagedCustomers.Select(c => BuildCustomerSummaryDto(c, latestSubByCustomer, plans, utcNow)),
                    page = safePage,
                    pageSize = safeSize,
                    totalCount,
                    totalPages
                });
            }

            var customers = await customerRepo.ListAllAsync(ct);
            var tenants = await tenantRepo.ListAllAsync(ct);
            var segments = await MasterSegmentCatalogStore.GetEffectiveSegmentsAsync(settingRepo, ct);
            var customAiTenants = await PitakoBotTrainingHelper.ListCustomStoreAiTenantIdsAsync(settingRepo, ct);
            var visuals = await visualRepo.ListVisualSummariesByTenantIdsAsync(tenants.Select(t => t.Id).ToList(), ct);
            var customerMap = customers.ToDictionary(c => c.Id);

            return Results.Ok(new
            {
                customers = customers.Select(c => BuildCustomerSummaryDto(c, latestSubByCustomer, plans, utcNow)),
                establishments = tenants.Select(t => BuildEstablishmentSummaryDto(t, customAiTenants, visuals, customerMap)),
                segments
            });
        });

        master.MapGet("/establishments", async (
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IStoreVisualIdentityRepository visualRepo,
            IMasterCustomerRepository customerRepo,
            IGlobalSettingRepository settingRepo,
            HttpContext http,
            CancellationToken ct,
            int page = 1,
            int pageSize = 20,
            string? search = null,
            TenantStatus? status = null,
            string? segmentCode = null,
            string? aiMode = null,
            Guid? customerAccountId = null) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null)
                return err;

            var safePage = Math.Max(1, page);
            var safeSize = Math.Clamp(pageSize, 1, 100);
            var customAiTenants = await PitakoBotTrainingHelper.ListCustomStoreAiTenantIdsAsync(settingRepo, ct);

            var cleanAiMode = aiMode?.Trim().ToLowerInvariant();
            IReadOnlyCollection<Guid>? includeIds = cleanAiMode == "custom" ? customAiTenants : null;
            IReadOnlyCollection<Guid>? excludeIds = cleanAiMode == "global" ? customAiTenants : null;

            var (items, totalCount) = await tenantRepo.SearchPagedAsync(
                search,
                status,
                segmentCode,
                customerAccountId,
                includeIds,
                excludeIds,
                safePage,
                safeSize,
                ct);

            var tenantIds = items.Select(t => t.Id).ToList();
            var visuals = await visualRepo.ListVisualSummariesByTenantIdsAsync(tenantIds, ct);
            var customerMap = (await customerRepo.ListAllAsync(ct)).ToDictionary(c => c.Id);
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)safeSize));

            return Results.Ok(new
            {
                items = items.Select(t => BuildEstablishmentSummaryDto(t, customAiTenants, visuals, customerMap)),
                page = safePage,
                pageSize = safeSize,
                totalCount,
                totalPages
            });
        });

        master.MapPost("/customers/{customerId:guid}/confirm-paid", async (
            Guid customerId,
            ConfirmCustomerPaidReq? req,
            ApiSecurityGuard guard,
            MasterPlanAndSubscriptionService planSvc,
            SaasFinanceService saasFinanceSvc,
            ISubscriptionRepository subRepo,
            IMasterCustomerRepository customerRepo,
            ITenantRepository tenantRepo,
            PitakoEmailService emailSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            var sub = await subRepo.FindLatestByCustomerIdAsync(customerId, ct);
            if (sub is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Subscription.NotFound", "Assinatura do cliente não encontrada."));

            var payMethod = string.IsNullOrWhiteSpace(req?.PaymentMethod) ? "PIX / Transferência" : req!.PaymentMethod!.Trim();
            var gatewayRef = string.IsNullOrWhiteSpace(req?.Reference) ? $"MASTER-{DateTimeOffset.UtcNow:yyyyMMddHHmm}" : req!.Reference!.Trim();

            var res = await planSvc.ConfirmPaidAndRenewAsync(
                user!,
                sub.Id,
                payMethod,
                gatewayRef,
                ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            var cust = await customerRepo.FindByIdAsync(customerId, ct);
            foreach (var inv in res.Value.Invoices.Where(i => i.Status == InvoiceStatus.Paid))
            {
                await saasFinanceSvc.ReconcilePaidInvoiceAsync(
                    inv,
                    cust?.Name ?? "Cliente PITAKO",
                    customerId,
                    user!.Id,
                    inv.PaymentMethod ?? payMethod,
                    http.Connection.RemoteIpAddress?.ToString(),
                    ct);
            }

            var tenants = await tenantRepo.ListAllAsync(ct);
            var reactivatedStores = 0;
            foreach (var t in tenants.Where(x => x.CustomerAccountId == customerId && x.Status == TenantStatus.Suspended))
            {
                t.Activate();
                reactivatedStores++;
            }
            if (reactivatedStores > 0)
                await tenantRepo.SaveChangesAsync(ct);

            if (cust is not null && !string.IsNullOrWhiteSpace(cust.BillingEmail))
            {
                await emailSvc.SendAsync(
                    cust.BillingEmail,
                    "Pagamento confirmado — Sua assinatura PITAKO está em dia",
                    $"Olá {cust.Name}!\n\nConfirmamos o pagamento da sua assinatura sem pendências. Seu próximo vencimento foi atualizado para {res.Value.CurrentPeriodEndUtc:dd/MM/yyyy} e todas as suas lojas permanecem ativas.",
                    kind: "BillingPaymentConfirmed",
                    ct: ct);
            }

            return Results.Ok(new
            {
                success = true,
                subscriptionStatus = res.Value.Status.ToString(),
                nextDueDateUtc = res.Value.CurrentPeriodEndUtc,
                reactivatedStores
            });
        });

        master.MapPost("/customers/{customerId:guid}/renew-trial", async (
            Guid customerId,
            RenewTrialReq? req,
            ApiSecurityGuard guard,
            MasterPlanAndSubscriptionService planSvc,
            ISubscriptionRepository subRepo,
            IMasterCustomerRepository customerRepo,
            ITenantRepository tenantRepo,
            PitakoEmailService emailSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            if (user!.SaasRole != SaasRole.MasterAdministrator)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Master.AdminOnly", "Somente o Administrador Master do SaaS pode renovar o período Free Teste."));

            var sub = await subRepo.FindLatestByCustomerIdAsync(customerId, ct);
            if (sub is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Subscription.NotFound", "Assinatura do cliente não encontrada."));

            var days = Math.Clamp(req?.ExtraDays ?? 7, 1, 30);
            var res = await planSvc.RenewTrialByMasterAsync(user, sub.Id, days, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            var tenants = await tenantRepo.ListAllAsync(ct);
            var reactivatedStores = 0;
            foreach (var t in tenants.Where(x => x.CustomerAccountId == customerId && x.Status == TenantStatus.Suspended))
            {
                t.Activate();
                reactivatedStores++;
            }
            if (reactivatedStores > 0)
                await tenantRepo.SaveChangesAsync(ct);

            var cust = await customerRepo.FindByIdAsync(customerId, ct);
            if (cust is not null && !string.IsNullOrWhiteSpace(cust.BillingEmail))
            {
                await emailSvc.SendAsync(
                    cust.BillingEmail,
                    $"Período Free Teste renovado por +{days} dias!",
                    $"Olá {cust.Name}!\n\nO Administrador Master renovou seu acesso de avaliação gratuita por +{days} dias (novo vencimento em {res.Value.TrialEndsAtUtc:dd/MM/yyyy}). Aproveite todos os módulos liberados!",
                    kind: "BillingTrialRenewed",
                    ct: ct);
            }

            return Results.Ok(new
            {
                success = true,
                subscriptionStatus = res.Value.Status.ToString(),
                trialEndsAtUtc = res.Value.TrialEndsAtUtc,
                reactivatedStores
            });
        });

        master.MapPut("/customers/{customerId:guid}/due-date", async (
            Guid customerId,
            UpdateDueDateReq req,
            ApiSecurityGuard guard,
            MasterPlanAndSubscriptionService planSvc,
            ISubscriptionRepository subRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            var sub = await subRepo.FindLatestByCustomerIdAsync(customerId, ct);
            if (sub is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Subscription.NotFound", "Assinatura do cliente não encontrada."));

            var res = await planSvc.UpdateDueDateByMasterAsync(user!, sub.Id, req.DueDateUtc, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            return Results.Ok(new { success = true, dueDateUtc = res.Value.CurrentPeriodEndUtc, trialEndsAtUtc = res.Value.TrialEndsAtUtc });
        });

        master.MapPut("/customers/{id:guid}", async (
            Guid id,
            UpdateMasterCustomerReq req,
            ApiSecurityGuard guard,
            IMasterCustomerRepository customerRepo,
            ISubscriptionRepository subRepo,
            ICommercialPlanRepository planRepo,
            ITenantRepository tenantRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null)
                return err;

            var actorGuard = MasterActorGuard.EnsureMasterPermission(user!, PermissionAction.Edit);
            if (actorGuard.IsFailure)
                return ApiSecurityGuard.ProblemFromError(actorGuard.Error);

            var customer = await customerRepo.FindByIdAsync(id, ct);
            if (customer is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Customer.NotFound", "Cliente não encontrado."));

            var updRes = customer.UpdateDetails(req.CustomerName, req.DocumentNumber, req.BillingEmail, req.Phone, req.Status);
            if (updRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(updRes.Error);

            var allCustomers = await customerRepo.ListAllAsync(ct);
            var nameTrimmed = customer.Name.Trim();
            var docDigits = new string(customer.DocumentNumber.Where(char.IsDigit).ToArray());
            var emailLower = customer.BillingEmail.Trim().ToLowerInvariant();
            if (allCustomers.Any(c => c.Id != customer.Id &&
                (c.Name.Trim().Equals(nameTrimmed, StringComparison.OrdinalIgnoreCase) ||
                 (!string.IsNullOrEmpty(docDigits) && new string(c.DocumentNumber.Where(char.IsDigit).ToArray()) == docDigits) ||
                 c.BillingEmail.Trim().Equals(emailLower, StringComparison.OrdinalIgnoreCase))))
            {
                return ApiSecurityGuard.ProblemFromError(
                    Error.Conflict("Customer.AlreadyExists", "Já existe outro cliente/dono cadastrado com este nome, CPF/CNPJ ou e-mail."));
            }

            if (req.PlanId.HasValue && req.PlanId.Value != Guid.Empty)
            {
                var sub = await subRepo.FindLatestByCustomerIdAsync(customer.Id, ct);
                var plan = await planRepo.FindByIdAsync(req.PlanId.Value, ct);
                if (plan is null)
                    return ApiSecurityGuard.ProblemFromError(Error.NotFound("Plan.NotFound", "Plano informado não encontrado."));

                if (sub is null)
                {
                    await subRepo.AddAsync(Subscription.Create(customer.Id, plan, clock.UtcNow, startWithTrial: false), ct);
                }
                else if (sub.PlanId != plan.Id)
                {
                    var linkedCount = (await tenantRepo.ListAllAsync(ct)).Count(t => t.CustomerAccountId == customer.Id);
                    var chRes = sub.ChangePlan(plan, new CurrentUsageSnapshot(linkedCount, 0, 0, 0, 0, 0), clock.UtcNow);
                    if (chRes.IsFailure)
                        return ApiSecurityGuard.ProblemFromError(chRes.Error);
                }
            }

            await customerRepo.SaveChangesAsync(ct);
            await subRepo.SaveChangesAsync(ct);
            return Results.Ok(new { customer.Id, customerName = customer.Name });
        });

        master.MapDelete("/customers/{id:guid}", async (
            Guid id,
            ApiSecurityGuard guard,
            IMasterCustomerRepository customerRepo,
            ISubscriptionRepository subRepo,
            ITenantRepository tenantRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null)
                return err;

            var actorGuard = MasterActorGuard.EnsureMasterPermission(user!, PermissionAction.Delete);
            if (actorGuard.IsFailure)
                return ApiSecurityGuard.ProblemFromError(actorGuard.Error);

            var customer = await customerRepo.FindByIdAsync(id, ct);
            if (customer is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Customer.NotFound", "Cliente não encontrado."));

            var linkedStores = (await tenantRepo.ListAllAsync(ct)).Where(t => t.CustomerAccountId == id).ToList();
            if (linkedStores.Count > 0)
            {
                return ApiSecurityGuard.ProblemFromError(Error.Conflict(
                    "Customer.HasStores",
                    $"Existem {linkedStores.Count} loja(s) vinculadas a este cliente. Exclua as lojas primeiro antes de excluir o cliente."));
            }

            var subs = (await subRepo.ListAllAsync(ct)).Where(s => s.CustomerAccountId == id).ToList();
            foreach (var sub in subs)
                subRepo.Remove(sub);

            customerRepo.Remove(customer);
            await subRepo.SaveChangesAsync(ct);
            await customerRepo.SaveChangesAsync(ct);
            return Results.Ok(new { success = true });
        });

        master.MapPut("/establishments/{id:guid}", async (
            Guid id,
            UpdateEstablishmentMasterReq req,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            UserAuthorizationService userAuth,
            Pitako.Api.Realtime.PitakoRealtimeConnectionRegistry realtimeRegistry,
            ITenantContextSetter setter,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Tenants, PermissionAction.Edit, ct);
            if (err is not null)
                return err;

            var actorGuard = MasterActorGuard.EnsureMasterPermission(user!, PermissionAction.Edit, SystemModules.Tenants);
            if (actorGuard.IsFailure)
                return ApiSecurityGuard.ProblemFromError(actorGuard.Error);

            var tenant = await tenantRepo.FindByIdAsync(id, ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Tenant.NotFound", "Loja não encontrada."));

            var previousStatus = tenant.Status;
            var existingSlugOwner = await tenantRepo.FindBySlugAsync(req.Slug, ct);
            if (existingSlugOwner is not null && existingSlugOwner.Id != tenant.Id)
                return ApiSecurityGuard.ProblemFromError(Error.Conflict("Tenant.SlugAlreadyExists", $"O slug '{req.Slug}' já está em uso por outra loja."));

            var res = tenant.UpdateMasterConfiguration(req.LegalName, req.TradeName, req.Slug, req.Cnpj, req.SegmentCode, req.Status);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            var allTenants = await tenantRepo.ListAllAsync(ct);
            var trimmedTrade = tenant.TradeName.Trim();
            if (allTenants.Any(t => t.Id != tenant.Id &&
                (t.Cnpj.Digits == tenant.Cnpj.Digits ||
                 t.TradeName.Trim().Equals(trimmedTrade, StringComparison.OrdinalIgnoreCase))))
                return ApiSecurityGuard.ProblemFromError(Error.Conflict("Tenant.DuplicateStore", "Já existe outra loja cadastrada com este nome ou CNPJ."));

            await tenantRepo.SaveChangesAsync(ct);

            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled &&
                previousStatus != tenant.Status)
            {
                setter.Clear();
                setter.SetTenant(tenant.Id, TenantResolutionSource.BackgroundJob);
                try
                {
                    var reason = $"Estabelecimento alterado para {tenant.Status} pelo Painel Master.";
                    await userAuth.RevokeAllTenantSessionsAsync(tenant.Id, user!.Id, reason, deactivateUsers: false, http.Connection.RemoteIpAddress?.ToString(), ct);
                    await realtimeRegistry.DisconnectTenantAsync(tenant.Id, reason, ct);
                }
                finally
                {
                    setter.Clear();
                    setter.SetMasterScope();
                }
            }

            return Results.Ok(new { tenant.Id, tenant.TradeName, tenant.Slug, tenant.SegmentCode, status = tenant.Status.ToString() });
        });

        master.MapPut("/establishments/{id:guid}/ai-settings", async (
            Guid id,
            SaveGlobalAiSettingsReq req,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Tenants, PermissionAction.Edit, ct);
            if (err is not null)
                return err;

            var actorGuard = MasterActorGuard.EnsureMasterPermission(user!, PermissionAction.Edit, SystemModules.Tenants);
            if (actorGuard.IsFailure)
                return ApiSecurityGuard.ProblemFromError(actorGuard.Error);

            var tenant = await tenantRepo.FindByIdAsync(id, ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Tenant.NotFound", "Loja não encontrada."));

            var raw = (req.ApiKey ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                await PitakoBotTrainingHelper.ClearEncryptedAiKeyAsync(settingRepo, tenant.Id, clock.UtcNow, ct);
                return Results.Ok(new { saved = true, hasCustomAiKey = false });
            }

            await PitakoBotTrainingHelper.SaveEncryptedAiKeyAsync(settingRepo, protector, tenant.Id, raw, clock.UtcNow, ct);
            return Results.Ok(new { saved = true, hasCustomAiKey = true });
        });

        master.MapDelete("/establishments/{id:guid}", async (
            Guid id,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            UserAuthorizationService userAuth,
            Pitako.Api.Realtime.PitakoRealtimeConnectionRegistry realtimeRegistry,
            ITenantContextSetter setter,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Tenants, PermissionAction.Delete, ct);
            if (err is not null)
                return err;

            var actorGuard = MasterActorGuard.EnsureMasterPermission(user!, PermissionAction.Delete, SystemModules.Tenants);
            if (actorGuard.IsFailure)
                return ApiSecurityGuard.ProblemFromError(actorGuard.Error);

            var tenant = await tenantRepo.FindByIdAsync(id, ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Tenant.NotFound", "Loja não encontrada."));

            setter.Clear();
            setter.SetTenant(tenant.Id, TenantResolutionSource.BackgroundJob);
            try
            {
                // Desativa usuários vinculados e revoga sessões/SignalR antes da remoção, preservando histórico e auditoria.
                var reason = $"Estabelecimento '{tenant.TradeName}' ({tenant.Slug}) excluído pelo Painel Master.";
                await userAuth.RevokeAllTenantSessionsAsync(tenant.Id, user!.Id, reason, deactivateUsers: true, http.Connection.RemoteIpAddress?.ToString(), ct);
                await realtimeRegistry.DisconnectTenantAsync(tenant.Id, reason, ct);
                await tenantRepo.RemoveWithChildrenAsync(tenant, ct);
            }
            finally
            {
                setter.Clear();
                setter.SetMasterScope();
            }

            return Results.Ok(new { success = true });
        });

        master.MapGet("/overview-indicators", async (
            ApiSecurityGuard guard,
            MasterOperationsAndDashboardService ops,
            ITenantRepository tenantRepo,
            HttpContext http,
            CancellationToken ct,
            string? periodPreset = null,
            DateTimeOffset? startUtc = null,
            DateTimeOffset? endUtc = null) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;
            var tenants = await tenantRepo.ListAllAsync(ct);
            var storeCreatedDates = tenants.Select(t => t.CreatedAtUtc).ToList();
            return ToHttp(await ops.GetOverviewIndicatorsByPeriodAsync(user!, periodPreset, startUtc, endUtc, storeCreatedDates, ct));
        });

        master.MapGet("/ai-settings", async (
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;

            var masked = (await settingRepo.FindByKeyAsync(PitakoBotTrainingHelper.GlobalAiMaskedSettingKey, ct))?.Value;
            var hasEnv = !string.IsNullOrWhiteSpace(configuration["PITAKO_AI_API_KEY"] ?? configuration["GEMINI_API_KEY"] ?? configuration["OPENAI_API_KEY"]);
            return Results.Ok(new
            {
                hasGlobalAiKey = !string.IsNullOrWhiteSpace(masked) || hasEnv,
                maskedKey = !string.IsNullOrWhiteSpace(masked) ? masked : (hasEnv ? "Variável de Ambiente" : null)
            });
        });

        master.MapPut("/ai-settings", async (
            SaveGlobalAiSettingsReq req,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            ISecurityAuditRepository auditRepo,
            SecurityDbContext secDb,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Administer, ct);
            if (err is not null) return err;

            var actorGuard = MasterActorGuard.EnsureMasterPermission(user!, PermissionAction.Administer);
            if (actorGuard.IsFailure)
                return ApiSecurityGuard.ProblemFromError(actorGuard.Error);

            var raw = (req.ApiKey ?? string.Empty).Trim();
            var now = clock.UtcNow;
            if (string.IsNullOrWhiteSpace(raw))
            {
                await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, PitakoBotTrainingHelper.GlobalAiSecretSettingKey, string.Empty, "Chave Global IA PITAKO", now, ct);
                await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, PitakoBotTrainingHelper.GlobalAiMaskedSettingKey, string.Empty, "Chave Global IA Mascarada", now, ct);
                await settingRepo.SaveChangesAsync(ct);
                await PitakoSecurityAlertService.RecordAdminChangeAsync(auditRepo, secDb, user!, null, http, "Master.GlobalAiCleared: Chave Global de IA removida.", now, ct);
                return Results.Ok(new { saved = true, hasGlobalAiKey = false, maskedKey = (string?)null });
            }

            var masked = raw.Length <= 8 ? "****" : $"{raw[..4]}****{raw[^4..]}";
            var encrypted = protector.Protect(raw);
            await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, PitakoBotTrainingHelper.GlobalAiSecretSettingKey, encrypted, "Chave Global IA PITAKO", now, ct, isSensitive: true);
            await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, PitakoBotTrainingHelper.GlobalAiMaskedSettingKey, masked, "Chave Global IA Mascarada", now, ct);
            await settingRepo.SaveChangesAsync(ct);
            await PitakoSecurityAlertService.RecordAdminChangeAsync(auditRepo, secDb, user!, null, http, $"Master.GlobalAiUpdated: Chave Global de IA atualizada ({masked}).", now, ct);
            return Results.Ok(new { saved = true, hasGlobalAiKey = true, maskedKey = masked });
        });

        master.MapGet("/wa-bridge-settings", async (
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;

            var dbUrl = (await settingRepo.FindByKeyAsync(PitakoBotTrainingHelper.GlobalWaBridgeUrlKey, ct))?.Value;
            var dbMasked = (await settingRepo.FindByKeyAsync(PitakoBotTrainingHelper.GlobalWaBridgeMaskedKey, ct))?.Value;
            var envUrl = configuration["PITAKO_WA_BRIDGE_URL"] ?? Environment.GetEnvironmentVariable("PITAKO_WA_BRIDGE_URL");
            var envKey = configuration["PITAKO_WA_BRIDGE_APIKEY"] ?? Environment.GetEnvironmentVariable("PITAKO_WA_BRIDGE_APIKEY");
            var hasDb = !string.IsNullOrWhiteSpace(dbUrl) && !string.IsNullOrWhiteSpace(dbMasked);
            var hasEnv = !string.IsNullOrWhiteSpace(envUrl) && !string.IsNullOrWhiteSpace(envKey);

            return Results.Ok(new
            {
                isConfigured = hasDb || hasEnv,
                bridgeUrl = hasDb ? dbUrl : (hasEnv ? envUrl!.Trim().TrimEnd('/') : string.Empty),
                maskedApiKey = hasDb ? dbMasked : (hasEnv ? "Variável de Ambiente" : null),
                fromEnv = !hasDb && hasEnv
            });
        });

        master.MapPut("/wa-bridge-settings", async (
            SaveGlobalWaBridgeReq req,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            IHostEnvironment env,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Administer, ct);
            if (err is not null) return err;

            var actorGuard = MasterActorGuard.EnsureMasterPermission(user!, PermissionAction.Administer);
            if (actorGuard.IsFailure)
                return ApiSecurityGuard.ProblemFromError(actorGuard.Error);

            var cleanUrl = (req.BridgeUrl ?? string.Empty).Trim().TrimEnd('/');
            var cleanKey = (req.ApiKey ?? string.Empty).Trim();
            var now = clock.UtcNow;

            if (string.IsNullOrWhiteSpace(cleanUrl))
            {
                await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, PitakoBotTrainingHelper.GlobalWaBridgeUrlKey, string.Empty, "URL Global Bridge WhatsApp", now, ct);
                await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, PitakoBotTrainingHelper.GlobalWaBridgeSecretKey, string.Empty, "API Key Global Bridge WhatsApp", now, ct, isSensitive: true);
                await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, PitakoBotTrainingHelper.GlobalWaBridgeMaskedKey, string.Empty, "API Key Mascarada Bridge WhatsApp", now, ct);
                await settingRepo.SaveChangesAsync(ct);
                return Results.Ok(new { saved = true, isConfigured = false, bridgeUrl = string.Empty, maskedApiKey = (string?)null });
            }

            var allowLocal = env.IsDevelopment() || env.IsEnvironment("Testing");
            if (!PitakoUriSafetyValidator.TryValidateExternalHttpUri(cleanUrl, allowLocal, out _, out var ssrfErr))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("WaBridge.InvalidBridgeUrl", ssrfErr ?? "URL da Bridge WhatsApp inválida ou bloqueada por política anti-SSRF."));

            string? masked = (await settingRepo.FindByKeyAsync(PitakoBotTrainingHelper.GlobalWaBridgeMaskedKey, ct))?.Value;
            if (!string.IsNullOrWhiteSpace(cleanKey) && !cleanKey.Contains('*', StringComparison.Ordinal))
            {
                masked = cleanKey.Length <= 8 ? "****" : $"{cleanKey[..4]}****{cleanKey[^4..]}";
                var encrypted = protector.Protect(cleanKey);
                await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, PitakoBotTrainingHelper.GlobalWaBridgeSecretKey, encrypted, "API Key Global Bridge WhatsApp", now, ct, isSensitive: true);
                await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, PitakoBotTrainingHelper.GlobalWaBridgeMaskedKey, masked, "API Key Mascarada Bridge WhatsApp", now, ct);
            }

            var hasSecret = !string.IsNullOrWhiteSpace((await settingRepo.FindByKeyAsync(PitakoBotTrainingHelper.GlobalWaBridgeSecretKey, ct))?.Value) ||
                            (!string.IsNullOrWhiteSpace(cleanKey) && !cleanKey.Contains('*', StringComparison.Ordinal));
            if (!hasSecret)
            {
                return ApiSecurityGuard.ProblemFromError(Error.Validation("WaBridge.ApiKeyRequired", "Informe a API Key da sua Evolution API."));
            }

            await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, PitakoBotTrainingHelper.GlobalWaBridgeUrlKey, cleanUrl, "URL Global Bridge WhatsApp", now, ct);
            await settingRepo.SaveChangesAsync(ct);
            return Results.Ok(new { saved = true, isConfigured = true, bridgeUrl = cleanUrl, maskedApiKey = masked });
        });

        master.MapPost("/billing/sweep-delinquency", async (
            ApiSecurityGuard guard,
            Pitako.Api.Bootstrap.SaasBillingLifecycleCoordinator coordinator,
            HttpContext http,
            CancellationToken ct,
            int? gracePeriodDays = null,
            bool onlyDelinquent = true) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Administer, ct);
            if (err is not null) return err;

            var actorGuard = MasterActorGuard.EnsureMasterPermission(user!, PermissionAction.Administer);
            if (actorGuard.IsFailure)
                return ApiSecurityGuard.ProblemFromError(actorGuard.Error);

            var summary = await coordinator.RunSweepAsync(
                Math.Max(0, gracePeriodDays ?? 2),
                blockExpiredTrials: !onlyDelinquent,
                ct);
            return Results.Ok(new
            {
                summary.NewlyOverdueInvoices,
                summary.WarningsSentToday,
                suspendedSubscriptions = summary.AutoBlockedSubscriptions,
                suspendedStores = summary.AutoBlockedStores,
                summary.TrialExpiredBlocked,
                summary.IssuedRecurringInvoices,
                summary.AutoChargesGenerated,
                summary.AutoCardPaymentsSettled,
                onlyDelinquent
            });
        });

        master.MapGet("/segments", async (
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            HttpContext http,
            CancellationToken ct,
            int? page = null,
            int? pageSize = null,
            string? search = null) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null)
                return err;

            var all = await MasterSegmentCatalogStore.GetEffectiveSegmentsAsync(settingRepo, ct);
            if (!page.HasValue)
                return Results.Ok(all);

            var filtered = string.IsNullOrWhiteSpace(search)
                ? all
                : all.Where(s =>
                    s.DisplayName.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    s.Code.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            var safePage = Math.Max(1, page.Value);
            var safeSize = Math.Clamp(pageSize ?? 10, 1, 100);
            var totalCount = filtered.Count;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)safeSize));
            var items = filtered.Skip((safePage - 1) * safeSize).Take(safeSize).ToList();

            return Results.Ok(new { items, page = safePage, pageSize = safeSize, totalCount, totalPages });
        });

        master.MapGet("/security-audit-logs", async (
            UserScope? scope,
            Guid? tenantId,
            SecurityEventType? eventType,
            string? search,
            ApiSecurityGuard guard,
            ISecurityAuditRepository auditRepo,
            HttpContext http,
            CancellationToken ct,
            int page = 1,
            int pageSize = 20) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            if (!user!.HasPermission(SystemModules.Security, PermissionAction.View) &&
                !user.HasPermission(SystemModules.MasterPanel, PermissionAction.Administer))
            {
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Security.AuditViewForbidden", "Permissão insuficiente para consultar logs de auditoria."));
            }

            var safePage = Math.Max(1, page);
            var safeSize = Math.Clamp(pageSize <= 0 ? 20 : pageSize, 1, 100);
            var (items, total) = await auditRepo.SearchAsync(scope, tenantId, eventType, search, safePage, safeSize, ct);
            var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)safeSize));

            return Results.Ok(new
            {
                items = items.Select(a => new
                {
                    a.Id,
                    eventType = a.EventType.ToString(),
                    scope = a.Scope?.ToString(),
                    a.TenantId,
                    a.ActorUserId,
                    a.TargetUserId,
                    a.Email,
                    a.IpAddress,
                    a.Succeeded,
                    a.ActionDescription,
                    a.OccurredAtUtc
                }),
                page = safePage,
                pageSize = safeSize,
                totalCount = total,
                totalPages
            });
        });

        master.MapPost("/segments", async (
            UpsertSegmentReq req,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            MasterOperationsAndDashboardService ops,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Tenants, PermissionAction.Create, ct);
            if (err is not null)
                return err;

            return await MasterSegmentCatalogStore.UpsertSegmentAsync(user!, req, settingRepo, ops, createOnly: true, ct);
        });

        master.MapPut("/segments/{code}", async (
            string code,
            UpsertSegmentReq req,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            MasterOperationsAndDashboardService ops,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Tenants, PermissionAction.Edit, ct);
            if (err is not null)
                return err;

            return await MasterSegmentCatalogStore.UpsertSegmentAsync(user!, req with { Code = code }, settingRepo, ops, createOnly: false, ct);
        });

        master.MapDelete("/segments/{code}", async (
            string code,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            MasterOperationsAndDashboardService ops,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Tenants, PermissionAction.Delete, ct);
            if (err is not null)
                return err;

            return await MasterSegmentCatalogStore.DeleteSegmentAsync(user!, code, settingRepo, ops, ct);
        });

        master.MapPost("/establishments/{tenantId:guid}/admin-user", async (
            Guid tenantId,
            CreateStoreUserReq req,
            ApiSecurityGuard guard,
            UserAuthorizationService userAuth,
            ITenantRepository tenantRepo,
            IMasterCustomerRepository customerRepo,
            PitakoEmailService emailSvc,
            ITenantContextSetter setter,
            HttpContext http,
            CancellationToken ct) =>
        {
            return await CreateEstablishmentUserFromMasterAsync(tenantId, req, guard, userAuth, tenantRepo, customerRepo, emailSvc, setter, http, ct);
        });

        master.MapGet("/establishments/{tenantId:guid}/users", async (
            Guid tenantId,
            ApiSecurityGuard guard,
            IUserRepository userRepo,
            ITenantContextSetter setter,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null)
                return err;

            if (!user!.HasPermission(SystemModules.MasterPanel, PermissionAction.View) &&
                !user.HasPermission(SystemModules.Security, PermissionAction.View))
            {
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Security.ViewForbidden", "Permissão insuficiente para consultar usuários da loja."));
            }

            setter.Clear();
            setter.SetTenant(tenantId, TenantResolutionSource.BackgroundJob);
            try
            {
                var list = await userRepo.ListByTenantAsync(tenantId, ct);
                return Results.Ok(list.Select(SerializeUserDto));
            }
            finally
            {
                setter.Clear();
                setter.SetMasterScope();
            }
        });

        master.MapPost("/establishments/{tenantId:guid}/users", async (
            Guid tenantId,
            CreateStoreUserReq req,
            ApiSecurityGuard guard,
            UserAuthorizationService userAuth,
            ITenantRepository tenantRepo,
            IMasterCustomerRepository customerRepo,
            PitakoEmailService emailSvc,
            ITenantContextSetter setter,
            HttpContext http,
            CancellationToken ct) =>
        {
            return await CreateEstablishmentUserFromMasterAsync(tenantId, req, guard, userAuth, tenantRepo, customerRepo, emailSvc, setter, http, ct);
        });

        master.MapPut("/establishments/{tenantId:guid}/users/{userId:guid}/permissions", async (
            Guid tenantId,
            Guid userId,
            UpdateUserPermissionsReq req,
            ApiSecurityGuard guard,
            UserAuthorizationService userAuth,
            IUserRepository userRepo,
            ITenantContextSetter setter,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null)
                return err;

            setter.Clear();
            setter.SetTenant(tenantId, TenantResolutionSource.BackgroundJob);
            try
            {
                var target = await userRepo.FindByIdAsync(userId, ct);
                if (target is null || target.Scope != UserScope.Establishment || target.TenantId != tenantId)
                    return ApiSecurityGuard.ProblemFromError(Error.NotFound("User.NotFound", "Usuário da loja não encontrado."));

                var grants = BuildEstablishmentPermissionGrants(req.AllowedModules);
                var permRes = await userAuth.UpdateEstablishmentUserPermissionsAsync(user!, userId, grants, http.Connection.RemoteIpAddress?.ToString(), ct);
                if (permRes.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(permRes.Error);

                if (req.IsActive.HasValue)
                {
                    var activeRes = await userAuth.SetEstablishmentUserActiveStateAsync(user!, userId, req.IsActive.Value, http.Connection.RemoteIpAddress?.ToString(), ct);
                    if (activeRes.IsFailure)
                        return ApiSecurityGuard.ProblemFromError(activeRes.Error);
                }

                var updated = await userRepo.FindByIdAsync(userId, ct);
                return Results.Ok(SerializeUserDto(updated!));
            }
            finally
            {
                setter.Clear();
                setter.SetMasterScope();
            }
        });

        master.MapDelete("/establishments/{tenantId:guid}/users/{userId:guid}", async (
            Guid tenantId,
            Guid userId,
            ApiSecurityGuard guard,
            UserAuthorizationService userAuth,
            IUserRepository userRepo,
            Pitako.Modules.DeliveryLogistics.Application.Abstractions.IDeliveryCourierRepository courierRepo,
            ITenantContextSetter setter,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null)
                return err;

            setter.Clear();
            setter.SetTenant(tenantId, TenantResolutionSource.BackgroundJob);
            try
            {
                var target = await userRepo.FindByIdAsync(userId, ct);
                if (target is null || target.Scope != UserScope.Establishment || target.TenantId != tenantId)
                    return ApiSecurityGuard.ProblemFromError(Error.NotFound("User.NotFound", "Usuário da loja não encontrado."));

                var res = await userAuth.DeleteEstablishmentUserAsync(user!, userId, http.Connection.RemoteIpAddress?.ToString(), ct);
                if (res.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(res.Error);

                await UnlinkCouriersForUserAsync(courierRepo, userId, ct);

                return Results.Ok(new { deleted = true, userId });
            }
            finally
            {
                setter.Clear();
                setter.SetMasterScope();
            }
        });

        master.MapGet("/saas-users", async (
            ApiSecurityGuard guard,
            IUserRepository userRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null)
                return err;

            if (!user!.HasPermission(SystemModules.MasterPanel, PermissionAction.View) &&
                !user.HasPermission(SystemModules.Security, PermissionAction.View))
            {
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Security.MasterViewForbidden", "Permissão insuficiente para listar usuários SaaS."));
            }

            var list = await userRepo.ListSaasUsersAsync(ct);
            return Results.Ok(list.Select(SerializeUserDto));
        });

        master.MapPost("/saas-users", async (
            CreateSaasUserReq req,
            ApiSecurityGuard guard,
            UserAuthorizationService userAuth,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null)
                return err;

            var customGrants = req.AllowedModules is not null
                ? BuildSaasPermissionGrants(req.AllowedModules, req.Role == SaasRole.MasterAdministrator, user)
                : null;

            var res = await userAuth.CreateSaasUserAsync(
                user,
                req.FullName,
                req.Email,
                req.Password,
                req.Role,
                http.Connection.RemoteIpAddress?.ToString(),
                ct,
                customGrants);

            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            return Results.Created($"/api/v1/master/saas-users/{res.Value.Id}", SerializeUserDto(res.Value));
        });

        master.MapPut("/saas-users/{userId:guid}/permissions", async (
            Guid userId,
            UpdateUserPermissionsReq req,
            ApiSecurityGuard guard,
            UserAuthorizationService userAuth,
            IUserRepository userRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null)
                return err;

            var target = await userRepo.FindByIdAsync(userId, ct);
            if (target is null || target.Scope != UserScope.Saas)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("User.NotFound", "Usuário SaaS não encontrado."));

            var grants = BuildSaasPermissionGrants(req.AllowedModules, target.SaasRole == SaasRole.MasterAdministrator, user);
            var res = await userAuth.UpdateSaasUserPermissionsAsync(
                user!,
                userId,
                grants,
                req.IsActive,
                http.Connection.RemoteIpAddress?.ToString(),
                ct);

            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            var updated = await userRepo.FindByIdAsync(userId, ct);
            return Results.Ok(SerializeUserDto(updated!));
        });

        master.MapPost("/establishments/{tenantId:guid}/users/{userId:guid}/reset-password", async (
            Guid tenantId,
            Guid userId,
            AdminResetPasswordReq req,
            ApiSecurityGuard guard,
            UserAuthorizationService userAuth,
            IUserRepository userRepo,
            ITenantContextSetter setter,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Security, PermissionAction.Edit, ct);
            if (err is not null) return err;

            setter.Clear();
            setter.SetTenant(tenantId, TenantResolutionSource.BackgroundJob);
            try
            {
                var target = await userRepo.FindByIdAsync(userId, ct);
                if (target is null || target.Scope != UserScope.Establishment || target.TenantId != tenantId)
                    return ApiSecurityGuard.ProblemFromError(Error.NotFound("User.NotFound", "Usuário da loja não encontrado."));

                var res = await userAuth.AdminResetUserPasswordAsync(user!, userId, req.NewPassword, http.Connection.RemoteIpAddress?.ToString(), ct);
                return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Ok(new { success = true });
            }
            finally
            {
                setter.Clear();
                setter.SetMasterScope();
            }
        });

        master.MapPost("/saas-users/{userId:guid}/reset-password", async (
            Guid userId,
            AdminResetPasswordReq req,
            ApiSecurityGuard guard,
            UserAuthorizationService userAuth,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Security, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var res = await userAuth.AdminResetUserPasswordAsync(user!, userId, req.NewPassword, http.Connection.RemoteIpAddress?.ToString(), ct);
            return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Ok(new { success = true });
        });
    }

    private static (DateTimeOffset? DueDateUtc, int DaysUntilDue, bool IsTrial, bool IsDelinquent) EvaluateSubscriptionWindow(
        Subscription? latestSub,
        CommercialPlan? plan,
        DateTimeOffset utcNow)
    {
        var openInvoice = latestSub?.Invoices
            .Where(i => i.Status is InvoiceStatus.Overdue or InvoiceStatus.Pending)
            .OrderBy(i => i.DueDateUtc)
            .FirstOrDefault();
        var dueDateUtc = latestSub is null
            ? (DateTimeOffset?)null
            : latestSub.Status == SubscriptionStatus.Trialing
                ? (latestSub.TrialEndsAtUtc ?? latestSub.CurrentPeriodEndUtc)
                : (openInvoice?.DueDateUtc ?? latestSub.CurrentPeriodEndUtc);
        var daysUntilDue = dueDateUtc.HasValue ? (int)Math.Ceiling((dueDateUtc.Value - utcNow).TotalDays) : 0;
        var isTrial = latestSub?.Status == SubscriptionStatus.Trialing ||
            (plan is not null && plan.Code.Contains("free-teste", StringComparison.OrdinalIgnoreCase));
        var isDelinquent = latestSub is not null &&
            (latestSub.Status is SubscriptionStatus.PastDue or SubscriptionStatus.Suspended ||
             (dueDateUtc.HasValue && dueDateUtc.Value <= utcNow && latestSub.Status != SubscriptionStatus.Cancelled));

        return (dueDateUtc, daysUntilDue, isTrial, isDelinquent);
    }

    private static bool MatchesDelinquencyFilter(
        Subscription sub,
        CommercialPlan? plan,
        string cleanDelinq,
        DateTimeOffset utcNow)
    {
        var (_, daysUntilDue, isTrial, isDelinquent) = EvaluateSubscriptionWindow(sub, plan, utcNow);
        return cleanDelinq switch
        {
            "delinquent" => isDelinquent,
            "suspended" => sub.Status == SubscriptionStatus.Suspended,
            "trial" => isTrial,
            "expiring" => !isDelinquent && daysUntilDue <= 7,
            "ok" => !isDelinquent && !isTrial && daysUntilDue > 7,
            _ => true
        };
    }

    private static object BuildCustomerSummaryDto(
        MasterCustomerAccount c,
        IReadOnlyDictionary<Guid, Subscription> latestSubByCustomer,
        IReadOnlyDictionary<Guid, CommercialPlan> plans,
        DateTimeOffset utcNow)
    {
        latestSubByCustomer.TryGetValue(c.Id, out var latestSub);
        var plan = latestSub is not null && plans.TryGetValue(latestSub.PlanId, out var pl) ? pl : null;
        var (dueDateUtc, daysUntilDue, isTrial, isDelinquent) = EvaluateSubscriptionWindow(latestSub, plan, utcNow);

        return new
        {
            c.Id,
            customerName = c.Name,
            document = c.DocumentNumber,
            c.BillingEmail,
            c.Phone,
            status = c.Status.ToString(),
            planId = plan?.Id,
            planName = plan?.Name ?? "—",
            billingCycle = plan?.BillingCycle.ToString() ?? "Monthly",
            subscriptionId = latestSub?.Id,
            subscriptionStatus = latestSub?.Status.ToString() ?? "None",
            dueDateUtc,
            trialEndsAtUtc = latestSub?.TrialEndsAtUtc,
            daysUntilDue,
            isTrial,
            isDelinquent,
            suspensionReason = latestSub?.SuspensionReason,
            billingPaymentMode = latestSub?.BillingPaymentMode ?? "PixOrBoleto",
            recurringCardLast4 = latestSub?.RecurringCardLast4,
            recurringCardBrand = latestSub?.RecurringCardBrand,
            gatewayCustomerId = latestSub?.GatewayCustomerId
        };
    }

    private static object BuildEstablishmentSummaryDto(
        Tenant t,
        IReadOnlySet<Guid> customAiTenants,
        IReadOnlyDictionary<Guid, StoreVisualSummary> visuals,
        IReadOnlyDictionary<Guid, MasterCustomerAccount> customerMap)
    {
        visuals.TryGetValue(t.Id, out var vis);
        var logoUrl = !string.IsNullOrWhiteSpace(vis?.PublishedLogoUrl)
            ? vis!.PublishedLogoUrl
            : vis?.DraftLogoUrl;
        var customerName = t.CustomerAccountId.HasValue && customerMap.TryGetValue(t.CustomerAccountId.Value, out var owner)
            ? owner.Name
            : null;

        return new
        {
            t.Id,
            t.CustomerAccountId,
            customerName,
            t.TradeName,
            t.LegalName,
            t.Slug,
            t.SegmentCode,
            cnpj = t.Cnpj.Formatted,
            cnpjDigits = t.Cnpj.Digits,
            status = t.Status.ToString(),
            hasCustomAiKey = customAiTenants.Contains(t.Id),
            logoUrl,
            primaryColorHex = vis?.PrimaryColorHex ?? "#E11D48"
        };
    }

    private static async Task<IResult> CreateEstablishmentUserFromMasterAsync(
        Guid tenantId,
        CreateStoreUserReq req,
        ApiSecurityGuard guard,
        UserAuthorizationService userAuth,
        ITenantRepository tenantRepo,
        IMasterCustomerRepository customerRepo,
        PitakoEmailService emailSvc,
        ITenantContextSetter setter,
        HttpContext http,
        CancellationToken ct)
    {
        var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
        if (err is not null)
            return err;

        setter.Clear();
        setter.SetTenant(tenantId, TenantResolutionSource.BackgroundJob);
        try
        {
            var customGrants = req.AllowedModules is not null
                ? BuildEstablishmentPermissionGrants(req.AllowedModules)
                : null;

            var res = await userAuth.CreateEstablishmentUserAsync(
                user!,
                tenantId,
                req.FullName,
                req.Email,
                req.Password,
                req.Role,
                http.Connection.RemoteIpAddress?.ToString(),
                ct,
                customGrants);

            if (res.IsSuccess)
            {
                var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
                var smtpCfg = await emailSvc.GetSettingsAsync(ct);
                var webBase = emailSvc.ResolveWebBaseUrl(smtpCfg, http.Request);
                var slug = tenant?.Slug ?? "";
                var storeName = tenant?.TradeName ?? "Sua Loja";
                var adminUrl = $"{webBase}/login?loja={slug}";
                var menuUrl = $"{webBase}/loja/{slug}";
                var portalUrl = $"{webBase}/portal/{slug}";
                var msgBody =
                    $"Olá {req.FullName}!\n\n" +
                    $"Seja bem-vindo(a)! Seu acesso ({req.Role}) ao painel e cardápio digital da loja {storeName} já está pronto.\n\n" +
                    $"Link de Acesso ao Painel Adm: {adminUrl}\n" +
                    $"Portal da Loja: {portalUrl}\n" +
                    $"Cardápio Digital dos Clientes: {menuUrl}\n\n" +
                    $"Dados para entrar:\n" +
                    $"- Slug da Loja: {slug}\n" +
                    $"- E-mail: {req.Email}\n" +
                    $"- Para sua segurança, a senha inicial foi entregue diretamente pelo administrador.\n\n" +
                    $"Caso precise definir ou redefinir sua senha, clique em \"Esqueci minha senha\" no Portal da Loja ({portalUrl}) informando o e-mail {req.Email}.";

                await emailSvc.SendAsync(
                    req.Email,
                    $"Acesso liberado ao Painel Adm — {storeName}",
                    msgBody,
                    kind: "StoreOnboarding",
                    ct: ct);

                if (tenant?.CustomerAccountId.HasValue == true)
                {
                    var cust = await customerRepo.FindByIdAsync(tenant.CustomerAccountId.Value, ct);
                    if (cust is not null && !string.Equals(cust.BillingEmail, req.Email, StringComparison.OrdinalIgnoreCase))
                    {
                        await emailSvc.SendAsync(
                            cust.BillingEmail,
                            $"Acesso liberado ao Painel Adm — {storeName}",
                            msgBody,
                            kind: "StoreOnboardingCopy",
                            ct: ct);
                    }
                }

                return Results.Created($"/api/v1/master/establishments/{tenantId}/users/{res.Value.Id}", SerializeUserDto(res.Value));
            }

            return ApiSecurityGuard.ProblemFromError(res.Error);
        }
        finally
        {
            setter.Clear();
            setter.SetMasterScope();
        }
    }

    private static async Task UnlinkCouriersForUserAsync(
        Pitako.Modules.DeliveryLogistics.Application.Abstractions.IDeliveryCourierRepository courierRepo,
        Guid userId,
        CancellationToken ct)
    {
        var allCouriers = await courierRepo.ListAllAsync(ct);
        var linkedIds = allCouriers.Where(c => c.LinkedUserId == userId).Select(c => c.Id).ToList();
        if (linkedIds.Count == 0)
            return;

        foreach (var courierId in linkedIds)
        {
            var tracked = await courierRepo.FindByIdAsync(courierId, ct);
            tracked?.UnlinkUser();
        }
        await courierRepo.SaveChangesAsync(ct);
    }

    private static void MapStoreAndPublicEndpoints(RouteGroupBuilder v1)
    {
        var store = v1.MapGroup("/store");

        store.MapPost("/establishments", async (
            CreateEstablishmentCommand req,
            ApiSecurityGuard guard,
            TenantProvisioningService provSvc,
            IServiceScopeFactory scopeFactory,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Tenants, PermissionAction.Create, ct);
            if (err is not null)
                return err;

            await StoreCreateGate.WaitAsync(ct);
            try
            {
                var res = await provSvc.CreateEstablishmentAsync(user!, req, ct);
                if (res.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(res.Error);

                using (var provScope = scopeFactory.CreateScope())
                {
                    var starter = provScope.ServiceProvider.GetRequiredService<StoreStarterProvisioner>();
                    await starter.ProvisionCompleteNewStoreAsync(res.Value.Tenant, ct);
                }

                return Results.Json(res.Value, statusCode: StatusCodes.Status201Created);
            }
            finally
            {
                StoreCreateGate.Release();
            }
        });

        store.MapGet("/branding", async (
            ApiSecurityGuard guard,
            StoreBrandingService brandingSvc,
            ITenantRepository tenantRepo,
            IGlobalSettingRepository settingRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, requiredModuleCode: null, ct: ct);
            if (err is not null)
                return err;

            var tenant = await tenantRepo.FindByIdAsync(user!.TenantId!.Value, ct);
            var preview = await brandingSvc.GetDraftPreviewAsync(user, user.TenantId.Value, ct);
            if (preview.IsFailure)
                return ApiSecurityGuard.ProblemFromError(preview.Error);

            var statusSetting = await settingRepo.FindByKeyAsync($"store_status_mode:{user.TenantId.Value:N}", ct);
            var storeStatusMode = !preview.Value.IsTemporarilyPaused
                ? "open"
                : statusSetting?.Value is "closed" or "paused"
                    ? statusSetting.Value
                    : (preview.Value.PauseReason?.Contains("fechad", StringComparison.OrdinalIgnoreCase) == true
                        ? "closed"
                        : "paused");

            return Results.Ok(new
            {
                tenantId = tenant?.Id,
                tenant?.LegalName,
                tenant?.TradeName,
                tenant?.Slug,
                tenant?.SegmentCode,
                tenant?.Address,
                tenant?.ContactPhone,
                tenant?.ContactEmail,
                cnpj = tenant?.Cnpj.Formatted,
                storeStatusMode,
                draft = preview.Value
            });
        });

        store.MapPut("/branding/draft", async (
            UpdateStoreBrandingDraftCommand req,
            ApiSecurityGuard guard,
            StoreBrandingService brandingSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Tenants, ct);
            if (err is not null)
                return err;

            return ToHttp(await brandingSvc.UpdateDraftAsync(user!, user!.TenantId!.Value, req, ct));
        });

        store.MapPost("/branding/publish", async (
            ApiSecurityGuard guard,
            StoreBrandingService brandingSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Tenants, ct);
            if (err is not null)
                return err;

            return ToHttp(await brandingSvc.PublishBrandingAsync(user!, user!.TenantId!.Value, ct));
        });

        store.MapGet("/segments", async (IGlobalSettingRepository settingRepo, CancellationToken ct) =>
            Results.Ok(await MasterSegmentCatalogStore.GetEffectiveSegmentsAsync(settingRepo, ct)));

        store.MapGet("/special-permissions", async (
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Security, ct);
            if (err is not null)
                return err;

            var profiles = await StoreSpecialPermissionsHelper.ListProfilesAsync(settingRepo, user!.TenantId!.Value, ct);
            return Results.Ok(profiles);
        });

        store.MapPost("/special-permissions", async (
            SaveSpecialPermissionProfileReq req,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Security, PermissionAction.Create, ct);
            if (err is not null)
                return err;

            if (string.IsNullOrWhiteSpace(req.Name))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("SpecialPermission.NameRequired", "Informe o nome do perfil de permissão especial."));

            var saved = await StoreSpecialPermissionsHelper.UpsertProfileAsync(settingRepo, user!.TenantId!.Value, req, ct);
            return Results.Ok(saved);
        });

        store.MapDelete("/special-permissions/{profileId}", async (
            string profileId,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Security, PermissionAction.Delete, ct);
            if (err is not null)
                return err;

            await StoreSpecialPermissionsHelper.DeleteProfileAsync(settingRepo, user!.TenantId!.Value, profileId, ct);
            return Results.Ok(new { deleted = true, profileId });
        });

        store.MapGet("/users", async (
            ApiSecurityGuard guard,
            IUserRepository userRepo,
            IGlobalSettingRepository settingRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Security, ct);
            if (err is not null)
                return err;

            var list = await userRepo.ListByTenantAsync(user!.TenantId!.Value, ct);
            var featureMap = await StoreSpecialPermissionsHelper.LoadUserFeaturesMapAsync(settingRepo, user.TenantId.Value, ct);
            return Results.Ok(list.Select(u => SerializeUserDto(u, StoreSpecialPermissionsHelper.ResolveUserFeatures(u, null, featureMap))));
        });

        store.MapPost("/users", async (
            CreateStoreUserReq req,
            ApiSecurityGuard guard,
            UserAuthorizationService userAuth,
            Pitako.Modules.DeliveryLogistics.Application.Abstractions.IDeliveryCourierRepository courierRepo,
            IGlobalSettingRepository settingRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Security, PermissionAction.Create, ct);
            if (err is not null)
                return err;

            var mergedModules = req.AllowedModules is not null || req.AllowedFeatures is not null
                ? StoreSpecialPermissionsHelper.MergeImpliedModules(req.AllowedModules, req.AllowedFeatures)
                : null;

            var customGrants = mergedModules is not null
                ? BuildEstablishmentPermissionGrants(mergedModules, user!)
                : null;

            var res = await userAuth.CreateEstablishmentUserAsync(
                user!,
                user!.TenantId!.Value,
                req.FullName,
                req.Email,
                req.Password,
                req.Role,
                http.Connection.RemoteIpAddress?.ToString(),
                ct,
                customGrants);

            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            string[]? savedFeatures = null;
            if (req.AllowedFeatures is not null && res.Value.EstablishmentRole != EstablishmentRole.Administrator)
            {
                savedFeatures = await StoreSpecialPermissionsHelper.SaveUserFeaturesAsync(settingRepo, user.TenantId.Value, res.Value.Id, req.AllowedFeatures, ct);
            }

            if (res.Value.EstablishmentRole == EstablishmentRole.Courier)
                await PitakoDeliveryFleetEndpoints.ResolveCourierForUserAsync(res.Value, courierRepo, ct, autoCreateIfMissing: false);

            var featureMap = savedFeatures is null
                ? await StoreSpecialPermissionsHelper.LoadUserFeaturesMapAsync(settingRepo, user.TenantId.Value, ct)
                : null;
            var effectiveFeatures = savedFeatures ?? StoreSpecialPermissionsHelper.ResolveUserFeatures(res.Value, null, featureMap!);
            return Results.Created($"/api/v1/store/users/{res.Value.Id}", SerializeUserDto(res.Value, effectiveFeatures));
        });

        store.MapPut("/users/{userId:guid}/permissions", async (
            Guid userId,
            UpdateUserPermissionsReq req,
            ApiSecurityGuard guard,
            UserAuthorizationService userAuth,
            IUserRepository userRepo,
            IGlobalSettingRepository settingRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Security, PermissionAction.Edit, ct);
            if (err is not null)
                return err;

            var mergedModules = StoreSpecialPermissionsHelper.MergeImpliedModules(req.AllowedModules, req.AllowedFeatures);
            var grants = BuildEstablishmentPermissionGrants(mergedModules, user!);
            var permRes = await userAuth.UpdateEstablishmentUserPermissionsAsync(
                user!,
                userId,
                grants,
                http.Connection.RemoteIpAddress?.ToString(),
                ct);
            if (permRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(permRes.Error);

            if (req.IsActive.HasValue)
            {
                var activeRes = await userAuth.SetEstablishmentUserActiveStateAsync(
                    user!,
                    userId,
                    req.IsActive.Value,
                    http.Connection.RemoteIpAddress?.ToString(),
                    ct);
                if (activeRes.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(activeRes.Error);
            }

            var updated = await userRepo.FindByIdAsync(userId, ct);
            string[]? savedFeatures = null;
            if (req.AllowedFeatures is not null && updated is not null)
            {
                if (updated.EstablishmentRole == EstablishmentRole.Administrator)
                    await StoreSpecialPermissionsHelper.RemoveUserFeaturesOverrideAsync(settingRepo, user!.TenantId!.Value, userId, ct);
                else
                    savedFeatures = await StoreSpecialPermissionsHelper.SaveUserFeaturesAsync(settingRepo, user!.TenantId!.Value, userId, req.AllowedFeatures, ct);
            }

            var featureMap = savedFeatures is null
                ? await StoreSpecialPermissionsHelper.LoadUserFeaturesMapAsync(settingRepo, user!.TenantId!.Value, ct)
                : null;
            var effectiveFeatures = savedFeatures ?? StoreSpecialPermissionsHelper.ResolveUserFeatures(updated!, null, featureMap!);
            return Results.Ok(SerializeUserDto(updated!, effectiveFeatures));
        });

        store.MapPost("/users/{userId:guid}/reset-password", async (
            Guid userId,
            AdminResetPasswordReq req,
            ApiSecurityGuard guard,
            UserAuthorizationService userAuth,
            PitakoEmailService emailSvc,
            IUserRepository userRepo,
            ITenantRepository tenantRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Security, PermissionAction.Edit, ct);
            if (err is not null)
                return err;

            var res = await userAuth.AdminResetUserPasswordAsync(
                user!,
                userId,
                req.NewPassword,
                http.Connection.RemoteIpAddress?.ToString(),
                ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            var target = await userRepo.FindByIdAsync(userId, ct);
            if (target is not null && !string.IsNullOrWhiteSpace(target.Email))
            {
                var tenant = user!.TenantId.HasValue ? await tenantRepo.FindByIdAsync(user.TenantId.Value, ct) : null;
                await emailSvc.SendAsync(
                    target.Email,
                    $"Sua senha foi redefinida — {tenant?.TradeName ?? "Portal da Loja"}",
                    $"Olá {target.FullName}!\n\nO administrador da loja {tenant?.TradeName ?? ""} redefiniu sua senha de acesso (por segurança, a nova senha é informada apenas pelo administrador).\n\nAcesse o portal da loja ({tenant?.Slug}) e, se desejar, utilize 'Esqueci minha senha' a qualquer momento.",
                    kind: "AdminEmployeePasswordReset",
                    ct: ct);
            }

            return Results.Ok(new { success = true });
        });

        store.MapDelete("/users/{userId:guid}", async (
            Guid userId,
            ApiSecurityGuard guard,
            UserAuthorizationService userAuth,
            Pitako.Modules.DeliveryLogistics.Application.Abstractions.IDeliveryCourierRepository courierRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Security, PermissionAction.Delete, ct);
            if (err is not null)
                return err;

            var res = await userAuth.DeleteEstablishmentUserAsync(
                user!,
                userId,
                http.Connection.RemoteIpAddress?.ToString(),
                ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            await UnlinkCouriersForUserAsync(courierRepo, userId, ct);

            return Results.Ok(new { deleted = true, userId });
        });

        store.MapPost("/test-mode/token", async (
            ApiSecurityGuard guard,
            IWhatsAppSecretProtector protector,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, ct: ct);
            if (err is not null)
                return err;

            if (user!.EstablishmentRole != EstablishmentRole.Administrator || !user.TenantId.HasValue)
            {
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden(
                    "TestOrder.AdminOnly",
                    "Somente usuários com perfil Administrador da loja podem gerar pedidos em Modo Teste."));
            }

            var token = PitakoTestModeHelper.Issue(protector, user.TenantId.Value, user.Id, clock.UtcNow);
            return Results.Ok(new
            {
                testModeToken = token,
                expiresInHours = 6
            });
        });

        var pub = v1.MapGroup("/public/store/{slug}").RequireRateLimiting("public-interactive");

        pub.MapGet("/", async (
            string slug,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            StoreBrandingService brandingSvc,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Suspended", "Esta loja encontra-se suspensa e não pode receber novos pedidos."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            return ToHttp(await brandingSvc.GetPublicStorefrontBySlugAsync(slug, ct));
        });

        pub.MapGet("/menu", async (
            string slug,
            ITenantRepository tenantRepo,
            IStoreVisualIdentityRepository identityRepo,
            ITenantContextSetter setter,
            ICategoryRepository categoryRepo,
            IProductRepository productRepo,
            IModifierGroupRepository modifierGroupRepo,
            IComboRepository comboRepo,
            IPromotionRepository promotionRepo,
            IOrderRepository orderRepo,
            IDeliveryPolicyRepository deliveryPolicyRepo,
            ITechnicalSheetRepository sheetRepo,
            AcaiBuilderManagementService acaiSvc,
            IClock clock,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Suspended", "Esta loja encontra-se suspensa e não pode receber novos pedidos."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Suspended", "Esta loja encontra-se temporariamente suspensa pela administração."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var identity = await identityRepo.FindByTenantIdForPublicViewAsync(tenant.Id, ct);
            var categories = await categoryRepo.ListOrderedAsync(ct);
            var products = await productRepo.ListAllOrderedAsync(ct);
            var modifierGroups = await modifierGroupRepo.ListAllAsync(ct);
            var combos = await comboRepo.ListAllOrderedAsync(ct);
            var promotions = await promotionRepo.ListActiveCandidatesAsync(ct);
            var salesCounts = await orderRepo.GetProductSalesCountsAsync(ct);
            var deliveryPolicy = await deliveryPolicyRepo.FindEffectivePolicyAsync(null, ct);
            var sheets = await sheetRepo.ListAllAsync(ct);
            var sheetByProduct = sheets
                .Where(s => s.IsActive && s.ProductId.HasValue)
                .GroupBy(s => s.ProductId!.Value)
                .ToDictionary(g => g.Key, g => g.First());
            var acai = await acaiSvc.GetMenuCatalogAsync(includePaused: false, ct);

            var utcNow = clock.UtcNow;
            var activePromos = promotions.Where(pr => pr.IsActiveAt(utcNow)).ToList();
            var opHoursJson = identity?.PublishedOperatingHoursJson ?? identity?.DraftOperatingHoursJson;
            var operatingStatus = StoreOperatingHoursHelper.Evaluate(opHoursJson, identity?.IsTemporarilyPaused ?? false, identity?.PauseReason, utcNow);

            var categoryMap = categories.ToDictionary(c => c.Id);
            var productMap = products.ToDictionary(p => p.Id);
            var activeProducts = products.Where(p => p.Status == CatalogItemStatus.Active).ToList();

            var productDtos = activeProducts.Select(p =>
            {
                var directEffective = p.GetDirectEffectiveBasePrice().Amount;
                decimal bestPrice = directEffective;
                string? appliedPromoName = directEffective < p.BasePrice.Amount ? "Oferta do item" : null;
                foreach (var promo in activePromos)
                {
                    if (!promo.AppliesTo(p)) continue;
                    var discounted = promo.CalculatePromotionalPrice(p.BasePrice).Amount;
                    if (discounted < bestPrice)
                    {
                        bestPrice = discounted;
                        appliedPromoName = promo.Name;
                    }
                }
                var primaryImg = p.Images.FirstOrDefault(i => i.IsPrimary)?.ImageUrl ?? p.Images.OrderBy(i => i.DisplayOrder).FirstOrDefault()?.ImageUrl;
                var salesCount = salesCounts.GetValueOrDefault(p.Id, 0);
                var prodSched = p.IsScheduledAvailableAt(utcNow);
                var catSched = !categoryMap.TryGetValue(p.CategoryId, out var catEntity) || catEntity.IsAvailableAt(utcNow);
                var isInStock = !p.TrackInventory || p.StockQuantity > 0;
                var discountPct = p.BasePrice.Amount > 0m && bestPrice < p.BasePrice.Amount
                    ? (int)Math.Round((p.BasePrice.Amount - bestPrice) / p.BasePrice.Amount * 100m, MidpointRounding.AwayFromZero)
                    : 0;
                var productSheet = sheetByProduct.TryGetValue(p.Id, out var matchedSheet) ? matchedSheet : null;
                var ingredients = productSheet is not null
                    ? productSheet.Ingredients
                        .Select(i => i.SupplyItemNameSnapshot)
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray()
                    : Array.Empty<string>();
                var yieldLabel = productSheet is not null && productSheet.YieldQuantity > 0m && !string.IsNullOrWhiteSpace(productSheet.YieldUnitCode)
                    ? $"{productSheet.YieldQuantity:0.##} {productSheet.YieldUnitCode}"
                    : null;

                return new
                {
                    p.Id,
                    p.CategoryId,
                    p.Name,
                    p.Description,
                    p.Sku,
                    price = p.BasePrice.Amount,
                    promotionalPrice = p.PromotionalPrice?.Amount,
                    effectivePrice = bestPrice,
                    discountAmount = decimal.Round(p.BasePrice.Amount - bestPrice, 2),
                    discountPercent = discountPct,
                    appliedPromotionName = appliedPromoName,
                    saleMode = p.SaleMode.ToString(),
                    pricingStrategy = p.PricingStrategy.ToString(),
                    pricingStrategyCode = (int)p.PricingStrategy,
                    p.IsFeatured,
                    p.IsNew,
                    p.IsRecommended,
                    p.AllowsNotes,
                    p.PreparationMinutes,
                    ingredients,
                    yieldLabel,
                    p.TrackInventory,
                    p.StockQuantity,
                    p.AutoPauseOnZeroStock,
                    isInStock,
                    isScheduledAvailable = prodSched && catSched,
                    p.ServesPeopleCount,
                    dietaryTags = string.IsNullOrWhiteSpace(p.DietaryTagsCsv) ? Array.Empty<string>() : p.DietaryTagsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    tags = string.IsNullOrWhiteSpace(p.TagsCsv) ? Array.Empty<string>() : p.TagsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    p.CustomTemplateKey,
                    p.DisplayOrder,
                    salesCount,
                    primaryImageUrl = primaryImg,
                    images = p.Images.OrderBy(i => i.DisplayOrder).Select(i => new { i.Id, i.ImageUrl, i.DisplayOrder, i.IsPrimary }),
                    variations = p.Variations.Where(v => v.IsActive).OrderBy(v => v.DisplayOrder).Select(v => new
                    {
                        v.Id,
                        variationName = v.Name,
                        v.Description,
                        price = v.Price.Amount,
                        v.MeasureAmount,
                        v.MeasureUnit,
                        v.MaxFlavors,
                        v.Sku,
                        v.DisplayOrder,
                        v.TrackInventory,
                        v.StockQuantity,
                        isInStock = !v.TrackInventory || v.StockQuantity > 0
                    }),
                    modifierGroupIds = p.ModifierLinks.OrderBy(l => l.DisplayOrder).Select(l => l.ModifierGroupId),
                    variationRules = p.VariationRules.Select(r => new
                    {
                        r.Id,
                        variationId = r.ProductVariationId,
                        r.ModifierGroupId,
                        r.MinSelections,
                        r.MaxSelections,
                        r.FreeAllowance,
                        r.IsRequired,
                        r.IsHidden
                    })
                };
            }).ToList();

            var bestSellerIds = productDtos
                .Where(p => p.salesCount > 0 || p.IsFeatured)
                .OrderByDescending(p => p.salesCount)
                .ThenByDescending(p => p.IsFeatured)
                .Take(10)
                .Select(p => p.Id)
                .ToList();

            return Results.Ok(new
            {
                tenantId = tenant.Id,
                storeTradeName = tenant.TradeName,
                segmentCode = tenant.SegmentCode,
                usesPitakoBranding = false,
                operatingStatus,
                categories = categories
                    .Where(c => c.Status == CatalogItemStatus.Active)
                    .Select(c => new
                    {
                        c.Id,
                        c.Name,
                        c.Description,
                        c.ImageUrl,
                        c.DisplayOrder,
                        c.SegmentTemplateCode,
                        c.RuleNotes,
                        templateKind = (int)c.TemplateKind,
                        templateKindName = c.TemplateKind.ToString(),
                        c.AvailabilityScheduleJson,
                        isScheduledAvailable = c.IsAvailableAt(utcNow),
                        status = c.Status.ToString()
                    }),
                products = productDtos,
                bestSellerIds,
                modifierGroups = modifierGroups
                    .Where(g => g.IsActive)
                    .OrderBy(g => g.DisplayOrder)
                    .Select(g => new
                    {
                        g.Id,
                        g.Name,
                        groupType = g.Type.ToString(),
                        selectionKind = (int)g.SelectionKind,
                        selectionKindName = g.SelectionKind.ToString(),
                        g.MinSelections,
                        g.MaxSelections,
                        g.FreeAllowance,
                        g.IsRequired,
                        countingMode = (int)g.CountingMode,
                        g.CategoryTag,
                        g.DisplayOrder,
                        options = g.Options.OrderBy(o => o.DisplayOrder).Select(o => new
                        {
                            o.Id,
                            o.Name,
                            o.Description,
                            additionalPrice = o.AdditionalPrice.Amount,
                            o.MaxQuantity,
                            o.DisplayOrder,
                            o.IsAvailable,
                            o.ReplacesLabel,
                            o.ImageUrl,
                            o.Sku,
                            incompatibleOptionIds = string.IsNullOrWhiteSpace(o.IncompatibleOptionIdsCsv)
                                ? Array.Empty<string>()
                                : o.IncompatibleOptionIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        })
                    }),
                combos = combos.Where(cb => cb.Status == CatalogItemStatus.Active).OrderBy(cb => cb.DisplayOrder).Select(cb => new
                {
                    cb.Id,
                    cb.Name,
                    cb.Description,
                    comboPrice = cb.ComboPrice.Amount,
                    originalPrice = cb.Items.Sum(it => (productMap.TryGetValue(it.ProductId, out var pr) ? pr.BasePrice.Amount : 0m) * it.Quantity),
                    cb.PrimaryImageUrl,
                    cb.IsFeatured,
                    cb.DisplayOrder,
                    items = cb.Items.Select(it => new
                    {
                        it.ProductId,
                        productName = productMap.TryGetValue(it.ProductId, out var pr) ? pr.Name : "Item",
                        it.Quantity,
                        it.VariationId,
                        it.Notes
                    })
                }),
                promotions = activePromos.Select(pr => new
                {
                    pr.Id,
                    pr.Name,
                    discountType = pr.DiscountType.ToString(),
                    pr.DiscountValue,
                    pr.StartsAtUtc,
                    pr.EndsAtUtc,
                    targets = pr.Targets.Select(t => new { targetType = t.TargetType.ToString(), t.TargetId })
                }),
                delivery = deliveryPolicy is null ? null : new
                {
                    deliveryPolicy.IsDeliveryEnabled,
                    deliveryPolicy.AllowPickup,
                    deliveryPolicy.IsTemporarilyPaused,
                    deliveryPolicy.PauseReason,
                    calculationMode = deliveryPolicy.CalculationMode.ToString(),
                    baseFee = deliveryPolicy.BaseFee.Amount,
                    deliveryPolicy.BaseEstimatedMinutes,
                    minimumOrderAmount = deliveryPolicy.MinimumOrderAmount.Amount,
                    freeShippingThreshold = deliveryPolicy.FreeShippingThreshold?.Amount,
                    zones = deliveryPolicy.ZoneRules.Where(z => !z.IsBlocked).Select(z => new { z.Id, z.ZoneName, fee = z.Fee.Amount, z.EstimatedMinutes })
                },
                acai = new
                {
                    cupSizes = acai.CupSizes.Select(c => new
                    {
                        c.Id,
                        c.Name,
                        c.VolumeMl,
                        c.Description,
                        basePrice = c.BasePrice.Amount,
                        c.FreeToppingsLimit,
                        c.MinFreeToppings,
                        countingMode = c.CountingMode.ToString(),
                        c.AllowFreeToppings,
                        c.AllowPaidAddons,
                        c.MaxPaidAddonsPerCup,
                        c.DisplayOrder
                    }),
                    addonCategories = (acai.AddonCategories ?? []).Select(cat => new
                    {
                        cat.Id,
                        cat.Name,
                        kind = (int)cat.Kind,
                        cat.IsFreeByDefault,
                        cat.Description,
                        cat.DisplayOrder
                    }),
                    baseFlavors = acai.BaseFlavors.Select(f => new { f.Id, f.Name, extraPrice = f.ExtraPrice.Amount }),
                    freeToppings = acai.FreeToppings.Select(t => new { t.Id, t.Name, t.Description, t.AddonCategoryId, t.CategoryName, t.MaxPortionsPerCup, t.DisplayOrder }),
                    paidAddons = acai.PaidAddons.Select(a => new { a.Id, a.Name, a.Description, a.AddonCategoryId, a.CategoryName, price = a.AdditionalPrice.Amount, a.MaxQuantityPerCup, a.DisplayOrder })
                }
            });
        });

        pub.MapGet("/payment-config", async (
            string slug,
            ITenantRepository tenantRepo,
            PitakoMercadoPagoService mpService,
            IGlobalSettingRepository settingRepo,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Suspended", "Esta loja encontra-se suspensa."));

            var mpCfg = await mpService.GetStoreConfigAsync(tenant.Id, ct);
            var pixKey = await PitakoPixPayloadGenerator.ResolveConfiguredPixKeyAsync(settingRepo, tenant.Id, ct);
            return Results.Ok(new
            {
                hasMercadoPagoOnline = mpCfg.HasAccessToken,
                mercadoPagoPublicKey = mpCfg.PublicKey,
                hasMercadoPagoPoint = mpCfg.HasAccessToken && !string.IsNullOrWhiteSpace(mpCfg.PointDeviceId),
                requirePaymentBeforeKitchenForOnlineOrders = mpCfg.RequirePaymentBeforeKitchenForOnlineOrders,
                pixConfigured = !string.IsNullOrWhiteSpace(pixKey) || mpCfg.HasAccessToken
            });
        });

        pub.MapPost("/checkout", async (
            string slug,
            PublicCheckoutReq req,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IStoreVisualIdentityRepository identityRepo,
            ITenantContextSetter setter,
            ShoppingCartService cartSvc,
            CatalogManagementService catalogSvc,
            ICouponRepository couponRepo,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            IOrderRealtimeNotifier realtimeNotifier,
            IGlobalSettingRepository settingRepo,
            PitakoMercadoPagoService mpService,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            AuthenticationService authSvc,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Suspended", "Esta loja encontra-se suspensa e não pode receber novos pedidos."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);

            var identity = await identityRepo.FindByTenantIdForPublicViewAsync(tenant.Id, ct);
            if (identity?.IsTemporarilyPaused == true)
            {
                return ApiSecurityGuard.ProblemFromError(Error.Conflict(
                    "Store.TemporarilyPaused",
                    identity.PauseReason ?? "Estabelecimento temporariamente fechado para novos pedidos."));
            }

            var sessionKey = string.IsNullOrWhiteSpace(req.CartSessionKey) ? $"web-{Guid.NewGuid():N}" : req.CartSessionKey.Trim();
            var cartRes = await cartSvc.GetOrCreateCartAsync(sessionKey, req.CustomerPhone ?? req.CustomerName, ct);
            if (cartRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(cartRes.Error);

            foreach (var item in req.Items ?? [])
            {
                var addRes = await cartSvc.AddCatalogProductAsync(sessionKey, item.ProductId, item.VariationId, item.Modifiers, item.Quantity, item.Notes, false, ct);
                if (addRes.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(addRes.Error);
            }

            if (req.AcaiCups is not null)
            {
                foreach (var cup in req.AcaiCups)
                {
                    var addCupRes = await cartSvc.AddCustomAcaiCupAsync(sessionKey, cup, false, ct);
                    if (addCupRes.IsFailure)
                        return ApiSecurityGuard.ProblemFromError(addCupRes.Error);
                }
            }

            var activeCart = cartRes.Value;
            if (!string.IsNullOrWhiteSpace(req.CouponCode) && string.IsNullOrWhiteSpace(activeCart.AppliedCouponCode))
            {
                var applyC = await cartSvc.ApplyCouponAsync(sessionKey, req.CouponCode, req.CustomerPhone ?? req.CustomerName, ct);
                if (applyC.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(applyC.Error);
                activeCart = applyC.Value;
            }

            if (!string.IsNullOrWhiteSpace(activeCart.AppliedCouponCode))
            {
                var appliedCoupon = await couponRepo.FindByCodeAsync(activeCart.AppliedCouponCode, ct);
                if (appliedCoupon is not null && appliedCoupon.IsFirstOrderOnly)
                {
                    var customerDigits = new string((req.CustomerPhone ?? string.Empty).Where(char.IsDigit).ToArray());
                    var customerNameNorm = (req.CustomerName ?? string.Empty).Trim().ToLowerInvariant();
                    var existingOrders = await orderRepo.ListRecentAllAsync(1000, ct);
                    var hasPrevOrder = existingOrders.Any(o =>
                        o.Status != OrderStatus.Cancelled &&
                        ((!string.IsNullOrWhiteSpace(customerDigits) &&
                          new string((o.CustomerPhone ?? string.Empty).Where(char.IsDigit).ToArray()) == customerDigits) ||
                         (!string.IsNullOrWhiteSpace(customerNameNorm) &&
                          (o.CustomerName ?? string.Empty).Trim().ToLowerInvariant() == customerNameNorm)));

                    if (hasPrevOrder)
                    {
                        return ApiSecurityGuard.ProblemFromError(Error.Conflict(
                            "Coupon.FirstOrderOnly",
                            "O cupom aplicado é válido exclusivamente para o 1º pedido na loja."));
                    }
                }
            }

            var transientActorRes = User.CreateEstablishmentUser(
                tenant.Id,
                "Cardápio Digital",
                $"digital@{tenant.Slug}.local",
                "StorefrontSystemActor!2026",
                EstablishmentRole.Manager);
            if (transientActorRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(transientActorRes.Error);

            var wantsTestOrder = req.IsTestOrder || !string.IsNullOrWhiteSpace(req.TestModeToken);
            if (wantsTestOrder)
            {
                var allowed = await PitakoTestModeHelper.ValidateAsync(req.TestModeToken, tenant.Id, http, protector, authSvc, clock, ct);
                if (!allowed)
                {
                    return ApiSecurityGuard.ProblemFromError(Error.Forbidden(
                        "TestOrder.AdminOnly",
                        "Apenas o Administrador da loja pode realizar pedidos em Modo Teste."));
                }
            }

            var catalogStockItems = activeCart.Items
                .Where(i => i.ItemKind == CartItemKind.CatalogProduct && i.ProductId.HasValue)
                .Select(i => (i.ProductId!.Value, i.VariationId, i.Quantity))
                .ToList();

            if (!wantsTestOrder)
            {
                var stockPreCheck = await catalogSvc.CheckCatalogStockAvailabilityAsync(catalogStockItems, ct);
                if (stockPreCheck.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(stockPreCheck.Error);
            }

            var effectivePaymentMethod = wantsTestOrder ? "PEDIDO TESTE · Sem cobrança (Sem estoque)" : BuildFormattedPaymentMethod(req);
            var effectiveChannel = req.Channel == OrderChannel.WhatsApp ? OrderChannel.WhatsApp : OrderChannel.OwnDeliveryMenu;
            var mpCfg = await mpService.GetStoreConfigAsync(tenant.Id, ct);
            var operatorUserPre = await guard.TryGetAuthenticatedStoreOperatorAsync(http, tenant.Id, ct);
            var isAuthorizedOperatorPre = operatorUserPre is not null &&
                (operatorUserPre.HasPermission(SystemModules.Orders, PermissionAction.Edit) ||
                 operatorUserPre.HasPermission(SystemModules.Pdv, PermissionAction.Create) ||
                 operatorUserPre.HasPermission(SystemModules.Finance, PermissionAction.Edit));
            var operatorConfirmedPre = isAuthorizedOperatorPre && !wantsTestOrder && !string.IsNullOrWhiteSpace(req.CardLast4) && IsOnlineCardMethod(req.PaymentMethod);
            var holdForOnlinePayment = !wantsTestOrder &&
                !operatorConfirmedPre &&
                mpCfg.HasAccessToken &&
                mpCfg.RequirePaymentBeforeKitchenForOnlineOrders &&
                IsOnlinePrepaymentMethod(effectivePaymentMethod);

            var checkoutRes = await orderSvc.CheckoutCartAsync(
                transientActorRes.Value,
                new CheckoutCartRequest(
                    CartSessionKey: sessionKey,
                    Channel: effectiveChannel,
                    FulfillmentMode: req.FulfillmentMode,
                    CustomerName: req.CustomerName ?? "Cliente",
                    CustomerPhone: req.CustomerPhone,
                    StoreUnitId: null,
                    DeliveryAddressSummary: req.DeliveryAddress,
                    DestinationLatitude: req.DestinationLatitude,
                    DestinationLongitude: req.DestinationLongitude,
                    Neighborhood: req.Neighborhood,
                    ZipCode: req.ZipCode,
                    PrecomputedDistanceKm: req.PrecomputedDistanceKm,
                    IdempotencyKey: req.IdempotencyKey,
                    PaymentMethod: effectivePaymentMethod,
                    LgpdConsentAccepted: req.LgpdConsentAccepted,
                    AllowFallbackZeroFreightIfNoPolicy: true,
                    IsTestOrder: wantsTestOrder,
                    SuppressKitchenRealtimeBroadcast: holdForOnlinePayment),
                ct);

            if (checkoutRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(checkoutRes.Error);

            if (!wantsTestOrder)
                await catalogSvc.ValidateAndDecrementCatalogStockAsync(catalogStockItems, ct);

            if (req.ClearCartAfterCheckout)
                await cartSvc.ClearCartAsync(sessionKey, ct);

            var order = checkoutRes.Value;
            if (req.FulfillmentMode == FulfillmentMode.Delivery &&
                (!order.DestinationLatitude.HasValue || !order.DestinationLongitude.HasValue) &&
                !string.IsNullOrWhiteSpace(req.DeliveryAddress))
            {
                try
                {
                    var queryAddress = string.Join(" ", new[] { req.DeliveryAddress, req.Neighborhood, req.ZipCode }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    var geo = await DeliveryGeocodingHelper.TryGeocodeAddressAsync(
                        queryAddress,
                        settingRepo,
                        protector,
                        configuration,
                        ct);
                    if (geo.HasValue)
                    {
                        order.SetDestinationCoordinates(geo.Value.Latitude, geo.Value.Longitude);
                        await orderRepo.SaveChangesAsync(ct);
                    }
                }
                catch { /* geocodificação best-effort não bloqueia checkout */ }
            }
            var operatorUser = operatorUserPre;
            var isAuthorizedOperator = isAuthorizedOperatorPre;

            string? mpPaymentId = null;
            string? pixBrCode = null;
            string? pixQrCodeBase64 = null;
            string? pixTicketUrl = null;
            string? cardPaymentStatus = null;
            string? threeDsUrl = null;
            string? paymentGatewayMessage = null;

            if (operatorConfirmedPre)
            {
                await orderSvc.ConfirmPaymentAsync(
                    operatorUser!,
                    order.Id,
                    $"Pagamento online aprovado ({effectivePaymentMethod})",
                    ct);
                order = await orderRepo.FindByOrderNumberAsync(order.OrderNumber, ct) ?? order;
                holdForOnlinePayment = false;
            }
            else if (!wantsTestOrder && IsOnlineCardMethod(req.PaymentMethod) && !string.IsNullOrWhiteSpace(req.MercadoPagoCardToken) && mpCfg.HasAccessToken)
            {
                var webhookUrl = BuildMercadoPagoWebhookUrl(http, tenant.Slug);
                var cardRes = await mpService.CreateTokenizedCardPaymentForOrderAsync(
                    tenant,
                    order,
                    req.MercadoPagoCardToken!,
                    req.PaymentMethodId,
                    req.Installments ?? 1,
                    req.PayerEmail,
                    req.PayerDocNumber,
                    webhookUrl,
                    ct);
                mpPaymentId = cardRes.PaymentId;
                cardPaymentStatus = cardRes.Status;
                threeDsUrl = cardRes.ThreeDsUrl;
                paymentGatewayMessage = cardRes.ErrorMessage;

                if (cardRes.IsApproved)
                {
                    var gwActor = User.CreateEstablishmentUser(tenant.Id, "Mercado Pago Online", $"mp-gw@{tenant.Slug}.local", "MpGw!2026", EstablishmentRole.Manager).Value;
                    await orderSvc.ConfirmPaymentAsync(gwActor, order.Id, $"Cartão online aprovado MP #{cardRes.PaymentId}", ct);
                    order = await orderRepo.FindByOrderNumberAsync(order.OrderNumber, ct) ?? order;
                    await mpService.ClearOrderAwaitingPaymentAsync(tenant.Id, order.Id, cardRes.PaymentId, ct);
                    if (holdForOnlinePayment)
                    {
                        await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(
                            order.TenantId, order.Id, order.OrderNumber, "OrderCreated", order.Status, clock.UtcNow), ct);
                    }
                    holdForOnlinePayment = false;
                }
            }

            if (holdForOnlinePayment && !order.IsPaymentConfirmed)
            {
                await mpService.MarkOrderAwaitingPaymentAsync(tenant.Id, order.Id, effectivePaymentMethod, order.TotalAmount.Amount, ct);
            }

            if (!wantsTestOrder && !order.IsPaymentConfirmed && IsPixPaymentMethod(effectivePaymentMethod))
            {
                if (mpCfg.HasAccessToken)
                {
                    var pixRes = await mpService.CreatePixPaymentForOrderAsync(
                        tenant,
                        order,
                        req.PayerEmail,
                        BuildMercadoPagoWebhookUrl(http, tenant.Slug),
                        ct);
                    if (pixRes.Ok)
                    {
                        mpPaymentId = pixRes.PaymentId;
                        pixBrCode = pixRes.QrCode;
                        pixQrCodeBase64 = pixRes.QrCodeBase64;
                        pixTicketUrl = pixRes.TicketUrl;
                    }
                }
                if (string.IsNullOrWhiteSpace(pixBrCode))
                {
                    var pixKeyOverride = await PitakoPixPayloadGenerator.ResolveConfiguredPixKeyAsync(settingRepo, tenant.Id, ct);
                    pixBrCode = PitakoPixPayloadGenerator.BuildBrCode(tenant, order.OrderNumber, order.TotalAmount.Amount, pixKeyOverride);
                }
            }

            if (!holdForOnlinePayment || order.IsPaymentConfirmed)
            {
                var autoAcceptCfg = await Services.KanbanAutoAcceptHelper.LoadConfigAsync(settingRepo, tenant.Id, ct);
                if (Services.KanbanAutoAcceptHelper.ApplyIfEnabled(
                    order,
                    autoAcceptCfg,
                    forceAcceptFromBinding: false,
                    actorUserId: operatorUser?.Id ?? Guid.Empty,
                    sourceLabel: effectiveChannel.ToString(),
                    utcNow: clock.UtcNow))
                {
                    await orderRepo.SaveChangesAsync(ct);
                    await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(
                        order.TenantId,
                        order.Id,
                        order.OrderNumber,
                        "OrderStatusChanged",
                        order.Status,
                        clock.UtcNow), ct);
                }
            }

            return Results.Created($"/api/v1/orders/{order.Id}", new
            {
                order.Id,
                order.OrderNumber,
                isTestOrder = wantsTestOrder || order.OrderNumber.StartsWith("TESTE-", StringComparison.OrdinalIgnoreCase),
                itemsSubtotal = order.ItemsSubtotal.Amount,
                itemsDiscount = order.ItemsDiscount.Amount,
                netDeliveryFee = order.NetDeliveryFee.Amount,
                totalAmount = order.TotalAmount.Amount,
                paymentMethod = order.PaymentMethod,
                isPaymentConfirmed = order.IsPaymentConfirmed,
                awaitingPayment = holdForOnlinePayment && !order.IsPaymentConfirmed,
                mpPaymentId,
                pixBrCode,
                pixQrCodeBase64,
                pixTicketUrl,
                cardPaymentStatus,
                threeDsUrl,
                paymentGatewayMessage,
                channel = order.Channel.ToString(),
                fulfillmentMode = order.FulfillmentMode.ToString(),
                status = order.Status.ToString(),
                order.PlacedAtUtc
            });
        }).RequireRateLimiting("public-checkout");
    }

    private static void MapCatalogAndAcaiEndpoints(RouteGroupBuilder v1)
    {
        var catalog = v1.MapGroup("/catalog");

        catalog.MapGet("/products", async (
            ApiSecurityGuard guard,
            ICategoryRepository categoryRepo,
            IProductRepository productRepo,
            IModifierGroupRepository groupRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Catalog, ct);
            if (err is not null)
                return err;

            var categories = await categoryRepo.ListOrderedAsync(ct);
            var products = (await productRepo.ListAllOrderedAsync(ct))
                .Where(p => p.Status != CatalogItemStatus.Archived)
                .ToList();
            var groups = await groupRepo.ListAllAsync(ct);
            return Results.Ok(new
            {
                categories = categories.Select(c => new
                {
                    c.Id,
                    c.Name,
                    c.Description,
                    c.ImageUrl,
                    c.DisplayOrder,
                    c.SegmentTemplateCode,
                    c.RuleNotes,
                    templateKind = (int)c.TemplateKind,
                    c.AvailabilityScheduleJson,
                    status = c.Status.ToString()
                }),
                products = products.Select(p => new
                {
                    p.Id,
                    p.CategoryId,
                    p.Name,
                    p.Description,
                    p.Sku,
                    barcode = PitakoOperationsEndpoints.PdvSalesRankingHelper.ExtractBarcode(p.Sku, p.TagsCsv),
                    basePrice = p.BasePrice.Amount,
                    promotionalPrice = p.PromotionalPrice?.Amount,
                    p.TrackInventory,
                    p.StockQuantity,
                    p.AutoPauseOnZeroStock,
                    p.ServesPeopleCount,
                    p.DietaryTagsCsv,
                    p.AvailabilityScheduleJson,
                    status = p.Status.ToString(),
                    saleMode = p.SaleMode.ToString(),
                    pricingStrategy = (int)p.PricingStrategy,
                    p.IsFeatured,
                    p.IsNew,
                    p.IsRecommended,
                    p.AllowsNotes,
                    p.PreparationMinutes,
                    p.TagsCsv,
                    p.CustomTemplateKey,
                    p.DisplayOrder,
                    primaryImageUrl = p.Images.FirstOrDefault(i => i.IsPrimary)?.ImageUrl ?? p.Images.OrderBy(i => i.DisplayOrder).FirstOrDefault()?.ImageUrl,
                    images = p.Images.OrderBy(i => i.DisplayOrder).Select(i => new { i.Id, i.ImageUrl, i.DisplayOrder, i.IsPrimary }),
                    variations = p.Variations.OrderBy(v => v.DisplayOrder).Select(v => new
                    {
                        v.Id,
                        variationName = v.Name,
                        v.Description,
                        price = v.Price.Amount,
                        costPrice = v.CostPrice.Amount,
                        v.MeasureAmount,
                        v.MeasureUnit,
                        v.MaxFlavors,
                        v.Sku,
                        v.DisplayOrder,
                        v.IsActive,
                        v.TrackInventory,
                        v.StockQuantity
                    }),
                    modifierGroupIds = p.ModifierLinks.OrderBy(l => l.DisplayOrder).Select(l => l.ModifierGroupId),
                    variationRules = p.VariationRules.Select(r => new
                    {
                        r.Id,
                        variationId = r.ProductVariationId,
                        r.ModifierGroupId,
                        r.MinSelections,
                        r.MaxSelections,
                        r.FreeAllowance,
                        r.IsRequired,
                        r.IsHidden
                    })
                }),
                modifierGroups = groups.OrderBy(g => g.DisplayOrder).Select(g => new
                {
                    g.Id,
                    g.Name,
                    groupType = (int)g.Type,
                    selectionKind = (int)g.SelectionKind,
                    g.MinSelections,
                    g.MaxSelections,
                    g.FreeAllowance,
                    g.IsRequired,
                    countingMode = (int)g.CountingMode,
                    g.CategoryTag,
                    g.DisplayOrder,
                    g.IsActive,
                    options = g.Options.OrderBy(o => o.DisplayOrder).Select(o => new
                    {
                        o.Id,
                        o.Name,
                        o.Description,
                        additionalPrice = o.AdditionalPrice.Amount,
                        costPrice = o.CostPrice.Amount,
                        o.MaxQuantity,
                        o.DisplayOrder,
                        o.IsAvailable,
                        o.SupplyItemId,
                        o.ConsumptionQuantity,
                        o.ConsumptionUnitCode,
                        o.LossPercent,
                        o.ReplacesLabel,
                        o.IncompatibleOptionIdsCsv,
                        o.ImageUrl,
                        o.Sku
                    })
                })
            });
        });

        catalog.MapPost("/categories", async (
            CreateCategoryReq req,
            ApiSecurityGuard guard,
            CatalogManagementService svc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Catalog, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.CreateCategoryAsync(user!, req.Name, req.Description, req.ImageUrl, req.DisplayOrder, req.SegmentTemplateCode, req.RuleNotes, ct, req.TemplateKind, req.AvailabilityScheduleJson), StatusCodes.Status201Created);
        });

        catalog.MapPost("/products", async (
            CreateProductReq req,
            ApiSecurityGuard guard,
            CatalogManagementService svc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Catalog, ct);
            if (err is not null)
                return err;

            var effectiveTags = req.Barcode is not null
                ? PitakoOperationsEndpoints.PdvSalesRankingHelper.UpsertBarcodeTag(req.TagsCsv, req.Barcode)
                : req.TagsCsv;
            return ToHttp(await svc.CreateProductAsync(user!, req.CategoryId, req.Name, req.BasePrice, req.Description, req.Sku, req.SaleMode, req.IsFeatured, req.DisplayOrder, req.IsNew, req.IsRecommended, req.PricingStrategy, effectiveTags, req.PreparationMinutes, req.CustomTemplateKey, req.AllowsNotes, ct, req.PromotionalPrice, req.TrackInventory, req.StockQuantity, req.AutoPauseOnZeroStock, req.ServesPeopleCount, req.DietaryTagsCsv, req.AvailabilityScheduleJson), StatusCodes.Status201Created);
        });

        catalog.MapPost("/products/{id:guid}/pause", async (Guid id, ApiSecurityGuard guard, CatalogManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Catalog, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.PauseProductAsync(user!, id, ct));
        });

        catalog.MapPost("/products/{id:guid}/reactivate", async (Guid id, ApiSecurityGuard guard, CatalogManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Catalog, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.ReactivateProductAsync(user!, id, ct));
        });

        var acai = v1.MapGroup("/acai");

        acai.MapGet("/config", async (ApiSecurityGuard guard, AcaiBuilderManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Acai, ct);
            if (err is not null)
                return err;

            return Results.Ok(await svc.GetMenuCatalogAsync(includePaused: true, ct));
        });

        acai.MapPost("/cup-sizes", async (CreateAcaiCupReq req, ApiSecurityGuard guard, AcaiBuilderManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Acai, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.CreateCupSizeAsync(
                user!,
                req.Name,
                req.VolumeMl,
                req.BasePrice,
                req.FreeToppingsLimit,
                req.MinFreeToppings,
                req.CountingMode,
                req.MaxPaidAddonsPerCup,
                null,
                null,
                req.DisplayOrder,
                ct,
                req.Description,
                req.CostPrice,
                req.AllowFreeToppings,
                req.AllowPaidAddons), StatusCodes.Status201Created);
        });

        acai.MapPost("/flavors", async (CreateAcaiFlavorReq req, ApiSecurityGuard guard, AcaiBuilderManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Acai, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.CreateBaseFlavorAsync(user!, req.Name, req.ExtraPrice, cancellationToken: ct), StatusCodes.Status201Created);
        });

        acai.MapPost("/free-toppings", async (CreateAcaiFreeReq req, ApiSecurityGuard guard, AcaiBuilderManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Acai, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.CreateFreeToppingAsync(
                user!,
                req.Name,
                req.MaxPortionsPerCup,
                req.DisplayOrder,
                null,
                null,
                null,
                ct,
                req.Description,
                req.CostPrice,
                req.AddonCategoryId,
                req.CategoryName), StatusCodes.Status201Created);
        });

        acai.MapPost("/paid-addons", async (CreateAcaiPaidReq req, ApiSecurityGuard guard, AcaiBuilderManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Acai, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.CreatePaidAddonAsync(
                user!,
                req.Name,
                req.AdditionalPrice,
                req.MaxQuantityPerCup,
                req.DisplayOrder,
                null,
                null,
                null,
                ct,
                req.Description,
                req.CostPrice,
                req.AddonCategoryId,
                req.CategoryName), StatusCodes.Status201Created);
        });
    }

    private static void MapInventoryAndWeighingEndpoints(RouteGroupBuilder v1)
    {
        v1.MapGet("/inventory/stock", async (ApiSecurityGuard guard, IStockBalanceRepository stockRepo, ISupplyItemRepository supplyRepo, HttpContext http, CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Inventory, ct);
            if (err is not null)
                return err;

            var stocks = await stockRepo.ListAllWithLotsAsync(ct);
            var lookup = await supplyRepo.FindLookupByIdsAsync(stocks.Select(s => s.SupplyItemId), ct);
            return Results.Ok(stocks.Select(s => new
            {
                s.SupplyItemId,
                supplyName = lookup.TryGetValue(s.SupplyItemId, out var sup) ? sup.Name : s.SupplyItemId.ToString(),
                s.QuantityOnHand
            }));
        });

        v1.MapGet("/weighing/devices", async (ApiSecurityGuard guard, WeighingService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Weighing, PermissionAction.View, ct);
            if (err is not null)
                return err;

            var res = await svc.GetStoreOverviewAsync(user!, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            return Results.Ok(new
            {
                devices = res.Value.Devices.Select(MapScaleDto),
                tarePresets = res.Value.TarePresets.Select(t => new
                {
                    t.Id,
                    t.Name,
                    t.TareWeightGrams,
                    t.IsActive
                })
            });
        });

        v1.MapPost("/weighing/devices", async (RegisterScaleReq req, ApiSecurityGuard guard, WeighingService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Weighing, PermissionAction.Create, ct);
            if (err is not null)
                return err;

            var res = await svc.UpsertScaleDeviceAsync(
                user!,
                null,
                req.Name,
                req.Manufacturer,
                req.ConnectionType,
                req.EndpointOrPort,
                string.IsNullOrWhiteSpace(req.ProtocolProfile) ? "TOLEDO_PRT" : req.ProtocolProfile,
                req.BaudRate > 0 ? req.BaudRate : 9600,
                req.AllowManualFallback,
                req.IsDefault ?? true,
                req.IsActive ?? true,
                ct);
            return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Created($"/api/v1/weighing/devices/{res.Value.Id}", MapScaleDto(res.Value));
        });

        v1.MapPut("/weighing/devices/{id:guid}", async (Guid id, RegisterScaleReq req, ApiSecurityGuard guard, WeighingService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Weighing, PermissionAction.Edit, ct);
            if (err is not null)
                return err;

            var res = await svc.UpsertScaleDeviceAsync(
                user!,
                id,
                req.Name,
                req.Manufacturer,
                req.ConnectionType,
                req.EndpointOrPort,
                string.IsNullOrWhiteSpace(req.ProtocolProfile) ? "TOLEDO_PRT" : req.ProtocolProfile,
                req.BaudRate > 0 ? req.BaudRate : 9600,
                req.AllowManualFallback,
                req.IsDefault ?? true,
                req.IsActive ?? true,
                ct);
            return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Ok(MapScaleDto(res.Value));
        });

        v1.MapDelete("/weighing/devices/{id:guid}", async (Guid id, ApiSecurityGuard guard, WeighingService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Weighing, PermissionAction.Delete, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.DeleteScaleDeviceAsync(user!, id, ct));
        });

        v1.MapPost("/weighing/devices/{id:guid}/test", async (Guid id, ApiSecurityGuard guard, WeighingService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Weighing, PermissionAction.View, ct);
            if (err is not null)
                return err;

            var res = await svc.TestScaleConnectionAsync(user!, id, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            return Results.Ok(new
            {
                connected = res.Value.Connected,
                connectionStatus = res.Value.ConnectionStatus,
                weightGrams = res.Value.WeightGrams,
                message = res.Value.Message,
                device = MapScaleDto(res.Value.Device)
            });
        });

        v1.MapGet("/weighing/auto-read", async (ApiSecurityGuard guard, WeighingService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Weighing, PermissionAction.View, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.TryAutoReadDefaultScaleAsync(user!, ct));
        });

        v1.MapPost("/weighing/tares", async (CreateTarePresetReq req, ApiSecurityGuard guard, WeighingService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Weighing, PermissionAction.Create, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.RegisterTarePresetAsync(user!, req.Name, req.TareWeightGrams, ct), StatusCodes.Status201Created);
        });

        v1.MapDelete("/weighing/tares/{id:guid}", async (Guid id, ApiSecurityGuard guard, WeighingService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Weighing, PermissionAction.Delete, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.DeleteTarePresetAsync(user!, id, ct));
        });

        v1.MapPost("/weighing/manual", async (ManualWeighingReq req, ApiSecurityGuard guard, WeighingService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Weighing, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.RegisterManualWeighingAsync(user!, req.ProductName, req.PricePerKg, req.GrossGrams, req.Reason, req.ScaleDeviceId, req.ProductId, req.TarePresetId, req.ManualTareGrams, ct), StatusCodes.Status201Created);
        });
    }

    private static void MapOrdersAndPdvEndpoints(RouteGroupBuilder v1)
    {
        v1.MapGet("/orders/kanban", async (ApiSecurityGuard guard, OrderManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Orders, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.GetKanbanBoardAsync(user!, ct));
        });

        v1.MapGet("/orders/auto-accept-setting", async (
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Orders, PermissionAction.View, ct);
            if (err is not null) return err;

            var cfg = await Services.KanbanAutoAcceptHelper.LoadConfigAsync(settingRepo, user!.TenantId!.Value, ct);
            return Results.Ok(new
            {
                autoAcceptKanbanOrders = cfg.AutoAcceptKanbanOrders,
                autoAcceptIncludeMarketplaces = cfg.AutoAcceptIncludeMarketplaces,
                autoAcceptTargetStatus = cfg.AutoAcceptTargetStatus
            });
        });

        v1.MapPut("/orders/auto-accept-setting", async (
            UpdateKanbanAutoAcceptReq req,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Orders, ct);
            if (err is not null) return err;

            var saved = await Services.KanbanAutoAcceptHelper.SavePartialAsync(
                settingRepo,
                user!.TenantId!.Value,
                req.AutoAcceptKanbanOrders,
                req.AutoAcceptIncludeMarketplaces,
                req.AutoAcceptTargetStatus,
                clock.UtcNow,
                ct);

            return Results.Ok(new
            {
                autoAcceptKanbanOrders = saved.AutoAcceptKanbanOrders,
                autoAcceptIncludeMarketplaces = saved.AutoAcceptIncludeMarketplaces,
                autoAcceptTargetStatus = saved.AutoAcceptTargetStatus
            });
        });

        v1.MapPost("/orders/{id:guid}/status", async (
            Guid id,
            TransitionOrderReq req,
            ApiSecurityGuard guard,
            OrderManagementService svc,
            CatalogManagementService catalogSvc,
            IDeliveryDispatchRunRepository runRepo,
            CourierDispatchAndGpsService dispatchSvc,
            IOrderRepository orderRepo,
            IDiningTabRepository tabRepo,
            IDiningTableRepository tableRepo,
            IQrTableSessionRepository sessionRepo,
            IWaiterCallRepository callRepo,
            ITenantRepository tenantRepo,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            IFoodIntegrationCoordinator ifoodCoordinator,
            IConfiguration configuration,
            IInboxRealtimeNotifier inboxNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Orders, ct);
            if (err is not null)
                return err;

            var res = await svc.TransitionKanbanStatusAsync(user!, id, req.NextStatus, req.Reason ?? "Atualização operacional", ct);
            if (res.IsSuccess)
            {
                if (req.NextStatus == OrderStatus.Cancelled)
                {
                    if (!res.Value.OrderNumber.StartsWith("TESTE-", StringComparison.OrdinalIgnoreCase))
                    {
                        var restoreItems = res.Value.Items
                            .Where(i => i.ProductId.HasValue && i.ProductId.Value != Guid.Empty && i.Quantity > 0)
                            .Select(i => (i.ProductId!.Value, i.VariationId, i.Quantity))
                            .ToList();
                        if (restoreItems.Count > 0)
                        {
                            await catalogSvc.RestoreCatalogStockAsync(restoreItems, ct);
                        }
                    }

                    await PitakoOperationsEndpoints.SyncCancelledOrderWithDiningTableAsync(
                        res.Value,
                        string.IsNullOrWhiteSpace(req.Reason) ? "Cancelado pelo painel operacional" : req.Reason.Trim(),
                        user!.Id,
                        tabRepo,
                        tableRepo,
                        orderRepo,
                        sessionRepo,
                        callRepo,
                        clock,
                        ct);
                }

                // Sincroniza parada pendente no romaneio quando Kanban conclui ou cancela o pedido
                if (req.NextStatus is OrderStatus.Completed or OrderStatus.Cancelled && user?.TenantId is Guid syncTenantId)
                {
                    var activeRun = await runRepo.FindActiveRunByOrderIdAsync(id, ct);
                    var pendingStop = activeRun?.Stops.FirstOrDefault(s => s.OrderId == id && s.Status == DeliveryStopStatus.Pending);
                    if (activeRun is not null && pendingStop is not null)
                    {
                        var syncActor = user.HasPermission(SystemModules.Delivery, PermissionAction.Edit)
                            ? user
                            : User.CreateEstablishmentUser(syncTenantId, user.FullName, $"kanban-sync-{user.Id:N}@pitako.local", "KanbanSync!2026", EstablishmentRole.Manager).Value;
                        await dispatchSvc.ResolveStopAsync(
                            syncActor,
                            activeRun.Id,
                            pendingStop.Id,
                            delivered: req.NextStatus == OrderStatus.Completed,
                            notesOrFailureReason: req.Reason ?? (req.NextStatus == OrderStatus.Completed ? "Concluído via Kanban" : "Cancelado via Kanban"),
                            ct);
                    }
                }

                var statusLabel = res.Value.Status switch
                {
                    OrderStatus.Accepted => "Pedido Aceito pela loja",
                    OrderStatus.InPreparation => "Em Preparo na cozinha",
                    OrderStatus.Ready => "Pronto para retirada/expedição",
                    OrderStatus.Dispatched => "Saiu para Entrega",
                    OrderStatus.Completed => "Concluído / Entregue",
                    OrderStatus.Cancelled => $"Cancelado ({req.Reason ?? "motivo operacional"})",
                    _ => res.Value.Status.ToString()
                };
                await PitakoStoreSuiteEndpoints.TryNotifyCustomerOrderUpdateAsync(
                    user!.TenantId!.Value,
                    res.Value,
                    $"Atualização do seu pedido #{res.Value.OrderNumber.TrimStart('#')}: {statusLabel}!",
                    tenantRepo,
                    channelRepo,
                    convRepo,
                    clock.UtcNow,
                    ct,
                    settingRepo,
                    protector,
                    configuration,
                    inboxNotifier);

                await ifoodCoordinator.SyncKanbanTransitionToIFoodAsync(res.Value, req.NextStatus, req.Reason, ct);
            }
            return ToHttp(res);
        });

        v1.MapPost("/pdv/sessions/open", async (OpenPdvReq req, ApiSecurityGuard guard, PdvCashierService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Pdv, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.OpenSessionAsync(user!, req.TerminalCode, req.OpeningBalance, req.StoreUnitId, ct), StatusCodes.Status201Created);
        });

        v1.MapPost("/pdv/coupons/validate", async (
            ValidatePdvCouponReq req,
            ApiSecurityGuard guard,
            CouponsManagementService couponSvc,
            ICouponRepository couponRepo,
            IProductRepository productRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Pdv, PermissionAction.View, ct);
            if (err is not null) return err;

            var lines = await ResolvePdvCouponLinesAsync(req.Items, req.BasketGross, productRepo, ct);
            var customerId = string.IsNullOrWhiteSpace(req.CustomerIdentifier) ? null : req.CustomerIdentifier.Trim();

            var evalRes = await couponSvc.EvaluateCouponAsync(req.CouponCode, customerId, lines, Money.Zero(), ct);
            if (evalRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(evalRes.Error);

            if (evalRes.Value.DiscountType == CouponDiscountType.FreeShipping)
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Coupon.DeliveryOnly", "Cupom de Frete Grátis só é válido para pedidos de delivery."));

            var coupon = await couponRepo.FindByCodeAsync(Coupon.NormalizeCode(req.CouponCode), ct);
            return Results.Ok(new
            {
                couponCode = evalRes.Value.CouponCode,
                description = coupon?.Description,
                discountType = evalRes.Value.DiscountType.ToString(),
                discountValue = coupon?.DiscountValue ?? 0m,
                calculatedDiscount = Math.Min(Math.Max(0m, req.BasketGross), evalRes.Value.TotalDiscount.Amount),
                minimumOrderAmount = coupon?.MinimumOrderAmount.Amount ?? 0m,
                validUntilUtc = coupon?.ValidUntilUtc
            });
        });

        v1.MapPost("/pdv/sales", async (
            SettlePdvHttpReq req,
            ApiSecurityGuard guard,
            PdvCashierService svc,
            CouponsManagementService couponSvc,
            CatalogManagementService catalogSvc,
            IProductRepository productRepo,
            IUserRepository userRepo,
            IInventoryOrderDeductionService inventoryDeduction,
            IGlobalSettingRepository settingRepo,
            IOrderRepository orderRepo,
            IPdvSaleRepository saleRepo,
            IOrderRealtimeNotifier realtimeNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Pdv, ct);
            if (err is not null)
                return err;

            if (string.IsNullOrWhiteSpace(req.AppliedCouponCode) && req.DiscountAmount > 0m)
            {
                return ApiSecurityGuard.ProblemFromError(Error.Validation(
                    "PdvSale.CouponRequiredForDiscount",
                    "Desconto no PDV só pode ser aplicado mediante cupom promocional válido."));
            }

            User? approverUser = null;
            if (req.DiscountApproverUserId.HasValue && req.DiscountApproverUserId.Value != Guid.Empty)
            {
                approverUser = await userRepo.FindByIdAsync(req.DiscountApproverUserId.Value, ct);
                if (approverUser is null || approverUser.TenantId != user!.TenantId)
                    return ApiSecurityGuard.ProblemFromError(Error.Forbidden("PdvSale.InvalidApprover", "Aprovador de desconto não pertence a este estabelecimento."));
            }

            var effectiveDiscount = 0m;
            var effectiveDiscountReason = req.DiscountReason;
            string? redeemedCouponCode = null;
            List<CouponBasketLine>? couponLines = null;
            string? couponCustomerKey = null;

            if (!string.IsNullOrWhiteSpace(req.AppliedCouponCode))
            {
                couponLines = await ResolvePdvCouponLinesAsync(req.CouponBasketItems, req.GrossAmount, productRepo, ct);

                var cpfDigits = new string((req.CustomerCpf ?? string.Empty).Where(char.IsDigit).ToArray());
                couponCustomerKey = !string.IsNullOrWhiteSpace(cpfDigits)
                    ? cpfDigits
                    : (!string.IsNullOrWhiteSpace(req.CustomerName) ? req.CustomerName.Trim() : null);

                var evalCouponRes = await couponSvc.EvaluateCouponAsync(req.AppliedCouponCode, couponCustomerKey, couponLines, Money.Zero(), ct);
                if (evalCouponRes.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(evalCouponRes.Error);

                if (evalCouponRes.Value.DiscountType == CouponDiscountType.FreeShipping)
                    return ApiSecurityGuard.ProblemFromError(Error.Validation("Coupon.DeliveryOnly", "Cupom de Frete Grátis só é válido para pedidos de delivery."));

                redeemedCouponCode = evalCouponRes.Value.CouponCode;
                effectiveDiscount = Math.Min(Math.Max(0m, req.GrossAmount), evalCouponRes.Value.TotalDiscount.Amount);
                effectiveDiscountReason = $"Cupom {redeemedCouponCode}";
            }

            var isDirectCounterProducts = !req.OrderId.HasValue && req.SoldProductCounts is { Count: > 0 };
            var catalogStockItems = isDirectCounterProducts
                ? req.SoldProductCounts!
                    .Where(x => x.ProductId != Guid.Empty && x.Quantity > 0)
                    .Select(x => (x.ProductId, x.VariationId, x.Quantity))
                    .ToList()
                : [];

            if (catalogStockItems.Count > 0)
            {
                var stockAvailability = await catalogSvc.CheckCatalogStockAvailabilityAsync(catalogStockItems, ct);
                if (stockAvailability.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(stockAvailability.Error);
            }

            var settleRes = await svc.SettleSaleAsync(
                user!,
                new SettlePdvSaleRequest(
                    req.CashRegisterSessionId,
                    req.GrossAmount,
                    req.Payments,
                    req.OrderId,
                    effectiveDiscount,
                    effectiveDiscountReason,
                    approverUser,
                    req.IdempotencyKey,
                    req.CustomerName,
                    req.CustomerCpf,
                    user!.FullName,
                    req.ItemsSnapshotJson),
                ct);
            if (settleRes.IsSuccess && !settleRes.Value.IsIdempotentReplay && !string.IsNullOrWhiteSpace(redeemedCouponCode) && couponLines is not null)
            {
                await couponSvc.RedeemCouponForOrderAsync(
                    redeemedCouponCode,
                    settleRes.Value.Sale.Id,
                    couponCustomerKey,
                    couponLines,
                    Money.Zero(),
                    ct);
            }
            if (settleRes.IsSuccess && !settleRes.Value.IsIdempotentReplay && req.SoldProductCounts is { Count: > 0 } && user!.TenantId.HasValue)
            {
                if (catalogStockItems.Count > 0)
                {
                    var decRes = await catalogSvc.ValidateAndDecrementCatalogStockAsync(catalogStockItems, ct);
                    if (decRes.IsSuccess)
                    {
                        var stockLines = catalogStockItems
                            .GroupBy(x => x.ProductId)
                            .Select(g => new OrderStockLineInput(g.Key, g.Sum(x => x.Quantity)))
                            .ToList();
                        await inventoryDeduction.DeductForOrderSaleAsync(
                            user,
                            settleRes.Value.Sale.Id,
                            settleRes.Value.Receipt.ReceiptNumber,
                            stockLines,
                            ct);
                    }
                }

                await PitakoOperationsEndpoints.PdvSalesRankingHelper.IncrementCountsAsync(
                    settingRepo,
                    user.TenantId.Value,
                    req.SoldProductCounts,
                    clock.UtcNow,
                    ct);
            }
            if (settleRes.IsSuccess && !settleRes.Value.IsIdempotentReplay && !req.OrderId.HasValue && !settleRes.Value.Sale.OrderId.HasValue && user!.TenantId is Guid tenantId)
            {
                var createdOrder = await CreateAndLinkPdvKanbanOrderAsync(
                    user,
                    tenantId,
                    settleRes.Value.Sale,
                    req,
                    effectiveDiscount,
                    redeemedCouponCode,
                    couponCustomerKey,
                    orderRepo,
                    saleRepo,
                    clock.UtcNow,
                    ct);
                if (createdOrder is not null)
                {
                    await realtimeNotifier.NotifyAsync(
                        new OrderRealtimeEvent(tenantId, createdOrder.Id, createdOrder.OrderNumber, "OrderCreated", createdOrder.Status, clock.UtcNow),
                        ct);
                }
            }
            return ToHttp(settleRes, StatusCodes.Status201Created);
        });

        v1.MapPost("/pdv/sessions/{id:guid}/close", async (Guid id, ClosePdvReq req, ApiSecurityGuard guard, PdvCashierService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Pdv, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.CloseSessionAsync(user!, id, req.CountedCashAmount, req.Notes, ct));
        });
    }

    private static void MapDiningAndSelfServiceEndpoints(RouteGroupBuilder v1)
    {
        v1.MapGet("/dining/tables", async (ApiSecurityGuard guard, IDiningSectorRepository sectorRepo, IDiningTableRepository tableRepo, HttpContext http, CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null)
                return err;

            var sectors = await sectorRepo.ListOrderedAsync(ct);
            var tables = new List<DiningTable>();
            foreach (var sector in sectors)
            {
                tables.AddRange(await tableRepo.ListBySectorAsync(sector.Id, ct));
            }
            return Results.Ok(tables.Select(t => new { t.Id, t.SectorId, t.TableCode, t.Capacity, t.QrCodeToken, status = t.Status.ToString(), t.CurrentTabId }));
        });

        v1.MapPost("/dining/sectors", async (CreateSectorReq req, ApiSecurityGuard guard, DiningHallManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.CreateSectorAsync(user!, req.Name, req.StoreUnitId, req.DisplayOrder, ct), StatusCodes.Status201Created);
        });

        v1.MapPost("/dining/tables", async (CreateTableReq req, ApiSecurityGuard guard, DiningHallManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.CreateTableAsync(user!, req.SectorId, req.TableCode, req.Capacity, req.QrCodeToken, ct), StatusCodes.Status201Created);
        });

        v1.MapPost("/public/qr/{slug}/{token}/session", async (
            string slug,
            string token,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            QrTableSelfServiceService qrSvc,
            IGlobalSettingRepository settingRepo,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Suspended", "Esta loja encontra-se suspensa e não pode receber novos pedidos."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var serviceChargeCfg = await PitakoOperationsEndpoints.DiningServiceChargeConfigHelper.LoadAsync(settingRepo, tenant.Id, ct);
            return ToHttp(await qrSvc.StartOrResumeByQrTokenAsync(
                token,
                defaultServiceChargePercent: serviceChargeCfg.Enabled ? serviceChargeCfg.Percent : 0m,
                cancellationToken: ct));
        }).RequireRateLimiting("public-interactive");

        v1.MapPost("/public/qr/{slug}/{token}/waiter-call", async (
            string slug,
            string token,
            QrWaiterCallReq req,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            QrTableSelfServiceService qrSvc,
            IGlobalSettingRepository settingRepo,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Suspended", "Esta loja encontra-se suspensa e não pode receber novos pedidos."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);

            if (req.CallType == WaiterCallType.CallWaiter)
            {
                var cfg = await PitakoOperationsEndpoints.DiningWaiterCallConfigHelper.LoadAsync(settingRepo, tenant.Id, ct);
                if (!cfg.Enabled)
                    return ApiSecurityGuard.ProblemFromError(Error.Conflict("Dining.WaiterCallDisabled", "Solicitação indisponível."));
            }

            var callRes = await qrSvc.CallWaiterAsync(token, req.CallType, req.Notes, ct);
            if (callRes.IsFailure && callRes.Error.Code is "QrSession.NotFound" or "QrSession.Inactive" or "QrSession.Expired" or "Tab.AlreadyClosed")
            {
                var scCfg = await PitakoOperationsEndpoints.DiningServiceChargeConfigHelper.LoadAsync(settingRepo, tenant.Id, ct);
                var resumed = await qrSvc.StartOrResumeByQrTokenAsync(
                    token,
                    defaultServiceChargePercent: scCfg.Enabled ? scCfg.Percent : 0m,
                    cancellationToken: ct);
                if (resumed.IsSuccess)
                    callRes = await qrSvc.CallWaiterAsync(resumed.Value.Session.SessionToken, req.CallType, req.Notes, ct);
            }
            return ToHttp(callRes, StatusCodes.Status201Created);
        }).RequireRateLimiting("public-interactive");
    }

    private static void MapPrintingMarketplaceWhatsAppEndpoints(RouteGroupBuilder v1)
    {
        v1.MapPost("/printing/printers", async (RegisterPrinterReq req, ApiSecurityGuard guard, PrintingManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Printing, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.RegisterPrinterAsync(user!, req.Code, req.DisplayName, req.ConnectionKind, req.EndpointOrPort, req.PaperWidthMm, cancellationToken: ct), StatusCodes.Status201Created);
        });

        v1.MapGet("/marketplaces/health", async (ApiSecurityGuard guard, MarketplaceBulkSyncService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.GetMultiStoreHealthDashboardAsync(user!, ct));
        });

        v1.MapGet("/whatsapp/inbox", async (ApiSecurityGuard guard, WhatsAppSupportService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.ListInboxAsync(user!, ct));
        });
    }

    private static void MapFinanceReportsLifecycleOfflineEndpoints(RouteGroupBuilder v1)
    {
        var finance = v1.MapGroup("/finance");

        finance.MapPost("/entries", async (CreateFinanceEntryReq req, ApiSecurityGuard guard, FinanceManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Finance, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.CreateEntryAsync(user!, req.Kind, req.DreCategory, req.CounterpartyName, req.Description, req.Amount, req.DueDateUtc, req.ReferenceDocument, req.StoreUnitId, ct), StatusCodes.Status201Created);
        });

        finance.MapPost("/entries/{id:guid}/settle", async (Guid id, SettleFinanceEntryReq req, ApiSecurityGuard guard, FinanceManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Finance, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.SettleEntryAsync(user!, id, req.NetPaidAmount, req.FeeAmount, req.PaymentMethod, ct));
        });

        finance.MapGet("/cash-flow", async (DateTimeOffset? startUtc, DateTimeOffset? endUtc, ApiSecurityGuard guard, FinanceManagementService svc, IClock clock, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Finance, ct);
            if (err is not null)
                return err;

            var s = startUtc ?? clock.UtcNow.AddDays(-30);
            var e = endUtc ?? clock.UtcNow.AddDays(30);
            return ToHttp(await svc.GetCashFlowSummaryAsync(user!, s, e, ct));
        });

        finance.MapGet("/dre", async (DateTimeOffset? startUtc, DateTimeOffset? endUtc, ApiSecurityGuard guard, FinanceManagementService svc, IClock clock, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Finance, ct);
            if (err is not null)
                return err;

            var s = startUtc ?? clock.UtcNow.AddDays(-30);
            var e = endUtc ?? clock.UtcNow.AddDays(30);
            return ToHttp(await svc.GetDreStatementAsync(user!, s, e, ct));
        });

        finance.MapPost("/gateways", async (ConfigureGatewayReq req, ApiSecurityGuard guard, FinanceManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Finance, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.ConfigurePaymentGatewayAsync(user!, req.Provider, req.MerchantAccountCode, req.ApiSecret, req.MdrPercent, req.SettlementDays, ct), StatusCodes.Status201Created);
        });

        finance.MapPost("/gateways/{gatewayId:guid}/charges", async (Guid gatewayId, ExternalGatewayChargeRequest req, ApiSecurityGuard guard, FinanceManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Finance, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.ProcessGatewayChargeAsync(user!, gatewayId, req, ct));
        });

        v1.MapPost("/reports/export", async (ExportReportReq req, ApiSecurityGuard guard, ReportingManagementService svc, IClock clock, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Reports, ct);
            if (err is not null)
                return err;

            var filter = new ReportQueryFilter(req.Category, req.PeriodStartUtc ?? clock.UtcNow.AddDays(-30), req.PeriodEndUtc ?? clock.UtcNow.AddDays(1));
            var res = await svc.ExportReportAsync(user!, filter, req.Format, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            return Results.File(res.Value.ContentBytes, res.Value.MimeType, res.Value.FileName);
        });

        v1.MapPost("/lifecycle/backups", async (ApiSecurityGuard guard, DataLifecycleService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DataLifecycle, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.CreateEncryptedBackupAsync(user!, cancellationToken: ct), StatusCodes.Status201Created);
        });

        v1.MapPost("/offline/terminals", async (RegisterOfflineTerminalReq req, ApiSecurityGuard guard, OfflineSynchronizationService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Pdv, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.RegisterTerminalAsync(user!, req.TerminalCode, req.DeviceFingerprint, req.CatalogSnapshotVersion, req.MaxOfflineHours, req.StoreUnitId, ct), StatusCodes.Status201Created);
        });

        v1.MapPost("/offline/sync", async (OfflineSyncReq req, ApiSecurityGuard guard, OfflineSynchronizationService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Pdv, ct);
            if (err is not null)
                return err;

            return ToHttp(await svc.SynchronizeBatchAsync(user!, req.TerminalId, req.Operations, ct));
        });
    }

    private static IResult ToHttp<T>(Result<T> result, int successCode = StatusCodes.Status200OK) =>
        result.IsFailure
            ? ApiSecurityGuard.ProblemFromError(result.Error)
            : Results.Json(result.Value, statusCode: successCode);

    private static IResult ToHttp(Result result) =>
        result.IsFailure
            ? ApiSecurityGuard.ProblemFromError(result.Error)
            : Results.Ok(new { success = true });

    private static object MapScaleDto(ScaleDeviceConfig d) => new
    {
        d.Id,
        d.Name,
        manufacturer = d.Manufacturer.ToString(),
        manufacturerCode = (int)d.Manufacturer,
        connectionType = d.ConnectionType.ToString(),
        connectionTypeCode = (int)d.ConnectionType,
        d.ProtocolProfile,
        d.EndpointOrPort,
        d.BaudRate,
        d.AllowManualFallback,
        d.IsDefault,
        d.IsActive,
        connectionStatus = d.ConnectionStatus.ToString(),
        isConnected = d.ConnectionStatus == ScaleConnectionStatus.Connected,
        d.LastCheckedAtUtc,
        d.LastConnectedAtUtc,
        d.LastWeightGrams,
        d.LastStatusMessage
    };

    private static bool IsOnlineCardMethod(string? method) =>
        !string.IsNullOrWhiteSpace(method) &&
        (method.Contains("Crédito Online", StringComparison.OrdinalIgnoreCase) ||
         method.Contains("Débito Online", StringComparison.OrdinalIgnoreCase));

    private static bool IsPixPaymentMethod(string? method) =>
        !string.IsNullOrWhiteSpace(method) &&
        method.Contains("PIX", StringComparison.OrdinalIgnoreCase);

    internal static bool IsOnlinePrepaymentMethod(string? method)
    {
        if (string.IsNullOrWhiteSpace(method)) return false;
        var m = method.Trim();
        if (m.Contains("Dinheiro", StringComparison.OrdinalIgnoreCase) ||
            m.Contains("Cash", StringComparison.OrdinalIgnoreCase) ||
            m.Contains("Entrega", StringComparison.OrdinalIgnoreCase) ||
            m.Contains("Retirada", StringComparison.OrdinalIgnoreCase) ||
            m.Contains("Maquininha", StringComparison.OrdinalIgnoreCase) ||
            m.Contains("Balc", StringComparison.OrdinalIgnoreCase) ||
            m.Contains("Caixa", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return IsPixPaymentMethod(m) || IsOnlineCardMethod(m) || m.Contains("Online", StringComparison.OrdinalIgnoreCase);
    }

    internal static string BuildMercadoPagoWebhookUrl(HttpContext http, string slug)
    {
        var cfg = http.RequestServices.GetService<IConfiguration>();
        var configured = cfg?["PublicApiUrl"]?.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(configured) &&
            Uri.TryCreate(configured, UriKind.Absolute, out var pubUri) &&
            (pubUri.Scheme == Uri.UriSchemeHttps || pubUri.Scheme == Uri.UriSchemeHttp))
        {
            return $"{pubUri.Scheme}://{pubUri.Authority}/api/v1/public/webhooks/mercadopago/{Uri.EscapeDataString(slug)}";
        }
        var scheme = string.Equals(http.Request.Headers["X-Forwarded-Proto"].FirstOrDefault(), "https", StringComparison.OrdinalIgnoreCase)
            ? "https"
            : http.Request.Scheme;
        var host = http.Request.Host.HasValue ? http.Request.Host.Value : "localhost";
        return $"{scheme}://{host}/api/v1/public/webhooks/mercadopago/{Uri.EscapeDataString(slug)}";
    }

    private static bool IsAllowedBrowserOrigin(HttpContext http, IConfiguration configuration)
    {
        var origin = http.Request.Headers.Origin.FirstOrDefault()?.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(origin))
            return true; // Requisições nativas/CLI sem cabeçalho Origin de navegador

        var envCors = (Environment.GetEnvironmentVariable("CORS_ALLOWED_ORIGINS") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var configCors = configuration.GetSection("Security:AllowedCorsOrigins").Get<string[]>() ?? [];
        var allowed = envCors.Length > 0 ? envCors : (configCors.Length > 0 ? configCors : ["http://localhost:3000"]);
        foreach (var item in allowed)
        {
            if (string.Equals(origin, item.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string BuildFormattedPaymentMethod(PublicCheckoutReq req)
    {
        var baseMethod = string.IsNullOrWhiteSpace(req.PaymentMethod) ? "PIX" : req.PaymentMethod.Trim();

        if (baseMethod.Contains("Dinheiro", StringComparison.OrdinalIgnoreCase) && req.ChangeForAmount is > 0m)
        {
            return $"{baseMethod} (Troco p/ R$ {req.ChangeForAmount.Value:0.00})";
        }

        if (IsOnlineCardMethod(baseMethod))
        {
            var digits = new string((req.CardLast4 ?? "").Where(char.IsDigit).ToArray());
            var last4 = digits.Length >= 4 ? digits[^4..] : (digits.Length > 0 ? digits : "0000");
            var brand = string.IsNullOrWhiteSpace(req.CardBrand) ? "Cartão" : req.CardBrand.Trim();
            var isCredit = baseMethod.Contains("Crédito", StringComparison.OrdinalIgnoreCase);
            var installments = isCredit ? Math.Clamp(req.Installments ?? 1, 1, 12) : 1;
            return $"{baseMethod} ({brand} ****{last4}{(installments > 1 ? $" · {installments}x" : "")})";
        }

        return baseMethod;
    }

    private static async Task<List<CouponBasketLine>> ResolvePdvCouponLinesAsync(
        IReadOnlyList<PdvCouponBasketItemReq>? items,
        decimal fallbackGross,
        IProductRepository productRepo,
        CancellationToken ct)
    {
        if (items is not { Count: > 0 })
            return [new CouponBasketLine(null, null, Money.Create(Math.Max(0m, fallbackGross)).Value, false)];

        var prodCache = new Dictionary<Guid, Product?>();
        var lines = new List<CouponBasketLine>(items.Count);
        foreach (var item in items)
        {
            var catId = item.CategoryId;
            var hasPromo = false;
            if (item.ProductId.HasValue && item.ProductId.Value != Guid.Empty)
            {
                if (!prodCache.TryGetValue(item.ProductId.Value, out var prod))
                {
                    prod = await productRepo.FindByIdAsync(item.ProductId.Value, ct);
                    prodCache[item.ProductId.Value] = prod;
                }
                if (prod is not null)
                {
                    if (!catId.HasValue || catId.Value == Guid.Empty)
                        catId = prod.CategoryId;
                    hasPromo = prod.PromotionalPrice is not null;
                }
            }
            lines.Add(new CouponBasketLine(item.ProductId, catId, Money.Create(Math.Max(0m, item.LineSubtotal)).Value, hasPromo));
        }
        return lines;
    }

    private sealed record PdvSnapshotOrderLine(
        Guid? ProductId = null,
        Guid? VariationId = null,
        string? Title = null,
        string? Detail = null,
        string? Note = null,
        decimal Quantity = 0m,
        decimal UnitPrice = 0m,
        decimal Total = 0m);

    private static async Task<Order?> CreateAndLinkPdvKanbanOrderAsync(
        User actor,
        Guid tenantId,
        PdvSale sale,
        SettlePdvHttpReq req,
        decimal effectiveDiscount,
        string? redeemedCouponCode,
        string? couponCustomerKey,
        IOrderRepository orderRepo,
        IPdvSaleRepository saleRepo,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var pdvIdemKey = $"pdv-sale:{sale.Id:N}";
        var existingOrder = await orderRepo.FindByIdempotencyKeyAsync(pdvIdemKey, ct);
        if (existingOrder is not null)
        {
            sale.LinkOrder(existingOrder.Id);
            await saleRepo.SaveChangesAsync(ct);
            return null;
        }

        var pdvFulfillment = req.FulfillmentMode == FulfillmentMode.CounterPickup
            ? FulfillmentMode.CounterPickup
            : FulfillmentMode.DineIn;

        var cartRes = ShoppingCart.Create(tenantId, $"pdv-{sale.Id:N}", utcNow.AddHours(1), couponCustomerKey);
        if (cartRes.IsFailure)
            return null;

        var cart = cartRes.Value;
        List<PdvSnapshotOrderLine>? parsedLines = null;
        if (!string.IsNullOrWhiteSpace(req.ItemsSnapshotJson))
        {
            try
            {
                parsedLines = JsonSerializer.Deserialize<List<PdvSnapshotOrderLine>>(
                    req.ItemsSnapshotJson,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }
            catch
            {
                parsedLines = null;
            }
        }

        if (parsedLines is { Count: > 0 })
        {
            foreach (var line in parsedLines)
            {
                var rawTitle = string.IsNullOrWhiteSpace(line.Title) ? "Item PDV" : line.Title.Trim();
                var intQty = (int)Math.Round(line.Quantity);
                var isExactInt = line.Quantity >= 1m &&
                                 Math.Abs(line.Quantity - intQty) < 0.001m &&
                                 line.UnitPrice >= 0m &&
                                 Math.Abs(line.UnitPrice * intQty - line.Total) <= 0.05m;

                var qty = isExactInt ? intQty : 1;
                var unitAmt = isExactInt
                    ? Math.Round(line.UnitPrice, 2)
                    : Math.Round(line.Total > 0m ? line.Total : Math.Max(0m, line.UnitPrice), 2);
                var title = !isExactInt && line.Quantity > 0m && Math.Abs(line.Quantity - 1m) >= 0.001m
                    ? $"{line.Quantity:0.###}x {rawTitle}"
                    : rawTitle;
                var detailText = !string.IsNullOrWhiteSpace(line.Detail)
                    ? line.Detail.Trim()
                    : (pdvFulfillment == FulfillmentMode.CounterPickup ? "PDV Balcão · Para Viagem" : "PDV Balcão · Consumir no Local");

                cart.AddItem(
                    CartItemKind.CatalogProduct,
                    line.ProductId is Guid pid && pid != Guid.Empty ? pid : null,
                    null,
                    line.VariationId is Guid vid && vid != Guid.Empty ? vid : null,
                    null,
                    null,
                    title,
                    detailText,
                    "{}",
                    Money.Create(Math.Max(0m, unitAmt)).Value,
                    qty,
                    false,
                    string.IsNullOrWhiteSpace(line.Note) ? null : line.Note.Trim(),
                    utcNow,
                    forceSeparateLine: true);
            }
        }

        if (cart.Items.Count == 0 || Math.Abs(cart.ItemsSubtotal.Amount - req.GrossAmount) > 0.05m)
        {
            var fallbackCartRes = ShoppingCart.Create(tenantId, $"pdv-fb-{sale.Id:N}", utcNow.AddHours(1), couponCustomerKey);
            if (fallbackCartRes.IsFailure)
                return null;

            cart = fallbackCartRes.Value;
            cart.AddItem(
                CartItemKind.CatalogProduct,
                null,
                null,
                null,
                null,
                null,
                "Pedido Balcão PDV",
                pdvFulfillment == FulfillmentMode.CounterPickup ? "Preparar PARA VIAGEM" : "Consumir no Local",
                "{}",
                Money.Create(Math.Max(0m, req.GrossAmount)).Value,
                1,
                false,
                null,
                utcNow,
                forceSeparateLine: true);
        }

        var paymentLabels = req.Payments
            .Select(p => p.Method switch
            {
                PaymentMethod.Cash => "Dinheiro",
                PaymentMethod.Pix => "Pix",
                PaymentMethod.DebitCard => "Débito",
                PaymentMethod.CreditCard => "Crédito",
                PaymentMethod.MealVoucher => "Vale Refeição",
                _ => "PDV"
            })
            .Distinct()
            .ToList();
        var paymentSummary = paymentLabels.Count > 0 ? $"{string.Join(" + ", paymentLabels)} (PDV)" : "Caixa PDV";

        var candidateOrderNumber = sale.ReceiptNumber;
        var collision = await orderRepo.FindByOrderNumberAsync(candidateOrderNumber, ct);
        if (collision is not null)
        {
            candidateOrderNumber = $"{sale.ReceiptNumber}-{sale.Id.ToString("N")[..4].ToUpperInvariant()}";
        }

        var itemsDiscRes = Money.Create(Math.Max(0m, Math.Min(cart.ItemsSubtotal.Amount, effectiveDiscount)));
        var orderRes = Order.CreateFromCart(
            cart,
            candidateOrderNumber,
            OrderChannel.PdvCounter,
            pdvFulfillment,
            string.IsNullOrWhiteSpace(req.CustomerName) ? "Consumidor Balcão" : req.CustomerName.Trim(),
            null,
            null,
            Money.Zero(),
            Money.Zero(),
            itemsDiscRes.IsSuccess ? itemsDiscRes.Value : Money.Zero(),
            redeemedCouponCode,
            null,
            actor.Id,
            pdvIdemKey,
            utcNow,
            paymentSummary,
            lgpdConsentAccepted: true);

        if (orderRes.IsFailure)
            return null;

        var order = orderRes.Value;
        order.ConfirmPayment(actor.Id, $"Pago no PDV ({sale.ReceiptNumber})", utcNow, paymentSummary);
        var prepReason = pdvFulfillment == FulfillmentMode.CounterPickup
            ? $"PDV {sale.ReceiptNumber}: PREPARAR PARA VIAGEM"
            : $"PDV {sale.ReceiptNumber}: Consumir no Local";
        order.TransitionTo(OrderStatus.InPreparation, actor.Id, prepReason, utcNow);

        await orderRepo.AddAsync(order, ct);
        await orderRepo.SaveChangesAsync(ct);

        sale.LinkOrder(order.Id);
        await saleRepo.SaveChangesAsync(ct);
        return order;
    }

    private static object SerializeUserDto(User u) => SerializeUserDto(u, null);

    private static object SerializeUserDto(User u, string[]? allowedFeatures)
    {
        var candidateModules = u.Scope == UserScope.Saas
            ? SystemModules.SaasSelectableModules
            : SystemModules.EstablishmentModules;

        var allowedModules = candidateModules
            .Where(m => u.HasPermission(m, PermissionAction.View))
            .ToArray();

        return new
        {
            u.Id,
            u.FullName,
            u.NormalizedEmail,
            email = u.Email,
            scope = u.Scope.ToString(),
            role = u.Scope == UserScope.Saas
                ? (u.SaasRole?.ToString() ?? "Unknown")
                : (u.EstablishmentRole?.ToString() ?? "Unknown"),
            roleCode = u.Scope == UserScope.Saas
                ? (int?)u.SaasRole
                : (int?)u.EstablishmentRole,
            u.IsActive,
            hasCustomPermissions = u.ModulePermissions.Any(),
            allowedModules,
            allowedFeatures = allowedFeatures ?? [],
            u.CreatedAtUtc
        };
    }

    private static List<ModulePermissionGrant> BuildSaasPermissionGrants(IReadOnlyList<string>? allowedModules, bool includeMasterAdmin = false, User? actor = null)
    {
        var selected = (allowedModules ?? [])
            .Select(SystemModules.Normalize)
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .ToHashSet(StringComparer.Ordinal);
        var actorIsMasterAdmin = actor is null || actor.SaasRole == SaasRole.MasterAdministrator;

        return SystemModules.SaasSelectableModules
            .Select(mod =>
            {
                if (selected.Contains(mod))
                {
                    var actions = mod == SystemModules.MasterPanel && (!includeMasterAdmin || !actorIsMasterAdmin)
                        ? (PermissionAction.View | PermissionAction.Create | PermissionAction.Edit | PermissionAction.Approve | PermissionAction.Export)
                        : PermissionAction.All;
                    if (!actorIsMasterAdmin && actor is not null)
                    {
                        actions &= actor.GetEffectivePermission(mod);
                        if (mod is SystemModules.Security or SystemModules.MasterPanel)
                            actions &= ~(PermissionAction.Administer | PermissionAction.Delete);
                    }
                    return new ModulePermissionGrant(mod, actions);
                }

                if (mod == SystemModules.MasterPanel && selected.Count > 0)
                {
                    var masterFallback = PermissionAction.View | PermissionAction.Create | PermissionAction.Edit | PermissionAction.Approve;
                    if (!actorIsMasterAdmin && actor is not null)
                        masterFallback &= actor.GetEffectivePermission(mod);
                    return new ModulePermissionGrant(mod, masterFallback);
                }

                return new ModulePermissionGrant(mod, PermissionAction.None);
            })
            .ToList();
    }

    private static List<ModulePermissionGrant> BuildEstablishmentPermissionGrants(IReadOnlyList<string>? allowedModules, User? actor = null)
    {
        var selected = (allowedModules ?? [])
            .Select(SystemModules.Normalize)
            .Where(m => !string.IsNullOrWhiteSpace(m) && !SystemModules.IsSaasOnlyModule(m))
            .ToHashSet(StringComparer.Ordinal);
        var canGrantAdmin = actor is null || actor.Scope == UserScope.Saas || actor.HasPermission(SystemModules.Security, PermissionAction.Administer);

        return SystemModules.EstablishmentModules
            .Select(mod =>
            {
                if (!selected.Contains(mod))
                    return new ModulePermissionGrant(mod, PermissionAction.None);

                if (canGrantAdmin)
                    return new ModulePermissionGrant(mod, PermissionAction.All);

                var actorHeld = actor!.GetEffectivePermission(mod);
                if (mod == SystemModules.Security)
                    actorHeld &= ~(PermissionAction.Administer | PermissionAction.Delete);
                return new ModulePermissionGrant(mod, actorHeld);
            })
            .ToList();
    }

    private static void AppendRefreshTokenCookie(HttpContext http, string refreshToken, DateTimeOffset expiresAtUtc)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            return;

        var env = http.RequestServices.GetService<IHostEnvironment>();
        var isProd = env is not null && !env.IsDevelopment() && !env.IsEnvironment("Testing");
        http.Response.Cookies.Append("pitako_refresh_token", refreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = isProd || http.Request.IsHttps,
            SameSite = isProd ? SameSiteMode.None : SameSiteMode.Lax,
            Expires = expiresAtUtc,
            Path = "/api/v1/auth",
            IsEssential = true
        });
    }

    private static void ClearRefreshTokenCookie(HttpContext http)
    {
        var env = http.RequestServices.GetService<IHostEnvironment>();
        var isProd = env is not null && !env.IsDevelopment() && !env.IsEnvironment("Testing");
        http.Response.Cookies.Delete("pitako_refresh_token", new CookieOptions
        {
            HttpOnly = true,
            Secure = isProd || http.Request.IsHttps,
            SameSite = isProd ? SameSiteMode.None : SameSiteMode.Lax,
            Path = "/api/v1/auth"
        });
    }
}

public sealed record SaasLoginReq(string Email, string Password);
public sealed record StoreLoginReq(string StoreSlug, string Email, string Password);
public sealed record RefreshSessionReq(string? RefreshToken = null);
public sealed record LogoutSessionReq(string? RefreshToken = null);
public sealed record PasswordRecoveryReq(string Email, string? StoreSlug = null, string? WebBaseUrl = null);
public sealed record CompletePasswordResetReq(string Token, string NewPassword);
public sealed record SaveEmailSmtpReq(string Host, int Port, bool UseSsl, string Username, string? Password, string FromEmail, string FromName, string PublicWebBaseUrl, string? ProviderMode = null, string? HttpApiKeyOrUrl = null);
public sealed record TestSmtpEmailReq(string ToEmail);
public sealed record SaveGlobalWaBridgeReq(string? BridgeUrl, string? ApiKey);
public sealed record CreateMasterPlanReq(string Code, string Name, decimal PriceAmount, string? Description = null, int TrialDays = 14, bool IsUnlimited = false, int? MaxEstablishments = null, int? MaxUnits = null, int? MaxMarketplaces = null, int? MaxUsers = null, int? MaxDevices = null, int? MaxSessions = null, int? MaxMonthlyOrders = null, IReadOnlyList<string>? EnabledModules = null, bool? IsActive = null, int? BillingCycle = null);
public sealed record CreateCustomerSubReq(string CustomerName, string DocumentNumber, string BillingEmail, string? Phone, Guid PlanId, bool StartWithTrial = false);
public sealed record ConfirmCustomerPaidReq(string? PaymentMethod = null, string? Reference = null);
public sealed record RenewTrialReq(int ExtraDays = 7);
public sealed record UpdateDueDateReq(DateTimeOffset DueDateUtc);
public sealed record AdminResetPasswordReq(string NewPassword);
public sealed record UpdateMasterCustomerReq(string CustomerName, string DocumentNumber, string BillingEmail, string? Phone, CustomerAccountStatus Status, Guid? PlanId = null);
public sealed record UpdateEstablishmentMasterReq(string LegalName, string TradeName, string Slug, string Cnpj, string SegmentCode, TenantStatus Status);
public sealed record UpsertSegmentReq(string Code, string DisplayName, bool SupportsAcaiBuilder, bool SupportsWeightScale, bool SupportsTableService, bool SupportsFractionalItems, bool SupportsPizzaBuilder = false, bool SupportsBurgerBuilder = false, bool SupportsSnackBuilder = false);
public sealed record SaveGlobalAiSettingsReq(string? ApiKey = null);

internal static class MasterAiSettingHelper
{
    internal static async Task UpsertGlobalAsync(
        IGlobalSettingRepository repo,
        string key,
        string value,
        string description,
        DateTimeOffset now,
        CancellationToken ct,
        bool isSensitive = false)
    {
        var rec = await repo.FindByKeyAsync(key, ct);
        if (rec is null)
        {
            var c = new Pitako.Modules.MasterPanel.Domain.GlobalPlatformSetting(Guid.NewGuid(), key, value, description, isSensitive);
            c.SetCreatedAudit(now);
            await repo.AddAsync(c, ct);
        }
        else
        {
            rec.UpdateValue(value, description);
            rec.SetUpdatedAudit(now);
        }
    }
}

internal static class MasterSegmentCatalogStore
{
    private const string CustomKey = "master.custom_segments";
    private const string HiddenKey = "master.hidden_segments";
    private static readonly SemaphoreSlim SegmentGate = new(1, 1);

    public static async Task<IReadOnlyList<BusinessSegmentProfile>> GetEffectiveSegmentsAsync(
        IGlobalSettingRepository settingRepo,
        CancellationToken ct)
    {
        var customSetting = await settingRepo.FindByKeyAsync(CustomKey, ct);
        var hiddenSetting = await settingRepo.FindByKeyAsync(HiddenKey, ct);

        var hidden = string.IsNullOrWhiteSpace(hiddenSetting?.Value)
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : (JsonSerializer.Deserialize<HashSet<string>>(hiddenSetting.Value) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        var customList = string.IsNullOrWhiteSpace(customSetting?.Value)
            ? []
            : (JsonSerializer.Deserialize<List<BusinessSegmentProfile>>(customSetting.Value) ?? []);

        var map = new Dictionary<string, BusinessSegmentProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in BusinessSegmentCatalog.AllBuiltIn)
        {
            if (!hidden.Contains(item.Code))
                map[item.Code] = item;
        }
        foreach (var item in customList)
        {
            if (!hidden.Contains(item.Code))
                map[item.Code] = item;
        }
        return map.Values.OrderBy(v => v.DisplayName).ToList();
    }

    public static async Task<IResult> UpsertSegmentAsync(
        User actor,
        UpsertSegmentReq req,
        IGlobalSettingRepository settingRepo,
        MasterOperationsAndDashboardService ops,
        bool createOnly = false,
        CancellationToken ct = default)
    {
        var check = BusinessSegmentCatalog.Resolve(req.Code);
        if (check.IsFailure)
            return ApiSecurityGuard.ProblemFromError(check.Error);
        if (string.IsNullOrWhiteSpace(req.DisplayName))
            return ApiSecurityGuard.ProblemFromError(Error.Validation("Segment.DisplayNameRequired", "Nome da modalidade é obrigatório."));

        var normalizedCode = BusinessSegmentCatalog.Normalize(req.Code);
        var trimmedName = req.DisplayName.Trim();
        await SegmentGate.WaitAsync(ct);
        try
        {
            var effective = await GetEffectiveSegmentsAsync(settingRepo, ct);
            if (createOnly)
            {
                if (effective.Any(s =>
                    s.Code.Equals(normalizedCode, StringComparison.OrdinalIgnoreCase) ||
                    s.DisplayName.Trim().Equals(trimmedName, StringComparison.OrdinalIgnoreCase)))
                {
                    return ApiSecurityGuard.ProblemFromError(
                        Error.Conflict("Segment.AlreadyExists", $"A modalidade '{trimmedName}' já está cadastrada."));
                }
            }
            else if (effective.Any(s =>
                !s.Code.Equals(normalizedCode, StringComparison.OrdinalIgnoreCase) &&
                s.DisplayName.Trim().Equals(trimmedName, StringComparison.OrdinalIgnoreCase)))
            {
                return ApiSecurityGuard.ProblemFromError(
                    Error.Conflict("Segment.AlreadyExists", $"Já existe outra modalidade com o nome '{trimmedName}'."));
            }

            var customSetting = await settingRepo.FindByKeyAsync(CustomKey, ct);
            var customList = string.IsNullOrWhiteSpace(customSetting?.Value)
                ? []
                : (JsonSerializer.Deserialize<List<BusinessSegmentProfile>>(customSetting.Value) ?? []);

            customList.RemoveAll(s => s.Code.Equals(normalizedCode, StringComparison.OrdinalIgnoreCase));
            var saved = new BusinessSegmentProfile(
                normalizedCode,
                trimmedName,
                req.SupportsAcaiBuilder,
                req.SupportsWeightScale,
                req.SupportsTableService,
                req.SupportsFractionalItems,
                req.SupportsPizzaBuilder,
                req.SupportsBurgerBuilder,
                req.SupportsSnackBuilder);
            customList.Add(saved);

            var hiddenSetting = await settingRepo.FindByKeyAsync(HiddenKey, ct);
            if (hiddenSetting is not null && !string.IsNullOrWhiteSpace(hiddenSetting.Value))
            {
                var hidden = JsonSerializer.Deserialize<HashSet<string>>(hiddenSetting.Value) ?? [];
                if (hidden.Remove(normalizedCode))
                    await ops.UpsertGlobalSettingAsync(actor, HiddenKey, JsonSerializer.Serialize(hidden), "Modalidades ocultas", false, ct);
            }

            await ops.UpsertGlobalSettingAsync(actor, CustomKey, JsonSerializer.Serialize(customList), "Modalidades customizadas", false, ct);
            return Results.Ok(saved);
        }
        finally
        {
            SegmentGate.Release();
        }
    }

    public static async Task<IResult> DeleteSegmentAsync(
        User actor,
        string code,
        IGlobalSettingRepository settingRepo,
        MasterOperationsAndDashboardService ops,
        CancellationToken ct)
    {
        var normalized = BusinessSegmentCatalog.Normalize(code);
        await SegmentGate.WaitAsync(ct);
        try
        {
            var customSetting = await settingRepo.FindByKeyAsync(CustomKey, ct);
            var customList = string.IsNullOrWhiteSpace(customSetting?.Value)
                ? []
                : (JsonSerializer.Deserialize<List<BusinessSegmentProfile>>(customSetting.Value) ?? []);
            customList.RemoveAll(s => s.Code.Equals(normalized, StringComparison.OrdinalIgnoreCase));
            await ops.UpsertGlobalSettingAsync(actor, CustomKey, JsonSerializer.Serialize(customList), "Modalidades customizadas", false, ct);

            if (BusinessSegmentCatalog.AllBuiltIn.Any(s => s.Code.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
            {
                var hiddenSetting = await settingRepo.FindByKeyAsync(HiddenKey, ct);
                var hidden = string.IsNullOrWhiteSpace(hiddenSetting?.Value)
                    ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    : (JsonSerializer.Deserialize<HashSet<string>>(hiddenSetting.Value) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                hidden.Add(normalized);
                await ops.UpsertGlobalSettingAsync(actor, HiddenKey, JsonSerializer.Serialize(hidden), "Modalidades ocultas", false, ct);
            }

            return Results.Ok(new { success = true });
        }
        finally
        {
            SegmentGate.Release();
        }
    }
}
public static class StoreSpecialPermissionsHelper
{
    public static readonly string[] AllFeatures =
    [
        "nav:admin",
        "nav:pdv",
        "nav:pedidos",
        "nav:salao",
        "nav:integracoes",
        "nav:financeiro",
        "nav:painel_senhas_tv",
        "header:store_status",
        "orders:filter_channel",
        "orders:filter_status",
        "orders:filter_period",
        "orders:filter_payment",
        "orders:btn_routes",
        "orders:btn_tv_senhas",
        "orders:btn_refresh",
        "orders:view_live4",
        "orders:view_all7",
        "orders:all_channels_bar"
    ];

    private static readonly HashSet<string> KnownFeatures = new(AllFeatures, StringComparer.OrdinalIgnoreCase);

    private static string ProfilesKey(Guid tenantId) => $"store_special_permission_profiles:{tenantId:N}";
    private static string UserFeaturesKey(Guid tenantId) => $"user_feature_permissions:{tenantId:N}";

    public static string[] NormalizeFeatures(IEnumerable<string>? raw)
    {
        if (raw is null) return [];
        return raw
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim().ToLowerInvariant())
            .Where(KnownFeatures.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static string[] DeriveDefaultFeatures(User user, IEnumerable<string>? effectiveModules)
    {
        if (user.Scope == UserScope.Establishment && user.EstablishmentRole == EstablishmentRole.Administrator)
            return AllFeatures;

        var mods = (effectiveModules ??
                    SystemModules.EstablishmentModules.Where(m => user.HasPermission(m, PermissionAction.View)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var result = new List<string>();
        if (mods.Overlaps(["catalog", "inventory", "whatsapp", "reports", "coupons", "printing", "tenants", "data_lifecycle", "security", "acai"]))
            result.Add("nav:admin");
        if (mods.Contains("tenants"))
            result.Add("header:store_status");
        if (mods.Contains("pdv"))
            result.Add("nav:pdv");
        if (mods.Contains("orders"))
        {
            result.AddRange([
                "nav:pedidos",
                "nav:painel_senhas_tv",
                "orders:filter_channel",
                "orders:filter_status",
                "orders:filter_period",
                "orders:filter_payment",
                "orders:btn_routes",
                "orders:btn_tv_senhas",
                "orders:btn_refresh",
                "orders:view_live4",
                "orders:view_all7",
                "orders:all_channels_bar"
            ]);
        }
        if (mods.Contains("dining_hall"))
            result.Add("nav:salao");
        if (mods.Contains("marketplaces") || mods.Contains("whatsapp"))
            result.Add("nav:integracoes");
        if (mods.Contains("finance"))
            result.Add("nav:financeiro");

        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static IReadOnlyList<string> MergeImpliedModules(IReadOnlyList<string>? allowedModules, IReadOnlyList<string>? allowedFeatures)
    {
        var modules = new HashSet<string>(
            (allowedModules ?? []).Select(SystemModules.Normalize).Where(m => !string.IsNullOrWhiteSpace(m)),
            StringComparer.Ordinal);
        var features = NormalizeFeatures(allowedFeatures);

        if (features.Any(f => f is "nav:pedidos" or "nav:painel_senhas_tv" || f.StartsWith("orders:", StringComparison.OrdinalIgnoreCase)))
            modules.Add(SystemModules.Orders);
        if (features.Contains("orders:btn_routes", StringComparer.OrdinalIgnoreCase))
            modules.Add(SystemModules.Delivery);
        if (features.Contains("nav:pdv", StringComparer.OrdinalIgnoreCase))
            modules.Add(SystemModules.Pdv);
        if (features.Contains("nav:salao", StringComparer.OrdinalIgnoreCase))
            modules.Add(SystemModules.DiningHall);
        if (features.Contains("nav:integracoes", StringComparer.OrdinalIgnoreCase))
            modules.Add(SystemModules.Marketplaces);
        if (features.Contains("nav:financeiro", StringComparer.OrdinalIgnoreCase))
            modules.Add(SystemModules.Finance);
        if (features.Contains("nav:admin", StringComparer.OrdinalIgnoreCase) &&
            !modules.Overlaps([
                SystemModules.Catalog, SystemModules.Inventory, SystemModules.WhatsApp,
                SystemModules.Reports, SystemModules.Coupons, SystemModules.Printing,
                SystemModules.Tenants, SystemModules.DataLifecycle, SystemModules.Security,
                "acai"
            ]))
        {
            modules.Add(SystemModules.Catalog);
        }

        return modules.ToArray();
    }

    public static async Task<Dictionary<string, string[]>> LoadUserFeaturesMapAsync(
        IGlobalSettingRepository settingRepo,
        Guid tenantId,
        CancellationToken ct)
    {
        var setting = await settingRepo.FindByKeyAsync(UserFeaturesKey(tenantId), ct);
        if (string.IsNullOrWhiteSpace(setting?.Value))
            return new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string[]>>(setting.Value);
            return parsed is not null
                ? new Dictionary<string, string[]>(parsed, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static string[] ResolveUserFeatures(
        User user,
        IEnumerable<string>? effectiveModules,
        IReadOnlyDictionary<string, string[]> map)
    {
        if (user.Scope == UserScope.Establishment && user.EstablishmentRole == EstablishmentRole.Administrator)
            return AllFeatures;

        if (map.TryGetValue(user.Id.ToString("N"), out var explicitFeatures))
            return NormalizeFeatures(explicitFeatures);

        if (map.TryGetValue(user.Id.ToString(), out explicitFeatures))
            return NormalizeFeatures(explicitFeatures);

        return DeriveDefaultFeatures(user, effectiveModules);
    }

    public static async Task<string[]> GetEffectiveFeaturesAsync(
        IGlobalSettingRepository settingRepo,
        User user,
        IEnumerable<string>? effectiveModules,
        CancellationToken ct)
    {
        if (!user.TenantId.HasValue)
            return DeriveDefaultFeatures(user, effectiveModules);

        if (user.EstablishmentRole == EstablishmentRole.Administrator)
            return AllFeatures;

        var map = await LoadUserFeaturesMapAsync(settingRepo, user.TenantId.Value, ct);
        return ResolveUserFeatures(user, effectiveModules, map);
    }

    public static async Task<bool> UserHasFeatureAsync(
        IGlobalSettingRepository settingRepo,
        User user,
        string featureCode,
        CancellationToken ct)
    {
        var features = await GetEffectiveFeaturesAsync(settingRepo, user, null, ct);
        return features.Contains(featureCode, StringComparer.OrdinalIgnoreCase);
    }

    public static async Task<string[]> SaveUserFeaturesAsync(
        IGlobalSettingRepository settingRepo,
        Guid tenantId,
        Guid userId,
        IEnumerable<string>? features,
        CancellationToken ct)
    {
        var normalized = NormalizeFeatures(features);
        var map = await LoadUserFeaturesMapAsync(settingRepo, tenantId, ct);
        map[userId.ToString("N")] = normalized;
        var key = UserFeaturesKey(tenantId);
        var json = JsonSerializer.Serialize(map);
        var existing = await settingRepo.FindByKeyAsync(key, ct);
        if (existing is null)
            await settingRepo.AddAsync(new GlobalPlatformSetting(Guid.NewGuid(), key, json, "Permissões especiais granulares por usuário"), ct);
        else
            existing.UpdateValue(json, "Permissões especiais granulares por usuário");
        await settingRepo.SaveChangesAsync(ct);
        return normalized;
    }

    public static async Task RemoveUserFeaturesOverrideAsync(
        IGlobalSettingRepository settingRepo,
        Guid tenantId,
        Guid userId,
        CancellationToken ct)
    {
        var map = await LoadUserFeaturesMapAsync(settingRepo, tenantId, ct);
        if (map.Remove(userId.ToString("N")) | map.Remove(userId.ToString()))
        {
            var key = UserFeaturesKey(tenantId);
            var existing = await settingRepo.FindByKeyAsync(key, ct);
            if (existing is not null)
            {
                existing.UpdateValue(JsonSerializer.Serialize(map), "Permissões especiais granulares por usuário");
                await settingRepo.SaveChangesAsync(ct);
            }
        }
    }

    public static async Task<List<StoreSpecialPermissionProfileDto>> ListProfilesAsync(
        IGlobalSettingRepository settingRepo,
        Guid tenantId,
        CancellationToken ct)
    {
        var setting = await settingRepo.FindByKeyAsync(ProfilesKey(tenantId), ct);
        if (string.IsNullOrWhiteSpace(setting?.Value))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<StoreSpecialPermissionProfileDto>>(setting.Value) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static async Task<StoreSpecialPermissionProfileDto> UpsertProfileAsync(
        IGlobalSettingRepository settingRepo,
        Guid tenantId,
        SaveSpecialPermissionProfileReq req,
        CancellationToken ct)
    {
        var list = await ListProfilesAsync(settingRepo, tenantId, ct);
        var id = string.IsNullOrWhiteSpace(req.Id) ? Guid.NewGuid().ToString("N")[..10] : req.Id.Trim();
        var dto = new StoreSpecialPermissionProfileDto(
            id,
            req.Name.Trim(),
            string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim(),
            MergeImpliedModules(req.AllowedModules, req.AllowedFeatures),
            NormalizeFeatures(req.AllowedFeatures));

        var idx = list.FindIndex(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) list[idx] = dto;
        else list.Add(dto);

        var key = ProfilesKey(tenantId);
        var json = JsonSerializer.Serialize(list);
        var existing = await settingRepo.FindByKeyAsync(key, ct);
        if (existing is null)
            await settingRepo.AddAsync(new GlobalPlatformSetting(Guid.NewGuid(), key, json, "Perfis de permissões especiais da loja"), ct);
        else
            existing.UpdateValue(json, "Perfis de permissões especiais da loja");
        await settingRepo.SaveChangesAsync(ct);
        return dto;
    }

    public static async Task DeleteProfileAsync(
        IGlobalSettingRepository settingRepo,
        Guid tenantId,
        string profileId,
        CancellationToken ct)
    {
        var list = await ListProfilesAsync(settingRepo, tenantId, ct);
        var removed = list.RemoveAll(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return;

        var key = ProfilesKey(tenantId);
        var existing = await settingRepo.FindByKeyAsync(key, ct);
        if (existing is not null)
        {
            existing.UpdateValue(JsonSerializer.Serialize(list), "Perfis de permissões especiais da loja");
            await settingRepo.SaveChangesAsync(ct);
        }
    }
}

public sealed record StoreSpecialPermissionProfileDto(
    string Id,
    string Name,
    string? Description,
    IReadOnlyList<string> AllowedModules,
    IReadOnlyList<string> AllowedFeatures);
public sealed record SaveSpecialPermissionProfileReq(
    string? Id,
    string Name,
    string? Description = null,
    IReadOnlyList<string>? AllowedModules = null,
    IReadOnlyList<string>? AllowedFeatures = null);
public sealed record CreateStoreUserReq(string FullName, string Email, string Password, EstablishmentRole Role = EstablishmentRole.Administrator, IReadOnlyList<string>? AllowedModules = null, IReadOnlyList<string>? AllowedFeatures = null);
public sealed record CreateSaasUserReq(string FullName, string Email, string Password, SaasRole Role = SaasRole.Support, IReadOnlyList<string>? AllowedModules = null);
public sealed record UpdateUserPermissionsReq(IReadOnlyList<string> AllowedModules, bool? IsActive = null, IReadOnlyList<string>? AllowedFeatures = null);
public sealed record PublicCheckoutItemReq(Guid ProductId, int Quantity = 1, string? Notes = null, Guid? VariationId = null, IReadOnlyList<CatalogModifierSelection>? Modifiers = null);
public sealed record PublicCheckoutReq(string CustomerName, string? CustomerPhone, FulfillmentMode FulfillmentMode, string? DeliveryAddress = null, string? CartSessionKey = null, string? IdempotencyKey = null, IReadOnlyList<PublicCheckoutItemReq>? Items = null, IReadOnlyList<AcaiCupBuildRequest>? AcaiCups = null, string? Neighborhood = null, string? ZipCode = null, double? DestinationLatitude = null, double? DestinationLongitude = null, decimal? PrecomputedDistanceKm = null, string? PaymentMethod = null, bool LgpdConsentAccepted = true, bool ClearCartAfterCheckout = true, string? CouponCode = null, int? Installments = null, decimal? ChangeForAmount = null, string? CardLast4 = null, string? CardBrand = null, OrderChannel? Channel = null, string? SourceLabel = null, string? TestModeToken = null, bool IsTestOrder = false, string? MercadoPagoCardToken = null, string? PaymentMethodId = null, string? PayerEmail = null, string? PayerDocNumber = null);
public sealed record CreateCategoryReq(string Name, string? Description = null, string? ImageUrl = null, int DisplayOrder = 0, string? SegmentTemplateCode = null, string? RuleNotes = null, CategoryTemplateKind TemplateKind = CategoryTemplateKind.Standard, string? AvailabilityScheduleJson = null);
public sealed record CreateProductReq(Guid CategoryId, string Name, decimal BasePrice, string? Description = null, string? Sku = null, ProductSaleMode SaleMode = ProductSaleMode.Unit, bool IsFeatured = false, int DisplayOrder = 0, bool IsNew = false, bool IsRecommended = false, ProductPricingStrategy PricingStrategy = ProductPricingStrategy.FixedPlusAddons, string? TagsCsv = null, int? PreparationMinutes = null, string? CustomTemplateKey = null, bool AllowsNotes = true, decimal? PromotionalPrice = null, bool TrackInventory = false, int StockQuantity = 0, bool AutoPauseOnZeroStock = false, int? ServesPeopleCount = null, string? DietaryTagsCsv = null, string? AvailabilityScheduleJson = null, string? Barcode = null);
public sealed record CreateAcaiCupReq(string Name, int VolumeMl, decimal BasePrice, int FreeToppingsLimit, int MinFreeToppings = 0, string? Description = null, decimal CostPrice = 0m, bool AllowFreeToppings = true, bool AllowPaidAddons = true, int? MaxPaidAddonsPerCup = null, AcaiFreeCountingMode CountingMode = AcaiFreeCountingMode.ByPortion, int DisplayOrder = 0);
public sealed record CreateAcaiFlavorReq(string Name, decimal ExtraPrice = 0m);
public sealed record CreateAcaiFreeReq(string Name, int MaxPortionsPerCup = 1, string? Description = null, decimal CostPrice = 0m, Guid? AddonCategoryId = null, string? CategoryName = null, int DisplayOrder = 0);
public sealed record CreateAcaiPaidReq(string Name, decimal AdditionalPrice, int MaxQuantityPerCup = 3, string? Description = null, decimal CostPrice = 0m, Guid? AddonCategoryId = null, string? CategoryName = null, int DisplayOrder = 0);
public sealed record RegisterScaleReq(
    string Name,
    ScaleManufacturer Manufacturer,
    ScaleConnectionType ConnectionType,
    string EndpointOrPort,
    bool AllowManualFallback = true,
    string? ProtocolProfile = "TOLEDO_PRT",
    int BaudRate = 9600,
    bool? IsDefault = true,
    bool? IsActive = true);
public sealed record CreateTarePresetReq(string Name, decimal TareWeightGrams);
public sealed record ManualWeighingReq(string ProductName, decimal PricePerKg, decimal GrossGrams, string Reason, Guid? ScaleDeviceId = null, Guid? ProductId = null, Guid? TarePresetId = null, decimal? ManualTareGrams = null);
public sealed record TransitionOrderReq(OrderStatus NextStatus, string? Reason = null);
public sealed record UpdateKanbanAutoAcceptReq(
    bool AutoAcceptKanbanOrders,
    bool? AutoAcceptIncludeMarketplaces = null,
    string? AutoAcceptTargetStatus = null);
public sealed record OpenPdvReq(string TerminalCode, decimal OpeningBalance, Guid? StoreUnitId = null);
public sealed record PdvCouponBasketItemReq(Guid? ProductId, Guid? CategoryId, decimal LineSubtotal);
public sealed record ValidatePdvCouponReq(
    string CouponCode,
    decimal BasketGross = 0m,
    string? CustomerIdentifier = null,
    IReadOnlyList<PdvCouponBasketItemReq>? Items = null);
public sealed record SettlePdvHttpReq(
    Guid CashRegisterSessionId,
    decimal GrossAmount,
    IReadOnlyList<PdvPaymentAllocationInput> Payments,
    Guid? OrderId = null,
    decimal DiscountAmount = 0m,
    string? DiscountReason = null,
    Guid? DiscountApproverUserId = null,
    string? IdempotencyKey = null,
    IReadOnlyList<PitakoOperationsEndpoints.PdvSoldProductCountReq>? SoldProductCounts = null,
    string? CustomerName = null,
    string? CustomerCpf = null,
    string? ItemsSnapshotJson = null,
    string? AppliedCouponCode = null,
    IReadOnlyList<PdvCouponBasketItemReq>? CouponBasketItems = null,
    FulfillmentMode FulfillmentMode = FulfillmentMode.DineIn);
public sealed record ClosePdvReq(decimal CountedCashAmount, string? Notes = null);
public sealed record CreateSectorReq(string Name, Guid? StoreUnitId = null, int DisplayOrder = 0);
public sealed record CreateTableReq(Guid SectorId, string TableCode, int Capacity, string? QrCodeToken = null);
public sealed record QrWaiterCallReq(WaiterCallType CallType, string? Notes = null);
public sealed record RegisterPrinterReq(string Code, string DisplayName, PrinterConnectionKind ConnectionKind, string EndpointOrPort, PaperWidthMm PaperWidthMm = PaperWidthMm.Mm80);
public sealed record CreateFinanceEntryReq(FinancialEntryKind Kind, DreLineCategory DreCategory, string CounterpartyName, string Description, decimal Amount, DateTimeOffset DueDateUtc, string? ReferenceDocument = null, Guid? StoreUnitId = null);
public sealed record SettleFinanceEntryReq(decimal NetPaidAmount, decimal FeeAmount, string PaymentMethod);
public sealed record ConfigureGatewayReq(PaymentGatewayProvider Provider, string MerchantAccountCode, string ApiSecret, decimal MdrPercent, int SettlementDays = 1);
public sealed record ExportReportReq(ReportCategory Category, ReportExportFormat Format, DateTimeOffset? PeriodStartUtc = null, DateTimeOffset? PeriodEndUtc = null);
public sealed record RegisterOfflineTerminalReq(string TerminalCode, string DeviceFingerprint, int CatalogSnapshotVersion = 1, int MaxOfflineHours = 48, Guid? StoreUnitId = null);
public sealed record OfflineSyncReq(Guid TerminalId, IReadOnlyList<OfflineOperationInput> Operations);
