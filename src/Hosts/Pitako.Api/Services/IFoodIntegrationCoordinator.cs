using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pitako.Api.Endpoints;
using Pitako.Modules.Catalog.Application.Abstractions;
using Pitako.Modules.Catalog.Application.Services;
using Pitako.Modules.Inventory.Application.Abstractions;
using Pitako.Modules.Marketplaces.Application.Abstractions;
using Pitako.Modules.Marketplaces.Application.Connectors;
using Pitako.Modules.Marketplaces.Application.Services;
using Pitako.Modules.Marketplaces.Domain;
using Pitako.Modules.Marketplaces.Infrastructure.Gateways;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Orders.Application.Abstractions;
using Pitako.Modules.Orders.Domain;
using Pitako.Modules.Printing.Application.Abstractions;
using Pitako.Modules.Printing.Domain;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Api.Services;

public sealed record PlatformIFoodCredentialsDto(
    bool Configured,
    string Source,
    string ClientId,
    string ClientSecret,
    string MaskedSecret,
    string AccountLabel,
    string Mode,
    DateTimeOffset? UpdatedAtUtc);

public sealed record IFoodWebhookBatchResult(
    int ReceivedCount,
    int ProcessedOrdersCount,
    int KeepAliveCount,
    int IgnoredDuplicatesCount,
    IReadOnlyList<string> CreatedOrderNumbers);

/// <summary>
/// Coordenador central da integração oficial iFood no Pitako:
/// - Gerencia app global da plataforma (Master) com herança automática para lojas existentes e novas;
/// - Autentica OAuth2, descobre merchants autorizados e executa polling + acknowledgment;
/// - Processa webhook centralizado (/ifood) e por loja (/ifood/{slug}) incluindo KEEPALIVE e hidratação de pedido completo;
/// - Sincroniza transições do Kanban (/pedidos) e auto-imprime no Pitako.LocalAgent quando pareado.
/// </summary>
public sealed class IFoodIntegrationCoordinator(
    IGlobalSettingRepository settingRepo,
    ITenantRepository tenantRepo,
    ITenantContextSetter tenantSetter,
    IMarketplacePartnerAccountRepository accRepo,
    IMarketplaceStoreBindingRepository bindRepo,
    IMarketplaceInboundEventRepository eventRepo,
    ISecretProtector secretProtector,
    MarketplaceConnectorRegistry connectorRegistry,
    IIFoodPlatformClient ifoodClient,
    IOrderRepository orderRepo,
    IProductRepository productRepo,
    CatalogManagementService catalogSvc,
    IInventoryOrderDeductionService inventoryDeduction,
    IOrderRealtimeNotifier realtimeNotifier,
    IPrinterProfileRepository printerRepo,
    IPrintJobRepository printJobRepo,
    IStorePrintIdentityProvider printIdentityProvider,
    IConfiguration configuration,
    IClock clock,
    ILogger<IFoodIntegrationCoordinator> logger)
{
    public const string GlobalIFoodConfigKey = "platform_ifood_app:config";
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private sealed class StoredGlobalIFoodPayload
    {
        public string ClientId { get; set; } = string.Empty;
        public string EncryptedSecret { get; set; } = string.Empty;
        public string MaskedSecret { get; set; } = string.Empty;
        public string AccountLabel { get; set; } = "App Centralizado iFood (Pitako)";
        public string Mode { get; set; } = "TEST";
        public DateTimeOffset? UpdatedAtUtc { get; set; }
    }

    public async Task<PlatformIFoodCredentialsDto> ResolveGlobalCredentialsAsync(CancellationToken ct = default)
    {
        var setting = await settingRepo.FindByKeyAsync(GlobalIFoodConfigKey, ct);
        if (setting is not null && !string.IsNullOrWhiteSpace(setting.Value))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<StoredGlobalIFoodPayload>(setting.Value, JsonOpts);
                if (parsed is not null &&
                    !string.IsNullOrWhiteSpace(parsed.ClientId) &&
                    !string.IsNullOrWhiteSpace(parsed.EncryptedSecret))
                {
                    var plainSecret = secretProtector.Unprotect(parsed.EncryptedSecret);
                    if (!string.IsNullOrWhiteSpace(plainSecret))
                    {
                        return new PlatformIFoodCredentialsDto(
                            Configured: true,
                            Source: "MasterPanel",
                            ClientId: parsed.ClientId.Trim(),
                            ClientSecret: plainSecret.Trim(),
                            MaskedSecret: parsed.MaskedSecret,
                            AccountLabel: string.IsNullOrWhiteSpace(parsed.AccountLabel) ? "App Centralizado iFood" : parsed.AccountLabel,
                            Mode: string.IsNullOrWhiteSpace(parsed.Mode) ? "PRODUCTION" : parsed.Mode,
                            UpdatedAtUtc: parsed.UpdatedAtUtc);
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha ao decifrar credencial global iFood do painel Master.");
            }
        }

        var envClientId = configuration["IFOOD_CLIENT_ID"]?.Trim() ?? string.Empty;
        var envClientSecret = configuration["IFOOD_CLIENT_SECRET"]?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(envClientId) && !string.IsNullOrWhiteSpace(envClientSecret))
        {
            return new PlatformIFoodCredentialsDto(
                Configured: true,
                Source: "Environment",
                ClientId: envClientId,
                ClientSecret: envClientSecret,
                MaskedSecret: MaskSecret(envClientSecret),
                AccountLabel: configuration["IFOOD_ACCOUNT_LABEL"]?.Trim() ?? "App iFood (Ambiente)",
                Mode: configuration["IFOOD_ENV_MODE"]?.Trim() ?? "PRODUCTION",
                UpdatedAtUtc: null);
        }

        return new PlatformIFoodCredentialsDto(false, "None", string.Empty, string.Empty, string.Empty, "iFood Não Configurado", "TEST", null);
    }

    public async Task<PlatformIFoodCredentialsDto> SaveGlobalPlatformCredentialsAsync(
        string? clientId,
        string? clientSecret,
        string? accountLabel,
        string? mode,
        CancellationToken ct = default)
    {
        var existing = await ResolveGlobalCredentialsAsync(ct);
        var cleanId = (clientId ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(cleanId))
        {
            await UpsertGlobalSettingAsync(settingRepo, GlobalIFoodConfigKey, string.Empty, "Credencial Global Aplicativo iFood Pitako", true, ct);
            await settingRepo.SaveChangesAsync(ct);
            return await ResolveGlobalCredentialsAsync(ct);
        }

        var cleanSecret = string.IsNullOrWhiteSpace(clientSecret) && existing.Configured && string.Equals(existing.ClientId, cleanId, StringComparison.OrdinalIgnoreCase)
            ? existing.ClientSecret
            : (clientSecret ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(cleanSecret))
        {
            throw new InvalidOperationException("Informe o Client Secret do aplicativo iFood.");
        }

        var cleanMode = string.Equals(mode?.Trim(), "PRODUCTION", StringComparison.OrdinalIgnoreCase) ? "PRODUCTION" : "TEST";
        var cleanLabel = string.IsNullOrWhiteSpace(accountLabel)
            ? (cleanMode == "PRODUCTION" ? "App Centralizado iFood (Produção)" : "App Teste iFood (Homologação)")
            : accountLabel.Trim();

        var stored = new StoredGlobalIFoodPayload
        {
            ClientId = cleanId,
            EncryptedSecret = secretProtector.Protect(cleanSecret),
            MaskedSecret = MaskSecret(cleanSecret),
            AccountLabel = cleanLabel,
            Mode = cleanMode,
            UpdatedAtUtc = clock.UtcNow
        };

        await UpsertGlobalSettingAsync(
            settingRepo,
            GlobalIFoodConfigKey,
            JsonSerializer.Serialize(stored),
            "Credencial Global Aplicativo iFood Pitako (AES-GCM)",
            isSensitive: true,
            ct);
        await settingRepo.SaveChangesAsync(ct);

        return await ResolveGlobalCredentialsAsync(ct);
    }

    /// <summary>
    /// Garante que a loja atual tenha conta iFood pronta: usa conta própria se existir ou herda automaticamente o app global da plataforma.
    /// </summary>
    public async Task<MarketplacePartnerAccount?> EnsureEffectiveIFoodAccountForCurrentTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        tenantSetter.SetTenant(tenantId, TenantResolutionSource.AuthenticatedSession);

        var accounts = await accRepo.ListAllAsync(ct);
        var own = accounts.FirstOrDefault(a => a.Provider == MarketplaceProvider.IFood && a.IsActive);
        if (own is not null)
            return own;

        var globalCfg = await ResolveGlobalCredentialsAsync(ct);
        if (!globalCfg.Configured)
            return null;

        var actor = User.CreateEstablishmentUser(
            tenantId,
            "Herança Plataforma iFood",
            $"ifood-inherit-{tenantId:N}@pitako.local",
            "IFoodInherit!2026",
            EstablishmentRole.Administrator).Value;

        var protectedSecret = secretProtector.Protect(globalCfg.ClientSecret);
        var createRes = MarketplacePartnerAccount.Create(
            tenantId,
            MarketplaceProvider.IFood,
            $"{globalCfg.AccountLabel} (Herdado)",
            globalCfg.ClientId,
            protectedSecret);

        if (createRes.IsFailure)
            return null;

        _ = actor;
        await accRepo.AddAsync(createRes.Value, ct);
        await accRepo.SaveChangesAsync(ct);
        return createRes.Value;
    }

    public async Task<int> BackfillInheritedAccountToAllExistingStoresAsync(CancellationToken ct = default)
    {
        var globalCfg = await ResolveGlobalCredentialsAsync(ct);
        if (!globalCfg.Configured)
            return 0;

        var tenants = await tenantRepo.ListAllAsync(ct);
        var existingGlobalAccounts = await accRepo.ListGlobalActiveByProviderAsync(MarketplaceProvider.IFood, ct);
        var tenantsWithIfood = existingGlobalAccounts.Select(a => a.TenantId).ToHashSet();

        var createdCount = 0;
        foreach (var tenant in tenants)
        {
            if (tenantsWithIfood.Contains(tenant.Id))
                continue;

            tenantSetter.SetTenant(tenant.Id, TenantResolutionSource.BackgroundJob);
            var res = MarketplacePartnerAccount.Create(
                tenant.Id,
                MarketplaceProvider.IFood,
                $"{globalCfg.AccountLabel} (Herdado)",
                globalCfg.ClientId,
                secretProtector.Protect(globalCfg.ClientSecret));
            if (res.IsSuccess)
            {
                await accRepo.AddAsync(res.Value, ct);
                createdCount++;
            }
        }

        if (createdCount > 0)
            await accRepo.SaveChangesAsync(ct);

        return createdCount;
    }

    public async Task<bool> VerifyWebhookSignatureAsync(
        string rawBody,
        string? signatureHeader,
        MarketplacePartnerAccount? preferredAccount,
        bool allowGlobalFallback = true,
        IReadOnlyCollection<MarketplacePartnerAccount>? scopedEventAccounts = null,
        CancellationToken ct = default)
    {
        var connector = connectorRegistry.GetRequired(MarketplaceProvider.IFood);
        if (string.IsNullOrWhiteSpace(signatureHeader))
            return false;

        if (scopedEventAccounts is { Count: > 0 })
        {
            var globalCfgScoped = await ResolveGlobalCredentialsAsync(ct);
            foreach (var acc in scopedEventAccounts)
            {
                var accSecret = SafeUnprotect(acc.EncryptedCredentialsBlob);
                var matchesAcc = !string.IsNullOrWhiteSpace(accSecret) &&
                    connector.VerifyWebhookSignature(rawBody, signatureHeader, accSecret);
                var usesGlobal = globalCfgScoped.Configured &&
                    string.Equals(acc.ClientOrMerchantIdentifier.Trim(), globalCfgScoped.ClientId.Trim(), StringComparison.OrdinalIgnoreCase);
                var matchesGlobal = usesGlobal &&
                    connector.VerifyWebhookSignature(rawBody, signatureHeader, globalCfgScoped.ClientSecret);

                if (!matchesAcc && !matchesGlobal)
                    return false;
            }
            return true;
        }

        if (preferredAccount is not null)
        {
            var preferredSecret = SafeUnprotect(preferredAccount.EncryptedCredentialsBlob);
            if (!string.IsNullOrWhiteSpace(preferredSecret) &&
                connector.VerifyWebhookSignature(rawBody, signatureHeader, preferredSecret))
            {
                return true;
            }

            if (allowGlobalFallback)
            {
                var globalCfgPref = await ResolveGlobalCredentialsAsync(ct);
                if (globalCfgPref.Configured &&
                    string.Equals(preferredAccount.ClientOrMerchantIdentifier.Trim(), globalCfgPref.ClientId.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    connector.VerifyWebhookSignature(rawBody, signatureHeader, globalCfgPref.ClientSecret))
                {
                    return true;
                }
            }

            return false;
        }

        if (allowGlobalFallback)
        {
            var globalCfg = await ResolveGlobalCredentialsAsync(ct);
            if (globalCfg.Configured && connector.VerifyWebhookSignature(rawBody, signatureHeader, globalCfg.ClientSecret))
                return true;
        }

        return false;
    }

    public async Task<Result<IFoodWebhookBatchResult>> ProcessIFoodWebhookPayloadAsync(
        string rawBody,
        string? explicitSlug,
        string? headerMerchantId,
        string? headerEventId,
        string? signatureHeader,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
            return Result.Failure<IFoodWebhookBatchResult>(Error.Validation("IFood.EmptyBody", "Corpo do webhook iFood vazio."));

        Guid? explicitTenantId = null;
        if (!string.IsNullOrWhiteSpace(explicitSlug))
        {
            var tenant = await tenantRepo.FindBySlugAsync(explicitSlug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return Result.Failure<IFoodWebhookBatchResult>(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            explicitTenantId = tenant.Id;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawBody);
        }
        catch (JsonException ex)
        {
            return Result.Failure<IFoodWebhookBatchResult>(Error.Validation("IFood.InvalidJson", $"JSON inválido no webhook iFood: {ex.Message}"));
        }

        using (doc)
        {
            var events = IFoodHttpApiClient.ParseEventsFromJsonElement(doc.RootElement);
            var isKeepAliveOnly = events.Count == 0 &&
                doc.RootElement.TryGetProperty("fullCode", out var fc) &&
                string.Equals(fc.GetString(), "KEEPALIVE", StringComparison.OrdinalIgnoreCase);

            // Se payload é formato direto simples (simulador interno / orderId na raiz sem events[])
            if (events.Count == 0 && !isKeepAliveOnly)
            {
                var fallbackOrderId = ReadStr(doc.RootElement, "orderId") ?? ReadStr(doc.RootElement, "id") ?? string.Empty;
                var fallbackMerchant = headerMerchantId ?? ReadStr(doc.RootElement, "merchantId") ?? string.Empty;
                var fallbackCode = ReadStr(doc.RootElement, "fullCode") ?? ReadStr(doc.RootElement, "code") ?? "PLACED";
                events.Add(new IFoodPolledEvent(
                    headerEventId ?? $"wh-{Guid.NewGuid():N}",
                    fallbackCode,
                    fallbackCode,
                    fallbackOrderId,
                    fallbackMerchant,
                    clock.UtcNow,
                    rawBody));
            }

            var hasSignature = !string.IsNullOrWhiteSpace(signatureHeader);
            if (!hasSignature)
            {
                return Result.Failure<IFoodWebhookBatchResult>(Error.Unauthorized(
                    "Marketplace.ApiKeyRequired",
                    "Envie o cabeçalho X-IFood-Signature (HMAC-SHA256) no webhook do iFood."));
            }

            MarketplacePartnerAccount? preferredAcc = null;
            List<MarketplacePartnerAccount>? scopedEventAccounts = null;
            var allowGlobalFallback = !explicitTenantId.HasValue;

            if (explicitTenantId.HasValue)
            {
                tenantSetter.SetTenant(explicitTenantId.Value, TenantResolutionSource.PublicStoreSlug);
                preferredAcc = (await accRepo.ListAllAsync(ct)).FirstOrDefault(a => a.Provider == MarketplaceProvider.IFood && a.IsActive);
                allowGlobalFallback = preferredAcc is null;
            }
            else if (!isKeepAliveOnly)
            {
                var merchantIds = events
                    .Select(e => e.MerchantId?.Trim())
                    .Where(m => !string.IsNullOrWhiteSpace(m))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (merchantIds.Count > 0)
                {
                    var accountMap = new Dictionary<Guid, MarketplacePartnerAccount>();
                    foreach (var mid in merchantIds)
                    {
                        var binding = await bindRepo.FindGlobalByProviderAndMerchantAsync(MarketplaceProvider.IFood, mid!, ct);
                        if (binding is null) continue;
                        var acc = await accRepo.FindByIdAsync(binding.PartnerAccountId, ct);
                        if (acc is not null && acc.IsActive)
                            accountMap[acc.Id] = acc;
                    }
                    if (accountMap.Count > 0)
                        scopedEventAccounts = accountMap.Values.ToList();
                }
            }

            var sigOk = await VerifyWebhookSignatureAsync(
                rawBody,
                signatureHeader,
                preferredAcc,
                allowGlobalFallback,
                scopedEventAccounts,
                ct);
            if (!sigOk)
            {
                return Result.Failure<IFoodWebhookBatchResult>(Error.Unauthorized(
                    "Marketplace.InvalidWebhookSignature",
                    "Assinatura X-IFood-Signature inválida para as credenciais iFood configuradas."));
            }

            return await ProcessNormalizedIFoodEventsAsync(events, rawBody, explicitTenantId, ct);
        }
    }

    public async Task<Result<IFoodWebhookBatchResult>> PollAndIngestForTenantAsync(Guid? tenantId, CancellationToken ct = default)
    {
        var globalCfg = await ResolveGlobalCredentialsAsync(ct);
        var bindings = await bindRepo.ListGlobalByProviderAsync(MarketplaceProvider.IFood, ct);
        if (tenantId.HasValue)
            bindings = bindings.Where(b => b.TenantId == tenantId.Value).ToList();

        var accounts = await accRepo.ListGlobalActiveByProviderAsync(MarketplaceProvider.IFood, ct);
        var accountById = accounts.ToDictionary(a => a.Id);

        var credentialGroups = new Dictionary<(string ClientId, string Secret), List<string>>();
        foreach (var binding in bindings)
        {
            if (binding.Status == MarketplaceBindingStatus.Disconnected || !Guid.TryParse(binding.ExternalMerchantId.Trim(), out _))
                continue;

            string clientId;
            string clientSecret;
            if (accountById.TryGetValue(binding.PartnerAccountId, out var acc) &&
                Guid.TryParse(acc.ClientOrMerchantIdentifier.Trim(), out _))
            {
                clientId = acc.ClientOrMerchantIdentifier.Trim();
                clientSecret = SafeUnprotect(acc.EncryptedCredentialsBlob);
            }
            else if (globalCfg.Configured && Guid.TryParse(globalCfg.ClientId, out _))
            {
                clientId = globalCfg.ClientId;
                clientSecret = globalCfg.ClientSecret;
            }
            else
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
                continue;

            var key = (clientId, clientSecret);
            if (!credentialGroups.TryGetValue(key, out var list))
            {
                list = [];
                credentialGroups[key] = list;
            }
            list.Add(binding.ExternalMerchantId.Trim());
        }

        // Também permite testar polling direto com a credencial da plataforma caso ainda não tenha bindings filtrados
        if (credentialGroups.Count == 0 && tenantId.HasValue)
        {
            var eff = await EnsureEffectiveIFoodAccountForCurrentTenantAsync(tenantId.Value, ct);
            if (eff is not null && Guid.TryParse(eff.ClientOrMerchantIdentifier.Trim(), out _))
            {
                var sec = SafeUnprotect(eff.EncryptedCredentialsBlob);
                if (!string.IsNullOrWhiteSpace(sec))
                    credentialGroups[(eff.ClientOrMerchantIdentifier.Trim(), sec)] = [];
            }
        }

        var totalReceived = 0;
        var totalOrders = 0;
        var totalKeepAlives = 0;
        var totalDupes = 0;
        var createdNumbers = new List<string>();

        foreach (var (creds, merchantIds) in credentialGroups)
        {
            var pollRes = await ifoodClient.PollEventsAsync(
                creds.ClientId,
                creds.Secret,
                merchantIds.Count > 0 ? merchantIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList() : null,
                ct);

            if (pollRes.IsFailure)
            {
                logger.LogWarning("Falha no polling iFood para ClientId {ClientId}: {Err}", creds.ClientId, pollRes.Error.Message);
                continue;
            }

            if (pollRes.Value.Count == 0)
                continue;

            var batch = await ProcessNormalizedIFoodEventsAsync(pollRes.Value, null, tenantId, ct);
            if (batch.IsSuccess)
            {
                totalReceived += batch.Value.ReceivedCount;
                totalOrders += batch.Value.ProcessedOrdersCount;
                totalKeepAlives += batch.Value.KeepAliveCount;
                totalDupes += batch.Value.IgnoredDuplicatesCount;
                createdNumbers.AddRange(batch.Value.CreatedOrderNumbers);
            }
        }

        return Result.Success(new IFoodWebhookBatchResult(totalReceived, totalOrders, totalKeepAlives, totalDupes, createdNumbers));
    }

    public async Task<Result<IFoodWebhookBatchResult>> ProcessNormalizedIFoodEventsAsync(
        IReadOnlyList<IFoodPolledEvent> events,
        string? inlineFallbackBody,
        Guid? explicitTenantId,
        CancellationToken ct = default)
    {
        var keepAliveCount = 0;
        var createdOrdersCount = 0;
        var duplicateCount = 0;
        var createdNumbers = new List<string>();
        var ackBuckets = new Dictionary<(string ClientId, string Secret), List<string>>();

        foreach (var ev in events)
        {
            var codeNorm = (string.IsNullOrWhiteSpace(ev.FullCode) ? ev.Code : ev.FullCode).Trim().ToUpperInvariant();
            if (codeNorm == "KEEPALIVE" || codeNorm == "HEARTBEAT")
            {
                keepAliveCount++;
                continue;
            }

            var binding = await ResolveBindingForEventAsync(ev.MerchantId, explicitTenantId, ct);
            if (binding is null)
            {
                logger.LogInformation("Evento iFood {EventId} ({Code}) ignorado: MerchantId '{MerchantId}' sem loja vinculada no Pitako.", ev.Id, codeNorm, ev.MerchantId);
                continue;
            }

            tenantSetter.SetTenant(binding.TenantId, TenantResolutionSource.PublicStoreSlug);

            var account = await accRepo.FindByIdAsync(binding.PartnerAccountId, ct);
            var globalCfg = await ResolveGlobalCredentialsAsync(ct);
            var clientId = account is not null && Guid.TryParse(account.ClientOrMerchantIdentifier.Trim(), out _)
                ? account.ClientOrMerchantIdentifier.Trim()
                : globalCfg.ClientId;
            var clientSecret = account is not null
                ? SafeUnprotect(account.EncryptedCredentialsBlob)
                : globalCfg.ClientSecret;
            if (string.IsNullOrWhiteSpace(clientSecret) && globalCfg.Configured)
                clientSecret = globalCfg.ClientSecret;

            var existingEvent = await eventRepo.FindByExternalEventIdAsync(MarketplaceProvider.IFood, ev.Id, ct);
            if (existingEvent is not null)
            {
                duplicateCount++;
                QueueAck(ackBuckets, clientId, clientSecret, ev.Id);
                continue;
            }

            var utcNow = clock.UtcNow;
            var isCancellationEvent = codeNorm is "CANCELLED" or "ORDER_CANCELLED" or "CANCELLATION_REQUESTED" or "CAN";
            var isPlacedEvent = codeNorm is "PLACED" or "PLC" or "ORDER_CREATED" or "CREATED" or "WEBHOOK_ORDER" or "";

            if (isCancellationEvent)
            {
                await HandleIFoodCancellationEventAsync(binding, ev, codeNorm, utcNow, ct);
                QueueAck(ackBuckets, clientId, clientSecret, ev.Id);
                continue;
            }

            if (!isPlacedEvent)
            {
                // Evento de progresso (CONFIRMED, PREPARATION_STARTED, DISPATCHED, CONCLUDED): registra trilha e envia ack
                var statusEvRes = MarketplaceInboundEvent.Receive(
                    binding.TenantId,
                    MarketplaceProvider.IFood,
                    binding.Id,
                    ev.Id,
                    ev.OrderId,
                    binding.ExternalMerchantId,
                    codeNorm,
                    ev.RawJson,
                    signatureVerified: true,
                    utcNow);
                if (statusEvRes.IsSuccess)
                {
                    statusEvRes.Value.MarkDispatchedOrAcknowledged(MarketplaceOrderSyncStatus.AcknowledgedAtPartner, null, utcNow);
                    await eventRepo.AddAsync(statusEvRes.Value, ct);
                    await eventRepo.SaveChangesAsync(ct);
                }
                QueueAck(ackBuckets, clientId, clientSecret, ev.Id);
                continue;
            }

            // Deduplicação forte por OrderId externo do iFood (impede duplicidade caso webhook e polling rodem juntos)
            var orderIdKey = !string.IsNullOrWhiteSpace(ev.OrderId) ? ev.OrderId.Trim() : ev.Id;
            var alreadyCreatedOrder = await orderRepo.FindByIdempotencyKeyAsync($"mp-IFood-order-{orderIdKey}", ct);
            if (alreadyCreatedOrder is not null)
            {
                duplicateCount++;
                QueueAck(ackBuckets, clientId, clientSecret, ev.Id);
                continue;
            }

            // Hidrata pedido completo da API oficial do iFood quando houver UUID válido; fallback para inline JSON em simulações/testes
            IFoodOrderHydrationDto? hydrated = null;
            var rawCandidate = !string.IsNullOrWhiteSpace(ev.RawJson) && ev.RawJson != "{}" ? ev.RawJson : (inlineFallbackBody ?? "{}");
            var connector = connectorRegistry.GetRequired(MarketplaceProvider.IFood);
            var inlineNorm = connector.NormalizeOrderWebhook(rawCandidate, binding.ExternalMerchantId);

            if (inlineNorm.IsFailure && Guid.TryParse(clientId, out _) && !string.IsNullOrWhiteSpace(clientSecret) && !string.IsNullOrWhiteSpace(ev.OrderId))
            {
                var fetchRes = await ifoodClient.GetOrderDetailsAsync(clientId, clientSecret, ev.OrderId, ct);
                if (fetchRes.IsSuccess)
                    hydrated = fetchRes.Value;
                else
                    logger.LogWarning("Falha ao buscar detalhes do pedido iFood {OrderId}: {Err}", ev.OrderId, fetchRes.Error.Message);
            }

            MarketplaceNormalizedOrderPayload? canonicalPayload = hydrated is not null
                ? new MarketplaceNormalizedOrderPayload(
                    MarketplaceProvider.IFood,
                    hydrated.ExternalOrderId,
                    hydrated.DisplayId,
                    binding.ExternalMerchantId,
                    hydrated.CustomerName,
                    hydrated.CustomerPhone,
                    hydrated.FulfillmentKind,
                    hydrated.DeliveryAddressSummary,
                    hydrated.Items,
                    hydrated.DeliveryFeeAmount,
                    hydrated.DiscountAmount,
                    hydrated.TotalAmount)
                : (inlineNorm.IsSuccess ? inlineNorm.Value : null);

            var inboundRes = MarketplaceInboundEvent.Receive(
                binding.TenantId,
                MarketplaceProvider.IFood,
                binding.Id,
                ev.Id,
                canonicalPayload?.ExternalOrderId ?? orderIdKey,
                binding.ExternalMerchantId,
                codeNorm,
                hydrated?.RawJson ?? rawCandidate,
                signatureVerified: true,
                utcNow);

            if (inboundRes.IsFailure)
                continue;

            var inbound = inboundRes.Value;
            if (canonicalPayload is null)
            {
                inbound.MarkFailed(inlineNorm.IsFailure ? inlineNorm.Error.Message : "Falha ao hidratar pedido iFood.", utcNow);
                await eventRepo.AddAsync(inbound, ct);
                await eventRepo.SaveChangesAsync(ct);
                continue;
            }

            inbound.MarkNormalized(canonicalPayload, JsonSerializer.Serialize(canonicalPayload.Items), utcNow);
            await eventRepo.AddAsync(inbound, ct);
            await eventRepo.SaveChangesAsync(ct);

            var order = await PitakoOperationsEndpoints.DispatchNormalizedMarketplaceOrderAsync(
                binding.TenantId,
                binding,
                inbound,
                canonicalPayload.CustomerName,
                $"Pedido iFood #{canonicalPayload.ExternalShortCode}",
                Math.Max(0m, canonicalPayload.TotalAmount - canonicalPayload.DeliveryFeeAmount),
                Math.Max(0m, canonicalPayload.DeliveryFeeAmount),
                orderRepo,
                productRepo,
                catalogSvc,
                inventoryDeduction,
                settingRepo,
                realtimeNotifier,
                clock,
                ct,
                canonicalPayload.CustomerPhone,
                canonicalPayload.DeliveryAddressSummary,
                hydrated?.PaymentMethodLabel ?? "iFood Online",
                customOrderIdempotencyKey: $"mp-IFood-order-{orderIdKey}");

            inbound.MarkDispatchedOrAcknowledged(MarketplaceOrderSyncStatus.AcknowledgedAtPartner, order.Id, clock.UtcNow);
            binding.Reconnect(clock.UtcNow);
            await eventRepo.SaveChangesAsync(ct);
            await bindRepo.SaveChangesAsync(ct);

            await TryEnqueueAutoPrintForLocalAgentAsync(binding.TenantId, order, ct);

            if ((order.Status is OrderStatus.Accepted or OrderStatus.InPreparation || binding.AutoAcceptOrders) &&
                Guid.TryParse(clientId, out _) &&
                !string.IsNullOrWhiteSpace(clientSecret) &&
                !string.IsNullOrWhiteSpace(canonicalPayload.ExternalOrderId))
            {
                var confirmRes = await ifoodClient.ExecuteOrderStatusTransitionAsync(
                    clientId, clientSecret, canonicalPayload.ExternalOrderId, "confirm", null, ct);
                if (confirmRes.IsFailure)
                    logger.LogWarning("Auto-aceite no iFood para pedido {OrderId} falhou: {Err}", canonicalPayload.ExternalOrderId, confirmRes.Error.Message);
            }

            QueueAck(ackBuckets, clientId, clientSecret, ev.Id);
            createdOrdersCount++;
            createdNumbers.Add(order.OrderNumber);
        }

        foreach (var (creds, ids) in ackBuckets)
        {
            if (Guid.TryParse(creds.ClientId, out _) && !string.IsNullOrWhiteSpace(creds.Secret) && ids.Count > 0)
            {
                var ackRes = await ifoodClient.AcknowledgeEventsAsync(creds.ClientId, creds.Secret, ids, ct);
                if (ackRes.IsFailure)
                    logger.LogWarning("Falha ao enviar acknowledgment iFood: {Err}", ackRes.Error.Message);
            }
        }

        return Result.Success(new IFoodWebhookBatchResult(events.Count, createdOrdersCount, keepAliveCount, duplicateCount, createdNumbers));
    }

    public async Task SyncKanbanTransitionToIFoodAsync(Order order, OrderStatus nextStatus, string? reason, CancellationToken ct = default)
    {
        if (order.Channel != OrderChannel.Marketplace)
            return;

        tenantSetter.SetTenant(order.TenantId, TenantResolutionSource.AuthenticatedSession);
        var inbound = await eventRepo.FindByInternalOrderIdAsync(order.Id, ct);
        if (inbound is null || inbound.Provider != MarketplaceProvider.IFood || !inbound.StoreBindingId.HasValue)
            return;

        var binding = await bindRepo.FindByIdAsync(inbound.StoreBindingId.Value, ct);
        if (binding is null)
            return;

        var account = await accRepo.FindByIdAsync(binding.PartnerAccountId, ct);
        var globalCfg = await ResolveGlobalCredentialsAsync(ct);

        var clientId = account is not null && Guid.TryParse(account.ClientOrMerchantIdentifier.Trim(), out _)
            ? account.ClientOrMerchantIdentifier.Trim()
            : globalCfg.ClientId;
        var clientSecret = account is not null
            ? SafeUnprotect(account.EncryptedCredentialsBlob)
            : globalCfg.ClientSecret;
        if (string.IsNullOrWhiteSpace(clientSecret) && globalCfg.Configured)
            clientSecret = globalCfg.ClientSecret;

        if (!Guid.TryParse(clientId, out _) || string.IsNullOrWhiteSpace(clientSecret))
            return;

        var ifoodAction = nextStatus switch
        {
            OrderStatus.Accepted => "confirm",
            OrderStatus.InPreparation => "startPreparation",
            OrderStatus.Ready => "readyToPickup",
            OrderStatus.Dispatched => "dispatch",
            OrderStatus.Cancelled => "requestCancellation",
            _ => string.Empty
        };

        if (string.IsNullOrEmpty(ifoodAction))
            return;

        var res = await ifoodClient.ExecuteOrderStatusTransitionAsync(
            clientId,
            clientSecret,
            inbound.ExternalOrderId,
            ifoodAction,
            reason,
            ct);

        if (res.IsFailure)
        {
            logger.LogWarning(
                "Não foi possível sincronizar transição {Status} -> {IFoodAction} do pedido iFood {ExternalOrderId}: {Err}",
                nextStatus, ifoodAction, inbound.ExternalOrderId, res.Error.Message);
        }
    }

    private async Task<MarketplaceStoreBinding?> ResolveBindingForEventAsync(string merchantId, Guid? explicitTenantId, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(merchantId))
        {
            var foundGlobal = await bindRepo.FindGlobalByProviderAndMerchantAsync(MarketplaceProvider.IFood, merchantId.Trim(), ct);
            if (foundGlobal is not null)
            {
                if (explicitTenantId.HasValue && foundGlobal.TenantId != explicitTenantId.Value)
                    return null;
                return foundGlobal;
            }
        }

        if (explicitTenantId.HasValue)
        {
            tenantSetter.SetTenant(explicitTenantId.Value, TenantResolutionSource.PublicStoreSlug);
            var tenantBindings = await bindRepo.ListAllAsync(ct);
            return tenantBindings.FirstOrDefault(b => b.Provider == MarketplaceProvider.IFood);
        }

        return null;
    }

    private async Task HandleIFoodCancellationEventAsync(
        MarketplaceStoreBinding binding,
        IFoodPolledEvent ev,
        string codeNorm,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var extOrderId = !string.IsNullOrWhiteSpace(ev.OrderId) ? ev.OrderId.Trim() : ev.Id;
        var order = await orderRepo.FindByIdempotencyKeyAsync($"mp-IFood-order-{extOrderId}", ct);
        if (order is not null && order.Status is not OrderStatus.Cancelled and not OrderStatus.Completed)
        {
            order.TransitionTo(OrderStatus.Cancelled, Guid.Empty, $"Cancelado no iFood ({codeNorm})", utcNow);
            await orderRepo.SaveChangesAsync(ct);
            await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(order.TenantId, order.Id, order.OrderNumber, "OrderStatusChanged", order.Status, utcNow), ct);
        }

        var inboundRes = MarketplaceInboundEvent.Receive(
            binding.TenantId,
            MarketplaceProvider.IFood,
            binding.Id,
            ev.Id,
            extOrderId,
            binding.ExternalMerchantId,
            codeNorm,
            ev.RawJson,
            signatureVerified: true,
            utcNow);
        if (inboundRes.IsSuccess)
        {
            inboundRes.Value.MarkDispatchedOrAcknowledged(MarketplaceOrderSyncStatus.Cancelled, order?.Id, utcNow);
            await eventRepo.AddAsync(inboundRes.Value, ct);
            await eventRepo.SaveChangesAsync(ct);
        }
    }

    private async Task TryEnqueueAutoPrintForLocalAgentAsync(Guid tenantId, Order order, CancellationToken ct)
    {
        try
        {
            if (!await PitakoLocalAgentEndpoints.HasActiveAgentTokenAsync(settingRepo, tenantId, ct))
                return;

            var printers = await printerRepo.ListAllAsync(ct);
            var targetPrinter = printers.FirstOrDefault();
            if (targetPrinter is null)
                return;

            var idRes = await printIdentityProvider.GetStorePrintIdentityAsync(tenantId, ct);
            if (idRes.IsFailure)
                return;

            var cols = targetPrinter.PaperWidthMm == PaperWidthMm.Mm58 ? 32 : 48;
            var lines = order.Items.Select(i => new TicketLineInput(
                i.ItemTitle,
                i.Quantity,
                string.IsNullOrWhiteSpace(i.CustomizationSummaryText) ? "Padrão iFood" : i.CustomizationSummaryText,
                i.CustomerNotes,
                i.LineSubtotal.Amount)).ToList();

            var payload = new ThermalTicketPayloadInput(
                ProductionSectorType.Kitchen,
                PrintDocumentKind.ProductionKitchenTicket,
                order.OrderNumber,
                "iFood (Delivery/App)",
                order.CustomerName,
                order.FulfillmentMode == FulfillmentMode.CounterPickup ? "Retirada iFood" : null,
                "Integração iFood",
                order.PlacedAtUtc,
                lines,
                order.TotalAmount.Amount,
                1);

            var (renderedText, escPosBase64) = ThermalTicketRenderer.Render(idRes.Value, payload, cols);
            await PitakoLocalAgentEndpoints.TryEnqueuePendingJobForAgentAsync(
                settingRepo,
                printJobRepo,
                tenantId,
                idRes.Value,
                targetPrinter,
                ProductionSectorType.Kitchen,
                PrintDocumentKind.ProductionKitchenTicket,
                order.OrderNumber,
                renderedText,
                escPosBase64,
                1,
                clock.UtcNow,
                ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha ao enfileirar impressão automática iFood para pedido {OrderNumber}.", order.OrderNumber);
        }
    }

    private static void QueueAck(Dictionary<(string ClientId, string Secret), List<string>> buckets, string clientId, string clientSecret, string eventId)
    {
        if (!Guid.TryParse(clientId, out _) || string.IsNullOrWhiteSpace(clientSecret) || string.IsNullOrWhiteSpace(eventId))
            return;

        var key = (clientId, clientSecret);
        if (!buckets.TryGetValue(key, out var list))
        {
            list = [];
            buckets[key] = list;
        }
        list.Add(eventId);
    }

    private string SafeUnprotect(string encrypted)
    {
        try
        {
            return secretProtector.Unprotect(encrypted);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string MaskSecret(string raw)
    {
        var trimmed = raw.Trim();
        return trimmed.Length <= 10 ? "****" : $"{trimmed[..6]}****{trimmed[^4..]}";
    }

    private static string? ReadStr(JsonElement elem, string key)
    {
        if (!elem.TryGetProperty(key, out var prop))
            return null;
        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString(),
            JsonValueKind.Number => prop.GetRawText(),
            _ => null
        };
    }

    private static async Task UpsertGlobalSettingAsync(
        IGlobalSettingRepository repo,
        string key,
        string value,
        string description,
        bool isSensitive,
        CancellationToken ct)
    {
        var existing = await repo.FindByKeyAsync(key, ct);
        if (existing is null)
        {
            await repo.AddAsync(new GlobalPlatformSetting(Guid.NewGuid(), key, value, description, isSensitive), ct);
        }
        else
        {
            existing.UpdateValue(value);
        }
    }
}
