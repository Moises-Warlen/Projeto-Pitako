using System.Globalization;
using System.Text;
using Pitako.Api.Security;
using Pitako.Api.Services;
using Pitako.Modules.Marketplaces.Application.Abstractions;
using Pitako.Modules.Marketplaces.Application.Services;
using Pitako.Modules.Marketplaces.Domain;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Domain;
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

    public sealed record BindIFoodByMerchantReq(
        string MerchantId,
        string? ExternalStoreName = null,
        bool AutoAcceptOrders = true);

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
            IMarketplaceStoreBindingRepository bindRepo,
            ITenantRepository tenantRepo,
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
                return Results.Ok(new { connected = false, message = authRes.Error.Message, merchants = Array.Empty<object>() });

            var merchRes = await ifoodClient.ListMerchantsAsync(cid, csec, ct);
            if (merchRes.IsFailure)
            {
                return Results.Ok(new
                {
                    connected = true,
                    message = "OAuth2 autenticado! (Aviso ao listar lojas: " + merchRes.Error.Message + ")",
                    merchants = Array.Empty<object>()
                });
            }

            var globalBindings = await bindRepo.ListGlobalByProviderAsync(MarketplaceProvider.IFood, ct);
            var tenantsById = (await tenantRepo.ListAllAsync(ct)).ToDictionary(t => t.Id);
            var bindingByMerchant = globalBindings
                .GroupBy(b => b.ExternalMerchantId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var enriched = merchRes.Value.Select(m =>
            {
                Tenant? owner = null;
                if (bindingByMerchant.TryGetValue(m.Id, out var b))
                    tenantsById.TryGetValue(b.TenantId, out owner);
                return new
                {
                    m.Id,
                    m.Name,
                    m.CorporateName,
                    m.Status,
                    boundStoreName = owner?.TradeName,
                    boundStoreSlug = owner?.Slug
                };
            }).ToList();

            return Results.Ok(new
            {
                connected = true,
                message = $"Conectado ao iFood! {enriched.Count} loja(s) autorizada(s) encontrada(s).",
                merchants = enriched
            });
        });

        var storeIfood = v1.MapGroup("/marketplaces/ifood");

        storeIfood.MapPost("/inherit-platform", async (
            ApiSecurityGuard guard,
            IFoodIntegrationCoordinator coordinator,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, PermissionAction.Edit, ct);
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
            ITenantRepository tenantRepo,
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

            var globalBindings = await bindRepo.ListGlobalByProviderAsync(MarketplaceProvider.IFood, ct);
            var boundToOtherTenantIds = globalBindings
                .Where(b => b.TenantId != user!.TenantId)
                .Select(b => b.ExternalMerchantId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var boundHereIds = globalBindings
                .Where(b => b.TenantId == user!.TenantId)
                .Select(b => b.ExternalMerchantId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var platformCfg = await coordinator.ResolveGlobalCredentialsAsync(ct);
            var usingSharedPlatformApp = platformCfg.Configured &&
                string.Equals(targetAcc.ClientOrMerchantIdentifier.Trim(), platformCfg.ClientId.Trim(), StringComparison.OrdinalIgnoreCase);
            var restrictedProductionDiscovery = usingSharedPlatformApp &&
                string.Equals(platformCfg.Mode, "PRODUCTION", StringComparison.OrdinalIgnoreCase);

            var currentTenant = user!.TenantId.HasValue ? await tenantRepo.FindByIdAsync(user.TenantId.Value, ct) : null;

            var filteredMerchants = merchRes.Value
                .Where(m => !boundToOtherTenantIds.Contains(m.Id))
                .Where(m =>
                {
                    if (!restrictedProductionDiscovery)
                        return true;
                    if (boundHereIds.Contains(m.Id))
                        return true;
                    return currentTenant is not null && MerchantLikelyBelongsToTenant(m, currentTenant);
                })
                .Select(m => new
                {
                    m.Id,
                    m.Name,
                    m.CorporateName,
                    m.Status,
                    alreadyBound = boundHereIds.Contains(m.Id)
                })
                .ToList();

            return Results.Ok(new
            {
                accountId = targetAcc.Id,
                accountLabel = targetAcc.AccountLabel,
                clientId = targetAcc.ClientOrMerchantIdentifier,
                restrictedProductionDiscovery,
                discoveryHint = restrictedProductionDiscovery
                    ? "Modo Produção com App Global ativo: lojas de outros clientes ficam ocultas por privacidade. Informe abaixo o Merchant ID oficial da loja iFood para vincular."
                    : null,
                merchants = filteredMerchants
            });
        });

        storeIfood.MapPost("/bind-by-merchant-id", async (
            BindIFoodByMerchantReq req,
            ApiSecurityGuard guard,
            IFoodIntegrationCoordinator coordinator,
            MarketplaceHubService hubSvc,
            IMarketplaceStoreBindingRepository bindRepo,
            ISecretProtector secretProtector,
            IIFoodPlatformClient ifoodClient,
            ITenantRepository tenantRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var cleanMerchantId = (req.MerchantId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(cleanMerchantId))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("IFood.MerchantRequired", "Informe o Merchant ID (UUID) da loja no iFood."));

            var targetAcc = await coordinator.EnsureEffectiveIFoodAccountForCurrentTenantAsync(user!.TenantId!.Value, ct);
            if (targetAcc is null)
                return ApiSecurityGuard.ProblemFromError(Error.Conflict("IFood.AccountRequired", "Conecte o Client ID e Client Secret do iFood nesta loja (ou configure o App Global no /master)."));

            var existingGlobal = await bindRepo.FindGlobalByProviderAndMerchantAsync(MarketplaceProvider.IFood, cleanMerchantId, ct);
            if (existingGlobal is not null)
            {
                if (existingGlobal.TenantId == user.TenantId)
                    return ApiSecurityGuard.ProblemFromError(Error.Conflict("Marketplace.DuplicateStoreBinding", $"Esta loja iFood ({cleanMerchantId}) já está vinculada aqui."));
                return ApiSecurityGuard.ProblemFromError(Error.Conflict("Marketplace.MerchantAlreadyBoundToAnotherStore", $"Este Merchant ID ({cleanMerchantId}) já está vinculado a outro estabelecimento no Pitako."));
            }

            var resolvedName = string.IsNullOrWhiteSpace(req.ExternalStoreName) ? null : req.ExternalStoreName.Trim();
            if (Guid.TryParse(targetAcc.ClientOrMerchantIdentifier.Trim(), out _) && Guid.TryParse(cleanMerchantId, out _))
            {
                var secret = secretProtector.Unprotect(targetAcc.EncryptedCredentialsBlob);
                var verifyRes = await ifoodClient.GetMerchantByIdAsync(targetAcc.ClientOrMerchantIdentifier, secret, cleanMerchantId, ct);
                if (verifyRes.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(verifyRes.Error);

                resolvedName ??= verifyRes.Value.Name;
            }

            if (string.IsNullOrWhiteSpace(resolvedName))
            {
                var tenant = user.TenantId.HasValue ? await tenantRepo.FindByIdAsync(user.TenantId.Value, ct) : null;
                resolvedName = !string.IsNullOrWhiteSpace(tenant?.TradeName) ? $"{tenant.TradeName} (iFood)" : $"Loja iFood ({cleanMerchantId})";
            }

            var bindRes = await hubSvc.BindExternalStoreAsync(
                user,
                targetAcc.Id,
                cleanMerchantId,
                resolvedName,
                null,
                req.AutoAcceptOrders,
                ct);

            if (bindRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(bindRes.Error);

            var b = bindRes.Value;
            return Results.Created($"/api/v1/marketplaces/bindings/{b.Id}", new
            {
                b.Id,
                b.PartnerAccountId,
                provider = (int)b.Provider,
                providerName = b.Provider.ToString(),
                b.ExternalMerchantId,
                b.ExternalStoreName,
                status = b.Status.ToString(),
                b.AutoAcceptOrders
            });
        });

        storeIfood.MapPost("/test-oauth", async (
            TestIFoodOAuthReq? req,
            ApiSecurityGuard guard,
            IFoodIntegrationCoordinator coordinator,
            ITenantRepository tenantRepo,
            IMarketplacePartnerAccountRepository accRepo,
            IMarketplaceStoreBindingRepository bindRepo,
            ISecretProtector secretProtector,
            IIFoodPlatformClient ifoodClient,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, PermissionAction.Edit, ct);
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
            IReadOnlyList<IFoodMerchantSummary> visibleMerchants = Array.Empty<IFoodMerchantSummary>();
            if (merchRes.IsSuccess)
            {
                var globalBindings = await bindRepo.ListGlobalByProviderAsync(MarketplaceProvider.IFood, ct);
                var boundToOtherTenantIds = globalBindings
                    .Where(b => b.TenantId != user!.TenantId)
                    .Select(b => b.ExternalMerchantId)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var boundHereIds = globalBindings
                    .Where(b => b.TenantId == user!.TenantId)
                    .Select(b => b.ExternalMerchantId)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var platformCfg = await coordinator.ResolveGlobalCredentialsAsync(ct);
                var usingSharedPlatformApp = platformCfg.Configured &&
                    string.Equals(cid, platformCfg.ClientId.Trim(), StringComparison.OrdinalIgnoreCase);
                var restrictedProductionDiscovery = usingSharedPlatformApp &&
                    string.Equals(platformCfg.Mode, "PRODUCTION", StringComparison.OrdinalIgnoreCase);
                var currentTenant = user!.TenantId.HasValue ? await tenantRepo.FindByIdAsync(user.TenantId.Value, ct) : null;

                visibleMerchants = merchRes.Value
                    .Where(m => !boundToOtherTenantIds.Contains(m.Id))
                    .Where(m =>
                    {
                        if (!restrictedProductionDiscovery)
                            return true;
                        if (boundHereIds.Contains(m.Id))
                            return true;
                        return currentTenant is not null && MerchantLikelyBelongsToTenant(m, currentTenant);
                    })
                    .ToList();
            }

            return Results.Ok(new
            {
                connected = true,
                accountId = usedAccId,
                message = merchRes.IsSuccess
                    ? $"Conectado ao iFood! {visibleMerchants.Count} loja(s) disponível(is) para vincular."
                    : "Token OAuth2 iFood válido! " + merchRes.Error.Message,
                merchants = visibleMerchants
            });
        });

        storeIfood.MapPost("/sync-now", async (
            ApiSecurityGuard guard,
            IFoodIntegrationCoordinator coordinator,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, PermissionAction.Edit, ct);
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
        }).RequireRateLimiting("webhook-ingress");
    }

    public static string ResolvePublicApiUrl(IConfiguration configuration, HttpContext http)
    {
        var configured = configuration["PublicApiBaseUrl"] ?? configuration["API_PUBLIC_URL"];
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.Trim().TrimEnd('/');

        return $"{http.Request.Scheme}://{http.Request.Host}";
    }

    private static bool MerchantLikelyBelongsToTenant(IFoodMerchantSummary merchant, Tenant tenant)
    {
        static string Norm(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            var formD = s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(formD.Length);
            foreach (var ch in formD)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(ch))
                    sb.Append(ch);
            }
            return sb.ToString();
        }

        var cnpjDigits = new string((tenant.Cnpj.Digits ?? string.Empty).Where(char.IsDigit).ToArray());
        var merchText = $"{merchant.Name} {merchant.CorporateName}";
        if (!string.IsNullOrWhiteSpace(cnpjDigits) && new string(merchText.Where(char.IsDigit).ToArray()).Contains(cnpjDigits, StringComparison.Ordinal))
            return true;

        var tradeNorm = Norm(tenant.TradeName);
        var legalNorm = Norm(tenant.LegalName);
        var merchNorm = Norm(merchText);
        if (string.IsNullOrWhiteSpace(merchNorm)) return false;

        return (!string.IsNullOrWhiteSpace(tradeNorm) && tradeNorm.Length >= 4 && merchNorm.Contains(tradeNorm, StringComparison.Ordinal)) ||
               (!string.IsNullOrWhiteSpace(legalNorm) && legalNorm.Length >= 4 && merchNorm.Contains(legalNorm, StringComparison.Ordinal));
    }
}
