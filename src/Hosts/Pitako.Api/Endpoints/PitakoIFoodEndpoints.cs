using System.Text;
using Pitako.Api.Security;
using Pitako.Api.Services;
using Pitako.Modules.Marketplaces.Application.Abstractions;
using Pitako.Modules.Marketplaces.Domain;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Security.Domain;
using Pitako.SharedKernel.Results;

namespace Pitako.Api.Endpoints;

public static class PitakoIFoodEndpoints
{
    public sealed record SaveMasterIFoodReq(
        string? ClientId,
        string? ClientSecret,
        string? AccountLabel,
        string? Mode,
        bool? ApplyToExistingStores = true);

    public sealed record TestIFoodOAuthReq(
        Guid? AccountId = null,
        string? ClientId = null,
        string? ClientSecret = null);

    public static void MapIFoodEndpoints(RouteGroupBuilder v1)
    {
        var masterIfood = v1.MapGroup("/master/marketplaces/ifood");

        masterIfood.MapGet("", async (
            ApiSecurityGuard guard,
            IFoodIntegrationCoordinator coordinator,
            IMarketplaceStoreBindingRepository bindRepo,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;

            var cfg = await coordinator.ResolveGlobalCredentialsAsync(ct);
            var bindings = await bindRepo.ListGlobalByProviderAsync(MarketplaceProvider.IFood, ct);
            var apiBase = ResolvePublicApiUrl(configuration, http);

            return Results.Ok(new
            {
                configured = cfg.Configured,
                source = cfg.Source,
                clientId = cfg.ClientId,
                maskedSecret = cfg.MaskedSecret,
                accountLabel = cfg.AccountLabel,
                mode = cfg.Mode,
                updatedAtUtc = cfg.UpdatedAtUtc,
                centralizedWebhookUrl = $"{apiBase}/api/v1/public/webhooks/marketplaces/ifood",
                perStoreWebhookTemplate = $"{apiBase}/api/v1/public/webhooks/marketplaces/ifood/{{slug-da-loja}}",
                totalBoundStores = bindings.Count
            });
        });

        masterIfood.MapPut("", async (
            SaveMasterIFoodReq req,
            ApiSecurityGuard guard,
            IFoodIntegrationCoordinator coordinator,
            IIFoodPlatformClient ifoodClient,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Administer, ct);
            if (err is not null) return err;

            try
            {
                var saved = await coordinator.SaveGlobalPlatformCredentialsAsync(req.ClientId, req.ClientSecret, req.AccountLabel, req.Mode, ct);
                var backfilled = saved.Configured && (req.ApplyToExistingStores ?? true)
                    ? await coordinator.BackfillInheritedAccountToAllExistingStoresAsync(ct)
                    : 0;

                bool? oauthConnected = null;
                string? oauthMessage = null;
                var merchants = Array.Empty<IFoodMerchantSummary>();
                if (saved.Configured && Guid.TryParse(saved.ClientId, out _))
                {
                    var authRes = await ifoodClient.AuthenticateAsync(saved.ClientId, saved.ClientSecret, ct);
                    oauthConnected = authRes.IsSuccess;
                    oauthMessage = authRes.IsSuccess ? "OAuth2 iFood autenticado com sucesso!" : authRes.Error.Message;
                    if (authRes.IsSuccess)
                    {
                        var merchRes = await ifoodClient.ListMerchantsAsync(saved.ClientId, saved.ClientSecret, ct);
                        if (merchRes.IsSuccess)
                            merchants = [.. merchRes.Value];
                    }
                }

                var apiBase = ResolvePublicApiUrl(configuration, http);
                return Results.Ok(new
                {
                    saved = true,
                    configured = saved.Configured,
                    source = saved.Source,
                    clientId = saved.ClientId,
                    maskedSecret = saved.MaskedSecret,
                    accountLabel = saved.AccountLabel,
                    mode = saved.Mode,
                    updatedAtUtc = saved.UpdatedAtUtc,
                    backfilledStoresCount = backfilled,
                    oauthConnected,
                    oauthMessage,
                    merchants,
                    centralizedWebhookUrl = $"{apiBase}/api/v1/public/webhooks/marketplaces/ifood"
                });
            }
            catch (InvalidOperationException ex)
            {
                return ApiSecurityGuard.ProblemFromError(Error.Validation("IFood.InvalidGlobalConfig", ex.Message));
            }
        });

        masterIfood.MapPost("/test", async (
            TestIFoodOAuthReq? req,
            ApiSecurityGuard guard,
            IFoodIntegrationCoordinator coordinator,
            IIFoodPlatformClient ifoodClient,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;

            var saved = await coordinator.ResolveGlobalCredentialsAsync(ct);
            var cid = !string.IsNullOrWhiteSpace(req?.ClientId) ? req.ClientId.Trim() : saved.ClientId;
            var csec = !string.IsNullOrWhiteSpace(req?.ClientSecret) ? req.ClientSecret.Trim() : saved.ClientSecret;

            if (string.IsNullOrWhiteSpace(cid) || string.IsNullOrWhiteSpace(csec))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("IFood.CredentialsMissing", "Salve ou informe Client ID e Client Secret para testar."));

            var authRes = await ifoodClient.AuthenticateAsync(cid, csec, ct);
            if (authRes.IsFailure)
                return Results.Ok(new { connected = false, message = authRes.Error.Message, merchants = Array.Empty<IFoodMerchantSummary>() });

            var merchRes = await ifoodClient.ListMerchantsAsync(cid, csec, ct);
            return Results.Ok(new
            {
                connected = true,
                message = merchRes.IsSuccess
                    ? $"Conectado ao iFood! {merchRes.Value.Count} loja(s) autorizada(s) encontrada(s)."
                    : "OAuth2 autenticado! (Aviso ao listar lojas: " + merchRes.Error.Message + ")",
                merchants = merchRes.IsSuccess ? merchRes.Value : []
            });
        });

        var storeIfood = v1.MapGroup("/marketplaces/ifood");

        storeIfood.MapPost("/inherit-platform", async (
            ApiSecurityGuard guard,
            IFoodIntegrationCoordinator coordinator,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, ct);
            if (err is not null) return err;

            var globalCfg = await coordinator.ResolveGlobalCredentialsAsync(ct);
            if (!globalCfg.Configured)
                return ApiSecurityGuard.ProblemFromError(Error.Conflict("IFood.GlobalAppNotConfigured", "A plataforma Master ainda não configurou o App Global iFood. Cole o Client ID e Secret da loja manualmente."));

            var acc = await coordinator.EnsureEffectiveIFoodAccountForCurrentTenantAsync(user!.TenantId!.Value, ct);
            if (acc is null)
                return ApiSecurityGuard.ProblemFromError(Error.Conflict("IFood.InheritFailed", "Não foi possível herdar a conta iFood da plataforma para esta loja."));

            return Results.Ok(new
            {
                inherited = true,
                accountId = acc.Id,
                accountLabel = acc.AccountLabel,
                clientId = acc.ClientOrMerchantIdentifier,
                mode = globalCfg.Mode
            });
        });

        storeIfood.MapGet("/merchants", async (
            Guid? accountId,
            ApiSecurityGuard guard,
            IFoodIntegrationCoordinator coordinator,
            IMarketplacePartnerAccountRepository accRepo,
            IMarketplaceStoreBindingRepository bindRepo,
            ISecretProtector secretProtector,
            IIFoodPlatformClient ifoodClient,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, PermissionAction.View, ct);
            if (err is not null) return err;

            var accounts = await accRepo.ListAllAsync(ct);
            var targetAcc = accountId.HasValue
                ? accounts.FirstOrDefault(a => a.Id == accountId.Value && a.Provider == MarketplaceProvider.IFood)
                : accounts.FirstOrDefault(a => a.Provider == MarketplaceProvider.IFood && a.IsActive);

            if (targetAcc is null)
                targetAcc = await coordinator.EnsureEffectiveIFoodAccountForCurrentTenantAsync(user!.TenantId!.Value, ct);

            if (targetAcc is null)
                return ApiSecurityGuard.ProblemFromError(Error.Conflict("IFood.AccountRequired", "Conecte o Client ID e Client Secret do iFood nesta loja (ou configure o App Global no /master)."));

            var secret = secretProtector.Unprotect(targetAcc.EncryptedCredentialsBlob);
            var merchRes = await ifoodClient.ListMerchantsAsync(targetAcc.ClientOrMerchantIdentifier, secret, ct);
            if (merchRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(merchRes.Error);

            var existingBindings = await bindRepo.ListAllAsync(ct);
            var boundByMerchant = existingBindings
                .Where(b => b.Provider == MarketplaceProvider.IFood)
                .ToDictionary(b => b.ExternalMerchantId, StringComparer.OrdinalIgnoreCase);

            return Results.Ok(new
            {
                accountId = targetAcc.Id,
                accountLabel = targetAcc.AccountLabel,
                clientId = targetAcc.ClientOrMerchantIdentifier,
                merchants = merchRes.Value.Select(m => new
                {
                    m.Id,
                    m.Name,
                    m.CorporateName,
                    m.Status,
                    alreadyBound = boundByMerchant.ContainsKey(m.Id)
                })
            });
        });

        storeIfood.MapPost("/test-oauth", async (
            TestIFoodOAuthReq? req,
            ApiSecurityGuard guard,
            IFoodIntegrationCoordinator coordinator,
            IMarketplacePartnerAccountRepository accRepo,
            ISecretProtector secretProtector,
            IIFoodPlatformClient ifoodClient,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, ct);
            if (err is not null) return err;

            string cid;
            string csec;
            Guid? usedAccId = req?.AccountId;

            if (!string.IsNullOrWhiteSpace(req?.ClientId) && !string.IsNullOrWhiteSpace(req?.ClientSecret))
            {
                cid = req.ClientId.Trim();
                csec = req.ClientSecret.Trim();
            }
            else
            {
                var accounts = await accRepo.ListAllAsync(ct);
                var target = usedAccId.HasValue
                    ? accounts.FirstOrDefault(a => a.Id == usedAccId.Value)
                    : accounts.FirstOrDefault(a => a.Provider == MarketplaceProvider.IFood && a.IsActive);

                target ??= await coordinator.EnsureEffectiveIFoodAccountForCurrentTenantAsync(user!.TenantId!.Value, ct);
                if (target is null)
                    return ApiSecurityGuard.ProblemFromError(Error.Validation("IFood.CredentialsMissing", "Conecte ou herde uma conta iFood primeiro."));

                usedAccId = target.Id;
                cid = target.ClientOrMerchantIdentifier;
                csec = secretProtector.Unprotect(target.EncryptedCredentialsBlob);
            }

            var authRes = await ifoodClient.AuthenticateAsync(cid, csec, ct);
            if (authRes.IsFailure)
                return Results.Ok(new { connected = false, accountId = usedAccId, message = authRes.Error.Message, merchants = Array.Empty<IFoodMerchantSummary>() });

            var merchRes = await ifoodClient.ListMerchantsAsync(cid, csec, ct);
            return Results.Ok(new
            {
                connected = true,
                accountId = usedAccId,
                message = merchRes.IsSuccess
                    ? $"Conectado ao iFood! {merchRes.Value.Count} loja(s) disponível(is) para vincular."
                    : "Token OAuth2 iFood válido! " + merchRes.Error.Message,
                merchants = merchRes.IsSuccess ? merchRes.Value : []
            });
        });

        storeIfood.MapPost("/sync-now", async (
            ApiSecurityGuard guard,
            IFoodIntegrationCoordinator coordinator,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, ct);
            if (err is not null) return err;

            var res = await coordinator.PollAndIngestForTenantAsync(user!.TenantId!.Value, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            return Results.Ok(new
            {
                synced = true,
                receivedEvents = res.Value.ReceivedCount,
                createdOrders = res.Value.ProcessedOrdersCount,
                ignoredDuplicates = res.Value.IgnoredDuplicatesCount,
                createdOrderNumbers = res.Value.CreatedOrderNumbers
            });
        });

        // Endpoint público CENTRALIZADO do Aplicativo iFood (recebe KEEPALIVE e eventos de TODAS as lojas via merchantId)
        v1.MapPost("/public/webhooks/marketplaces/ifood", async (
            IFoodIntegrationCoordinator coordinator,
            HttpContext http,
            CancellationToken ct) =>
        {
            using var reader = new StreamReader(http.Request.Body, Encoding.UTF8);
            var rawBody = await reader.ReadToEndAsync(ct);

            var merchantId = http.Request.Headers["X-Merchant-Id"].FirstOrDefault();
            var eventId = http.Request.Headers["X-Event-Id"].FirstOrDefault();
            var signature = http.Request.Headers["X-IFood-Signature"].FirstOrDefault()
                ?? http.Request.Headers["X-Hub-Signature-256"].FirstOrDefault()
                ?? http.Request.Headers["X-Signature"].FirstOrDefault();

            var res = await coordinator.ProcessIFoodWebhookPayloadAsync(rawBody, explicitSlug: null, merchantId, eventId, signature, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            return Results.Ok(new
            {
                status = "ok",
                received = res.Value.ReceivedCount,
                keepAlive = res.Value.KeepAliveCount,
                processedOrders = res.Value.ProcessedOrdersCount,
                ignoredDuplicates = res.Value.IgnoredDuplicatesCount,
                createdOrderNumbers = res.Value.CreatedOrderNumbers
            });
        });
    }

    public static string ResolvePublicApiUrl(IConfiguration configuration, HttpContext http)
    {
        var configured = configuration["PublicApiBaseUrl"] ?? configuration["API_PUBLIC_URL"];
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.Trim().TrimEnd('/');

        return $"{http.Request.Scheme}://{http.Request.Host}";
    }
}
