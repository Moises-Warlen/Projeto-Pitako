using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pitako.Api.Bootstrap;
using Pitako.Api.Security;
using Pitako.Api.Services;
using Pitako.Modules.Catalog.Application.Abstractions;
using Pitako.Modules.Catalog.Domain;
using Pitako.Modules.Coupons.Application.Abstractions;
using Pitako.Modules.DeliveryLogistics.Application.Abstractions;
using Pitako.Modules.Inventory.Application.Abstractions;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Orders.Application.Abstractions;
using Pitako.Modules.Orders.Domain;
using Pitako.Modules.Printing.Application.Abstractions;
using Pitako.Modules.Printing.Domain;
using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Security.Infrastructure.Persistence;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Application.Services;
using Pitako.Modules.Tenants.Domain;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Application.Services;
using Pitako.Modules.WhatsAppSupport.Domain;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Api.Endpoints;

public static partial class PitakoStoreSuiteEndpoints
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public static void MapStoreSuiteExtensions(RouteGroupBuilder v1)
    {
        MapCatalogKitAndBestSellersEndpoints(v1);
        MapWhatsAppChatAndBotEndpoints(v1);
        MapPrintingSuiteEndpoints(v1);
        MapReportsAndSettlementEndpoints(v1);
        MapSecurityAuditEndpoints(v1);
        MapOperationalSettingsEndpoints(v1);
        MapMediaAndSegmentArtEndpoints(v1);
        MapProductFullConfigAndQrPayEndpoints(v1);
        MapStoreDataSuiteEndpoints(v1);
    }

    private static void MapCatalogKitAndBestSellersEndpoints(RouteGroupBuilder v1)
    {
        v1.MapPost("/catalog/import-spreadsheet-kit", async (
            ImportKitReq req,
            ApiSecurityGuard guard,
            StoreStarterProvisioner starter,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Catalog, ct);
            if (err is not null) return err;

            if (string.IsNullOrWhiteSpace(req.SegmentCode))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Catalog.SegmentRequired", "Informe o segmento da planilha de ficha técnica."));

            var summary = await starter.ImportSpreadsheetKitAsync(user!, req.SegmentCode.Trim(), ct);
            return Results.Ok(summary);
        });

        v1.MapGet("/inventory/technical-sheets/summary", async (
            ApiSecurityGuard guard,
            ITechnicalSheetRepository sheetRepo,
            IProductRepository productRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Inventory, ct);
            if (err is not null) return err;

            var sheets = await sheetRepo.ListAllAsync(ct);
            var products = await productRepo.ListAllOrderedAsync(ct);
            var productMap = products.ToDictionary(p => p.Id);

            return Results.Ok(sheets.Where(s => s.IsActive).Select(s =>
            {
                productMap.TryGetValue(s.ProductId ?? Guid.Empty, out var prod);
                var sellingPrice = prod?.BasePrice.Amount ?? 0m;
                var cost = s.CostPerPortion;
                var profit = sellingPrice > 0m ? decimal.Round(sellingPrice - cost, 2, MidpointRounding.ToEven) : 0m;
                var marginPct = sellingPrice > 0m ? decimal.Round((profit / sellingPrice) * 100m, 1, MidpointRounding.ToEven) : 0m;
                var cmvPct = sellingPrice > 0m ? decimal.Round((cost / sellingPrice) * 100m, 1, MidpointRounding.ToEven) : 0m;

                return new
                {
                    s.Id,
                    s.ProductId,
                    productName = prod?.Name ?? s.Name,
                    productSellingPrice = sellingPrice,
                    s.Name,
                    s.YieldQuantity,
                    s.YieldUnitCode,
                    s.IngredientsTotalCost,
                    s.PackagingsTotalCost,
                    s.TotalCost,
                    s.CostPerPortion,
                    profitPerUnit = profit,
                    marginPercent = marginPct,
                    cmvPercent = cmvPct,
                    isLossAlert = sellingPrice > 0m && cost >= sellingPrice,
                    isLowMarginAlert = sellingPrice > 0m && marginPct < 25m,
                    s.Notes,
                    s.Version,
                    ingredients = s.Ingredients.Select(i => new
                    {
                        i.SupplyItemId,
                        name = i.SupplyItemNameSnapshot,
                        i.Quantity,
                        i.UnitCode,
                        i.LossPercent,
                        i.CalculatedCost
                    }),
                    packagings = s.Packagings.Select(p => new
                    {
                        p.SupplyItemId,
                        p.Description,
                        p.Quantity,
                        p.UnitCode,
                        p.CalculatedCost
                    })
                };
            }));
        });
    }

    private static void MapWhatsAppChatAndBotEndpoints(RouteGroupBuilder v1)
    {
        var wa = v1.MapGroup("/whatsapp");

        wa.MapGet("/dashboard", async (
            string? tab,
            string? search,
            Guid? agentId,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toUtc,
            int? page,
            int? pageSize,
            ApiSecurityGuard guard,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IUserRepository userRepo,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            ITenantRepository tenantRepo,
            ICategoryRepository categoryRepo,
            IProductRepository productRepo,
            IModifierGroupRepository modifierRepo,
            ISecurityAuditRepository auditRepo,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            var channels = await channelRepo.ListAllAsync(ct);
            var channel = channels.FirstOrDefault();

            var parsedTab = ParseConversationTab(tab);
            var effectivePage = Math.Max(1, page ?? 1);
            var effectivePageSize = Math.Clamp(pageSize ?? 5, 1, 50);
            var pageResult = await convRepo.QueryPaginatedAsync(
                new ConversationPageQuery(parsedTab, search, agentId, fromUtc, toUtc, effectivePage, effectivePageSize),
                ct);

            var allConversationsForMetrics = await convRepo.ListInboxAsync(ct);
            var staffUsers = await userRepo.ListByTenantAsync(tenantId, ct);
            var agentNames = staffUsers.ToDictionary(u => u.Id, u => u.FullName);

            var ops = await LoadStoreOpsStateAsync(settingRepo, tenantId, tenant, ct);
            var botState = await LoadBotOpsStateAsync(settingRepo, tenantId, ct);
            var publicMenuUrl = await PitakoBotTrainingHelper.ResolveStoreMenuUrlAsync(settingRepo, configuration, http, tenant?.Slug, ct);
            var training = await PitakoBotTrainingHelper.LoadTrainingAsync(settingRepo, tenantId, ct, tenant, publicMenuUrl);
            var effectiveAgentName = PitakoBotTrainingHelper.ResolveEffectiveAttendantName(training.AttendantName, ops.ChatAgentName, tenant?.TradeName);
            training = training with { AttendantName = effectiveAgentName };
            ops.ChatAgentName = effectiveAgentName;
            var allCategories = await categoryRepo.ListOrderedAsync(ct);
            var activeProducts = (await productRepo.ListAllOrderedAsync(ct)).Where(p => p.Status == CatalogItemStatus.Active).ToList();
            var allModifiers = await modifierRepo.ListAllAsync(ct);
            var lastSyncedAtUtc = await PitakoBotTrainingHelper.LoadCatalogSyncTimestampAsync(settingRepo, tenantId, ct);
            var catalogSync = new CatalogSyncSummaryDto(
                allCategories.Count,
                activeProducts.Count,
                allModifiers.Count,
                allCategories.Select(c => c.Name).Take(12).ToList(),
                lastSyncedAtUtc);
            var qrSession = await PitakoBotTrainingHelper.LoadQrSessionAsync(settingRepo, tenantId, ct);
            var (bridgeCfg, bridgeKey, fromEnv) = await PitakoBotTrainingHelper.LoadBridgeConfigAsync(
                settingRepo, protector, configuration, tenantId, tenant?.Slug, ct);
            var baseHost = PitakoIFoodEndpoints.ResolvePublicApiUrl(configuration, http);
            var webhookUrl = BuildEvolutionWebhookUrl(http, tenant?.Slug, configuration);
            var feedbacks = await PitakoBotTrainingHelper.LoadFeedbacksAsync(
                settingRepo,
                tenantId,
                botState.Feedbacks.Select(f => (f.Id, f.CustomerPhone, f.MessageText, f.CreatedAtUtc)).ToList(),
                ct);
            var audits = await auditRepo.ListByTenantAsync(tenantId, ct);

            var allMessages = allConversationsForMetrics.SelectMany(c => c.Messages).ToList();
            var inboundCount = allMessages.Count(m => m.Direction == WhatsAppMessageDirection.Inbound);
            var aiCount = allMessages.Count(m => m.Direction == WhatsAppMessageDirection.OutboundAiGrounded);
            var outboundCount = allMessages.Count(m => m.Direction != WhatsAppMessageDirection.Inbound);
            var handoffCount = allConversationsForMetrics.Count(c =>
                !c.IsArchived && (
                c.Status == WhatsAppConversationStatus.WaitingHuman ||
                c.Status == WhatsAppConversationStatus.AssignedHuman));
            var profanityCount = audits.Count(a => a.ActionDescription.Contains("ofensiv", StringComparison.OrdinalIgnoreCase)) + botState.ProfanityBlockedCount;

            return Results.Ok(new
            {
                channel = channel is null ? null : new
                {
                    channel.Id,
                    channel.StoreTradeName,
                    channel.DisplayPhoneNumber,
                    channel.PhoneNumberId,
                    autoReplyMode = channel.AutoReplyMode.ToString(),
                    channel.MenuUrl,
                    channel.IsActive,
                    channel.LastWebhookUtc
                },
                chatAgentName = ops.ChatAgentName,
                storeSlug = tenant?.Slug,
                segmentCode = tenant?.SegmentCode,
                publicMenuUrl,
                aiEnabled = channel?.AutoReplyMode != WhatsAppAutoReplyMode.TraditionalBotOnly && botState.AiEnabled,
                hasGeminiApiKey = !string.IsNullOrWhiteSpace(botState.GeminiApiKeyMasked),
                hasGlobalAiKey = await PitakoBotTrainingHelper.HasGlobalAiKeyAsync(settingRepo, configuration, ct),
                geminiApiKeyMasked = botState.GeminiApiKeyMasked,
                metrics = new
                {
                    messagesReceived = inboundCount,
                    aiReplies = aiCount,
                    messagesSent = outboundCount,
                    humanHandoffs = handoffCount,
                    profanityBlocked = profanityCount,
                    menuReturns = botState.MenuReturnCount,
                    customersInBase = allConversationsForMetrics.Select(c => c.CustomerPhone).Distinct().Count(),
                    optOuts = botState.OptOutCount
                },
                canDeleteConversations = user.HasPermission(SystemModules.WhatsApp, PermissionAction.Delete),
                agents = staffUsers
                    .Where(u => u.IsActive && u.EstablishmentRole != EstablishmentRole.Courier)
                    .OrderBy(u => u.FullName)
                    .Select(u => new { id = u.Id, fullName = u.FullName, email = u.Email }),
                pagination = new
                {
                    totalCount = pageResult.TotalCount,
                    page = pageResult.Page,
                    pageSize = pageResult.PageSize,
                    totalPages = pageResult.TotalPages
                },
                tabCounts = new
                {
                    allOpen = pageResult.Counts.AllOpen,
                    waiting = pageResult.Counts.Waiting,
                    inService = pageResult.Counts.InService,
                    archived = pageResult.Counts.Archived
                },
                conversations = pageResult.Items.Select(c => SerializeConversationDto(c, agentNames)),
                campaigns = botState.Campaigns,
                weeklySchedule = new
                {
                    enabled = botState.WeeklyScheduleEnabled,
                    dayOfWeek = botState.WeeklyScheduleDay,
                    time = botState.WeeklyScheduleHour
                },
                feedbacks,
                training,
                catalogSync,
                qrSession,
                bridgeConfig = new
                {
                    isConfigured = !string.IsNullOrWhiteSpace(bridgeCfg.BridgeUrl) && !string.IsNullOrWhiteSpace(bridgeKey),
                    bridgeUrl = bridgeCfg.BridgeUrl,
                    instanceName = bridgeCfg.InstanceName,
                    maskedApiKey = bridgeCfg.MaskedApiKey,
                    fromGlobalEnv = fromEnv,
                    webhookUrl
                }
            });
        });

        wa.MapPut("/bridge-settings", async (
            SaveWaBridgeReq req,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IHostEnvironment env,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Edit, ct);
            if (err is not null) return err;

            if (!string.IsNullOrWhiteSpace(req.BridgeUrl))
            {
                var allowLocal = env.IsDevelopment() || env.IsEnvironment("Testing");
                if (!PitakoUriSafetyValidator.TryValidateExternalHttpUri(req.BridgeUrl, allowLocal, out _, out var ssrfErr))
                    return ApiSecurityGuard.ProblemFromError(Error.Validation("WhatsApp.InvalidBridgeUrl", ssrfErr ?? "URL da Bridge inválida."));
            }

            var tenantId = user!.TenantId!.Value;
            await PitakoBotTrainingHelper.SaveBridgeConfigAsync(
                settingRepo,
                protector,
                tenantId,
                req.BridgeUrl,
                req.InstanceName,
                req.ApiKey,
                clock.UtcNow,
                ct);

            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            var (bridgeCfg, bridgeKey, _) = await PitakoBotTrainingHelper.LoadBridgeConfigAsync(
                settingRepo, protector, configuration, tenantId, tenant?.Slug, ct);
            if (!string.IsNullOrWhiteSpace(bridgeCfg.BridgeUrl) && !string.IsNullOrWhiteSpace(bridgeKey))
            {
                var webhookUrl = BuildEvolutionWebhookUrl(http, tenant?.Slug, configuration);
                var webhookSecret = PitakoWhatsAppMediaAndSecurityHelper.ComputeEvolutionWebhookSecret(configuration, tenantId, tenant?.Slug);
                await PitakoBotTrainingHelper.EnsureEvolutionWebhookAsync(
                    bridgeCfg.BridgeUrl, bridgeKey, bridgeCfg.InstanceName, webhookUrl, ct, webhookSecret);
            }

            return Results.Ok(new { saved = true });
        });

        wa.MapPost("/qr-session", async (
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Create, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            var sessionId = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
            var pairingCode = $"{sessionId[..4]}-{sessionId[4..8]}";
            var now = clock.UtcNow;
            var cleanPhone = NormalizeDigits(tenant?.ContactPhone);

            var (bridgeCfg, bridgeKey, _) = await PitakoBotTrainingHelper.LoadBridgeConfigAsync(
                settingRepo, protector, configuration, tenantId, tenant?.Slug, ct);
            var hasBridge = !string.IsNullOrWhiteSpace(bridgeCfg.BridgeUrl) && !string.IsNullOrWhiteSpace(bridgeKey);

            if (hasBridge)
            {
                var webhookUrl = BuildEvolutionWebhookUrl(http, tenant?.Slug, configuration);
                var webhookSecret = PitakoWhatsAppMediaAndSecurityHelper.ComputeEvolutionWebhookSecret(configuration, tenantId, tenant?.Slug);
                var outcome = await PitakoBotTrainingHelper.CallEvolutionConnectAsync(
                    bridgeCfg.BridgeUrl, bridgeKey!, bridgeCfg.InstanceName, webhookUrl, ct, webhookSecret);
                if (!outcome.Success)
                {
                    return ApiSecurityGuard.ProblemFromError(Error.Conflict(
                        "WhatsApp.BridgeConnectFailed",
                        outcome.ErrorMessage ?? "Não foi possível obter o QR Code real da Bridge WhatsApp."));
                }

                var qrStateReal = new WhatsAppQrSessionState
                {
                    SessionId = sessionId,
                    PairingCode = string.IsNullOrWhiteSpace(outcome.PairingCode) ? pairingCode : outcome.PairingCode,
                    QrPayload = outcome.QrCodeText ?? string.Empty,
                    Status = outcome.AlreadyConnected ? "Connected" : "WaitingScan",
                    Provider = "BridgeEvolution",
                    BridgeConfigured = true,
                    PairedPhone = string.IsNullOrWhiteSpace(cleanPhone) ? null : $"+{cleanPhone}",
                    CreatedAtUtc = now,
                    ExpiresAtUtc = now.AddSeconds(120)
                };
                await PitakoBotTrainingHelper.SaveQrSessionAsync(settingRepo, tenantId, qrStateReal, now, ct);
                return Results.Ok(new
                {
                    qrStateReal.SessionId,
                    qrStateReal.QrPayload,
                    qrBase64 = outcome.QrBase64,
                    qrStateReal.PairingCode,
                    qrStateReal.Status,
                    qrStateReal.Provider,
                    qrStateReal.BridgeConfigured,
                    qrStateReal.PairedPhone
                });
            }

            var connectText = Uri.EscapeDataString($"Olá! Quero testar o atendimento da {tenant?.TradeName ?? "loja"} ({pairingCode})");
            var qrState = new WhatsAppQrSessionState
            {
                SessionId = sessionId,
                PairingCode = pairingCode,
                QrPayload = string.IsNullOrWhiteSpace(cleanPhone)
                    ? $"https://wa.me/?text={connectText}"
                    : $"https://wa.me/{cleanPhone}?text={connectText}",
                Status = "WaitingScan",
                Provider = "SandboxDirectLink",
                BridgeConfigured = false,
                PairedPhone = string.IsNullOrWhiteSpace(cleanPhone) ? null : $"+{cleanPhone}",
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddSeconds(180)
            };

            await PitakoBotTrainingHelper.SaveQrSessionAsync(settingRepo, tenantId, qrState, now, ct);
            return Results.Ok(new
            {
                qrState.SessionId,
                qrState.QrPayload,
                qrBase64 = (string?)null,
                qrState.PairingCode,
                qrState.Status,
                qrState.Provider,
                qrState.BridgeConfigured,
                qrState.PairedPhone
            });
        });

        wa.MapPost("/qr-session/confirm", async (
            ConfirmQrReq? req,
            ApiSecurityGuard guard,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppSecretProtector protector,
            WhatsAppSupportService waSvc,
            IGlobalSettingRepository settingRepo,
            ITenantRepository tenantRepo,
            IConfiguration configuration,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            var now = clock.UtcNow;

            var (bridgeCfg, bridgeKey, _) = await PitakoBotTrainingHelper.LoadBridgeConfigAsync(
                settingRepo, protector, configuration, tenantId, tenant?.Slug, ct);
            if (!string.IsNullOrWhiteSpace(bridgeCfg.BridgeUrl) && !string.IsNullOrWhiteSpace(bridgeKey))
            {
                var (connected, stateLabel) = await PitakoBotTrainingHelper.CheckEvolutionConnectionAsync(
                    bridgeCfg.BridgeUrl, bridgeKey, bridgeCfg.InstanceName, ct);
                if (!connected)
                {
                    return ApiSecurityGuard.ProblemFromError(Error.Conflict(
                        "WhatsApp.NotPairedYet",
                        $"Aparelho ainda não pareado na Bridge (status: '{stateLabel}'). Leia o QR Code em Dispositivos Conectados no celular e clique novamente."));
                }
                var webhookUrl = BuildEvolutionWebhookUrl(http, tenant?.Slug, configuration);
                var webhookSecret = PitakoWhatsAppMediaAndSecurityHelper.ComputeEvolutionWebhookSecret(configuration, tenantId, tenant?.Slug);
                await PitakoBotTrainingHelper.EnsureEvolutionWebhookAsync(
                    bridgeCfg.BridgeUrl, bridgeKey, bridgeCfg.InstanceName, webhookUrl, ct, webhookSecret);
            }
            var channels = await channelRepo.ListAllAsync(ct);
            var existing = channels.FirstOrDefault();
            var rawPhone = NormalizeDigits(req?.DisplayPhoneNumber ?? existing?.DisplayPhoneNumber ?? tenant?.ContactPhone);
            if (string.IsNullOrWhiteSpace(rawPhone)) rawPhone = "5516991098863";

            if (existing is null)
            {
                await waSvc.ConfigureChannelAsync(
                    user,
                    tenant?.TradeName ?? "Loja",
                    $"+{rawPhone}",
                    $"qr-{tenant?.Slug ?? tenantId.ToString("N")[..6]}",
                    $"waba-qr-{tenant?.Slug ?? tenantId.ToString("N")[..6]}",
                    protector.Protect("qr-session-token"),
                    protector.Protect("qr-session-secret"),
                    "pitako-qr-verify",
                    WhatsAppAutoReplyMode.HybridBotThenAi,
                    $"/loja/{tenant?.Slug}",
                    null,
                    ct);
            }
            else
            {
                existing.Activate();
                await channelRepo.SaveChangesAsync(ct);
            }

            var currentQr = await PitakoBotTrainingHelper.LoadQrSessionAsync(settingRepo, tenantId, ct) ?? new WhatsAppQrSessionState();
            currentQr.Status = "Connected";
            currentQr.PairedPhone = $"+{rawPhone}";
            if (string.IsNullOrWhiteSpace(currentQr.SessionId))
                currentQr.SessionId = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
            await PitakoBotTrainingHelper.SaveQrSessionAsync(settingRepo, tenantId, currentQr, now, ct);

            return Results.Ok(new { connected = true, qrSession = currentQr, displayPhoneNumber = $"+{rawPhone}" });
        });

        wa.MapPut("/training", async (
            SaveBotTrainingReq req,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            var currentTraining = await PitakoBotTrainingHelper.LoadTrainingAsync(settingRepo, tenantId, ct, tenant);
            var effectiveAttendant = string.IsNullOrWhiteSpace(req.AttendantName)
                ? currentTraining.AttendantName
                : req.AttendantName.Trim();

            var bundle = new BotTrainingBundleDto(
                req.AssistantPersona ?? "Amigável e Acolhedor",
                req.WelcomeGreeting ?? string.Empty,
                req.StoreKnowledgeNotes ?? string.Empty,
                (req.Faqs ?? []).Select(f => new BotTrainingFaqEntry(f.Id, f.QuestionTitle, f.KeywordsCsv, f.AnswerText, f.IsActive)).ToList(),
                req.EmployeeRoleTitle ?? "Atendente Virtual",
                req.EmployeeDirectives ?? string.Empty,
                effectiveAttendant);

            await PitakoBotTrainingHelper.SaveTrainingAsync(settingRepo, tenantId, bundle, clock.UtcNow, ct);
            if (!string.IsNullOrWhiteSpace(req.AttendantName))
            {
                var ops = await LoadStoreOpsStateAsync(settingRepo, tenantId, tenant, ct);
                ops.ChatAgentName = effectiveAttendant;
                await SaveStoreOpsStateAsync(settingRepo, tenantId, ops, clock.UtcNow, ct);
            }
            var saved = await PitakoBotTrainingHelper.LoadTrainingAsync(settingRepo, tenantId, ct, tenant);
            return Results.Ok(new { saved = true, training = saved, chatAgentName = saved.AttendantName });
        });

        wa.MapGet("/training/preset", async (
            string? segmentCode,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IGlobalSettingRepository settingRepo,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, ct);
            if (err is not null) return err;

            var tenant = await tenantRepo.FindByIdAsync(user!.TenantId!.Value, ct);
            var slug = tenant?.Slug ?? "loja";
            var tradeName = tenant?.TradeName ?? "Nossa Loja";
            var effectiveSegment = string.IsNullOrWhiteSpace(segmentCode) ? tenant?.SegmentCode : segmentCode;
            var publicMenuUrl = await PitakoBotTrainingHelper.ResolveStoreMenuUrlAsync(settingRepo, configuration, http, slug, ct);
            var preset = PitakoBotTrainingHelper.BuildDefaultTrainingForSegment(effectiveSegment, tradeName, publicMenuUrl);
            return Results.Ok(new { segmentCode = effectiveSegment, publicMenuUrl, training = preset });
        });

        wa.MapPost("/training/sync-catalog", async (
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            ICategoryRepository categoryRepo,
            IProductRepository productRepo,
            IModifierGroupRepository modifierRepo,
            IGlobalSettingRepository settingRepo,
            IConfiguration configuration,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var tenant = await tenantRepo.FindByIdAsync(user!.TenantId!.Value, ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Tenant.NotFound", "Loja não encontrada."));

            var allCategories = await categoryRepo.ListOrderedAsync(ct);
            var activeProducts = (await productRepo.ListAllOrderedAsync(ct)).Where(p => p.Status == CatalogItemStatus.Active).ToList();
            var allModifiers = await modifierRepo.ListAllAsync(ct);
            var publicMenuUrl = await PitakoBotTrainingHelper.ResolveStoreMenuUrlAsync(settingRepo, configuration, http, tenant.Slug, ct);

            var (training, catalogSync) = await PitakoBotTrainingHelper.SyncCatalogToTrainingAsync(
                settingRepo, tenant, allCategories, activeProducts, allModifiers, publicMenuUrl, clock.UtcNow, ct);

            return Results.Ok(new { synced = true, publicMenuUrl, catalogSync, training });
        });

        wa.MapPost("/training/test", async (
            TestBotTrainingReq req,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IGlobalSettingRepository settingRepo,
            PitakoWhatsAppSalesAgentService salesAgent,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, ct);
            if (err is not null) return err;

            if (string.IsNullOrWhiteSpace(req.Question))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Training.QuestionRequired", "Digite uma pergunta para testar o bot."));

            var tenantId = user!.TenantId!.Value;
            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Tenant.NotFound", "Loja não encontrada."));

            var publicMenuUrl = await PitakoBotTrainingHelper.ResolveStoreMenuUrlAsync(settingRepo, configuration, http, tenant.Slug, ct);
            var simDigits = string.IsNullOrWhiteSpace(req.SimulationSessionId)
                ? string.Empty
                : new string(req.SimulationSessionId.Where(char.IsDigit).ToArray());
            var simPhone = simDigits.Length >= 6
                ? simDigits
                : (tenant.ContactPhone ?? "simulador-painel");
            var historyLines = req.HistoryLines is { Length: > 0 }
                ? req.HistoryLines.Where(l => !string.IsNullOrWhiteSpace(l)).TakeLast(18).ToArray()
                : Array.Empty<string>();
            var turnResult = await salesAgent.ProcessTurnAsync(new SalesAgentTurnRequest(
                tenant,
                simPhone,
                user.FullName,
                "simulator",
                req.Question.Trim(),
                historyLines,
                publicMenuUrl,
                SendMediaViaBridge: false), ct);

            return Results.Ok(new
            {
                replyText = turnResult.ReplyText,
                matchedFaqTitle = (string?)null,
                usedTraining = true,
                usedExternalLlm = turnResult.UsedExternalLlm,
                aiEngineLabel = turnResult.AiEngineLabel,
                imageUrls = turnResult.SentImageUrls,
                requestedHumanHandoff = turnResult.RequestedHumanHandoff,
                requestedSessionClose = turnResult.RequestedSessionClose
            });
        });

        wa.MapPut("/weekly-schedule", async (
            UpdateWeeklyScheduleReq req,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var botState = await LoadBotOpsStateAsync(settingRepo, tenantId, ct);
            botState.WeeklyScheduleEnabled = req.Enabled;
            botState.WeeklyScheduleDay = string.IsNullOrWhiteSpace(req.DayOfWeek) ? "Sexta-feira" : req.DayOfWeek.Trim();
            botState.WeeklyScheduleHour = string.IsNullOrWhiteSpace(req.Time) ? "17:00" : req.Time.Trim();
            await SaveBotOpsStateAsync(settingRepo, tenantId, botState, clock.UtcNow, ct);
            return Results.Ok(new { saved = true });
        });

        wa.MapPost("/feedbacks/{id:guid}/analyze", async (
            Guid id,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            ITenantRepository tenantRepo,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            var botState = await LoadBotOpsStateAsync(settingRepo, tenantId, ct);
            var list = await PitakoBotTrainingHelper.LoadFeedbacksAsync(
                settingRepo,
                tenantId,
                botState.Feedbacks.Select(f => (f.Id, f.CustomerPhone, f.MessageText, f.CreatedAtUtc)).ToList(),
                ct);

            var target = list.FirstOrDefault(f => f.Id == id);
            if (target is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Feedback.NotFound", "Ocorrência não encontrada."));

            list = list.Select(f => f.Id == id ? f with { Status = "Analyzing", UpdatedAtUtc = clock.UtcNow } : f).ToList();
            await PitakoBotTrainingHelper.SaveFeedbacksAsync(settingRepo, tenantId, list, clock.UtcNow, ct);
            if (botState.Feedbacks.Count > 0)
            {
                botState.Feedbacks = [];
                await SaveBotOpsStateAsync(settingRepo, tenantId, botState, clock.UtcNow, ct);
            }

            // Send notification message directly into the customer's chat conversation
            var channels = await channelRepo.ListAllAsync(ct);
            var channel = channels.FirstOrDefault();
            if (channel is not null && !string.IsNullOrWhiteSpace(target.CustomerPhone))
            {
                var conv = await convRepo.FindByCustomerPhoneAsync(channel.Id, target.CustomerPhone, ct);
                if (conv is null)
                {
                    var st = WhatsAppConversation.Start(tenantId, channel.Id, target.CustomerPhone, target.CustomerName, clock.UtcNow);
                    conv = st.Value;
                    await convRepo.AddAsync(conv, ct);
                }
                var greeting = PitakoBotTrainingHelper.GetBrazilGreeting(clock.UtcNow);
                var tradeName = tenant?.TradeName ?? "nossa loja";
                var snippet = target.MessageText.Length > 70 ? target.MessageText[..70] + "..." : target.MessageText;
                var notifyMsg = $"{greeting}! Aqui é da equipe da {tradeName}. Recebemos sua mensagem (\"{snippet}\") e já estamos analisando com atenção para te dar um retorno rápido!";
                conv.RecordOutbound(WhatsAppMessageDirection.OutboundHumanAgent, null, notifyMsg, true, null, true, clock.UtcNow);
                await convRepo.SaveChangesAsync(ct);
            }

            return Results.Ok(new { analyzing = true, id });
        });

        wa.MapPost("/feedbacks/{id:guid}/resolve", async (
            Guid id,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var botState = await LoadBotOpsStateAsync(settingRepo, tenantId, ct);
            var list = await PitakoBotTrainingHelper.LoadFeedbacksAsync(
                settingRepo,
                tenantId,
                botState.Feedbacks.Select(f => (f.Id, f.CustomerPhone, f.MessageText, f.CreatedAtUtc)).ToList(),
                ct);

            list = list.Select(f => f.Id == id ? f with { Status = "Resolved", UpdatedAtUtc = clock.UtcNow } : f).ToList();
            await PitakoBotTrainingHelper.SaveFeedbacksAsync(settingRepo, tenantId, list, clock.UtcNow, ct);
            if (botState.Feedbacks.Count > 0)
            {
                botState.Feedbacks = [];
                await SaveBotOpsStateAsync(settingRepo, tenantId, botState, clock.UtcNow, ct);
            }
            return Results.Ok(new { resolved = true });
        });

        wa.MapDelete("/feedbacks/{id:guid}", async (
            Guid id,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Delete, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var botState = await LoadBotOpsStateAsync(settingRepo, tenantId, ct);
            var list = await PitakoBotTrainingHelper.LoadFeedbacksAsync(
                settingRepo,
                tenantId,
                botState.Feedbacks.Select(f => (f.Id, f.CustomerPhone, f.MessageText, f.CreatedAtUtc)).ToList(),
                ct);

            list = list.Where(f => f.Id != id).ToList();
            await PitakoBotTrainingHelper.SaveFeedbacksAsync(settingRepo, tenantId, list, clock.UtcNow, ct);
            if (botState.Feedbacks.Count > 0)
            {
                botState.Feedbacks = [];
                await SaveBotOpsStateAsync(settingRepo, tenantId, botState, clock.UtcNow, ct);
            }
            return Results.Ok(new { deleted = true });
        });

        wa.MapPut("/channel", async (
            UpdateWhatsAppChannelReq req,
            ApiSecurityGuard guard,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppSecretProtector protector,
            WhatsAppSupportService waSvc,
            IGlobalSettingRepository settingRepo,
            ITenantRepository tenantRepo,
            IConfiguration configuration,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            var channels = await channelRepo.ListAllAsync(ct);
            var existing = channels.FirstOrDefault();

            var phoneDigits = NormalizeDigits(req.DisplayPhoneNumber ?? existing?.DisplayPhoneNumber ?? tenant?.ContactPhone ?? "5516991098863");
            if (string.IsNullOrWhiteSpace(phoneDigits)) phoneDigits = "5516991098863";

            if (existing is null)
            {
                var mode = req.AiEnabled ? WhatsAppAutoReplyMode.HybridBotThenAi : WhatsAppAutoReplyMode.TraditionalBotOnly;
                var cfgRes = await waSvc.ConfigureChannelAsync(
                    user,
                    tenant?.TradeName ?? "Loja",
                    $"+{phoneDigits}",
                    $"phone-{tenant?.Slug ?? tenantId.ToString("N")[..6]}",
                    $"waba-{tenant?.Slug ?? tenantId.ToString("N")[..6]}",
                    protector.Protect("sandbox-wa-token"),
                    protector.Protect("sandbox-wa-secret"),
                    "pitako-verify",
                    mode,
                    $"/loja/{tenant?.Slug}",
                    null,
                    ct);

                if (cfgRes.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(cfgRes.Error);
                existing = cfgRes.Value;
            }
            else
            {
                if (req.IsActive) existing.Activate();
                else existing.Deactivate();
                existing.SetAutoReplyMode(req.AiEnabled ? WhatsAppAutoReplyMode.HybridBotThenAi : WhatsAppAutoReplyMode.TraditionalBotOnly);
                await channelRepo.SaveChangesAsync(ct);
            }

            var ops = await LoadStoreOpsStateAsync(settingRepo, tenantId, tenant, ct);
            if (!string.IsNullOrWhiteSpace(req.ChatAgentName))
            {
                ops.ChatAgentName = req.ChatAgentName.Trim();
                var curTrain = await PitakoBotTrainingHelper.LoadTrainingAsync(settingRepo, tenantId, ct, tenant);
                await PitakoBotTrainingHelper.SaveTrainingAsync(settingRepo, tenantId, curTrain with { AttendantName = req.ChatAgentName.Trim() }, clock.UtcNow, ct);
            }
            ops.StoreWhatsAppPhone = phoneDigits;
            await SaveStoreOpsStateAsync(settingRepo, tenantId, ops, clock.UtcNow, ct);

            var botState = await LoadBotOpsStateAsync(settingRepo, tenantId, ct);
            botState.AiEnabled = req.AiEnabled;
            if (req.ClearGeminiApiKey)
            {
                botState.GeminiApiKeyMasked = null;
                await PitakoBotTrainingHelper.ClearEncryptedAiKeyAsync(settingRepo, tenantId, clock.UtcNow, ct);
            }
            else if (!string.IsNullOrWhiteSpace(req.GeminiApiKey) && !req.GeminiApiKey.Contains('*', StringComparison.Ordinal))
            {
                botState.GeminiApiKeyMasked = MaskSecret(req.GeminiApiKey.Trim());
                await PitakoBotTrainingHelper.SaveEncryptedAiKeyAsync(settingRepo, protector, tenantId, req.GeminiApiKey.Trim(), clock.UtcNow, ct);
            }
            await SaveBotOpsStateAsync(settingRepo, tenantId, botState, clock.UtcNow, ct);

            var (bridgeCfg, bridgeKey, _) = await PitakoBotTrainingHelper.LoadBridgeConfigAsync(
                settingRepo, protector, configuration, tenantId, tenant?.Slug, ct);
            if (!string.IsNullOrWhiteSpace(bridgeCfg.BridgeUrl) && !string.IsNullOrWhiteSpace(bridgeKey))
            {
                var webhookUrl = BuildEvolutionWebhookUrl(http, tenant?.Slug, configuration);
                var webhookSecret = PitakoWhatsAppMediaAndSecurityHelper.ComputeEvolutionWebhookSecret(configuration, tenantId, tenant?.Slug);
                await PitakoBotTrainingHelper.EnsureEvolutionWebhookAsync(
                    bridgeCfg.BridgeUrl, bridgeKey, bridgeCfg.InstanceName, webhookUrl, ct, webhookSecret);
            }

            return Results.Ok(new { updated = true, existing.Id, existing.IsActive, botState.AiEnabled, botState.GeminiApiKeyMasked });
        });

        wa.MapPost("/conversations/{id:guid}/reply", async (
            Guid id,
            ReplyChatReq req,
            ApiSecurityGuard guard,
            WhatsAppSupportService waSvc,
            IWhatsAppConversationRepository convRepo,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            ITenantRepository tenantRepo,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, ct);
            if (err is not null) return err;

            if (string.IsNullOrWhiteSpace(req.MessageText))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Chat.MessageRequired", "Digite uma resposta antes de enviar."));

            var cleanMsg = req.MessageText.Trim();
            var res = await waSvc.SendHumanReplyAsync(user!, id, cleanMsg, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            var tenantId = user!.TenantId!.Value;
            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            var conv = await convRepo.FindByIdAsync(id, ct);
            var (bridgeCfg, bridgeKey, _) = await PitakoBotTrainingHelper.LoadBridgeConfigAsync(settingRepo, protector, configuration, tenantId, tenant?.Slug, ct);
            var forwardedViaBridge = false;
            if (conv is not null && !string.IsNullOrWhiteSpace(bridgeCfg.BridgeUrl) && !string.IsNullOrWhiteSpace(bridgeKey))
            {
                (forwardedViaBridge, _) = await PitakoBotTrainingHelper.SendEvolutionTextAsync(
                    bridgeCfg.BridgeUrl, bridgeKey, bridgeCfg.InstanceName, conv.CustomerPhone, cleanMsg, ct);
            }

            return Results.Ok(new { sent = true, forwardedViaBridge, res.Value.LastMessagePreview });
        });

        wa.MapGet("/conversations", async (
            string? tab,
            string? search,
            Guid? agentId,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toUtc,
            int? page,
            int? pageSize,
            ApiSecurityGuard guard,
            WhatsAppSupportService waSvc,
            IUserRepository userRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.View, ct);
            if (err is not null) return err;

            var query = new ConversationPageQuery(
                ParseConversationTab(tab),
                search,
                agentId,
                fromUtc,
                toUtc,
                Math.Max(1, page ?? 1),
                Math.Clamp(pageSize ?? 5, 1, 50));

            var res = await waSvc.QueryPaginatedInboxAsync(user!, query, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            var tenantId = user!.TenantId!.Value;
            var staffUsers = await userRepo.ListByTenantAsync(tenantId, ct);
            var agentNames = staffUsers.ToDictionary(u => u.Id, u => u.FullName);

            return Results.Ok(new
            {
                items = res.Value.Items.Select(c => SerializeConversationDto(c, agentNames)),
                totalCount = res.Value.TotalCount,
                page = res.Value.Page,
                pageSize = res.Value.PageSize,
                totalPages = res.Value.TotalPages,
                tabCounts = new
                {
                    allOpen = res.Value.Counts.AllOpen,
                    waiting = res.Value.Counts.Waiting,
                    inService = res.Value.Counts.InService,
                    archived = res.Value.Counts.Archived
                },
                canDeleteConversations = user.HasPermission(SystemModules.WhatsApp, PermissionAction.Delete),
                agents = staffUsers
                    .Where(u => u.IsActive && u.EstablishmentRole != EstablishmentRole.Courier)
                    .OrderBy(u => u.FullName)
                    .Select(u => new { id = u.Id, fullName = u.FullName, email = u.Email })
            });
        });

        wa.MapGet("/conversations/{id:guid}", async (
            Guid id,
            ApiSecurityGuard guard,
            WhatsAppSupportService waSvc,
            IUserRepository userRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.View, ct);
            if (err is not null) return err;

            var res = await waSvc.GetConversationByIdAsync(user!, id, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            var staffUsers = await userRepo.ListByTenantAsync(user!.TenantId!.Value, ct);
            var agentNames = staffUsers.ToDictionary(u => u.Id, u => u.FullName);
            return Results.Ok(SerializeConversationDto(res.Value, agentNames));
        });

        wa.MapPost("/conversations/{id:guid}/resolve", async (
            Guid id,
            ApiSecurityGuard guard,
            WhatsAppSupportService waSvc,
            IUserRepository userRepo,
            ISecurityAuditRepository auditRepo,
            SecurityDbContext secDb,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Create, ct);
            if (err is not null) return err;

            var res = await waSvc.ResolveConversationAsync(user!, id, ct, autoArchive: true);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            await RecordConversationAuditAsync(
                auditRepo, secDb, user, user!.TenantId!.Value, user.Email, http,
                $"Conversa {id} ({res.Value.CustomerName} - {res.Value.CustomerPhone}) marcada como resolvida e arquivada automaticamente.",
                clock.UtcNow, ct);

            var staffUsers = await userRepo.ListByTenantAsync(user.TenantId.Value, ct);
            var agentNames = staffUsers.ToDictionary(u => u.Id, u => u.FullName);
            return Results.Ok(new { resolved = true, archived = res.Value.IsArchived, conversation = SerializeConversationDto(res.Value, agentNames) });
        });

        wa.MapPost("/conversations/{id:guid}/archive", async (
            Guid id,
            ApiSecurityGuard guard,
            WhatsAppSupportService waSvc,
            IUserRepository userRepo,
            ISecurityAuditRepository auditRepo,
            SecurityDbContext secDb,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Create, ct);
            if (err is not null) return err;

            var res = await waSvc.ArchiveConversationAsync(user!, id, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            await RecordConversationAuditAsync(
                auditRepo, secDb, user, user!.TenantId!.Value, user.Email, http,
                $"Conversa {id} ({res.Value.CustomerName} - {res.Value.CustomerPhone}) arquivada manualmente.",
                clock.UtcNow, ct);

            var staffUsers = await userRepo.ListByTenantAsync(user.TenantId.Value, ct);
            var agentNames = staffUsers.ToDictionary(u => u.Id, u => u.FullName);
            return Results.Ok(new { archived = true, conversation = SerializeConversationDto(res.Value, agentNames) });
        });

        wa.MapPost("/conversations/{id:guid}/reopen", async (
            Guid id,
            ReopenConversationReq? req,
            ApiSecurityGuard guard,
            WhatsAppSupportService waSvc,
            IUserRepository userRepo,
            ISecurityAuditRepository auditRepo,
            SecurityDbContext secDb,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Create, ct);
            if (err is not null) return err;

            var res = await waSvc.ReopenConversationAsync(user!, id, req?.Reason, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            await RecordConversationAuditAsync(
                auditRepo, secDb, user, user!.TenantId!.Value, user.Email, http,
                $"Conversa {id} ({res.Value.CustomerName} - {res.Value.CustomerPhone}) reaberta manualmente para Aguardando Atendimento.",
                clock.UtcNow, ct);

            var staffUsers = await userRepo.ListByTenantAsync(user.TenantId.Value, ct);
            var agentNames = staffUsers.ToDictionary(u => u.Id, u => u.FullName);
            return Results.Ok(new { reopened = true, conversation = SerializeConversationDto(res.Value, agentNames) });
        });

        wa.MapDelete("/conversations/{id:guid}", async (
            Guid id,
            string? reason,
            ApiSecurityGuard guard,
            WhatsAppSupportService waSvc,
            ISecurityAuditRepository auditRepo,
            SecurityDbContext secDb,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Delete, ct);
            if (err is not null) return err;

            var res = await waSvc.SoftDeleteConversationAsync(user!, id, reason, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            await RecordConversationAuditAsync(
                auditRepo, secDb, user, user!.TenantId!.Value, user.Email, http,
                $"Exclusão lógica individual da conversa {id} ({res.Value.CustomerName} - {res.Value.CustomerPhone}). Motivo: {reason ?? "Não informado"}.",
                clock.UtcNow, ct);

            return Results.Ok(new { deleted = true, id });
        });

        wa.MapPost("/conversations/cleanup", async (
            CleanupConversationsReq req,
            ApiSecurityGuard guard,
            WhatsAppSupportService waSvc,
            ISecurityAuditRepository auditRepo,
            SecurityDbContext secDb,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Delete, ct);
            if (err is not null) return err;

            var res = await waSvc.CleanupConversationsAsync(user!, req.ConversationIds ?? [], req.Reason, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            await RecordConversationAuditAsync(
                auditRepo, secDb, user, user!.TenantId!.Value, user.Email, http,
                $"Limpeza em lote: {res.Value.DeletedCount} conversa(s) resolvida(s)/arquivada(s) removida(s) logicamente (abertas ignoradas: {res.Value.SkippedOpenCount}, retidas: {res.Value.SkippedRetentionCount}).",
                clock.UtcNow, ct);

            return Results.Ok(new
            {
                deletedCount = res.Value.DeletedCount,
                skippedOpenCount = res.Value.SkippedOpenCount,
                skippedRetentionCount = res.Value.SkippedRetentionCount,
                deletedIds = res.Value.DeletedIds
            });
        });

        wa.MapPost("/test-message", async (
            SendTestWaReq req,
            ApiSecurityGuard guard,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            WhatsAppSupportService waSvc,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            ITenantRepository tenantRepo,
            IConfiguration configuration,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            var channels = await channelRepo.ListAllAsync(ct);
            var channel = channels.FirstOrDefault();
            if (channel is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("WhatsApp.ChannelNotFound", "Configure o número do WhatsApp da loja primeiro."));

            var phone = NormalizeDigits(req.TargetPhone);
            if (string.IsNullOrWhiteSpace(phone) || phone.Length < 10)
                return ApiSecurityGuard.ProblemFromError(Error.Validation("WhatsApp.InvalidPhone", "Informe DDD + número válido."));

            var existing = await convRepo.FindByCustomerPhoneAsync(channel.Id, phone, ct);
            if (existing is null)
            {
                var convRes = WhatsAppConversation.Start(tenantId, channel.Id, phone, $"Teste ({phone})", clock.UtcNow);
                if (convRes.IsFailure) return ApiSecurityGuard.ProblemFromError(convRes.Error);
                existing = convRes.Value;
                existing.RecordInbound($"test-in-{Guid.NewGuid():N}", "Teste de conexão WhatsApp", clock.UtcNow);
                await convRepo.AddAsync(existing, ct);
                await convRepo.SaveChangesAsync(ct);
            }

            var sendRes = await waSvc.SendHumanReplyAsync(user, existing.Id, req.MessageText.Trim(), ct);
            if (sendRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(sendRes.Error);

            var (bridgeCfg, bridgeKey, _) = await PitakoBotTrainingHelper.LoadBridgeConfigAsync(
                settingRepo, protector, configuration, tenantId, tenant?.Slug, ct);
            var sentViaBridge = false;
            string? bridgeNote = null;
            if (!string.IsNullOrWhiteSpace(bridgeCfg.BridgeUrl) && !string.IsNullOrWhiteSpace(bridgeKey))
            {
                (sentViaBridge, bridgeNote) = await PitakoBotTrainingHelper.SendEvolutionTextAsync(
                    bridgeCfg.BridgeUrl, bridgeKey, bridgeCfg.InstanceName, phone, req.MessageText.Trim(), ct);
            }

            var latestMsg = sendRes.Value.Messages.OrderByDescending(m => m.SentAtUtc).FirstOrDefault();
            var deliveredExternal = sentViaBridge || latestMsg?.DeliveryStatus == WhatsAppDeliveryStatus.SentToCloud;
            return Results.Ok(new
            {
                conversationId = existing.Id,
                deliveredToExternalMeta = deliveredExternal,
                note = bridgeNote ?? latestMsg?.DeliveryError ?? "Mensagem registrada no histórico interno da loja (configure Bridge ou Meta API para entrega real no celular).",
                preview = req.MessageText.Trim()
            });
        });

        v1.MapPost("/public/whatsapp/evolution-webhook/{slug}", async (
            string slug,
            JsonElement payload,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            PitakoWhatsAppSalesAgentService salesAgent,
            IInboxRealtimeNotifier inboxNotifier,
            ISecurityAuditRepository auditRepo,
            SecurityDbContext secDb,
            IConfiguration configuration,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return Results.NotFound();

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);

            var (bridgeCfg, bridgeKey, fromGlobalEnv) = await PitakoBotTrainingHelper.LoadBridgeConfigAsync(settingRepo, protector, configuration, tenant.Id, tenant.Slug, ct);
            if (!PitakoWhatsAppMediaAndSecurityHelper.VerifyEvolutionWebhookSecret(http, configuration, tenant.Id, tenant.Slug, bridgeKey, fromGlobalEnv))
                return Results.Unauthorized();

            if (payload.TryGetProperty("event", out var evEl) && evEl.ValueKind == JsonValueKind.String)
            {
                var evName = evEl.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(evName) && !evName.Contains("message", StringComparison.OrdinalIgnoreCase))
                    return Results.Ok(new { ignored = true, reason = $"event:{evName}" });
            }

            if (!payload.TryGetProperty("data", out var dataRaw))
                return Results.Ok(new { ignored = true });

            var dataEl = dataRaw.ValueKind == JsonValueKind.Array && dataRaw.GetArrayLength() > 0
                ? dataRaw[0]
                : dataRaw;
            if (dataEl.ValueKind != JsonValueKind.Object)
                return Results.Ok(new { ignored = true });

            if (dataEl.TryGetProperty("key", out var keyEl) &&
                keyEl.TryGetProperty("fromMe", out var fromMeEl) &&
                fromMeEl.ValueKind == JsonValueKind.True)
            {
                return Results.Ok(new { ignored = true, reason = "fromMe" });
            }

            var rawRemoteJid = dataEl.TryGetProperty("key", out var k2) && k2.TryGetProperty("remoteJid", out var jidEl)
                ? jidEl.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(rawRemoteJid) || rawRemoteJid.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase) || string.Equals(rawRemoteJid, "status@broadcast", StringComparison.OrdinalIgnoreCase))
                return Results.Ok(new { ignored = true, reason = "group_or_empty" });

            var remoteJidAlt = dataEl.TryGetProperty("key", out var k3) && k3.TryGetProperty("remoteJidAlt", out var altEl)
                ? altEl.GetString()
                : null;
            var senderPn = dataEl.TryGetProperty("key", out var k4) && k4.TryGetProperty("senderPn", out var pnKeyEl)
                ? pnKeyEl.GetString()
                : null;
            var externalMsgId = dataEl.TryGetProperty("key", out var k5) && k5.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                ? idEl.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(externalMsgId))
                externalMsgId = $"evo-{Guid.NewGuid():N}";

            var preferredJid = rawRemoteJid.EndsWith("@lid", StringComparison.OrdinalIgnoreCase)
                ? (!string.IsNullOrWhiteSpace(remoteJidAlt) && !remoteJidAlt.EndsWith("@lid", StringComparison.OrdinalIgnoreCase)
                    ? remoteJidAlt
                    : (!string.IsNullOrWhiteSpace(senderPn) ? senderPn : rawRemoteJid))
                : rawRemoteJid;

            var phoneDigits = NormalizeDigits(preferredJid.Split('@')[0]);
            var replyTarget = preferredJid.EndsWith("@lid", StringComparison.OrdinalIgnoreCase) ? preferredJid : phoneDigits;
            if (string.IsNullOrWhiteSpace(phoneDigits))
                return Results.Ok(new { ignored = true, reason = "no_phone" });

            var text = ExtractEvolutionMessageText(dataEl);
            var isAudioMessage = false;
            var audioTranscribed = false;
            if (string.IsNullOrWhiteSpace(text))
            {
                var audioMeta = PitakoWhatsAppMediaAndSecurityHelper.TryExtractAudioMetadata(dataEl);
                if (audioMeta is not null)
                {
                    isAudioMessage = true;
                    var (dlOk, b64Audio, audioMime, _) = await PitakoWhatsAppMediaAndSecurityHelper.DownloadEvolutionAudioBase64Async(
                        bridgeCfg.BridgeUrl, bridgeKey, bridgeCfg.InstanceName, dataEl, audioMeta, ct);
                    if (dlOk && !string.IsNullOrWhiteSpace(b64Audio))
                    {
                        var aiKey = await PitakoBotTrainingHelper.ResolveEffectiveAiKeyAsync(settingRepo, protector, configuration, tenant.Id, ct);
                        var (trOk, transcript, _) = await PitakoWhatsAppMediaAndSecurityHelper.TranscribeAudioWithAiAsync(
                            aiKey, b64Audio, audioMime, settingRepo, tenant.Id, clock.UtcNow, ct);
                        if (trOk && !string.IsNullOrWhiteSpace(transcript))
                        {
                            text = transcript.Trim();
                            audioTranscribed = true;
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(text) && !isAudioMessage)
                return Results.Ok(new { ignored = true, reason = "no_text" });

            var convLock = PitakoWhatsAppSalesAgentService.GetConversationLock(tenant.Id, phoneDigits);
            await convLock.WaitAsync(ct);
            try
            {
                var channels = await channelRepo.ListAllAsync(ct);
                var channel = channels.FirstOrDefault();
                if (channel is null)
                {
                    var chRes = WhatsAppChannelConfig.Create(
                        tenant.Id,
                        tenant.TradeName,
                        tenant.ContactPhone ?? "+5516991098863",
                        $"phone-{tenant.Slug}",
                        $"waba-{tenant.Slug}",
                        "bridge-token",
                        "bridge-secret",
                        "pitako-verify",
                        WhatsAppAutoReplyMode.HybridBotThenAi,
                        $"/loja/{tenant.Slug}");
                    channel = chRes.Value;
                    await channelRepo.AddAsync(channel, ct);
                    await channelRepo.SaveChangesAsync(ct);
                }
                channel.RecordWebhookActivity(clock.UtcNow);
                if (!channel.IsActive)
                    channel.Activate();

                var pushName = dataEl.TryGetProperty("pushName", out var pnEl) ? pnEl.GetString() : null;
                var conv = await convRepo.FindMatchingForInboundAsync(channel.Id, phoneDigits, text, ct);
                if (conv is null)
                {
                    conv = WhatsAppConversation.Start(tenant.Id, channel.Id, phoneDigits, string.IsNullOrWhiteSpace(pushName) ? $"WhatsApp {phoneDigits}" : pushName!, clock.UtcNow).Value;
                    await convRepo.AddAsync(conv, ct);
                }
                else
                {
                    conv.UpdateCustomerNameIfPlaceholder(pushName);
                }

                if (conv.HasExternalMessage(externalMsgId))
                    return Results.Ok(new { ignored = true, reason = "duplicate", externalMsgId });

                var wasArchivedOrResolved = conv.IsArchived || conv.Status == WhatsAppConversationStatus.Resolved;
                var closedByBotInactivity = wasArchivedOrResolved &&
                    !conv.ResolvedByUserId.HasValue &&
                    (conv.ResolvedByUserName?.Contains("Inatividade", StringComparison.OrdinalIgnoreCase) == true ||
                     string.IsNullOrWhiteSpace(conv.ResolvedByUserName));
                var inboundStoredText = isAudioMessage
                    ? (audioTranscribed ? $"[Áudio] {text.Trim()}" : "[Áudio recebido - transcrição indisponível]")
                    : text.Trim();
                conv.RecordInbound(externalMsgId, inboundStoredText, clock.UtcNow);
                if (closedByBotInactivity)
                {
                    // Conversa encerrada automaticamente pelo bot (inatividade / opção 6): reabre em OpenBot para atender novamente
                    conv.ReturnToBot(clock.UtcNow);
                    wasArchivedOrResolved = false;
                }
                else if (wasArchivedOrResolved)
                {
                    await RecordConversationAuditAsync(
                        auditRepo, secDb, null, tenant.Id, phoneDigits, http,
                        $"Conversa {conv.Id} ({conv.CustomerName} - {conv.CustomerPhone}) reaberta automaticamente via WhatsApp por nova mensagem do cliente.",
                        clock.UtcNow, ct);
                }

                var botState = await LoadBotOpsStateAsync(settingRepo, tenant.Id, ct);
                var publicMenuUrl = await PitakoBotTrainingHelper.ResolveStoreMenuUrlAsync(settingRepo, configuration, http, tenant.Slug, ct);
                string? outgoingReply = null;
                var outgoingDirection = WhatsAppMessageDirection.OutboundTraditionalBot;
                var hasBridge = !string.IsNullOrWhiteSpace(bridgeCfg.BridgeUrl) && !string.IsNullOrWhiteSpace(bridgeKey);
                var shouldCloseConversation = false;

                if (isAudioMessage && !audioTranscribed)
                {
                    if (conv.Status != WhatsAppConversationStatus.AssignedHuman && channel.AutoReplyMode != WhatsAppAutoReplyMode.HumanOnly)
                        outgoingReply = $"Recebi seu áudio aqui, mas não consegui entendê-lo direitinho agora. Pode mandar por texto ou gravar mais pertinho do microfone? 😊";
                }
                else
                {
                    var moderation = PitakoBotTrainingHelper.EvaluateMessageModeration(text, tenant.TradeName, $"{publicMenuUrl.TrimEnd('/')}?origem=whatsapp", clock.UtcNow);
                    var lowerIncoming = text.Trim().ToLowerInvariant();
                    var normIncoming = PitakoBotTrainingHelper.NormalizeSearchText(text);
                    var wantsExitToBot = normIncoming is "0" or "opcao 0" or "numero 0" or "sair" or "voltar" or "menu" or "bot" or "opcoes" or "inicio"
                        || normIncoming.Contains("voltar pro bot") || normIncoming.Contains("voltar ao bot")
                        || normIncoming.Contains("voltar ao menu") || normIncoming.Contains("voltar pro menu")
                        || normIncoming.Contains("sair do atendimento") || normIncoming.Contains("cancelar atendimento");
                    var wantsHuman = !wantsExitToBot && (normIncoming is "5" or "opcao 5" or "numero 5"
                        || lowerIncoming.Contains("atendente") || lowerIncoming.Contains("humano") || lowerIncoming.Contains("gerente")
                        || normIncoming.Contains("responsavel") || lowerIncoming.Contains("ouvidoria") || normIncoming.Contains("falar com alguem"));

                    if (moderation.Triggered)
                    {
                        if (moderation.ShouldCountAsOffensive)
                        {
                            botState.ProfanityBlockedCount += 1;
                            await SaveBotOpsStateAsync(settingRepo, tenant.Id, botState, clock.UtcNow, ct);
                        }
                        outgoingReply = moderation.NeutralReply;
                    }
                    else if (wantsExitToBot)
                    {
                        var greeting = PitakoBotTrainingHelper.GetBrazilGreeting(clock.UtcNow);
                        var wasInHumanQueue = conv.Status is WhatsAppConversationStatus.WaitingHuman or WhatsAppConversationStatus.AssignedHuman;
                        if (normIncoming == "sair" && !wasInHumanQueue)
                        {
                            botState.OptOutCount += 1;
                            await SaveBotOpsStateAsync(settingRepo, tenant.Id, botState, clock.UtcNow, ct);
                            shouldCloseConversation = true;
                            outgoingReply = $"{greeting}! Tudo certo! Quando quiser consultar nosso cardápio ou pedir na {tenant.TradeName}, é só mandar *0* ou *Oi* por aqui ou acessar: {publicMenuUrl}?origem=whatsapp";
                        }
                        else
                        {
                            conv.ReturnToBot(clock.UtcNow);
                            var historyLines = conv.Messages
                                .OrderBy(m => m.SentAtUtc)
                                .SkipLast(1)
                                .TakeLast(18)
                                .Select(m => $"{(m.Direction == WhatsAppMessageDirection.Inbound ? "Cliente" : "Atendente")}: {m.ContentText}")
                                .ToList();
                            var menuResult = await salesAgent.ProcessTurnAsync(new SalesAgentTurnRequest(
                                tenant,
                                phoneDigits,
                                string.IsNullOrWhiteSpace(pushName) ? conv.CustomerName : pushName!,
                                replyTarget,
                                "0",
                                historyLines,
                                publicMenuUrl,
                                SendMediaViaBridge: hasBridge,
                                BridgeUrl: bridgeCfg.BridgeUrl,
                                BridgeApiKey: bridgeKey,
                                BridgeInstanceName: bridgeCfg.InstanceName), ct);
                            outgoingReply = menuResult.ReplyText;
                        }
                    }
                    else if (wantsHuman)
                    {
                        conv.RequestHumanHandoff("Cliente solicitou gerente / atendimento humano", clock.UtcNow);
                        outgoingReply = $"Vou transferir você para o nosso gerente / equipe aqui na *{tenant.TradeName}* agora mesmo. Em instantes alguém continua por aqui com você!\n\n_(Se preferir sair da fila e voltar ao autoatendimento, digite *0*, *VOLTAR* ou *SAIR*.)_";
                    }
                    else if (wasArchivedOrResolved || conv.Status is WhatsAppConversationStatus.AssignedHuman or WhatsAppConversationStatus.WaitingHuman)
                    {
                        outgoingReply = null;
                    }
                    else if (botState.AiEnabled && channel.IsActive && channel.AutoReplyMode != WhatsAppAutoReplyMode.HumanOnly)
                    {
                        var historyLines = conv.Messages
                            .OrderBy(m => m.SentAtUtc)
                            .SkipLast(1)
                            .TakeLast(18)
                            .Select(m => $"{(m.Direction == WhatsAppMessageDirection.Inbound ? "Cliente" : "Atendente")}: {m.ContentText}")
                            .ToList();

                        var agentResult = await salesAgent.ProcessTurnAsync(new SalesAgentTurnRequest(
                            tenant,
                            phoneDigits,
                            string.IsNullOrWhiteSpace(pushName) ? conv.CustomerName : pushName!,
                            replyTarget,
                            text.Trim(),
                            historyLines,
                            publicMenuUrl,
                            SendMediaViaBridge: hasBridge,
                            BridgeUrl: bridgeCfg.BridgeUrl,
                            BridgeApiKey: bridgeKey,
                            BridgeInstanceName: bridgeCfg.InstanceName), ct);

                        outgoingReply = agentResult.ReplyText;
                        outgoingDirection = agentResult.UsedExternalLlm
                            ? WhatsAppMessageDirection.OutboundAiGrounded
                            : WhatsAppMessageDirection.OutboundTraditionalBot;
                        if (agentResult.RequestedHumanHandoff)
                            conv.RequestHumanHandoff("Agente solicitou atendimento humano", clock.UtcNow);
                        if (agentResult.RequestedSessionClose)
                            shouldCloseConversation = true;
                    }
                }

                var bridgeSent = false;
                string? bridgeSendDetail = null;
                Guid? outboundMsgId = null;

                if (!string.IsNullOrWhiteSpace(outgoingReply))
                {
                    if (hasBridge)
                    {
                        (bridgeSent, bridgeSendDetail) = await PitakoBotTrainingHelper.SendEvolutionTextAsync(
                            bridgeCfg.BridgeUrl, bridgeKey!, bridgeCfg.InstanceName, replyTarget, outgoingReply, ct);
                    }
                    else
                    {
                        bridgeSent = false;
                        bridgeSendDetail = "Bridge WhatsApp não configurada";
                    }

                    var outRes = conv.RecordOutbound(
                        outgoingDirection,
                        null,
                        outgoingReply,
                        deliveredToCloud: bridgeSent,
                        deliveryError: bridgeSent ? null : bridgeSendDetail,
                        groundedByFacts: true,
                        clock.UtcNow);
                    if (outRes.IsSuccess)
                        outboundMsgId = outRes.Value.Id;
                }

                if (shouldCloseConversation)
                    conv.Resolve(clock.UtcNow);

                await convRepo.SaveChangesAsync(ct);

                await inboxNotifier.NotifyAsync(new InboxRealtimeNotification(
                    tenant.Id,
                    conv.Id,
                    conv.CustomerPhone,
                    conv.Status,
                    conv.LastMessagePreview,
                    clock.UtcNow), ct);

                return Results.Ok(new
                {
                    processed = true,
                    externalMsgId,
                    audioTranscribed,
                    replied = !string.IsNullOrWhiteSpace(outgoingReply),
                    bridgeSent,
                    bridgeSendDetail,
                    outboundMsgId
                });
            }
            finally
            {
                convLock.Release();
            }
        }).RequireRateLimiting("webhook-ingress");

        wa.MapPost("/campaigns", async (
            CreateCampaignReq req,
            ApiSecurityGuard guard,
            IWhatsAppConversationRepository convRepo,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.WhatsApp, PermissionAction.Create, ct);
            if (err is not null) return err;

            if (string.IsNullOrWhiteSpace(req.Title) || string.IsNullOrWhiteSpace(req.MessageText))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Campaign.Required", "Título e texto da campanha são obrigatórios."));

            var tenantId = user!.TenantId!.Value;
            var conversations = await convRepo.ListInboxAsync(ct);
            var targetCount = Math.Max(0, conversations.Select(c => c.CustomerPhone).Distinct().Count());
            var state = await LoadBotOpsStateAsync(settingRepo, tenantId, ct);

            state.Campaigns.Insert(0, new BotCampaignEntry(
                Guid.NewGuid(),
                req.Title.Trim(),
                req.MessageText.Trim(),
                targetCount,
                clock.UtcNow,
                "Pronta / Base LGPD"));
            if (state.Campaigns.Count > 12)
                state.Campaigns = state.Campaigns.Take(12).ToList();

            await SaveBotOpsStateAsync(settingRepo, tenantId, state, clock.UtcNow, ct);
            return Results.Ok(new { created = true, campaigns = state.Campaigns });
        });

        v1.MapGet("/public/store/{slug}/whatsapp-menu-card.png", async (
            string slug,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            IStoreVisualIdentityRepository identityRepo,
            IGlobalSettingRepository settingRepo,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return Results.NotFound();

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var identity = await identityRepo.FindByTenantIdForPublicViewAsync(tenant.Id, ct);
            var png = await PitakoWhatsAppMenuCardRenderer.RenderStoreMenuCardPngAsync(
                tenant,
                identity?.GetPublishedView(),
                settingRepo,
                ct);
            return Results.File(png, "image/png");
        });

        v1.MapGet("/public/store/{slug}/chat", async (
            string slug,
            string? sessionToken,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            IWhatsAppConversationRepository convRepo,
            IWhatsAppSecretProtector protector,
            IGlobalSettingRepository settingRepo,
            IStoreVisualIdentityRepository identityRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou inativo no momento."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var ops = await LoadStoreOpsStateAsync(settingRepo, tenant.Id, tenant, ct);
            var identity = await identityRepo.FindByTenantIdForPublicViewAsync(tenant.Id, ct);
            var pub = identity?.GetPublishedView();
            var opStatus = StoreOperatingHoursHelper.Evaluate(pub?.OperatingHoursJson, pub?.IsTemporarilyPaused ?? false, pub?.PauseReason, clock.UtcNow);

            var effectiveSessionToken = !string.IsNullOrWhiteSpace(sessionToken)
                ? sessionToken
                : http.Request.Headers["X-Pitako-Chat-Token"].FirstOrDefault();

            WhatsAppConversation? conv = null;
            if (TryValidateWebChatToken(protector, effectiveSessionToken, tenant.Id, clock.UtcNow, out var verifiedConvId))
            {
                conv = await convRepo.FindByIdAsync(verifiedConvId, ct);
                if (conv is not null && conv.TenantId != tenant.Id)
                    conv = null;
            }

            var messagesDto = conv is null
                ? []
                : conv.Messages.OrderBy(m => m.SentAtUtc).Select(m => new ChatMessageDto(m.Id, m.Direction.ToString(), m.ContentText, m.SentAtUtc)).ToList();

            return Results.Ok(new
            {
                agentName = ops.ChatAgentName,
                storeName = tenant.TradeName,
                isOpen = opStatus.IsOpenNow,
                statusBadge = opStatus.StatusLabel,
                messages = messagesDto
            });
        }).RequireRateLimiting("public-order-tracking");

        v1.MapPost("/public/store/{slug}/chat", async (
            string slug,
            PublicChatMessageReq req,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IWhatsAppSecretProtector protector,
            IGlobalSettingRepository settingRepo,
            IStoreVisualIdentityRepository identityRepo,
            PitakoWhatsAppSalesAgentService salesAgent,
            IInboxRealtimeNotifier inboxNotifier,
            IConfiguration configuration,
            ISecurityAuditRepository auditRepo,
            SecurityDbContext secDb,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou inativo no momento."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);

            if (string.IsNullOrWhiteSpace(req.Message))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Chat.Empty", "Digite sua mensagem."));

            var headerChatToken = !string.IsNullOrWhiteSpace(req.SessionToken)
                ? req.SessionToken
                : http.Request.Headers["X-Pitako-Chat-Token"].FirstOrDefault();

            var cleanPhone = NormalizeDigits(req.CustomerPhone);
            if (cleanPhone.Length < 8)
            {
                var suffixDigits = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
                cleanPhone = string.IsNullOrWhiteSpace(cleanPhone) ? $"web{suffixDigits}" : $"web{cleanPhone}{suffixDigits[^8..]}";
            }

            var channels = await channelRepo.ListAllAsync(ct);
            var channel = channels.FirstOrDefault();
            if (channel is null)
            {
                var chRes = WhatsAppChannelConfig.Create(
                    tenant.Id,
                    tenant.TradeName,
                    tenant.ContactPhone ?? "+5516991098863",
                    $"phone-{tenant.Slug}",
                    $"waba-{tenant.Slug}",
                    "sandbox-token",
                    "sandbox-secret",
                    "pitako-verify",
                    WhatsAppAutoReplyMode.HybridBotThenAi,
                    $"/loja/{tenant.Slug}");
                channel = chRes.Value;
                await channelRepo.AddAsync(channel, ct);
                await channelRepo.SaveChangesAsync(ct);
            }

            var textTrimmed = req.Message.Trim();
            var lowerText = textTrimmed.ToLowerInvariant();
            var botState = await LoadBotOpsStateAsync(settingRepo, tenant.Id, ct);
            var publicMenuUrl = await PitakoBotTrainingHelper.ResolveStoreMenuUrlAsync(settingRepo, configuration, http, tenant.Slug, ct);
            var moderation = PitakoBotTrainingHelper.EvaluateMessageModeration(textTrimmed, tenant.TradeName, $"{publicMenuUrl.TrimEnd('/')}?origem=whatsapp", clock.UtcNow);

            if (moderation.Triggered && moderation.ShouldCountAsOffensive)
            {
                var ip = http.Connection.RemoteIpAddress?.ToString() ?? "WebChat";
                await auditRepo.AddAsync(new SecurityAuditLog(
                    Guid.NewGuid(),
                    SecurityEventType.CrossTenantAttemptBlocked,
                    UserScope.Establishment,
                    tenant.Id,
                    null,
                    null,
                    cleanPhone,
                    ip,
                    false,
                    $"Linguagem ofensiva moderada ({moderation.Category}) no chat web do remetente {cleanPhone}.",
                    clock.UtcNow), ct);
                await secDb.SaveChangesAsync(ct);

                botState.ProfanityBlockedCount += 1;
                await SaveBotOpsStateAsync(settingRepo, tenant.Id, botState, clock.UtcNow, ct);
            }

            var isComplaint = lowerText.Contains("reclam") || lowerText.Contains("atras") || lowerText.Contains("errado") || lowerText.Contains("ruim") || lowerText.Contains("demor") || lowerText.Contains("sugest") || lowerText.Contains("problema") || lowerText.Contains("faltou");
            if (isComplaint)
            {
                var fbList = await PitakoBotTrainingHelper.LoadFeedbacksAsync(
                    settingRepo,
                    tenant.Id,
                    botState.Feedbacks.Select(f => (f.Id, f.CustomerPhone, f.MessageText, f.CreatedAtUtc)).ToList(),
                    ct);
                fbList.Insert(0, new BotFeedbackRecord(
                    Guid.NewGuid(),
                    cleanPhone,
                    string.IsNullOrWhiteSpace(req.CustomerName) ? "Cliente" : req.CustomerName.Trim(),
                    textTrimmed,
                    clock.UtcNow,
                    "Pending"));
                await PitakoBotTrainingHelper.SaveFeedbacksAsync(settingRepo, tenant.Id, fbList, clock.UtcNow, ct);
                if (botState.Feedbacks.Count > 0)
                {
                    botState.Feedbacks = [];
                    await SaveBotOpsStateAsync(settingRepo, tenant.Id, botState, clock.UtcNow, ct);
                }
            }

            var ops = await LoadStoreOpsStateAsync(settingRepo, tenant.Id, tenant, ct);
            var identity = await identityRepo.FindByTenantIdForPublicViewAsync(tenant.Id, ct);
            var pub = identity?.GetPublishedView();
            var opStatus = StoreOperatingHoursHelper.Evaluate(pub?.OperatingHoursJson, pub?.IsTemporarilyPaused ?? false, pub?.PauseReason, clock.UtcNow);

            var turnStartedAtUtc = clock.UtcNow;
            var conv = await convRepo.FindMatchingForInboundAsync(channel.Id, cleanPhone, textTrimmed, ct);
            var isNewWebConv = conv is null;
            if (conv is null)
            {
                var st = WhatsAppConversation.Start(tenant.Id, channel.Id, cleanPhone, string.IsNullOrWhiteSpace(req.CustomerName) ? "Cliente Vitrine" : req.CustomerName.Trim(), clock.UtcNow);
                if (st.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(st.Error);
                conv = st.Value;
                await convRepo.AddAsync(conv, ct);
            }
            else
            {
                conv.UpdateCustomerNameIfPlaceholder(req.CustomerName);
            }

            var wasArchivedOrResolved = conv.IsArchived || conv.Status == WhatsAppConversationStatus.Resolved;
            var closedByBotInactivity = wasArchivedOrResolved &&
                !conv.ResolvedByUserId.HasValue &&
                (conv.ResolvedByUserName?.Contains("Inatividade", StringComparison.OrdinalIgnoreCase) == true ||
                 string.IsNullOrWhiteSpace(conv.ResolvedByUserName));
            conv.RecordInbound($"web-{Guid.NewGuid():N}", textTrimmed, clock.UtcNow);
            if (closedByBotInactivity)
            {
                conv.ReturnToBot(clock.UtcNow);
                wasArchivedOrResolved = false;
            }
            else if (wasArchivedOrResolved)
            {
                await RecordConversationAuditAsync(
                    auditRepo, secDb, null, tenant.Id, cleanPhone, http,
                    $"Conversa {conv.Id} ({conv.CustomerName} - {conv.CustomerPhone}) reaberta automaticamente via Chat Vitrine por nova mensagem do cliente.",
                    clock.UtcNow, ct);
            }

            var normWebMsg = PitakoBotTrainingHelper.NormalizeSearchText(textTrimmed);
            var wantsWebMenu = normWebMsg is "0" or "opcao 0" or "numero 0" or "sair" or "voltar" or "menu" or "bot" or "opcoes" or "inicio"
                || normWebMsg.Contains("voltar pro bot") || normWebMsg.Contains("voltar ao bot")
                || normWebMsg.Contains("voltar ao menu") || normWebMsg.Contains("voltar pro menu")
                || normWebMsg.Contains("sair do atendimento");
            var wantsWebHuman = !wantsWebMenu && (normWebMsg is "5" or "opcao 5" or "numero 5"
                || lowerText.Contains("atendente") || lowerText.Contains("humano") || lowerText.Contains("gerente")
                || normWebMsg.Contains("responsavel") || lowerText.Contains("ouvidoria"));

            if (moderation.Triggered)
            {
                conv.RecordOutbound(WhatsAppMessageDirection.OutboundTraditionalBot, null, moderation.NeutralReply, true, null, true, clock.UtcNow);
            }
            else if (wantsWebMenu)
            {
                conv.ReturnToBot(clock.UtcNow);
                var historyLines = conv.Messages
                    .OrderBy(m => m.SentAtUtc)
                    .SkipLast(1)
                    .TakeLast(18)
                    .Select(m => $"{(m.Direction == WhatsAppMessageDirection.Inbound ? "Cliente" : "Atendente")}: {m.ContentText}")
                    .ToList();
                var menuResult = await salesAgent.ProcessTurnAsync(new SalesAgentTurnRequest(
                    tenant,
                    cleanPhone,
                    string.IsNullOrWhiteSpace(req.CustomerName) ? conv.CustomerName : req.CustomerName.Trim(),
                    cleanPhone,
                    "0",
                    historyLines,
                    publicMenuUrl,
                    SendMediaViaBridge: false), ct);
                conv.RecordOutbound(
                    WhatsAppMessageDirection.OutboundTraditionalBot,
                    null,
                    menuResult.ReplyText,
                    true,
                    null,
                    true,
                    clock.UtcNow);
            }
            else if (wantsWebHuman)
            {
                conv.RequestHumanHandoff("Cliente solicitou gerente / atendimento humano no chat", clock.UtcNow);
                conv.RecordOutbound(
                    WhatsAppMessageDirection.OutboundTraditionalBot,
                    null,
                    $"Vou transferir você para o nosso gerente / equipe da *{tenant.TradeName}* agora mesmo. Em instantes alguém continua por aqui!\n\n_(Se preferir voltar comigo no automático, digite *0*, *VOLTAR* ou *SAIR*.)_",
                    true,
                    null,
                    true,
                    clock.UtcNow);
            }
            else if (wasArchivedOrResolved || conv.Status is WhatsAppConversationStatus.AssignedHuman or WhatsAppConversationStatus.WaitingHuman)
            {
                // Mantém em Aguardando Atendimento / Em Atendimento sem sobrescrever com bot automático
            }
            else if (botState.AiEnabled && channel.IsActive && channel.AutoReplyMode != WhatsAppAutoReplyMode.HumanOnly)
            {
                var historyLines = conv.Messages
                    .OrderBy(m => m.SentAtUtc)
                    .SkipLast(1)
                    .TakeLast(18)
                    .Select(m => $"{(m.Direction == WhatsAppMessageDirection.Inbound ? "Cliente" : "Atendente")}: {m.ContentText}")
                    .ToList();

                var agentResult = await salesAgent.ProcessTurnAsync(new SalesAgentTurnRequest(
                    tenant,
                    cleanPhone,
                    string.IsNullOrWhiteSpace(req.CustomerName) ? conv.CustomerName : req.CustomerName.Trim(),
                    cleanPhone,
                    textTrimmed,
                    historyLines,
                    publicMenuUrl,
                    SendMediaViaBridge: false), ct);

                conv.RecordOutbound(
                    agentResult.UsedExternalLlm ? WhatsAppMessageDirection.OutboundAiGrounded : WhatsAppMessageDirection.OutboundTraditionalBot,
                    null,
                    agentResult.ReplyText,
                    true,
                    null,
                    true,
                    clock.UtcNow);
                if (agentResult.RequestedHumanHandoff)
                    conv.RequestHumanHandoff("Agente solicitou atendimento humano no chat", clock.UtcNow);
                if (agentResult.RequestedSessionClose)
                    conv.Resolve(clock.UtcNow, null, "Atendimento Encerrado", autoArchive: true);
            }
            else if (!opStatus.IsOpenNow && ops.AutoReplyWhenClosedEnabled && !string.IsNullOrWhiteSpace(ops.AutoReplyWhenClosedMessage))
            {
                var formatted = ops.AutoReplyWhenClosedMessage.Replace("{HORARIO}", opStatus.DetailText, StringComparison.OrdinalIgnoreCase);
                conv.RecordOutbound(WhatsAppMessageDirection.OutboundAiGrounded, null, formatted, true, null, true, clock.UtcNow);
            }

            await convRepo.SaveChangesAsync(ct);

            await inboxNotifier.NotifyAsync(new InboxRealtimeNotification(
                tenant.Id,
                conv.Id,
                conv.CustomerPhone,
                conv.Status,
                conv.LastMessagePreview,
                clock.UtcNow), ct);

            var webTraining = await PitakoBotTrainingHelper.LoadTrainingAsync(settingRepo, tenant.Id, ct, tenant, publicMenuUrl);
            var effectiveWebAgentName = PitakoBotTrainingHelper.ResolveEffectiveAttendantName(webTraining.AttendantName, ops.ChatAgentName, tenant.TradeName);
            var issuedChatToken = IssueWebChatToken(protector, tenant.Id, conv.Id, clock.UtcNow);
            var canReadHistory = isNewWebConv ||
                (TryValidateWebChatToken(protector, headerChatToken, tenant.Id, clock.UtcNow, out var tokConvId) && tokConvId == conv.Id);
            var visibleMsgs = (canReadHistory
                    ? conv.Messages
                    : conv.Messages.Where(m => m.SentAtUtc >= turnStartedAtUtc))
                .OrderBy(m => m.SentAtUtc)
                .Select(m => new ChatMessageDto(m.Id, m.Direction.ToString(), m.ContentText, m.SentAtUtc));

            return Results.Ok(new
            {
                conversationId = conv.Id,
                sessionToken = issuedChatToken,
                agentName = effectiveWebAgentName,
                messages = visibleMsgs
            });
        }).RequireRateLimiting("public-order-tracking");
    }

    private static void MapPrintingSuiteEndpoints(RouteGroupBuilder v1)
    {
        var printing = v1.MapGroup("/printing");
        PitakoLocalAgentEndpoints.MapLocalAgentEndpoints(printing);

        printing.MapGet("/printers", async (
            ApiSecurityGuard guard,
            IPrinterProfileRepository printerRepo,
            ISectorRoutingRuleRepository routingRepo,
            IPrintJobRepository jobRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Printing, ct);
            if (err is not null) return err;

            var printers = await printerRepo.ListAllAsync(ct);
            var printerMap = printers.ToDictionary(p => p.Id);
            var rules = await routingRepo.ListActiveAsync(ct);
            var jobs = await jobRepo.ListRecentAsync(15, ct);

            return Results.Ok(new
            {
                printers = printers.Select(p =>
                {
                    var matchingRule = rules.FirstOrDefault(r => r.PrimaryPrinterId == p.Id);
                    var sectorLabel = matchingRule?.SectorType.ToString() ?? (p.PrinterCode.Contains("COZINHA", StringComparison.OrdinalIgnoreCase) ? "Kitchen" : "Counter");
                    return new
                    {
                        p.Id,
                        p.PrinterCode,
                        p.DisplayName,
                        sector = sectorLabel,
                        isPrimaryForSector = matchingRule is not null,
                        connectionKind = p.ConnectionKind.ToString(),
                        p.EndpointOrPort,
                        paperWidthMm = (int)p.PaperWidthMm,
                        status = p.Status.ToString(),
                        isAutoPrintEnabled = p.Status == PrinterStatus.Online
                    };
                }),
                recentJobs = jobs.Select(j =>
                {
                    printerMap.TryGetValue(j.ActualPrinterId ?? j.TargetPrinterId, out var targetPrinter);
                    return new
                    {
                        j.Id,
                        j.OrderOrTabReference,
                        printerDisplayName = targetPrinter?.DisplayName ?? j.SectorType.ToString(),
                        printerCode = targetPrinter?.PrinterCode ?? j.SectorType.ToString(),
                        status = j.Status.ToString(),
                        createdAtUtc = j.JobCreatedAtUtc
                    };
                })
            });
        });

        printing.MapPost("/printers/register", async (
            CreatePrinterProfileReq req,
            ApiSecurityGuard guard,
            IPrinterProfileRepository printerRepo,
            ISectorRoutingRuleRepository routingRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Printing, PermissionAction.Create, ct);
            if (err is not null) return err;

            if (string.IsNullOrWhiteSpace(req.DisplayName) || string.IsNullOrWhiteSpace(req.EndpointOrPort))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Printer.FieldsRequired", "Informe o nome e a porta/IP da impressora."));

            var rawCode = string.IsNullOrWhiteSpace(req.PrinterCode)
                ? $"PRT-{req.Sector}-{DateTimeOffset.UtcNow:HHmmss}"
                : req.PrinterCode.Trim();
            var normalizedCode = new string(rawCode.ToUpperInvariant().Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
            if (string.IsNullOrWhiteSpace(normalizedCode))
                normalizedCode = $"PRT-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

            if (await printerRepo.FindByCodeAsync(normalizedCode, ct) is not null)
                normalizedCode = $"{normalizedCode[..Math.Min(28, normalizedCode.Length)]}-{DateTimeOffset.UtcNow:ss}";

            var connKind = Enum.TryParse<PrinterConnectionKind>(req.ConnectionKind, true, out var parsedConn)
                ? parsedConn
                : (req.EndpointOrPort.Contains(':') || req.EndpointOrPort.Contains('.')
                    ? PrinterConnectionKind.NetworkTcpEscPos
                    : PrinterConnectionKind.UsbSpooler);
            var paperWidth = req.PaperWidthMm == 58 ? PaperWidthMm.Mm58 : PaperWidthMm.Mm80;
            var sectorType = Enum.TryParse<ProductionSectorType>(req.Sector, true, out var parsedSec)
                ? parsedSec
                : ProductionSectorType.Kitchen;

            var createRes = PrinterProfile.Create(
                user!.TenantId!.Value,
                normalizedCode,
                req.DisplayName.Trim(),
                connKind,
                req.EndpointOrPort.Trim(),
                paperWidth);

            if (createRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(createRes.Error);

            var printer = createRes.Value;
            await printerRepo.AddAsync(printer, ct);

            var existingRule = await routingRepo.FindMatchingRuleAsync(sectorType, null, ct);
            if (req.SetAsPrimary || existingRule is null)
            {
                if (existingRule is null)
                {
                    var ruleRes = SectorRoutingRule.Create(user.TenantId!.Value, sectorType, printer.Id);
                    if (ruleRes.IsSuccess)
                        await routingRepo.AddAsync(ruleRes.Value, ct);
                }
                else
                {
                    existingRule.UpdatePrinters(printer.Id, existingRule.FallbackPrinterId, existingRule.CopiesCount);
                }
            }

            await printerRepo.SaveChangesAsync(ct);
            await routingRepo.SaveChangesAsync(ct);

            return Results.Ok(new
            {
                printer.Id,
                printer.PrinterCode,
                printer.DisplayName,
                sector = sectorType.ToString(),
                isPrimaryForSector = req.SetAsPrimary || existingRule is null,
                connectionKind = printer.ConnectionKind.ToString(),
                printer.EndpointOrPort,
                paperWidthMm = (int)printer.PaperWidthMm
            });
        });

        printing.MapPost("/printers/{id:guid}/select", async (
            Guid id,
            string? sector,
            ApiSecurityGuard guard,
            IPrinterProfileRepository printerRepo,
            ISectorRoutingRuleRepository routingRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Printing, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var printer = await printerRepo.FindByIdAsync(id, ct);
            if (printer is null || printer.TenantId != user!.TenantId)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Printer.NotFound", "Impressora não encontrada."));

            printer.SetStatus(PrinterStatus.Online);

            var rules = await routingRepo.ListActiveAsync(ct);
            var existingPrinterRule = rules.FirstOrDefault(r => r.PrimaryPrinterId == id);
            var sectorType = Enum.TryParse<ProductionSectorType>(sector, true, out var parsedSec)
                ? parsedSec
                : existingPrinterRule?.SectorType
                    ?? (printer.PrinterCode.Contains("COZINHA", StringComparison.OrdinalIgnoreCase)
                        ? ProductionSectorType.Kitchen
                        : ProductionSectorType.Counter);

            var targetRule = await routingRepo.FindMatchingRuleAsync(sectorType, null, ct);
            if (targetRule is null)
            {
                var ruleRes = SectorRoutingRule.Create(user.TenantId!.Value, sectorType, printer.Id);
                if (ruleRes.IsSuccess)
                    await routingRepo.AddAsync(ruleRes.Value, ct);
            }
            else
            {
                var backup = targetRule.FallbackPrinterId == printer.Id ? null : targetRule.FallbackPrinterId;
                targetRule.UpdatePrinters(printer.Id, backup, targetRule.CopiesCount);
            }

            await printerRepo.SaveChangesAsync(ct);
            await routingRepo.SaveChangesAsync(ct);

            return Results.Ok(new { selected = true, printer.Id, printer.DisplayName, sector = sectorType.ToString() });
        });

        printing.MapDelete("/printers/{id:guid}", async (
            Guid id,
            ApiSecurityGuard guard,
            IPrinterProfileRepository printerRepo,
            ISectorRoutingRuleRepository routingRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Printing, PermissionAction.Delete, ct);
            if (err is not null) return err;

            var printer = await printerRepo.FindByIdAsync(id, ct);
            if (printer is null || printer.TenantId != user!.TenantId)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Printer.NotFound", "Impressora não encontrada."));

            await routingRepo.RemoveRulesForPrinterAsync(id, ct);
            await routingRepo.SaveChangesAsync(ct);

            printerRepo.Remove(printer);
            await printerRepo.SaveChangesAsync(ct);

            return Results.Ok(new { deleted = true, id });
        });

        printing.MapPost("/printers/{id:guid}/toggle-auto", async (
            Guid id,
            ApiSecurityGuard guard,
            IPrinterProfileRepository printerRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Printing, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var printer = await printerRepo.FindByIdAsync(id, ct);
            if (printer is null || printer.TenantId != user!.TenantId)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Printer.NotFound", "Impressora não encontrada."));

            var nextStatus = printer.Status == PrinterStatus.Online ? PrinterStatus.Paused : PrinterStatus.Online;
            printer.SetStatus(nextStatus);
            await printerRepo.SaveChangesAsync(ct);

            return Results.Ok(new
            {
                printer.Id,
                printer.PrinterCode,
                status = printer.Status.ToString(),
                isAutoPrintEnabled = printer.Status == PrinterStatus.Online
            });
        });

        printing.MapPost("/printers/{id:guid}/test", async (
            Guid id,
            ApiSecurityGuard guard,
            IPrinterProfileRepository printerRepo,
            IPrintJobRepository jobRepo,
            IGlobalSettingRepository settingRepo,
            IStorePrintIdentityProvider identityProvider,
            IThermalPrinterTransport transport,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Printing, PermissionAction.Print, ct);
            if (err is not null) return err;

            var printer = await printerRepo.FindByIdAsync(id, ct);
            if (printer is null || printer.TenantId != user!.TenantId)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Printer.NotFound", "Impressora não encontrada."));

            var idRes = await identityProvider.GetStorePrintIdentityAsync(user.TenantId!.Value, ct);
            if (idRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(idRes.Error);

            var storeId = idRes.Value;
            var width = printer.ColumnWidth;
            var divider = new string('-', width);
            var sb = new StringBuilder();
            sb.AppendLine(CenterText(storeId.TradeName.ToUpperInvariant(), width));
            sb.AppendLine(CenterText($"CNPJ: {storeId.Cnpj.Formatted}", width));
            if (!string.IsNullOrWhiteSpace(storeId.Address))
                sb.AppendLine(CenterText(storeId.Address, width));
            sb.AppendLine(divider);
            sb.AppendLine($"TESTE DE IMPRESSAO - {printer.PrinterCode}");
            sb.AppendLine($"Equipamento: {printer.DisplayName}");
            sb.AppendLine($"Bobina: {(int)printer.PaperWidthMm}mm ({printer.EndpointOrPort})");
            sb.AppendLine($"Data/Hora: {clock.UtcNow.ToOffset(TimeSpan.FromHours(-3)):dd/MM/yyyy HH:mm}");
            sb.AppendLine(divider);
            sb.AppendLine("1x Item de Teste Operacional ....... R$ 24,90");
            sb.AppendLine("   Obs: Impressao termica configurada.");
            sb.AppendLine(divider);
            sb.AppendLine(CenterText("DOCUMENTO NAO FISCAL - CONFERENCIA", width));

            var text = sb.ToString();
            var bytes = Encoding.UTF8.GetBytes(text);
            var sendRes = await transport.SendEscPosAsync(printer, bytes, 1, ct);
            var queuedForLocalAgent = false;
            if (!sendRes.IsSuccess)
            {
                queuedForLocalAgent = await PitakoLocalAgentEndpoints.TryEnqueuePendingJobForAgentAsync(
                    settingRepo,
                    jobRepo,
                    user.TenantId!.Value,
                    storeId,
                    printer,
                    ProductionSectorType.Counter,
                    PrintDocumentKind.OrderReceiptNonFiscal,
                    $"TESTE-{printer.PrinterCode}",
                    text,
                    Convert.ToBase64String(bytes),
                    1,
                    clock.UtcNow,
                    ct);
            }

            return Results.Ok(new
            {
                printer.Id,
                printer.PrinterCode,
                printer.DisplayName,
                paperWidthMm = (int)printer.PaperWidthMm,
                storeLogoUrl = storeId.LogoReference,
                storeTradeName = storeId.TradeName,
                storeCnpj = storeId.Cnpj.Formatted,
                hardwareDispatched = sendRes.IsSuccess,
                queuedForLocalAgent,
                statusMessage = sendRes.IsSuccess
                    ? "Comando ESC/POS enviado à impressora."
                    : queuedForLocalAgent
                        ? "Teste enviado para a fila do Agente Local (Windows) desta loja!"
                        : "Prévia térmica gerada com sucesso (sem spooler físico USB/TCP conectado neste host).",
                previewTicketText = text
            });
        });

        v1.MapPost("/orders/{id:guid}/print-ticket", async (
            Guid id,
            int? paperWidthMm,
            string? sector,
            Guid? printerId,
            ApiSecurityGuard guard,
            IOrderRepository orderRepo,
            IPrinterProfileRepository printerRepo,
            IPrintJobRepository jobRepo,
            IGlobalSettingRepository settingRepo,
            IStorePrintIdentityProvider identityProvider,
            IThermalPrinterTransport transport,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Orders, PermissionAction.Print, ct);
            if (err is not null) return err;

            var order = await orderRepo.FindByIdAsync(id, ct);
            if (order is null || order.TenantId != user!.TenantId)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Order.NotFound", "Pedido não encontrado."));

            var idRes = await identityProvider.GetStorePrintIdentityAsync(user.TenantId!.Value, ct);
            if (idRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(idRes.Error);

            var printers = await printerRepo.ListAllAsync(ct);
            var explicitPrinter = printerId.HasValue ? printers.FirstOrDefault(p => p.Id == printerId.Value) : null;
            var widthMm = paperWidthMm == 58 || (paperWidthMm is null && explicitPrinter?.PaperWidthMm == PaperWidthMm.Mm58) ? 58 : 80;
            var cols = widthMm == 58 ? 32 : 48;
            var sec = Enum.TryParse<ProductionSectorType>(sector, true, out var parsedSec)
                ? parsedSec
                : ProductionSectorType.Kitchen;
            var docKind = sec == ProductionSectorType.Cashier
                ? PrintDocumentKind.OrderReceiptNonFiscal
                : order.FulfillmentMode == FulfillmentMode.Delivery
                    ? PrintDocumentKind.ProductionKitchenTicket
                    : PrintDocumentKind.CounterPickupConference;

            var fulfillmentLabel = order.FulfillmentMode switch
            {
                FulfillmentMode.Delivery => "Delivery",
                FulfillmentMode.CounterPickup => order.Channel is OrderChannel.SelfServiceTotem or OrderChannel.PdvCounter
                    ? "PARA VIAGEM"
                    : "Retirada Balcão",
                _ => order.Channel is OrderChannel.SelfServiceTotem or OrderChannel.PdvCounter
                    ? "CONSUMIR NO LOCAL"
                    : "Mesa / Salão"
            };

            var ticketLines = order.Items.Select(i => new TicketLineInput(
                i.ItemTitle,
                i.Quantity,
                string.IsNullOrWhiteSpace(i.CustomizationSummaryText) ? "Padrão" : i.CustomizationSummaryText,
                i.CustomerNotes,
                i.LineSubtotal.Amount)).ToList();

            var payload = new ThermalTicketPayloadInput(
                sec,
                docKind,
                order.OrderNumber,
                $"{order.Channel} ({fulfillmentLabel})",
                string.IsNullOrWhiteSpace(order.CustomerName) ? "Consumidor" : order.CustomerName,
                order.Channel is OrderChannel.SelfServiceTotem or OrderChannel.PdvCounter
                    ? fulfillmentLabel
                    : (order.FulfillmentMode == FulfillmentMode.DineIn ? "Mesa / Salão" : null),
                user.FullName,
                order.PlacedAtUtc,
                ticketLines,
                order.TotalAmount.Amount,
                1);

            var isTestOrder = order.OrderNumber.StartsWith("TESTE-", StringComparison.OrdinalIgnoreCase);
            var (renderedText, escPosBase64) = ThermalTicketRenderer.Render(idRes.Value, payload, cols);
            var divider = new string('-', cols);
            var extraBlock = new StringBuilder();
            if (isTestOrder)
            {
                extraBlock.AppendLine(divider);
                extraBlock.AppendLine("*** MODO TESTE — SEM VALOR FISCAL ***");
                extraBlock.AppendLine("*** SEM COBRANCA / SEM BAIXA ESTOQUE ***");
                extraBlock.AppendLine(divider);
            }
            if (order.FulfillmentMode == FulfillmentMode.CounterPickup)
            {
                extraBlock.AppendLine(new string('=', cols));
                extraBlock.AppendLine(widthMm == 58 ? "*** PREPARAR PARA VIAGEM ***" : "*** ATENCAO COZINHA: PREPARAR PARA VIAGEM ***");
                extraBlock.AppendLine(new string('=', cols));
            }
            else if (order.Channel == OrderChannel.PdvCounter && order.FulfillmentMode == FulfillmentMode.DineIn)
            {
                extraBlock.AppendLine(divider);
                extraBlock.AppendLine("*** CONSUMO NO LOCAL (BALCAO) ***");
                extraBlock.AppendLine(divider);
            }
            extraBlock.Append(renderedText);
            extraBlock.AppendLine($"Pagamento: {order.PaymentMethod} ({(order.IsPaymentConfirmed ? "CONFIRMADO" : "COBRAR")})");
            if (!string.IsNullOrWhiteSpace(order.CustomerPhone))
                extraBlock.AppendLine($"Fone: {order.CustomerPhone}");
            if (!string.IsNullOrWhiteSpace(order.DeliveryAddressSummary))
                extraBlock.AppendLine($"Entrega: {order.DeliveryAddressSummary}");
            if (order.NetDeliveryFee.Amount > 0m)
                extraBlock.AppendLine($"Frete: R$ {order.NetDeliveryFee.Amount:N2}");
            if (order.ItemsDiscount.Amount > 0m)
                extraBlock.AppendLine($"Desconto: -R$ {order.ItemsDiscount.Amount:N2}");
            extraBlock.AppendLine(divider);
            if (isTestOrder)
                extraBlock.AppendLine("MARCA D'AGUA: PEDIDO DE TESTE (ADMIN)");
            extraBlock.AppendLine($"Impresso em: {clock.UtcNow.ToOffset(TimeSpan.FromHours(-3)):dd/MM/yyyy HH:mm:ss}");

            var finalTicketText = extraBlock.ToString();
            var finalEscPos = Convert.ToBase64String(Encoding.UTF8.GetBytes(finalTicketText));

            var targetPrinter = explicitPrinter
                ?? printers
                    .Where(p => p.Status == PrinterStatus.Online)
                    .OrderByDescending(p => (int)p.PaperWidthMm == widthMm)
                    .FirstOrDefault();

            var hardwareDispatched = false;
            var queuedForLocalAgent = false;
            if (!isTestOrder && targetPrinter is not null)
            {
                var sendRes = await transport.SendEscPosAsync(targetPrinter, Encoding.UTF8.GetBytes(finalTicketText), 1, ct);
                hardwareDispatched = sendRes.IsSuccess;
                if (!hardwareDispatched)
                {
                    queuedForLocalAgent = await PitakoLocalAgentEndpoints.TryEnqueuePendingJobForAgentAsync(
                        settingRepo,
                        jobRepo,
                        user.TenantId!.Value,
                        idRes.Value,
                        targetPrinter,
                        sec,
                        docKind,
                        order.OrderNumber,
                        finalTicketText,
                        finalEscPos,
                        1,
                        clock.UtcNow,
                        ct);
                }
            }

            return Results.Ok(new
            {
                orderId = order.Id,
                orderNumber = order.OrderNumber,
                paperWidthMm = widthMm,
                columnWidth = cols,
                storeLogoUrl = idRes.Value.LogoReference,
                storeTradeName = idRes.Value.TradeName,
                storeCnpj = idRes.Value.Cnpj.Formatted,
                storeAddress = idRes.Value.Address,
                storePhone = idRes.Value.Phone,
                hardwareDispatched,
                queuedForLocalAgent,
                printerName = targetPrinter?.DisplayName,
                printerConnectionKind = targetPrinter?.ConnectionKind.ToString(),
                printerEndpointOrPort = targetPrinter?.EndpointOrPort,
                statusMessage = hardwareDispatched
                    ? $"Comanda {widthMm}mm enviada para {targetPrinter!.DisplayName}."
                    : queuedForLocalAgent
                        ? $"Comanda {widthMm}mm enviada para fila do Agente Local ({targetPrinter!.DisplayName})!"
                        : $"Comanda {widthMm}mm pronta para impressão no navegador ou spooler ESC/POS.",
                previewTicketText = finalTicketText,
                escPosBase64 = finalEscPos
            });
        });
    }

    private static void MapReportsAndSettlementEndpoints(RouteGroupBuilder v1)
    {
        v1.MapGet("/reports/executive", async (
            int? days,
            string? startDate,
            string? endDate,
            Guid? courierId,
            string? runStatus,
            ApiSecurityGuard guard,
            IOrderRepository orderRepo,
            ITechnicalSheetRepository sheetRepo,
            IProductRepository productRepo,
            IDeliveryCourierRepository courierRepo,
            IDeliveryDispatchRunRepository runRepo,
            IGlobalSettingRepository settingRepo,
            ITenantRepository tenantRepo,
            IConfiguration configuration,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Reports, ct);
            if (err is not null) return err;

            var brOffset = TimeSpan.FromHours(-3);
            var nowBr = clock.UtcNow.ToOffset(brOffset);
            var windowDays = Math.Clamp(days ?? 7, 1, 90);

            DateTimeOffset cutoffUtc;
            DateTimeOffset endUtc;
            string effectiveStartIso;
            string effectiveEndIso;

            if (DateTime.TryParse(startDate, out var parsedStart) && DateTime.TryParse(endDate, out var parsedEnd))
            {
                if (parsedEnd < parsedStart) (parsedStart, parsedEnd) = (parsedEnd, parsedStart);
                cutoffUtc = new DateTimeOffset(parsedStart.Year, parsedStart.Month, parsedStart.Day, 0, 0, 0, brOffset).ToUniversalTime();
                endUtc = new DateTimeOffset(parsedEnd.Year, parsedEnd.Month, parsedEnd.Day, 23, 59, 59, 999, brOffset).ToUniversalTime();
                effectiveStartIso = parsedStart.ToString("yyyy-MM-dd");
                effectiveEndIso = parsedEnd.ToString("yyyy-MM-dd");
                windowDays = Math.Max(1, (int)Math.Ceiling((parsedEnd - parsedStart).TotalDays) + 1);
            }
            else if (DateTime.TryParse(startDate, out var onlyStart))
            {
                cutoffUtc = new DateTimeOffset(onlyStart.Year, onlyStart.Month, onlyStart.Day, 0, 0, 0, brOffset).ToUniversalTime();
                endUtc = clock.UtcNow;
                effectiveStartIso = onlyStart.ToString("yyyy-MM-dd");
                effectiveEndIso = nowBr.ToString("yyyy-MM-dd");
            }
            else
            {
                cutoffUtc = clock.UtcNow.AddDays(-windowDays);
                endUtc = clock.UtcNow;
                effectiveStartIso = nowBr.AddDays(-windowDays + 1).ToString("yyyy-MM-dd");
                effectiveEndIso = nowBr.ToString("yyyy-MM-dd");
            }

            var tenant = user?.TenantId.HasValue == true
                ? await tenantRepo.FindByIdAsync(user.TenantId.Value, ct)
                : null;
            var ops = tenant is not null
                ? await LoadStoreOpsStateAsync(settingRepo, tenant.Id, tenant, ct)
                : null;

            var allOrders = (await orderRepo.ListRecentAllAsync(500, ct))
                .Where(o => o.PlacedAtUtc >= cutoffUtc && o.PlacedAtUtc <= endUtc)
                .ToList();

            var sheets = await sheetRepo.ListAllAsync(ct);
            var sheetByProduct = sheets.Where(s => s.IsActive && s.ProductId.HasValue)
                .GroupBy(s => s.ProductId!.Value)
                .ToDictionary(g => g.Key, g => g.First());

            var validOrders = allOrders.Where(o => o.Status != OrderStatus.Cancelled).ToList();
            var cancelledOrders = allOrders.Where(o => o.Status == OrderStatus.Cancelled).ToList();

            var netRevenue = validOrders.Sum(o => o.TotalAmount.Amount);
            var deliveryFees = validOrders.Sum(o => o.NetDeliveryFee.Amount);
            var discounts = validOrders.Sum(o => o.ItemsDiscount.Amount + o.DeliveryDiscount.Amount);
            var cancelledTotal = cancelledOrders.Sum(o => o.TotalAmount.Amount);
            var avgTicket = validOrders.Count > 0 ? decimal.Round(netRevenue / validOrders.Count, 2, MidpointRounding.ToEven) : 0m;

            decimal totalCogs = 0m;
            var productSales = new Dictionary<string, SalesBucket>(StringComparer.OrdinalIgnoreCase);
            var addOnCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var order in validOrders)
            {
                foreach (var item in order.Items)
                {
                    var unitCost = item.ProductId.HasValue && sheetByProduct.TryGetValue(item.ProductId.Value, out var sheet)
                        ? sheet.CostPerPortion
                        : decimal.Round(item.UnitPrice.Amount * 0.35m, 2, MidpointRounding.ToEven);
                    var lineCost = unitCost * item.Quantity;
                    totalCogs += lineCost;

                    var cur = productSales.TryGetValue(item.ItemTitle, out var prev) ? prev : new SalesBucket(0, 0m, 0m);
                    productSales[item.ItemTitle] = new SalesBucket(cur.Qty + item.Quantity, cur.Revenue + item.LineSubtotal.Amount, cur.Cost + lineCost);

                    if (!string.IsNullOrWhiteSpace(item.CustomizationSummaryText))
                    {
                        foreach (var rawPart in item.CustomizationSummaryText.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (rawPart.Length is > 2 and < 40)
                                addOnCounts[rawPart] = addOnCounts.GetValueOrDefault(rawPart) + item.Quantity;
                        }
                    }
                }
            }

            var products = await productRepo.ListAllOrderedAsync(ct);
            foreach (var prod in products)
            {
                if (!productSales.ContainsKey(prod.Name))
                    productSales[prod.Name] = new SalesBucket(0, 0m, 0m);
            }

            var grossProfit = decimal.Round(netRevenue - totalCogs, 2, MidpointRounding.ToEven);
            var finishedMinutes = validOrders
                .Where(o => o.CompletedAtUtc.HasValue)
                .Select(o => (o.CompletedAtUtc!.Value - o.PlacedAtUtc).TotalMinutes)
                .Where(m => m > 0 && m < 300)
                .ToList();
            var avgPrepMinutes = finishedMinutes.Count > 0 ? Math.Round(finishedMinutes.Average(), 0) : 0;

            var byHour = Enumerable.Range(0, 24)
                .Select(h => new
                {
                    hour = $"{h:00}h",
                    count = validOrders.Count(o => o.PlacedAtUtc.ToOffset(TimeSpan.FromHours(-3)).Hour == h)
                })
                .Where(x => x.count > 0)
                .OrderByDescending(x => x.count)
                .Take(8)
                .ToList();

            var paymentMethods = validOrders
                .GroupBy(o => string.IsNullOrWhiteSpace(o.PaymentMethod) ? "PIX" : o.PaymentMethod!)
                .Select(g => new { method = g.Key, count = g.Count(), total = g.Sum(x => x.TotalAmount.Amount) })
                .OrderByDescending(x => x.total)
                .ToList();

            var statusCounts = allOrders
                .GroupBy(o => o.Status.ToString())
                .Select(g => new { status = g.Key, count = g.Count() })
                .ToList();

            var couriers = await courierRepo.ListAllAsync(ct);
            var courierRepoIdFilter = courierId;
            var courierMap = couriers.ToDictionary(c => c.Id);
            var unified = await DeliverySettlementCalculator.ComputeAsync(
                couriers,
                runRepo,
                http.RequestServices.GetRequiredService<IDeliveryHubRepository>(),
                orderRepo,
                cutoffUtc,
                endUtc,
                courierRepoIdFilter,
                runStatus,
                ct);

            var settlementBalance = decimal.Round(unified.TotalNetPayable - unified.TotalCashCollected, 2, MidpointRounding.ToEven);

            return Results.Ok(new
            {
                windowDays,
                startDateIso = effectiveStartIso,
                endDateIso = effectiveEndIso,
                storeWhatsAppPhone = ops?.StoreWhatsAppPhone ?? tenant?.ContactPhone,
                financialKpis = new
                {
                    netRevenue,
                    validOrderCount = validOrders.Count,
                    deliveryFees,
                    discounts,
                    cancelledCount = cancelledOrders.Count,
                    cancelledTotal,
                    returnedCount = 0,
                    cogs = decimal.Round(totalCogs, 2, MidpointRounding.ToEven),
                    grossProfit,
                    avgTicket,
                    avgPrepMinutes
                },
                bestSellingProducts = productSales
                    .OrderByDescending(kv => kv.Value.Qty)
                    .ThenByDescending(kv => kv.Value.Revenue)
                    .Take(8)
                    .Select(kv => new { name = kv.Key, quantity = kv.Value.Qty, revenue = kv.Value.Revenue, cost = kv.Value.Cost }),
                leastSellingProducts = productSales
                    .OrderBy(kv => kv.Value.Qty)
                    .Take(6)
                    .Select(kv => new { name = kv.Key, quantity = kv.Value.Qty, revenue = kv.Value.Revenue }),
                topCustomizations = addOnCounts
                    .OrderByDescending(kv => kv.Value)
                    .Take(10)
                    .Select(kv => new { name = kv.Key, count = kv.Value }),
                peakHours = byHour,
                paymentMethods,
                statusCounts,
                courierSettlement = new
                {
                    couriers = couriers.Select(c => new
                    {
                        c.Id,
                        c.FullName,
                        c.Phone,
                        vehicleType = c.VehicleType.ToString(),
                        c.LicensePlate
                    }),
                    totalDeliveries = unified.TotalDeliveredStops,
                    totalDistanceKm = unified.TotalDistanceKm,
                    totalCommissions = unified.TotalCommissions,
                    totalShifts = unified.TotalShifts,
                    totalBonuses = unified.TotalBonuses,
                    totalDeductions = unified.TotalDeductions,
                    totalAdvances = unified.TotalAdvances,
                    totalFreightPayable = unified.TotalNetPayable,
                    cashCollected = unified.TotalCashCollected,
                    settlementBalance,
                    rows = unified.CourierRows,
                    runs = unified.ValidRuns.Select(r => new
                    {
                        r.Id,
                        r.RunCode,
                        courierName = courierMap.TryGetValue(r.CourierId, out var c) ? c.FullName : "Entregador",
                        status = r.Status.ToString(),
                        r.TotalEstimatedDistanceKm,
                        freightCommission = r.TotalCommission.Amount,
                        r.AssignedAtUtc,
                        stops = r.Stops.OrderBy(s => s.StopSequence).Select(s => new
                        {
                            s.OrderNumberSnapshot,
                            s.CustomerNameSnapshot,
                            s.DestinationAddress,
                            s.LegDistanceKm,
                            commission = s.CourierCommission.Amount,
                            status = s.Status.ToString()
                        })
                    })
                }
            });
        });
    }

    private static void MapSecurityAuditEndpoints(RouteGroupBuilder v1)
    {
        v1.MapGet("/security/audit-logs", async (
            string? severity,
            ApiSecurityGuard guard,
            ISecurityAuditRepository auditRepo,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Security, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var clearSetting = await settingRepo.FindByKeyAsync($"sec_clear:{tenantId:N}", ct);
            DateTimeOffset? clearedAfter = clearSetting is not null && DateTimeOffset.TryParse(clearSetting.Value, out var dt) ? dt : null;
            var logs = (await auditRepo.ListByTenantAsync(tenantId, ct))
                .Where(l => !clearedAfter.HasValue || l.OccurredAtUtc > clearedAfter.Value)
                .ToList();
            var cutoff24h = clock.UtcNow.AddHours(-24);

            var mapped = logs.OrderByDescending(l => l.OccurredAtUtc).Take(80).Select(l =>
            {
                var (sev, eventLabel, routeMethod) = l.EventType switch
                {
                    SecurityEventType.LoginLockedOut or SecurityEventType.LoginRateLimited => ("Critico", "Bloqueio Força Bruta (429)", "POST /api/v1/auth/login-store"),
                    SecurityEventType.LoginFailed => ("Alto", "Senha Incorreta (Login)", "POST /api/v1/auth/login-store"),
                    SecurityEventType.CrossTenantAttemptBlocked or SecurityEventType.UnauthorizedMasterAccessAttempt => ("Alto", l.ActionDescription.Contains("ofensiv", StringComparison.OrdinalIgnoreCase) ? "Linguagem Ofensiva Barrada" : "Acesso Não Autorizado (401/403)", "GUARD /api/v1"),
                    SecurityEventType.AdminConfigurationChanged => ("Medio", $"Alteração Admin ({l.Email ?? "Admin"})", "ADMIN /api/v1"),
                    SecurityEventType.UserCreated => ("Medio", $"Usuário Criado ({l.Email ?? "Admin"})", "POST /api/v1/team"),
                    SecurityEventType.PermissionsUpdated => ("Medio", $"Permissões Alteradas ({l.Email ?? "Admin"})", "PUT /api/v1/team"),
                    SecurityEventType.AllSessionsRevoked => ("Alto", "Sessões Revogadas pelo Admin", "POST /api/v1/security"),
                    SecurityEventType.DataExported => ("Info", "Exportação de Dados", "GET /api/v1/data"),
                    SecurityEventType.DataAnonymized => ("Alto", "Limpeza / Anonimização", "POST /api/v1/data"),
                    SecurityEventType.LoginSucceeded => ("Info", "Login Autorizado", "POST /api/v1/auth/login-store"),
                    _ => ("Medio", l.EventType.ToString(), "POST /api/v1/security")
                };

                return new
                {
                    l.Id,
                    l.OccurredAtUtc,
                    severity = sev,
                    eventType = eventLabel,
                    ipAddress = l.IpAddress ?? "127.0.0.1",
                    routeMethod,
                    details = l.ActionDescription,
                    l.Succeeded
                };
            }).ToList();

            var filtered = string.IsNullOrWhiteSpace(severity) || severity.Equals("Todos", StringComparison.OrdinalIgnoreCase)
                ? mapped
                : mapped.Where(x => x.severity.Equals(severity, StringComparison.OrdinalIgnoreCase)).ToList();

            return Results.Ok(new
            {
                kpis = new
                {
                    criticalBlocks = mapped.Count(x => x.severity == "Critico"),
                    failedLogins = mapped.Count(x => x.eventType.Contains("Senha", StringComparison.OrdinalIgnoreCase)),
                    unauthorizedOrProfanity = mapped.Count(x => x.eventType.Contains("Não Autorizado", StringComparison.OrdinalIgnoreCase) || x.eventType.Contains("Ofensiva", StringComparison.OrdinalIgnoreCase)),
                    totalEvents24h = logs.Count(x => x.OccurredAtUtc >= cutoff24h)
                },
                events = filtered
            });
        });

        v1.MapGet("/security/alert-rules", async (
            ApiSecurityGuard guard,
            PitakoSecurityAlertService alertSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Security, PermissionAction.View, ct);
            if (err is not null) return err;

            return Results.Ok(await alertSvc.GetRulesViewAsync(false, user!.TenantId, ct));
        });

        v1.MapPut("/security/alert-rules", async (
            SaveSecurityAlertRulesReq req,
            ApiSecurityGuard guard,
            PitakoSecurityAlertService alertSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Security, PermissionAction.Administer, ct);
            if (err is not null) return err;

            var (ok, errorMessage, view) = await alertSvc.SaveRulesAsync(
                false,
                user!.TenantId,
                req,
                user,
                http.Connection.RemoteIpAddress?.ToString(),
                ct);
            return ok
                ? Results.Ok(view)
                : ApiSecurityGuard.ProblemFromError(Error.Validation("SecurityAlerts.Invalid", errorMessage ?? "Configuração inválida."));
        });

        v1.MapPost("/security/alert-rules/test", async (
            ApiSecurityGuard guard,
            PitakoSecurityAlertService alertSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Security, PermissionAction.Administer, ct);
            if (err is not null) return err;

            return Results.Ok(await alertSvc.SendTestAlertAsync(
                false,
                user!.TenantId,
                user,
                http.Connection.RemoteIpAddress?.ToString(),
                ct));
        });
    }

    private static void MapOperationalSettingsEndpoints(RouteGroupBuilder v1)
    {
        v1.MapGet("/store/operational-settings", async (
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IStoreVisualIdentityRepository identityRepo,
            IDeliveryPolicyRepository deliveryRepo,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Tenants, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));

            var identity = await identityRepo.FindCurrentTenantIdentityAsync(ct) ?? StoreVisualIdentity.CreateDefault(tenantId);
            var pub = identity.GetPublishedView();
            var opStatus = StoreOperatingHoursHelper.Evaluate(pub.OperatingHoursJson, pub.IsTemporarilyPaused, pub.PauseReason, clock.UtcNow);
            var policy = await deliveryRepo.FindEffectivePolicyAsync(null, ct);
            var ops = await LoadStoreOpsStateAsync(settingRepo, tenantId, tenant, ct);

            return Results.Ok(new
            {
                feePerKm = policy?.FeePerKm.Amount ?? 1.50m,
                minFreightFee = policy?.BaseFee.Amount ?? 5.00m,
                freeFreightUpToKm = policy?.IncludedKm ?? 1m,
                storeWhatsAppPhone = ops.StoreWhatsAppPhone ?? tenant.ContactPhone ?? "16991098863",
                chatAgentName = ops.ChatAgentName,
                storeAddress = tenant.Address ?? string.Empty,
                topBannerText = pub.AnnouncementText ?? pub.Slogan ?? $"Peça direto na {tenant.TradeName}!",
                autoOpenCloseBySchedule = ops.AutoOpenCloseBySchedule,
                isTemporarilyPaused = pub.IsTemporarilyPaused,
                schedule = opStatus.Schedule,
                autoReplyWhenClosedEnabled = ops.AutoReplyWhenClosedEnabled,
                autoReplyWhenClosedMessage = ops.AutoReplyWhenClosedMessage,
                pixKey = string.IsNullOrWhiteSpace(ops.PixKey) ? tenant.Cnpj.Formatted : ops.PixKey,
                mercadoPagoAccessTokenMasked = ops.MercadoPagoTokenMasked,
                hasMercadoPagoToken = !string.IsNullOrWhiteSpace(ops.MercadoPagoAccessTokenEncrypted),
                mercadoPagoPublicKey = ops.MercadoPagoPublicKey,
                mercadoPagoWebhookSecretMasked = ops.MercadoPagoWebhookSecretMasked,
                hasMercadoPagoWebhookSecret = !string.IsNullOrWhiteSpace(ops.MercadoPagoWebhookSecretEncrypted),
                mercadoPagoPointDeviceId = ops.MercadoPagoPointDeviceId,
                requirePaymentBeforeKitchenForOnlineOrders = ops.RequirePaymentBeforeKitchenForOnlineOrders,
                autoOpenCashDrawerOnCashPayment = ops.AutoOpenCashDrawerOnCashPayment,
                whatsappGatewayUrl = ops.WhatsappGatewayUrl,
                whatsappGatewayTokenMasked = ops.WhatsappGatewayTokenMasked,
                autoAcceptKanbanOrders = ops.AutoAcceptKanbanOrders,
                autoAcceptIncludeMarketplaces = ops.AutoAcceptIncludeMarketplaces,
                autoAcceptTargetStatus = ops.AutoAcceptTargetStatus,
                enableBarcodeScanner = ops.EnableBarcodeScanner
            });
        });

        v1.MapPut("/store/operational-settings", async (
            UpdateOperationalSettingsReq req,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IStoreVisualIdentityRepository identityRepo,
            StoreBrandingService brandingSvc,
            IDeliveryPolicyRepository deliveryRepo,
            IGlobalSettingRepository settingRepo,
            ISecurityAuditRepository auditRepo,
            SecurityDbContext secDb,
            PitakoMercadoPagoService mpService,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Tenants, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));

            await brandingSvc.UpdateStoreProfileAsync(
                user,
                tenantId,
                tenant.LegalName,
                tenant.TradeName,
                string.IsNullOrWhiteSpace(req.StoreAddress) ? tenant.Address : req.StoreAddress.Trim(),
                string.IsNullOrWhiteSpace(req.StoreWhatsAppPhone) ? tenant.ContactPhone : req.StoreWhatsAppPhone.Trim(),
                tenant.ContactEmail,
                ct);

            var identity = await identityRepo.FindCurrentTenantIdentityAsync(ct) ?? StoreVisualIdentity.CreateDefault(tenantId);
            var curDraft = identity.GetDraftPreview();
            var hoursJson = req.Schedule is { Count: 7 }
                ? JsonSerializer.Serialize(req.Schedule, JsonOpts)
                : curDraft.OperatingHoursJson;

            await brandingSvc.UpdateDraftAsync(
                user,
                tenantId,
                new UpdateStoreBrandingDraftCommand(
                    curDraft.LogoUrl,
                    curDraft.CoverImageUrl,
                    curDraft.Slogan,
                    curDraft.PrimaryColorHex,
                    curDraft.SecondaryColorHex,
                    curDraft.AccentColorHex,
                    curDraft.MenuLayoutMode,
                    curDraft.Banners,
                    hoursJson,
                    string.IsNullOrWhiteSpace(req.TopBannerText) ? curDraft.AnnouncementText : req.TopBannerText.Trim(),
                    req.StoreWhatsAppPhone ?? curDraft.WhatsAppNumber,
                    curDraft.InstagramHandle),
                ct);
            await brandingSvc.PublishBrandingAsync(user, tenantId, ct);

            var policy = await deliveryRepo.FindEffectivePolicyAsync(null, ct);
            if (policy is not null)
            {
                policy.UpdateConfiguration(
                    policy.OriginLatitude,
                    policy.OriginLongitude,
                    policy.MaxRadiusKm,
                    policy.CalculationMode,
                    Money.Create(Math.Max(0m, req.MinFreightFee), "BRL").Value,
                    Math.Max(0m, req.FreeFreightUpToKm),
                    Money.Create(Math.Max(0m, req.FeePerKm), "BRL").Value,
                    policy.BaseEstimatedMinutes,
                    policy.MinimumOrderAmount,
                    policy.FreeShippingThreshold,
                    policy.IsDeliveryEnabled,
                    policy.AllowPickup);
                await deliveryRepo.SaveChangesAsync(ct);
            }

            var ops = await LoadStoreOpsStateAsync(settingRepo, tenantId, tenant, ct);
            ops.StoreWhatsAppPhone = req.StoreWhatsAppPhone?.Trim() ?? ops.StoreWhatsAppPhone;
            ops.ChatAgentName = string.IsNullOrWhiteSpace(req.ChatAgentName) ? ops.ChatAgentName : req.ChatAgentName.Trim();
            ops.AutoOpenCloseBySchedule = req.AutoOpenCloseBySchedule;
            ops.AutoReplyWhenClosedEnabled = req.AutoReplyWhenClosedEnabled;
            if (!string.IsNullOrWhiteSpace(req.AutoReplyWhenClosedMessage))
                ops.AutoReplyWhenClosedMessage = req.AutoReplyWhenClosedMessage.Trim();
            if (!string.IsNullOrWhiteSpace(req.PixKey))
                ops.PixKey = req.PixKey.Trim();
            if (!string.IsNullOrWhiteSpace(req.MercadoPagoAccessToken) && !req.MercadoPagoAccessToken.Contains('*', StringComparison.Ordinal))
            {
                var cleanMp = req.MercadoPagoAccessToken.Trim();
                ops.MercadoPagoTokenMasked = MaskSecret(cleanMp);
                ops.MercadoPagoAccessTokenEncrypted = mpService.ProtectSecret(cleanMp);
            }
            if (req.MercadoPagoPublicKey is not null)
                ops.MercadoPagoPublicKey = string.IsNullOrWhiteSpace(req.MercadoPagoPublicKey) ? null : req.MercadoPagoPublicKey.Trim();
            if (!string.IsNullOrWhiteSpace(req.MercadoPagoWebhookSecret) && !req.MercadoPagoWebhookSecret.Contains('*', StringComparison.Ordinal))
            {
                var cleanWh = req.MercadoPagoWebhookSecret.Trim();
                ops.MercadoPagoWebhookSecretMasked = MaskSecret(cleanWh);
                ops.MercadoPagoWebhookSecretEncrypted = mpService.ProtectSecret(cleanWh);
            }
            if (req.MercadoPagoPointDeviceId is not null)
                ops.MercadoPagoPointDeviceId = string.IsNullOrWhiteSpace(req.MercadoPagoPointDeviceId) ? null : req.MercadoPagoPointDeviceId.Trim();
            if (req.RequirePaymentBeforeKitchenForOnlineOrders.HasValue)
                ops.RequirePaymentBeforeKitchenForOnlineOrders = req.RequirePaymentBeforeKitchenForOnlineOrders.Value;
            if (req.AutoOpenCashDrawerOnCashPayment.HasValue)
                ops.AutoOpenCashDrawerOnCashPayment = req.AutoOpenCashDrawerOnCashPayment.Value;
            ops.WhatsappGatewayUrl = req.WhatsappGatewayUrl?.Trim();
            if (!string.IsNullOrWhiteSpace(req.WhatsappGatewayToken) && !req.WhatsappGatewayToken.Contains('*', StringComparison.Ordinal))
                ops.WhatsappGatewayTokenMasked = MaskSecret(req.WhatsappGatewayToken.Trim());
            if (req.AutoAcceptKanbanOrders.HasValue)
                ops.AutoAcceptKanbanOrders = req.AutoAcceptKanbanOrders.Value;
            if (req.AutoAcceptIncludeMarketplaces.HasValue)
                ops.AutoAcceptIncludeMarketplaces = req.AutoAcceptIncludeMarketplaces.Value;
            if (!string.IsNullOrWhiteSpace(req.AutoAcceptTargetStatus))
                ops.AutoAcceptTargetStatus = string.Equals(req.AutoAcceptTargetStatus.Trim(), "InPreparation", StringComparison.OrdinalIgnoreCase)
                    ? "InPreparation"
                    : "Accepted";
            if (req.EnableBarcodeScanner.HasValue)
                ops.EnableBarcodeScanner = req.EnableBarcodeScanner.Value;

            await SaveStoreOpsStateAsync(settingRepo, tenantId, ops, clock.UtcNow, ct);
            var changedParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(req.PixKey)) changedParts.Add("Chave PIX");
            if (!string.IsNullOrWhiteSpace(req.MercadoPagoAccessToken) && !req.MercadoPagoAccessToken.Contains('*')) changedParts.Add("Token Mercado Pago");
            if (!string.IsNullOrWhiteSpace(req.MercadoPagoWebhookSecret) && !req.MercadoPagoWebhookSecret.Contains('*')) changedParts.Add("Webhook Secret Mercado Pago");
            if (req.MercadoPagoPointDeviceId is not null) changedParts.Add($"Point Device={ops.MercadoPagoPointDeviceId ?? "(vazio)"}");
            if (req.RequirePaymentBeforeKitchenForOnlineOrders.HasValue) changedParts.Add($"Trava Pgto Online={(ops.RequirePaymentBeforeKitchenForOnlineOrders ? "ON" : "OFF")}");
            if (req.AutoOpenCashDrawerOnCashPayment.HasValue) changedParts.Add($"Gaveta Auto Dinheiro={(ops.AutoOpenCashDrawerOnCashPayment ? "ON" : "OFF")}");
            if (req.AutoAcceptKanbanOrders.HasValue) changedParts.Add($"Aceite Automático Kanban={(ops.AutoAcceptKanbanOrders ? "ON" : "OFF")}");
            if (req.EnableBarcodeScanner.HasValue) changedParts.Add($"Leitor Código de Barras PDV={(ops.EnableBarcodeScanner ? "ON" : "OFF")}");
            if (!string.IsNullOrWhiteSpace(req.WhatsappGatewayUrl) || (!string.IsNullOrWhiteSpace(req.WhatsappGatewayToken) && !req.WhatsappGatewayToken.Contains('*'))) changedParts.Add("Gateway WhatsApp");
            changedParts.Add($"Frete Base R$ {req.MinFreightFee:F2} / KM R$ {req.FeePerKm:F2}");
            await PitakoSecurityAlertService.RecordAdminChangeAsync(
                auditRepo,
                secDb,
                user,
                tenantId,
                http,
                $"Store.OperationalSettingsUpdated: Alterado por {user.FullName} ({user.Email}) -> {string.Join(", ", changedParts)}",
                clock.UtcNow,
                ct);
            return Results.Ok(new { saved = true });
        });
    }

    private static async Task<StoreOpsState> LoadStoreOpsStateAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        Tenant? tenant,
        CancellationToken ct)
    {
        var key = $"store_ops:{tenantId:N}";
        var setting = await repo.FindByKeyAsync(key, ct);
        if (setting is not null)
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<StoreOpsState>(setting.Value, JsonOpts);
                if (parsed is not null) return parsed;
            }
            catch { }
        }

        return new StoreOpsState
        {
            ChatAgentName = "Gustavo",
            StoreWhatsAppPhone = tenant?.ContactPhone ?? "16991098863",
            AutoOpenCloseBySchedule = true,
            AutoReplyWhenClosedEnabled = true,
            AutoReplyWhenClosedMessage = $"Olá! Agradecemos sua mensagem. No momento a {tenant?.TradeName ?? "nossa loja"} está fechada ({{HORARIO}}). Seu recado foi registrado e responderemos assim que abrirmos!",
            PixKey = tenant?.Cnpj.Formatted ?? string.Empty
        };
    }

    private static async Task SaveStoreOpsStateAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        StoreOpsState state,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var key = $"store_ops:{tenantId:N}";
        var json = JsonSerializer.Serialize(state, JsonOpts);

        var existing = await repo.FindByKeyAsync(key, ct);
        if (existing is null)
        {
            var item = new GlobalPlatformSetting(Guid.NewGuid(), key, json, $"Configurações operacionais tenant {tenantId:N}", true);
            item.SetCreatedAudit(utcNow);
            await repo.AddAsync(item, ct);
        }
        else
        {
            existing.UpdateValue(json);
        }

        await repo.SaveChangesAsync(ct);
    }

    private static async Task<BotOpsState> LoadBotOpsStateAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        CancellationToken ct)
    {
        var key = $"wa_ops:{tenantId:N}";
        var setting = await repo.FindByKeyAsync(key, ct);
        if (setting is not null)
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<BotOpsState>(setting.Value, JsonOpts);
                if (parsed is not null) return parsed;
            }
            catch { }
        }

        return new BotOpsState { AiEnabled = true, MenuReturnCount = 0 };
    }

    private static async Task SaveBotOpsStateAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        BotOpsState state,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var key = $"wa_ops:{tenantId:N}";
        var json = JsonSerializer.Serialize(state, JsonOpts);

        var existing = await repo.FindByKeyAsync(key, ct);
        if (existing is null)
        {
            var item = new GlobalPlatformSetting(Guid.NewGuid(), key, json, $"Estado Bot IA WhatsApp tenant {tenantId:N}", true);
            item.SetCreatedAudit(utcNow);
            await repo.AddAsync(item, ct);
        }
        else
        {
            existing.UpdateValue(json);
        }

        await repo.SaveChangesAsync(ct);
    }

    private static string? BuildEvolutionWebhookUrl(HttpContext http, string? slug, IConfiguration? configuration = null)
    {
        if (string.IsNullOrWhiteSpace(slug))
            return null;

        var baseRoot = configuration is not null
            ? PitakoIFoodEndpoints.ResolvePublicApiUrl(configuration, http)
            : $"{http.Request.Scheme}://{http.Request.Host}";

        return $"{baseRoot.TrimEnd('/')}/api/v1/public/whatsapp/evolution-webhook/{slug.Trim().ToLowerInvariant()}";
    }

    private static string ExtractEvolutionMessageText(JsonElement dataEl)
    {
        if (!dataEl.TryGetProperty("message", out var msgEl) || msgEl.ValueKind != JsonValueKind.Object)
            return string.Empty;

        if (msgEl.TryGetProperty("ephemeralMessage", out var epEl) && epEl.TryGetProperty("message", out var epInner) && epInner.ValueKind == JsonValueKind.Object)
            msgEl = epInner;
        else if (msgEl.TryGetProperty("viewOnceMessage", out var voEl) && voEl.TryGetProperty("message", out var voInner) && voInner.ValueKind == JsonValueKind.Object)
            msgEl = voInner;

        if (msgEl.TryGetProperty("conversation", out var cEl))
            return cEl.GetString() ?? string.Empty;
        if (msgEl.TryGetProperty("extendedTextMessage", out var extEl) && extEl.TryGetProperty("text", out var tEl))
            return tEl.GetString() ?? string.Empty;
        if (msgEl.TryGetProperty("imageMessage", out var imgEl) && imgEl.TryGetProperty("caption", out var capEl))
            return capEl.GetString() ?? string.Empty;
        if (msgEl.TryGetProperty("buttonsResponseMessage", out var btnEl) && btnEl.TryGetProperty("selectedDisplayText", out var btnText))
            return btnText.GetString() ?? string.Empty;
        if (msgEl.TryGetProperty("listResponseMessage", out var listEl) && listEl.TryGetProperty("title", out var listTitle))
            return listTitle.GetString() ?? string.Empty;

        return string.Empty;
    }

    private static ConversationPageTab ParseConversationTab(string? tab) =>
        (tab ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "waiting" or "aguardando" => ConversationPageTab.Waiting,
            "in_service" or "em_atendimento" or "assigned" => ConversationPageTab.InService,
            "archived" or "arquivadas" or "resolved" => ConversationPageTab.Archived,
            _ => ConversationPageTab.AllOpen
        };

    private static object SerializeConversationDto(WhatsAppConversation c, IReadOnlyDictionary<Guid, string> agentNames)
    {
        var assignedAgentName = c.AssignedAgentUserId.HasValue && agentNames.TryGetValue(c.AssignedAgentUserId.Value, out var aName)
            ? aName
            : null;
        var resolvedByName = !string.IsNullOrWhiteSpace(c.ResolvedByUserName)
            ? c.ResolvedByUserName
            : (c.ResolvedByUserId.HasValue && agentNames.TryGetValue(c.ResolvedByUserId.Value, out var rName) ? rName : null);

        return new
        {
            c.Id,
            c.CustomerName,
            c.CustomerPhone,
            status = c.Status.ToString(),
            c.HumanHandoffReason,
            c.LastMessagePreview,
            c.UnreadCount,
            c.StartedAtUtc,
            c.LastInteractionAtUtc,
            c.ResolvedAtUtc,
            c.ResolvedByUserId,
            resolvedByUserName = resolvedByName,
            c.IsArchived,
            c.ArchivedAtUtc,
            c.ReopenedAtUtc,
            c.AssignedAgentUserId,
            assignedAgentName,
            c.SubjectKey,
            c.LegalRetentionHold,
            messages = c.Messages.OrderBy(m => m.SentAtUtc).Select(m => new
            {
                m.Id,
                direction = m.Direction.ToString(),
                m.ContentText,
                deliveryStatus = m.DeliveryStatus.ToString(),
                m.DeliveryError,
                m.GroundedByFacts,
                m.SentAtUtc
            })
        };
    }

    private static async Task RecordConversationAuditAsync(
        ISecurityAuditRepository auditRepo,
        SecurityDbContext secDb,
        User? actor,
        Guid tenantId,
        string? emailOrPhone,
        HttpContext? http,
        string actionDescription,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        await auditRepo.AddAsync(new SecurityAuditLog(
            Guid.NewGuid(),
            SecurityEventType.WhatsAppConversationOperation,
            UserScope.Establishment,
            tenantId,
            actor?.Id,
            null,
            emailOrPhone ?? actor?.Email,
            http?.Connection.RemoteIpAddress?.ToString(),
            true,
            actionDescription,
            utcNow), ct);
        await secDb.SaveChangesAsync(ct);
    }

    private static string NormalizeDigits(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? string.Empty : NonDigitsRegex().Replace(raw, string.Empty);

    private static string MaskSecret(string secret) =>
        secret.Length <= 8 ? "********" : $"{secret[..4]}********{secret[^4..]}";

    private static string CenterText(string text, int width)
    {
        var clean = text.Length > width ? text[..width] : text;
        var pad = Math.Max(0, (width - clean.Length) / 2);
        return new string(' ', pad) + clean;
    }

    [GeneratedRegex("[^0-9]")]
    private static partial Regex NonDigitsRegex();

    private sealed record ChatMessageDto(Guid Id, string Direction, string ContentText, DateTimeOffset SentAtUtc);
    private sealed record SalesBucket(int Qty, decimal Revenue, decimal Cost);

    private sealed class StoreOpsState
    {
        public string ChatAgentName { get; set; } = "Gustavo";
        public string? StoreWhatsAppPhone { get; set; }
        public bool AutoOpenCloseBySchedule { get; set; } = true;
        public bool AutoReplyWhenClosedEnabled { get; set; } = true;
        public string? AutoReplyWhenClosedMessage { get; set; }
        public string? PixKey { get; set; }
        public string? MercadoPagoTokenMasked { get; set; }
        public string? MercadoPagoAccessTokenEncrypted { get; set; }
        public string? MercadoPagoPublicKey { get; set; }
        public string? MercadoPagoWebhookSecretMasked { get; set; }
        public string? MercadoPagoWebhookSecretEncrypted { get; set; }
        public string? MercadoPagoPointDeviceId { get; set; }
        public bool RequirePaymentBeforeKitchenForOnlineOrders { get; set; } = true;
        public bool AutoOpenCashDrawerOnCashPayment { get; set; } = true;
        public string? WhatsappGatewayUrl { get; set; }
        public string? WhatsappGatewayTokenMasked { get; set; }
        public bool AutoAcceptKanbanOrders { get; set; }
        public bool AutoAcceptIncludeMarketplaces { get; set; } = true;
        public string AutoAcceptTargetStatus { get; set; } = "Accepted";
        public bool EnableBarcodeScanner { get; set; }
    }

    private sealed class BotOpsState
    {
        public bool AiEnabled { get; set; } = true;
        public string? GeminiApiKeyMasked { get; set; }
        public int ProfanityBlockedCount { get; set; }
        public int MenuReturnCount { get; set; }
        public int OptOutCount { get; set; }
        public bool WeeklyScheduleEnabled { get; set; }
        public string WeeklyScheduleDay { get; set; } = "Sexta-feira";
        public string WeeklyScheduleHour { get; set; } = "17:00";
        public List<BotCampaignEntry> Campaigns { get; set; } = [];
        public List<BotFeedbackEntry> Feedbacks { get; set; } = [];
    }

    public sealed record BotCampaignEntry(Guid Id, string Title, string MessageText, int AudienceCount, DateTimeOffset CreatedAtUtc, string Status);
    public sealed record BotFeedbackEntry(Guid Id, string CustomerPhone, string MessageText, DateTimeOffset CreatedAtUtc);
    public sealed record CreatePrinterProfileReq(string? PrinterCode, string DisplayName, string Sector, string? ConnectionKind, string EndpointOrPort, int PaperWidthMm = 80, bool SetAsPrimary = true);
    public sealed record ConfirmQrReq(string? DisplayPhoneNumber = null);
    public sealed record SaveWaBridgeReq(string? BridgeUrl, string? ApiKey, string? InstanceName);
    public sealed record SaveBotTrainingReq(string? AssistantPersona, string? WelcomeGreeting, string? StoreKnowledgeNotes, IReadOnlyList<BotTrainingFaqReq>? Faqs, string? EmployeeRoleTitle = null, string? EmployeeDirectives = null, string? AttendantName = null);
    public sealed record BotTrainingFaqReq(Guid Id, string QuestionTitle, string KeywordsCsv, string AnswerText, bool IsActive = true);
    public sealed record TestBotTrainingReq(string Question, string[]? HistoryLines = null, string? SimulationSessionId = null);
    public sealed record UpdateWeeklyScheduleReq(bool Enabled, string DayOfWeek, string Time);
    public sealed record ImportKitReq(string SegmentCode);
    public sealed record UpdateWhatsAppChannelReq(string? DisplayPhoneNumber, bool IsActive = true, bool AiEnabled = true, string? GeminiApiKey = null, string? ChatAgentName = null, bool ClearGeminiApiKey = false);
    public sealed record ReplyChatReq(string MessageText);
    public sealed record ReopenConversationReq(string? Reason = null);
    public sealed record CleanupConversationsReq(IReadOnlyList<Guid> ConversationIds, string? Reason = null);
    public sealed record SendTestWaReq(string TargetPhone, string MessageText);
    public sealed record CreateCampaignReq(string Title, string MessageText);
    private static string IssueWebChatToken(IWhatsAppSecretProtector protector, Guid tenantId, Guid conversationId, DateTimeOffset utcNow) =>
        protector.Protect($"WEBCHAT|{tenantId:N}|{conversationId:N}|{utcNow.AddDays(30):O}");

    private static bool TryValidateWebChatToken(
        IWhatsAppSecretProtector protector,
        string? rawToken,
        Guid tenantId,
        DateTimeOffset utcNow,
        out Guid conversationId)
    {
        conversationId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(rawToken))
            return false;
        try
        {
            var raw = protector.Unprotect(rawToken.Trim());
            var parts = raw.Split('|');
            if (parts.Length == 4 &&
                parts[0] == "WEBCHAT" &&
                Guid.TryParseExact(parts[1], "N", out var tokTenant) &&
                tokTenant == tenantId &&
                Guid.TryParseExact(parts[2], "N", out var tokConv) &&
                DateTimeOffset.TryParse(parts[3], out var exp) &&
                exp > utcNow)
            {
                conversationId = tokConv;
                return true;
            }
        }
        catch { }
        return false;
    }

    public sealed record PublicChatMessageReq(string? CustomerName, string? CustomerPhone, string Message, string? SessionToken = null);
    public sealed record UpdateOperationalSettingsReq(
        decimal FeePerKm,
        decimal MinFreightFee,
        decimal FreeFreightUpToKm,
        string? StoreWhatsAppPhone,
        string? ChatAgentName,
        string? StoreAddress,
        string? TopBannerText,
        bool AutoOpenCloseBySchedule,
        IReadOnlyList<StoreOperatingHoursEntry>? Schedule,
        bool AutoReplyWhenClosedEnabled,
        string? AutoReplyWhenClosedMessage,
        string? PixKey,
        string? MercadoPagoAccessToken,
        string? WhatsappGatewayUrl,
        string? WhatsappGatewayToken,
        bool? AutoAcceptKanbanOrders = null,
        bool? AutoAcceptIncludeMarketplaces = null,
        string? AutoAcceptTargetStatus = null,
        bool? EnableBarcodeScanner = null,
        string? MercadoPagoPublicKey = null,
        string? MercadoPagoWebhookSecret = null,
        string? MercadoPagoPointDeviceId = null,
        bool? RequirePaymentBeforeKitchenForOnlineOrders = null,
        bool? AutoOpenCashDrawerOnCashPayment = null);
}
