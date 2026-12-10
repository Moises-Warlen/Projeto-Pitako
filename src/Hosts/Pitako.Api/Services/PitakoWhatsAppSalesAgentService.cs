using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Pitako.Api.Endpoints;
using Pitako.Modules.AcaiBuilder.Application.Abstractions;
using Pitako.Modules.AcaiBuilder.Application.Services;
using Pitako.Modules.AcaiBuilder.Domain;
using Pitako.Modules.Catalog.Application.Abstractions;
using Pitako.Modules.Catalog.Application.Services;
using Pitako.Modules.Catalog.Domain;
using Pitako.Modules.Coupons.Application.Abstractions;
using Pitako.Modules.Coupons.Domain;
using Pitako.Modules.DeliveryLogistics.Application.Abstractions;
using Pitako.Modules.DeliveryLogistics.Application.Services;
using Pitako.Modules.DeliveryLogistics.Domain;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Orders.Application.Abstractions;
using Pitako.Modules.Orders.Application.Services;
using Pitako.Modules.Orders.Domain;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Domain;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Domain;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;

namespace Pitako.Api.Services;

public sealed record SalesAgentTurnRequest(
    Tenant Tenant,
    string CustomerPhoneDigits,
    string CustomerName,
    string ReplyTargetJid,
    string MessageText,
    IReadOnlyList<string> RecentHistoryLines,
    string PublicMenuUrl,
    bool SendMediaViaBridge,
    string? BridgeUrl = null,
    string? BridgeApiKey = null,
    string? BridgeInstanceName = null);

public sealed record SalesAgentTurnResult(
    string ReplyText,
    bool UsedExternalLlm,
    string AiEngineLabel,
    bool RequestedHumanHandoff,
    string? CreatedOrderNumber,
    IReadOnlyList<string> SentImageUrls,
    bool RequestedSessionClose = false);

/// <summary>
/// Agente Vendedor Inteligente multiempresa para WhatsApp e Chat Web.
/// Orquestra LLM (Gemini/OpenAI Function Calling) e Motor Local Determinístico reutilizando
/// integralmente Catálogo, Açaí Builder, Carrinho, Cupons, Frete, Pedidos e PIX do PITAKO.
/// </summary>
public sealed class PitakoWhatsAppSalesAgentService(
    IStoreVisualIdentityRepository identityRepo,
    ICategoryRepository categoryRepo,
    IProductRepository productRepo,
    IModifierGroupRepository modifierRepo,
    IComboRepository comboRepo,
    IPromotionRepository promotionRepo,
    IAcaiCupSizeRepository acaiCupRepo,
    IAcaiBaseFlavorRepository acaiFlavorRepo,
    IAcaiFreeToppingRepository acaiFreeRepo,
    IAcaiPaidAddonRepository acaiAddonRepo,
    IDeliveryPolicyRepository deliveryPolicyRepo,
    DeliveryPolicyAndFreightService deliveryService,
    ICouponRepository couponRepo,
    IOrderRepository orderRepo,
    ShoppingCartService cartService,
    CatalogManagementService catalogService,
    OrderManagementService orderService,
    IGlobalSettingRepository settingRepo,
    IWhatsAppSecretProtector secretProtector,
    IConfiguration configuration,
    ITenantContextSetter tenantSetter,
    IClock clock)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ConversationLocks = new();
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static SemaphoreSlim GetConversationLock(Guid tenantId, string phoneOrSessionKey)
    {
        if (ConversationLocks.Count > 4096)
        {
            foreach (var item in ConversationLocks)
            {
                if (item.Value.CurrentCount > 0)
                    ConversationLocks.TryRemove(item.Key, out _);
                if (ConversationLocks.Count <= 2048)
                    break;
            }
        }
        var key = $"{tenantId:N}:{(phoneOrSessionKey ?? "anon").Trim().ToLowerInvariant()}";
        return ConversationLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
    }

    public async Task<SalesAgentTurnResult> ProcessTurnAsync(SalesAgentTurnRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        tenantSetter.SetTenant(request.Tenant.Id, TenantResolutionSource.PublicStoreSlug);

        var ctx = await BuildTurnContextAsync(request, ct);

        // Sempre reseta os timers/flags de inatividade ao receber nova mensagem do cliente
        ctx.State.InactivityFollowUpSent = false;
        ctx.State.InactivityFollowUpSentAtUtc = null;
        ctx.State.InactivityAutoClosed = false;
        ctx.State.InactivityAutoClosedAtUtc = null;
        ctx.State.LastCustomerMessageAtUtc = ctx.UtcNow;

        var todaySpYmd = ConvertToBrazilTime(ctx.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (ctx.IsOpenNow || !string.Equals(ctx.State.ClosedNoticeDateYmd, todaySpYmd, StringComparison.Ordinal))
        {
            ctx.State.ClosedNoticeSent = false;
            ctx.State.ClosedNoticeDateYmd = null;
        }

        var menuLink = $"{ctx.MenuUrl}?origem=whatsapp";
        var moderation = PitakoBotTrainingHelper.EvaluateMessageModeration(request.MessageText, request.Tenant.TradeName, menuLink, clock.UtcNow);
        if (moderation.Triggered)
        {
            ctx.State.LastAgentReplyAtUtc = ctx.UtcNow;
            await SaveAgentStateAsync(ctx, ct);
            return new SalesAgentTurnResult(
                moderation.NeutralReply,
                false,
                "Guardrail Educado",
                false,
                null,
                Array.Empty<string>());
        }

        // Resolvemos a chave efetiva antes para decidir se a IA assume a abertura conversacional natural
        var apiKey = await PitakoBotTrainingHelper.ResolveEffectiveAiKeyAsync(settingRepo, secretProtector, configuration, request.Tenant.Id, ct);
        var hasEffectiveAi = !string.IsNullOrWhiteSpace(apiKey);

        // Pedido explícito de gerente/responsável/humano -> transbordo imediato pausando o bot
        if (IsExplicitManagerOrHumanRequest(request.MessageText))
        {
            ToolRequestHumanHandoff(ctx, JsonSerializer.SerializeToElement(new { motivo = "Cliente solicitou gerente / atendente humano" }));
            ctx.State.GreetedInSession = true;
            ctx.State.LastAgentReplyAtUtc = ctx.UtcNow;
            await SaveAgentStateAsync(ctx, ct);
            var transferReply = PitakoBotTrainingHelper.NormalizeSearchText(request.MessageText).Contains("gerente", StringComparison.Ordinal) ||
                                PitakoBotTrainingHelper.NormalizeSearchText(request.MessageText).Contains("responsavel", StringComparison.Ordinal)
                ? $"Claro! Vou transferir você para o nosso gerente agora mesmo aqui na *{ctx.Tenant.TradeName}*. Só um instante que já vão falar com você!\n\n_(Se quiser voltar ao autoatendimento a qualquer momento, digite *0* ou *VOLTAR*.)_"
                : $"Perfeito! Vou transferir você para um atendente da *{ctx.Tenant.TradeName}* agora mesmo. Em instantes alguém continua por aqui com você!\n\n_(Se quiser voltar ao autoatendimento, digite *0* ou *VOLTAR*.)_";
            return new SalesAgentTurnResult(
                transferReply,
                false,
                "Transbordo Humano",
                true,
                ctx.CreatedOrderNumber,
                ctx.SentImageUrls);
        }

        // Roteamento determinístico antes da IA livre: opções explícitas 1..6 e 0;
        // saudações naturais só entram no cartão 1..6 quando NÃO há IA ativa (preservando abertura natural com IA)
        var deterministicMenuReply = await TryHandleDeterministicMenuRoutingAsync(ctx, hasEffectiveAi, ct);
        if (!string.IsNullOrWhiteSpace(deterministicMenuReply))
        {
            ctx.State.GreetedInSession = true;
            ctx.State.LastAgentReplyAtUtc = ctx.UtcNow;
            await SaveAgentStateAsync(ctx, ct);
            var deterministicLabel = ctx.RequestedHumanHandoff
                ? "Transbordo Humano"
                : ctx.RequestedSessionClose
                    ? "Atendimento Encerrado"
                    : "Menu Visual Interativo (1-6 / 0)";
            return new SalesAgentTurnResult(
                deterministicMenuReply,
                false,
                deterministicLabel,
                ctx.RequestedHumanHandoff,
                ctx.CreatedOrderNumber,
                ctx.SentImageUrls,
                ctx.RequestedSessionClose);
        }

        if (hasEffectiveAi &&
            PitakoWhatsAppMediaAndSecurityHelper.TryConsumeAiRateSlot(request.Tenant.Id, clock.UtcNow))
        {
            var (ok, reply, provider) = await RunExternalLlmLoopAsync(ctx, apiKey!.Trim(), ct);
            if (ok && !string.IsNullOrWhiteSpace(reply))
            {
                var snapshot = BuildGroundingSnapshot(ctx);
                var validation = AiGroundingValidator.ValidateResponse(snapshot, reply);
                if (validation.IsSuccess)
                {
                    var normalizedReply = PitakoBotTrainingHelper.NormalizeOutgoingEmojiTone(reply);
                    MarkTurnCompletionFlags(ctx, normalizedReply, todaySpYmd);
                    await SaveAgentStateAsync(ctx, ct);
                    return new SalesAgentTurnResult(
                        normalizedReply,
                        true,
                        provider,
                        ctx.RequestedHumanHandoff,
                        ctx.CreatedOrderNumber,
                        ctx.SentImageUrls);
                }
                ctx.LastLlmFailureDetail = $"Grounding ({validation.Error.Message})";
            }
            else if (string.IsNullOrWhiteSpace(ctx.LastLlmFailureDetail))
            {
                ctx.LastLlmFailureDetail = provider;
            }
        }

        // Fallback determinístico completo usando exatamente os mesmos serviços reais do PITAKO
        var localReply = await RunLocalSalesFallbackAsync(ctx, ct);
        MarkTurnCompletionFlags(ctx, localReply, todaySpYmd);
        await SaveAgentStateAsync(ctx, ct);
        var engineLabel = ctx.RequestedHumanHandoff
            ? "Transbordo Humano"
            : (!string.IsNullOrWhiteSpace(ctx.LastLlmFailureDetail)
                ? $"Agente Local Integrado (IA fallback: {ctx.LastLlmFailureDetail})"
                : "Agente Local Integrado");

        return new SalesAgentTurnResult(
            localReply,
            false,
            engineLabel,
            ctx.RequestedHumanHandoff,
            ctx.CreatedOrderNumber,
            ctx.SentImageUrls,
            ctx.RequestedSessionClose);
    }

    private async Task<TurnContext> BuildTurnContextAsync(SalesAgentTurnRequest request, CancellationToken ct)
    {
        var tenant = request.Tenant;
        var utcNow = clock.UtcNow;
        var phoneDigits = NormalizeDigits(request.CustomerPhoneDigits);
        if (string.IsNullOrWhiteSpace(phoneDigits))
            phoneDigits = "anon";

        var menuUrl = string.IsNullOrWhiteSpace(request.PublicMenuUrl)
            ? await PitakoBotTrainingHelper.ResolveStoreMenuUrlAsync(settingRepo, configuration, null, tenant.Slug, ct)
            : request.PublicMenuUrl.TrimEnd('/');

        var training = await PitakoBotTrainingHelper.LoadTrainingAsync(settingRepo, tenant.Id, ct, tenant, menuUrl);
        var identity = await identityRepo.FindByTenantIdForPublicViewAsync(tenant.Id, ct);
        var pub = identity?.GetPublishedView();
        var opStatus = StoreOperatingHoursHelper.Evaluate(pub?.OperatingHoursJson, pub?.IsTemporarilyPaused ?? false, pub?.PauseReason, utcNow);

        var (pixKey, autoOpenCloseBySchedule) = await LoadStoreOpsSummaryAsync(settingRepo, tenant.Id, ct);
        var isOpenEffective = autoOpenCloseBySchedule
            ? opStatus.IsOpenNow
            : !(pub?.IsTemporarilyPaused ?? false);
        var detailEffective = autoOpenCloseBySchedule
            ? opStatus.DetailText
            : (isOpenEffective ? "Atendimento aberto manualmente." : (pub?.PauseReason ?? "Loja pausada temporariamente."));

        var categories = (await categoryRepo.ListOrderedAsync(ct)).Where(c => c.Status == CatalogItemStatus.Active).ToList();
        var products = (await productRepo.ListAllOrderedAsync(ct))
            .Where(p => p.CanReceiveOrders())
            .ToList();
        var modifierGroups = (await modifierRepo.ListAllAsync(ct)).Where(g => g.IsActive).ToList();
        var combos = (await comboRepo.ListAllOrderedAsync(ct)).Where(c => c.Status == CatalogItemStatus.Active).ToList();
        var promotions = (await promotionRepo.ListActiveCandidatesAsync(ct)).Where(p => p.IsActiveAt(utcNow)).ToList();

        var acaiCups = await acaiCupRepo.ListAsync(false, ct);
        var acaiFlavors = await acaiFlavorRepo.ListAsync(false, ct);
        var acaiFreeToppings = await acaiFreeRepo.ListAsync(false, ct);
        var acaiPaidAddons = await acaiAddonRepo.ListAsync(false, ct);

        var deliveryPolicy = await deliveryPolicyRepo.FindEffectivePolicyAsync(null, ct);
        var coupons = (await couponRepo.ListAllAsync(ct)).Where(c => c.IsActive).ToList();
        var salesCounts = await orderRepo.GetProductSalesCountsAsync(ct);

        var recentOrders = await orderRepo.ListRecentAllAsync(120, ct);
        var customerOrders = phoneDigits.Length < 8 || phoneDigits == "anon"
            ? []
            : recentOrders
                .Where(o =>
                {
                    var ordDigits = NormalizeDigits(o.CustomerPhone);
                    return ordDigits.Length >= 8 && ordDigits.EndsWith(phoneDigits[^8..], StringComparison.Ordinal);
                })
                .OrderByDescending(o => o.PlacedAtUtc)
                .Take(10)
                .ToList();

        var pixKeyUnused = pixKey;
        var cartSessionKey = $"wa:{tenant.Id:N}:{phoneDigits}";
        var cartRes = await cartService.GetOrCreateCartAsync(cartSessionKey, phoneDigits, ct);
        var cart = cartRes.IsSuccess ? cartRes.Value : null;

        var agentState = await LoadAgentStateAsync(settingRepo, tenant.Id, phoneDigits, ct);
        var attendantName = PitakoBotTrainingHelper.ResolveEffectiveAttendantName(training.AttendantName, null, tenant.TradeName);
        var isKnownReturning = customerOrders.Count > 0 || agentState.HasPriorCompletedSession;

        return new TurnContext(
            request,
            tenant,
            phoneDigits,
            menuUrl,
            utcNow,
            training,
            attendantName,
            isKnownReturning,
            pub,
            opStatus.Schedule,
            isOpenEffective,
            detailEffective,
            categories,
            products,
            modifierGroups,
            combos,
            promotions,
            acaiCups,
            acaiFlavors,
            acaiFreeToppings,
            acaiPaidAddons,
            deliveryPolicy,
            coupons,
            salesCounts,
            customerOrders,
            pixKey,
            cartSessionKey,
            cart,
            agentState);
    }

    public static async Task<AgentConversationState> LoadAgentStateAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        string phoneDigits,
        CancellationToken ct)
    {
        var key = $"wa_agent_state:{tenantId:N}:{phoneDigits}";
        var existing = await repo.FindByKeyAsync(key, ct);
        if (existing is not null && !string.IsNullOrWhiteSpace(existing.Value))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<AgentConversationState>(existing.Value, JsonOpts);
                if (parsed is not null)
                    return parsed;
            }
            catch { }
        }
        return new AgentConversationState();
    }

    public static async Task SaveAgentStateAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        string phoneDigits,
        AgentConversationState state,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        try
        {
            var key = $"wa_agent_state:{tenantId:N}:{phoneDigits}";
            var json = JsonSerializer.Serialize(state, JsonOpts);
            var existing = await repo.FindByKeyAsync(key, ct);
            if (existing is null)
            {
                var item = new GlobalPlatformSetting(Guid.NewGuid(), key, json, $"Estado vendedor WA {tenantId:N}", true);
                item.SetCreatedAudit(utcNow);
                await repo.AddAsync(item, ct);
            }
            else
            {
                existing.UpdateValue(json);
                existing.SetUpdatedAudit(utcNow);
            }
            await repo.SaveChangesAsync(ct);
        }
        catch { }
    }

    private Task SaveAgentStateAsync(TurnContext ctx, CancellationToken ct) =>
        SaveAgentStateAsync(settingRepo, ctx.Tenant.Id, ctx.PhoneDigits, ctx.State, ctx.UtcNow, ct);

    private async Task<(bool Ok, string? Reply, string Provider)> RunExternalLlmLoopAsync(
        TurnContext ctx,
        string apiKey,
        CancellationToken ct)
    {
        var systemPrompt = BuildAgentSystemPrompt(ctx);
        var cleanKey = apiKey.Trim();
        var candidates = PitakoWhatsAppMediaAndSecurityHelper.ResolveExternalAiProviderCandidates(cleanKey);

        try
        {
            for (var i = 0; i < candidates.Length; i++)
            {
                var spec = candidates[i];
                var result = spec.Kind switch
                {
                    PitakoWhatsAppMediaAndSecurityHelper.ExternalAiProviderKind.Gemini
                        => await RunGeminiToolsLoopAsync(ctx, cleanKey, systemPrompt, ct),
                    PitakoWhatsAppMediaAndSecurityHelper.ExternalAiProviderKind.AnthropicClaude
                        => await RunAnthropicToolsLoopAsync(ctx, spec, cleanKey, systemPrompt, ct),
                    _ => await RunOpenAiCompatibleToolsLoopAsync(ctx, spec, cleanKey, systemPrompt, ct)
                };

                if (result.Ok)
                    return result;

                // Se OpenAI retornou 401/403 (ex.: chave sk-* da DeepSeek), tenta próximo provedor compatível com sk-*.
                var canTryNextProvider = i + 1 < candidates.Length &&
                    (result.Provider.Contains("401", StringComparison.Ordinal) ||
                     result.Provider.Contains("403", StringComparison.Ordinal));
                if (!canTryNextProvider)
                    return result;
            }

            return (false, null, ctx.LastLlmFailureDetail ?? "Fallback Local");
        }
        catch
        {
            return (false, null, ctx.LastLlmFailureDetail ?? "Fallback Local");
        }
    }

    private async Task<(bool Ok, string? Reply, string Provider)> RunOpenAiCompatibleToolsLoopAsync(
        TurnContext ctx,
        PitakoWhatsAppMediaAndSecurityHelper.ExternalAiEndpointSpec spec,
        string apiKey,
        string systemPrompt,
        CancellationToken ct)
    {
        var baseMessages = new List<object>
        {
            new { role = "system", content = systemPrompt }
        };
        if (ctx.Request.RecentHistoryLines.Count > 0)
        {
            baseMessages.Add(new
            {
                role = "user",
                content = "Histórico recente da conversa:\n" + string.Join("\n", ctx.Request.RecentHistoryLines.TakeLast(18))
            });
            baseMessages.Add(new { role = "assistant", content = "Entendido, vou manter o contexto sem repetir cumprimentos desnecessários." });
        }
        baseMessages.Add(new { role = "user", content = ctx.Request.MessageText.Trim() });

        var toolSpecs = BuildOpenAiToolSpecs();

        foreach (var modelId in spec.CandidateModels)
        {
            var messages = new List<object>(baseMessages);
            var tryNextModel = false;

            for (var step = 0; step < 6; step++)
            {
                var payload = JsonSerializer.Serialize(new
                {
                    model = modelId,
                    temperature = 0.35,
                    max_tokens = 750,
                    messages,
                    tools = toolSpecs,
                    tool_choice = "auto"
                });

                using var req = PitakoWhatsAppMediaAndSecurityHelper.CreateOpenAiCompatibleChatRequest(spec, apiKey, payload);
                using var resp = await PitakoWhatsAppMediaAndSecurityHelper.GetSharedHttp().SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    var errBody = await resp.Content.ReadAsStringAsync(ct);
                    var errCode = PitakoWhatsAppMediaAndSecurityHelper.ExtractGeminiErrorReason(errBody);
                    ctx.LastLlmFailureDetail = string.IsNullOrWhiteSpace(errCode)
                        ? $"{spec.DisplayName} ({modelId}) HTTP {(int)resp.StatusCode}"
                        : $"{spec.DisplayName} ({modelId}) HTTP {(int)resp.StatusCode}: {errCode}";

                    if (resp.StatusCode is System.Net.HttpStatusCode.NotFound
                        or System.Net.HttpStatusCode.BadRequest
                        or System.Net.HttpStatusCode.ServiceUnavailable)
                    {
                        tryNextModel = true;
                        break;
                    }
                    return (false, null, ctx.LastLlmFailureDetail);
                }

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var (pt, ctok) = PitakoWhatsAppMediaAndSecurityHelper.ExtractOpenAiUsageTokens(doc.RootElement);
                await PitakoWhatsAppMediaAndSecurityHelper.RecordAiUsageAsync(settingRepo, ctx.Tenant.Id, pt, ctok, $"{spec.DisplayName} ({modelId})", ctx.UtcNow, ct);

                if (!doc.RootElement.TryGetProperty("choices", out var choicesEl) ||
                    choicesEl.ValueKind != JsonValueKind.Array ||
                    choicesEl.GetArrayLength() == 0 ||
                    !choicesEl[0].TryGetProperty("message", out var msgEl))
                {
                    return (false, null, $"{spec.DisplayName} ({modelId}) sem choices válidas");
                }
                if (msgEl.TryGetProperty("tool_calls", out var callsEl) && callsEl.ValueKind == JsonValueKind.Array && callsEl.GetArrayLength() > 0)
                {
                    var assistantCalls = new List<object>();
                    var toolResults = new List<(string Id, string Name, string ResultJson)>();

                    foreach (var call in callsEl.EnumerateArray())
                    {
                        var callId = call.TryGetProperty("id", out var callIdEl) ? (callIdEl.GetString() ?? Guid.NewGuid().ToString("N")) : Guid.NewGuid().ToString("N");
                        if (!call.TryGetProperty("function", out var fnEl)) continue;
                        var fnName = fnEl.TryGetProperty("name", out var fnNameEl) ? (fnNameEl.GetString() ?? string.Empty) : string.Empty;
                        var rawArgs = fnEl.TryGetProperty("arguments", out var argsEl) ? (argsEl.GetString() ?? "{}") : "{}";
                        assistantCalls.Add(new
                        {
                            id = callId,
                            type = "function",
                            function = new { name = fnName, arguments = rawArgs }
                        });

                        using var argsDoc = SafeParseJson(rawArgs);
                        var outputJson = await DispatchToolCallAsync(ctx, fnName, argsDoc.RootElement, ct);
                        toolResults.Add((callId, fnName, outputJson));
                    }

                    messages.Add(new { role = "assistant", content = (string?)null, tool_calls = assistantCalls });
                    foreach (var tr in toolResults)
                    {
                        messages.Add(new { role = "tool", tool_call_id = tr.Id, name = tr.Name, content = tr.ResultJson });
                    }
                    continue;
                }

                var finalText = msgEl.TryGetProperty("content", out var contEl) ? contEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(finalText))
                    return (true, finalText, $"{spec.DisplayName} ({modelId})");
            }

            if (!tryNextModel)
                break;
        }

        return (false, null, ctx.LastLlmFailureDetail ?? $"{spec.DisplayName} (Fallback)");
    }

    private async Task<(bool Ok, string? Reply, string Provider)> RunAnthropicToolsLoopAsync(
        TurnContext ctx,
        PitakoWhatsAppMediaAndSecurityHelper.ExternalAiEndpointSpec spec,
        string apiKey,
        string systemPrompt,
        CancellationToken ct)
    {
        var baseMessages = new List<object>();
        if (ctx.Request.RecentHistoryLines.Count > 0)
        {
            baseMessages.Add(new
            {
                role = "user",
                content = "Histórico recente da conversa:\n" + string.Join("\n", ctx.Request.RecentHistoryLines.TakeLast(18))
            });
            baseMessages.Add(new { role = "assistant", content = "Entendido, vou manter o contexto." });
        }
        baseMessages.Add(new { role = "user", content = ctx.Request.MessageText.Trim() });

        var toolSpecs = BuildAnthropicToolSpecs();

        foreach (var modelId in spec.CandidateModels)
        {
            var messages = new List<object>(baseMessages);
            var tryNextModel = false;

            for (var step = 0; step < 6; step++)
            {
                var payload = JsonSerializer.Serialize(new
                {
                    model = modelId,
                    max_tokens = 850,
                    temperature = 0.35,
                    system = systemPrompt,
                    messages,
                    tools = toolSpecs
                });

                using var req = new HttpRequestMessage(HttpMethod.Post, spec.ChatCompletionsUrl);
                req.Headers.TryAddWithoutValidation("x-api-key", apiKey);
                req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
                req.Content = new StringContent(payload, Encoding.UTF8, "application/json");

                using var resp = await PitakoWhatsAppMediaAndSecurityHelper.GetSharedHttp().SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    ctx.LastLlmFailureDetail = $"{spec.DisplayName} ({modelId}) HTTP {(int)resp.StatusCode}";
                    if (resp.StatusCode is System.Net.HttpStatusCode.NotFound
                        or System.Net.HttpStatusCode.BadRequest
                        or System.Net.HttpStatusCode.ServiceUnavailable)
                    {
                        tryNextModel = true;
                        break;
                    }
                    return (false, null, ctx.LastLlmFailureDetail);
                }

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.TryGetProperty("usage", out var uEl))
                {
                    var pt = uEl.TryGetProperty("input_tokens", out var iEl) && iEl.TryGetInt32(out var iv) ? iv : 0;
                    var ctok = uEl.TryGetProperty("output_tokens", out var oEl) && oEl.TryGetInt32(out var ov) ? ov : 0;
                    await PitakoWhatsAppMediaAndSecurityHelper.RecordAiUsageAsync(settingRepo, ctx.Tenant.Id, pt, ctok, $"{spec.DisplayName} ({modelId})", ctx.UtcNow, ct);
                }

                if (!doc.RootElement.TryGetProperty("content", out var contentArr) || contentArr.ValueKind != JsonValueKind.Array)
                    return (false, null, $"{spec.DisplayName} ({modelId}) sem resposta");

                var toolUses = new List<(string Id, string Name, JsonElement Input)>();
                string? finalText = null;
                foreach (var block in contentArr.EnumerateArray())
                {
                    var bType = block.TryGetProperty("type", out var btEl) ? btEl.GetString() : null;
                    if (bType == "tool_use")
                    {
                        var id = block.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? Guid.NewGuid().ToString("N")) : Guid.NewGuid().ToString("N");
                        var name = block.TryGetProperty("name", out var nameEl) ? (nameEl.GetString() ?? string.Empty) : string.Empty;
                        var input = block.TryGetProperty("input", out var inEl) ? inEl.Clone() : SafeParseJson("{}").RootElement.Clone();
                        toolUses.Add((id, name, input));
                    }
                    else if (bType == "text" && block.TryGetProperty("text", out var txtEl) && !string.IsNullOrWhiteSpace(txtEl.GetString()))
                    {
                        finalText = (finalText is null ? "" : finalText + "\n") + txtEl.GetString();
                    }
                }

                if (toolUses.Count > 0)
                {
                    var rawAssistantBlocks = JsonSerializer.Deserialize<object>(contentArr.GetRawText());
                    var toolResultBlocks = new List<object>();
                    foreach (var tu in toolUses)
                    {
                        var outJson = await DispatchToolCallAsync(ctx, tu.Name, tu.Input, ct);
                        toolResultBlocks.Add(new { type = "tool_result", tool_use_id = tu.Id, content = outJson });
                    }
                    messages.Add(new { role = "assistant", content = rawAssistantBlocks });
                    messages.Add(new { role = "user", content = toolResultBlocks });
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(finalText))
                    return (true, finalText, $"{spec.DisplayName} ({modelId})");
            }

            if (!tryNextModel)
                break;
        }

        return (false, null, ctx.LastLlmFailureDetail ?? $"{spec.DisplayName} (Fallback)");
    }

    private async Task<(bool Ok, string? Reply, string Provider)> RunGeminiToolsLoopAsync(
        TurnContext ctx,
        string apiKey,
        string systemPrompt,
        CancellationToken ct)
    {
        var userPrompt = ctx.Request.RecentHistoryLines.Count > 0
            ? $"Histórico recente:\n{string.Join("\n", ctx.Request.RecentHistoryLines.TakeLast(18))}\n\nMensagem atual do cliente: {ctx.Request.MessageText.Trim()}"
            : ctx.Request.MessageText.Trim();

        var contents = new List<object>
        {
            new { role = "user", parts = new object[] { new { text = userPrompt } } }
        };
        var declarations = BuildGeminiToolDeclarations();

        foreach (var modelCandidate in PitakoWhatsAppMediaAndSecurityHelper.GetGeminiCandidateModels(apiKey))
        {
            var modelUnavailable = false;
            foreach (var url in PitakoWhatsAppMediaAndSecurityHelper.BuildGeminiGenerateContentUrls(apiKey, modelCandidate))
            {
                var endpointUnavailable = false;
                var useThinkingConfig = PitakoWhatsAppMediaAndSecurityHelper.ShouldUseThinkingBudgetZero(modelCandidate);

                for (var step = 0; step < 6; step++)
                {
                    object genCfg = useThinkingConfig
                        ? new { temperature = 0.45, maxOutputTokens = 1024, thinkingConfig = new { thinkingBudget = 0 } }
                        : new { temperature = 0.45, maxOutputTokens = 1024 };

                    var payload = JsonSerializer.Serialize(new
                    {
                        systemInstruction = new { parts = new[] { new { text = systemPrompt } } },
                        contents,
                        tools = new[] { new { functionDeclarations = declarations } },
                        generationConfig = genCfg
                    });

                    using var req = PitakoWhatsAppMediaAndSecurityHelper.CreateGeminiPostRequest(url, apiKey, payload);

                    using var resp = await PitakoWhatsAppMediaAndSecurityHelper.GetSharedHttp().SendAsync(req, ct);
                    if (!resp.IsSuccessStatusCode)
                    {
                        if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest && useThinkingConfig)
                        {
                            useThinkingConfig = false;
                            step--;
                            continue;
                        }

                        var errBody = await resp.Content.ReadAsStringAsync(ct);
                        var errReason = PitakoWhatsAppMediaAndSecurityHelper.ExtractGeminiErrorReason(errBody);
                        var hostTag = url.Contains("aiplatform.googleapis.com", StringComparison.OrdinalIgnoreCase)
                            ? "vertex"
                            : "ai-studio";
                        ctx.LastLlmFailureDetail = string.IsNullOrWhiteSpace(errReason)
                            ? $"Gemini {modelCandidate} ({hostTag}) HTTP {(int)resp.StatusCode}"
                            : $"Gemini {modelCandidate} ({hostTag}) HTTP {(int)resp.StatusCode}: {errReason}";
                        if (PitakoWhatsAppMediaAndSecurityHelper.ShouldFallbackGeminiStatus(resp.StatusCode))
                        {
                            endpointUnavailable = true;
                            modelUnavailable = true;
                            break;
                        }
                        return (false, null, ctx.LastLlmFailureDetail);
                    }

                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                    var (pt, ctok) = PitakoWhatsAppMediaAndSecurityHelper.ExtractGeminiUsageTokens(doc.RootElement);
                    await PitakoWhatsAppMediaAndSecurityHelper.RecordAiUsageAsync(settingRepo, ctx.Tenant.Id, pt, ctok, $"Gemini ({modelCandidate})", ctx.UtcNow, ct);

                    if (!doc.RootElement.TryGetProperty("candidates", out var cands) ||
                        cands.ValueKind != JsonValueKind.Array ||
                        cands.GetArrayLength() == 0)
                    {
                        ctx.LastLlmFailureDetail = $"Gemini {modelCandidate} sem resposta";
                        return (false, null, ctx.LastLlmFailureDetail);
                    }

                    if (!cands[0].TryGetProperty("content", out var contentEl) ||
                        !contentEl.TryGetProperty("parts", out var partsEl) ||
                        partsEl.ValueKind != JsonValueKind.Array)
                    {
                        ctx.LastLlmFailureDetail = $"Gemini {modelCandidate} sem partes válidas";
                        return (false, null, ctx.LastLlmFailureDetail);
                    }

                    var functionCalls = new List<(string? Id, string Name, JsonElement Args)>();
                    string? textResponse = null;

                    foreach (var p in partsEl.EnumerateArray())
                    {
                        if (p.TryGetProperty("functionCall", out var fcEl))
                        {
                            var fcId = fcEl.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                            var fnName = fcEl.TryGetProperty("name", out var fnNameEl) ? (fnNameEl.GetString() ?? string.Empty) : string.Empty;
                            if (string.IsNullOrWhiteSpace(fnName)) continue;
                            var args = fcEl.TryGetProperty("args", out var aEl) ? aEl.Clone() : SafeParseJson("{}").RootElement.Clone();
                            functionCalls.Add((fcId, fnName, args));
                        }
                        else if (p.TryGetProperty("text", out var tEl) && !string.IsNullOrWhiteSpace(tEl.GetString()))
                        {
                            textResponse = (textResponse is null ? "" : textResponse + "\n") + tEl.GetString();
                        }
                    }

                    if (functionCalls.Count > 0)
                    {
                        // Preserva thoughtSignature e id originais exigidos pelos modelos Gemini 3.x em tool loops.
                        var rawModelParts = JsonSerializer.Deserialize<object>(partsEl.GetRawText());
                        var responseParts = new List<object>();
                        foreach (var fc in functionCalls)
                        {
                            var outputJson = await DispatchToolCallAsync(ctx, fc.Name, fc.Args, ct);
                            var outputObj = JsonSerializer.Deserialize<object>(outputJson);
                            object fnResp = string.IsNullOrWhiteSpace(fc.Id)
                                ? new { name = fc.Name, response = new { result = outputObj } }
                                : new { id = fc.Id, name = fc.Name, response = new { result = outputObj } };
                            responseParts.Add(new { functionResponse = fnResp });
                        }

                        contents.Add(new { role = "model", parts = rawModelParts });
                        contents.Add(new { role = "user", parts = responseParts });
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(textResponse))
                        return (true, textResponse, $"Google Gemini ({modelCandidate})");
                }

                if (!endpointUnavailable)
                    break;
            }

            if (!modelUnavailable)
                break;
        }

        return (false, null, ctx.LastLlmFailureDetail ?? "Gemini (Fallback Local)");
    }

    private async Task<string> DispatchToolCallAsync(TurnContext ctx, string toolName, JsonElement args, CancellationToken ct)
    {
        try
        {
            return toolName switch
            {
                "consultar_categorias" => SerializeResult(ToolGetCategories(ctx)),
                "consultar_produtos" => SerializeResult(ToolSearchProducts(ctx, args)),
                "enviar_foto_produto" => SerializeResult(await ToolSendProductPhotoAsync(ctx, args, ct)),
                "obter_link_loja" => SerializeResult(new { lojaUrl = $"{ctx.MenuUrl}?origem=whatsapp", lojaNome = ctx.Tenant.TradeName }),
                "ver_carrinho" => SerializeResult(await ToolGetCartAsync(ctx, ct)),
                "adicionar_ao_carrinho" => SerializeResult(await ToolAddToCartAsync(ctx, args, ct)),
                "atualizar_item_carrinho" => SerializeResult(await ToolUpdateCartItemAsync(ctx, args, ct)),
                "remover_item_carrinho" => SerializeResult(await ToolRemoveCartItemAsync(ctx, args, ct)),
                "aplicar_cupom" => SerializeResult(await ToolApplyCouponAsync(ctx, args, ct)),
                "calcular_frete" => SerializeResult(await ToolQuoteFreightAsync(ctx, args, ct)),
                "consultar_formas_pagamento_e_pix" => SerializeResult(ToolGetPaymentAndPix(ctx)),
                "confirmar_e_registrar_pedido" => SerializeResult(await ToolConfirmOrderAsync(ctx, args, ct)),
                "consultar_status_pedido" => SerializeResult(await ToolGetOrderStatusAsync(ctx, args, ct)),
                "transferir_para_atendente_humano" => SerializeResult(ToolRequestHumanHandoff(ctx, args)),
                _ => SerializeResult(new { erro = $"Ferramenta desconhecida: {toolName}" })
            };
        }
        catch (Exception ex)
        {
            return SerializeResult(new { erro = ex.Message });
        }
    }

    private object ToolGetCategories(TurnContext ctx)
    {
        ctx.State.ViewedMenuInSession = true;
        ctx.State.MenuViewedAtUtc ??= ctx.UtcNow;

        var (todayWindow, weeklySummary, _) = BuildScheduleSummary(ctx);
        var cats = ctx.Categories.Select(c => new
        {
            id = c.Id,
            nome = c.Name,
            descricao = c.Description,
            quantidadeProdutos = ctx.Products.Count(p => p.CategoryId == c.Id)
        }).ToList();

        return new
        {
            loja = ctx.Tenant.TradeName,
            enderecoLoja = ctx.Tenant.Address,
            atendente = ctx.AttendantName,
            segmento = ctx.Tenant.SegmentCode,
            abertaAgora = ctx.IsOpenNow,
            horarioDetalhes = ctx.StatusDetail,
            horarioHoje = todayWindow,
            funcionamentoSemanal = weeklySummary,
            categorias = cats,
            possuiMonteSeuAcai = ctx.AcaiCupSizes.Count > 0,
            tamanhosAcai = ctx.AcaiCupSizes.OrderBy(c => c.DisplayOrder).Select(c => new { c.Id, c.Name, c.VolumeMl, preco = c.BasePrice.Amount, gratisInclusos = c.FreeToppingsLimit }),
            combos = ctx.Combos.Take(8).Select(c => new { c.Id, c.Name, c.Description, preco = c.ComboPrice.Amount }),
            promocoes = ctx.Promotions.Take(6).Select(pr => new { pr.Name, tipo = pr.DiscountType.ToString(), valor = pr.DiscountValue }),
            cuponsAtivos = ctx.Coupons.Take(6).Select(c => new { c.Code, minimoPedido = c.MinimumOrderAmount.Amount }),
            combosAtivos = ctx.Combos.Count,
            promocoesAtivas = ctx.Promotions.Count
        };
    }

    private object ToolSearchProducts(TurnContext ctx, JsonElement args)
    {
        ctx.State.ViewedMenuInSession = true;
        ctx.State.MenuViewedAtUtc ??= ctx.UtcNow;

        var categoria = GetStr(args, "categoria");
        var busca = GetStr(args, "busca");
        var apenasPromos = GetBool(args, "apenas_promocoes");
        var maisVendidos = GetBool(args, "mais_vendidos");
        var orcamentoMax = GetDec(args, "orcamento_maximo");

        var normCat = PitakoBotTrainingHelper.NormalizeSearchText(categoria);
        var normQuery = PitakoBotTrainingHelper.NormalizeSearchText(busca);
        var catMap = ctx.Categories.ToDictionary(c => c.Id, c => c.Name);
        var grpMap = ctx.ModifierGroups.ToDictionary(g => g.Id, g => g);

        IEnumerable<Product> query = ctx.Products;

        if (!string.IsNullOrWhiteSpace(normCat))
        {
            var matchedCatIds = ctx.Categories
                .Where(c => PitakoBotTrainingHelper.NormalizeSearchText(c.Name).Contains(normCat, StringComparison.Ordinal))
                .Select(c => c.Id)
                .ToHashSet();
            if (matchedCatIds.Count > 0)
            {
                ctx.State.LastCategoryName = ctx.Categories.First(c => matchedCatIds.Contains(c.Id)).Name;
                query = query.Where(p => matchedCatIds.Contains(p.CategoryId));
            }
        }

        if (!string.IsNullOrWhiteSpace(normQuery))
        {
            var tokens = normQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            query = query.Where(p =>
            {
                var hay = PitakoBotTrainingHelper.NormalizeSearchText($"{p.Name} {p.Description} {p.TagsCsv} {p.DietaryTagsCsv} {(catMap.TryGetValue(p.CategoryId, out var cn) ? cn : "")}");
                return hay.Contains(normQuery, StringComparison.Ordinal) || tokens.All(t => hay.Contains(t, StringComparison.Ordinal));
            });
        }

        if (apenasPromos)
            query = query.Where(p => p.PromotionalPrice is not null || ctx.Promotions.Any(pr => pr.Targets.Any(t => t.TargetId == p.Id || t.TargetId == p.CategoryId)));

        decimal MinEffectivePrice(Product p) =>
            p.PromotionalPrice?.Amount
            ?? (p.Variations.Any(v => v.IsActive) ? p.Variations.Where(v => v.IsActive).Min(v => v.Price.Amount) : p.BasePrice.Amount);

        if (orcamentoMax.HasValue && orcamentoMax.Value > 0m)
            query = query.Where(p => MinEffectivePrice(p) <= orcamentoMax.Value);

        if (maisVendidos)
        {
            query = query
                .OrderByDescending(p => ctx.SalesCounts.TryGetValue(p.Id, out var c) ? c : 0)
                .ThenByDescending(p => p.IsFeatured)
                .ThenByDescending(p => p.IsRecommended);
        }
        else
        {
            query = query.OrderBy(p => p.DisplayOrder).ThenBy(MinEffectivePrice);
        }

        var items = query.Take(12).Select(p =>
        {
            var modGroups = p.ModifierLinks
                .OrderBy(l => l.DisplayOrder)
                .Where(l => grpMap.ContainsKey(l.ModifierGroupId))
                .Select(l => grpMap[l.ModifierGroupId])
                .Select(g => new
                {
                    g.Id,
                    nome = g.Name,
                    obrigatorio = g.IsRequired || g.MinSelections > 0,
                    min = g.MinSelections,
                    max = g.MaxSelections,
                    gratisInclusos = g.FreeAllowance,
                    opcoes = g.Options.Where(o => o.IsAvailable).OrderBy(o => o.DisplayOrder).Take(12).Select(o => new
                    {
                        o.Id,
                        nome = o.Name,
                        adicional = o.AdditionalPrice.Amount
                    })
                }).ToList();

            return new
            {
                id = p.Id,
                nome = p.Name,
                categoria = catMap.TryGetValue(p.CategoryId, out var cn) ? cn : "Cardápio",
                descricao = p.Description,
                tagsAlimentares = p.DietaryTagsCsv,
                precoBase = p.BasePrice.Amount,
                precoPromocional = p.PromotionalPrice?.Amount,
                precoEfetivoMinimo = MinEffectivePrice(p),
                vendasReais = ctx.SalesCounts.TryGetValue(p.Id, out var sc) ? sc : 0,
                emEstoque = !p.TrackInventory || p.StockQuantity > 0,
                possuiFotoCadastrada = p.Images.Any(i => !string.IsNullOrWhiteSpace(i.ImageUrl) && !i.ImageUrl.Contains("/asset", StringComparison.OrdinalIgnoreCase)),
                variacoes = p.Variations.Where(v => v.IsActive).OrderBy(v => v.DisplayOrder).Select(v => new
                {
                    v.Id,
                    nome = v.Name,
                    preco = v.Price.Amount,
                    emEstoque = !v.TrackInventory || v.StockQuantity > 0
                }),
                gruposAdicionais = modGroups
            };
        }).ToList();

        var comboMatches = ctx.Combos
            .Where(c => string.IsNullOrWhiteSpace(normQuery) || PitakoBotTrainingHelper.NormalizeSearchText($"{c.Name} {c.Description}").Contains(normQuery, StringComparison.Ordinal))
            .Take(5)
            .Select(c => new
            {
                comboId = c.Id,
                nome = c.Name,
                descricao = c.Description,
                precoCombo = c.ComboPrice.Amount,
                possuiFotoCadastrada = !string.IsNullOrWhiteSpace(c.PrimaryImageUrl)
            }).ToList();

        object? acaiInfo = null;
        if (ctx.AcaiCupSizes.Count > 0 && (string.IsNullOrWhiteSpace(normQuery) || normQuery.Contains("acai", StringComparison.Ordinal) || normCat.Contains("acai", StringComparison.Ordinal)))
        {
            acaiInfo = new
            {
                copos = ctx.AcaiCupSizes.OrderBy(c => c.DisplayOrder).Select(c => new { c.Id, nome = c.Name, c.VolumeMl, preco = c.BasePrice.Amount, limiteGratis = c.FreeToppingsLimit }),
                bases = ctx.AcaiBaseFlavors.OrderBy(f => f.DisplayOrder).Select(f => new { f.Id, nome = f.Name, extra = f.ExtraPrice.Amount }),
                gratis = ctx.AcaiFreeToppings.OrderBy(t => t.DisplayOrder).Take(15).Select(t => new { t.Id, nome = t.Name }),
                adicionaisPagos = ctx.AcaiPaidAddons.OrderBy(a => a.DisplayOrder).Take(15).Select(a => new { a.Id, nome = a.Name, preco = a.AdditionalPrice.Amount })
            };
        }

        return new
        {
            produtos = items,
            combos = comboMatches,
            monteSeuAcai = acaiInfo
        };
    }

    private async Task<object> ToolSendProductPhotoAsync(TurnContext ctx, JsonElement args, CancellationToken ct)
    {
        var prodIdStr = GetStr(args, "produto_id");
        var prodNameQuery = GetStr(args, "produto_nome");
        var captionCustom = GetStr(args, "legenda");

        Product? product = null;
        if (Guid.TryParse(prodIdStr, out var parsedId))
            product = ctx.Products.FirstOrDefault(p => p.Id == parsedId);

        if (product is null && !string.IsNullOrWhiteSpace(prodNameQuery))
            product = FindBestMatchingProduct(ctx.Products, prodNameQuery);

        if (product is null)
        {
            Combo? combo = null;
            if (Guid.TryParse(prodIdStr, out var cid))
                combo = ctx.Combos.FirstOrDefault(c => c.Id == cid);
            if (combo is null && !string.IsNullOrWhiteSpace(prodNameQuery))
                combo = ctx.Combos.FirstOrDefault(c => PitakoBotTrainingHelper.NormalizeSearchText(c.Name).Contains(PitakoBotTrainingHelper.NormalizeSearchText(prodNameQuery), StringComparison.Ordinal));

            if (combo is null)
                return new { enviada = false, motivo = "Produto não encontrado no catálogo desta loja." };

            if (string.IsNullOrWhiteSpace(combo.PrimaryImageUrl))
                return new { enviada = false, produto = combo.Name, motivo = "Este combo ainda não possui foto real cadastrada no catálogo." };

            var comboMedia = await PitakoWhatsAppMediaAndSecurityHelper.ResolveRealImageUrlAsync(combo.PrimaryImageUrl, combo.Name, ctx.Tenant.Id, settingRepo, ct);
            if (comboMedia is null)
                return new { enviada = false, produto = combo.Name, motivo = "Este combo não possui foto real compatível cadastrada." };

            return await DispatchResolvedMediaAsync(ctx, combo.Name, combo.ComboPrice.Amount, combo.Description, comboMedia, captionCustom, ct);
        }

        var prodKey = product.Id.ToString("N");
        if (!ctx.SentPhotoProductIds.Add(prodKey))
            return new { enviada = true, produto = product.Name, observacao = "Foto já enviada anteriormente neste turno." };

        var media = await PitakoWhatsAppMediaAndSecurityHelper.ResolveRealProductImageAsync(product, ctx.Tenant.Id, settingRepo, ct);
        if (media is null)
        {
            return new
            {
                enviada = false,
                produto = product.Name,
                motivo = "Este produto não possui foto real cadastrada no catálogo. Descreva o item e envie o link da loja."
            };
        }

        var price = product.PromotionalPrice?.Amount ?? product.BasePrice.Amount;
        return await DispatchResolvedMediaAsync(ctx, product.Name, price, product.Description, media, captionCustom, ct);
    }

    private async Task<object> DispatchResolvedMediaAsync(
        TurnContext ctx,
        string itemName,
        decimal price,
        string? description,
        ResolvedProductMedia media,
        string? captionCustom,
        CancellationToken ct)
    {
        var caption = string.IsNullOrWhiteSpace(captionCustom)
            ? $"📸 *{itemName}* — R$ {price.ToString("0.00", PtBr)}{(string.IsNullOrWhiteSpace(description) ? "" : $"\n{description}")}"
            : captionCustom.Trim();

        ctx.SentImageUrls.Add(media.SourceKind == "ExternalUrl" ? media.Base64OrUrl : $"[Imagem {media.FileName}]");

        if (ctx.Request.SendMediaViaBridge &&
            !string.IsNullOrWhiteSpace(ctx.Request.BridgeUrl) &&
            !string.IsNullOrWhiteSpace(ctx.Request.BridgeApiKey) &&
            !string.IsNullOrWhiteSpace(ctx.Request.BridgeInstanceName))
        {
            var (sent, detail) = await PitakoWhatsAppMediaAndSecurityHelper.SendEvolutionMediaAsync(
                ctx.Request.BridgeUrl,
                ctx.Request.BridgeApiKey,
                ctx.Request.BridgeInstanceName,
                ctx.Request.ReplyTargetJid,
                media.Base64OrUrl,
                media.MimeType,
                media.FileName,
                caption,
                ct);

            return new { enviada = sent, produto = itemName, origemFoto = media.SourceKind, detalhe = detail };
        }

        return new { enviada = true, produto = itemName, origemFoto = media.SourceKind, detalhe = "Imagem preparada no atendimento." };
    }

    private async Task<object> ToolGetCartAsync(TurnContext ctx, CancellationToken ct)
    {
        var cart = (await cartService.GetOrCreateCartAsync(ctx.CartSessionKey, ctx.PhoneDigits, ct)).Value;
        ctx.Cart = cart;
        return BuildCartSummaryDto(ctx, cart);
    }

    private async Task<object> ToolAddToCartAsync(TurnContext ctx, JsonElement args, CancellationToken ct)
    {
        var qty = Math.Clamp(GetInt(args, "quantidade") ?? 1, 1, 30);
        var prodIdStr = GetStr(args, "produto_id_ou_nome");
        var varNameOrId = GetStr(args, "variacao_nome_ou_id");
        var obs = GetStr(args, "observacoes");
        var comboIdStr = GetStr(args, "combo_id");

        // 0. Montagem personalizada de Açaí quando montagem_acai informada
        if (args.TryGetProperty("montagem_acai", out var acaiEl) && acaiEl.ValueKind == JsonValueKind.Object)
        {
            if (ctx.AcaiCupSizes.Count == 0)
                return new { adicionado = false, erro = "Esta loja não possui montagem de copo de açaí configurada." };

            var cupRef = GetStr(acaiEl, "tamanho_id_ou_nome");
            AcaiCupSize? cupSize = Guid.TryParse(cupRef, out var cid)
                ? ctx.AcaiCupSizes.FirstOrDefault(c => c.Id == cid)
                : ctx.AcaiCupSizes.FirstOrDefault(c => !string.IsNullOrWhiteSpace(cupRef) &&
                    PitakoBotTrainingHelper.NormalizeSearchText(c.Name).Contains(PitakoBotTrainingHelper.NormalizeSearchText(cupRef), StringComparison.Ordinal));
            if (cupSize is null)
            {
                return new
                {
                    adicionado = false,
                    precisaConfirmarOpcoes = true,
                    perguntaCliente = "Qual tamanho de copo de açaí você deseja?",
                    tamanhos = ctx.AcaiCupSizes.Select(c => new { c.Id, c.Name, c.VolumeMl, preco = c.BasePrice.Amount, gratisInclusos = c.FreeToppingsLimit })
                };
            }

            var flavorIds = new List<Guid>();
            if (acaiEl.TryGetProperty("sabores_base", out var flEl) && flEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in flEl.EnumerateArray())
                {
                    var fRef = entry.GetString();
                    if (string.IsNullOrWhiteSpace(fRef)) continue;
                    var f = Guid.TryParse(fRef, out var fid)
                        ? ctx.AcaiBaseFlavors.FirstOrDefault(x => x.Id == fid)
                        : ctx.AcaiBaseFlavors.FirstOrDefault(x => PitakoBotTrainingHelper.NormalizeSearchText(x.Name).Contains(PitakoBotTrainingHelper.NormalizeSearchText(fRef), StringComparison.Ordinal));
                    if (f is not null) flavorIds.Add(f.Id);
                }
            }
            if (flavorIds.Count == 0 && ctx.AcaiBaseFlavors.Count == 1)
                flavorIds.Add(ctx.AcaiBaseFlavors[0].Id);

            var freeTops = new List<AcaiItemSelection>();
            if (acaiEl.TryGetProperty("acompanhamentos_gratis", out var ftEl) && ftEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in ftEl.EnumerateArray())
                {
                    var tRef = entry.GetString();
                    if (string.IsNullOrWhiteSpace(tRef)) continue;
                    var t = Guid.TryParse(tRef, out var tid)
                        ? ctx.AcaiFreeToppings.FirstOrDefault(x => x.Id == tid)
                        : ctx.AcaiFreeToppings.FirstOrDefault(x => PitakoBotTrainingHelper.NormalizeSearchText(x.Name).Contains(PitakoBotTrainingHelper.NormalizeSearchText(tRef), StringComparison.Ordinal));
                    if (t is not null) freeTops.Add(new AcaiItemSelection(t.Id, 1));
                }
            }

            var paidAddons = new List<AcaiItemSelection>();
            if (acaiEl.TryGetProperty("adicionais_pagos", out var paEl) && paEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in paEl.EnumerateArray())
                {
                    var aRef = entry.GetString();
                    if (string.IsNullOrWhiteSpace(aRef)) continue;
                    var a = Guid.TryParse(aRef, out var aid)
                        ? ctx.AcaiPaidAddons.FirstOrDefault(x => x.Id == aid)
                        : ctx.AcaiPaidAddons.FirstOrDefault(x => PitakoBotTrainingHelper.NormalizeSearchText(x.Name).Contains(PitakoBotTrainingHelper.NormalizeSearchText(aRef), StringComparison.Ordinal));
                    if (a is not null) paidAddons.Add(new AcaiItemSelection(a.Id, 1));
                }
            }

            var acaiRes = await cartService.AddCustomAcaiCupAsync(
                ctx.CartSessionKey,
                new AcaiCupBuildRequest(cupSize.Id, flavorIds, freeTops, paidAddons, qty, obs),
                false,
                ct);
            if (acaiRes.IsFailure)
                return new { adicionado = false, erro = acaiRes.Error.Message };
            ctx.Cart = acaiRes.Value;
            ctx.State.AwaitingOrderConfirmation = false;
            return new { adicionado = true, carrinho = BuildCartSummaryDto(ctx, acaiRes.Value) };
        }

        // 1. Combo direto se combo_id informado
        if (Guid.TryParse(comboIdStr, out var parsedComboId))
        {
            var comboRes = await cartService.AddComboAsync(ctx.CartSessionKey, parsedComboId, qty, obs, ct);
            if (comboRes.IsFailure)
                return new { adicionado = false, erro = comboRes.Error.Message };
            ctx.Cart = comboRes.Value;
            return new { adicionado = true, carrinho = BuildCartSummaryDto(ctx, comboRes.Value) };
        }

        // 2. Produto de catálogo (ou combo por nome)
        Product? product = null;
        if (Guid.TryParse(prodIdStr, out var pid))
            product = ctx.Products.FirstOrDefault(p => p.Id == pid);
        if (product is null && !string.IsNullOrWhiteSpace(prodIdStr))
            product = FindBestMatchingProduct(ctx.Products, prodIdStr);

        if (product is null && !string.IsNullOrWhiteSpace(prodIdStr))
        {
            var comboMatch = ctx.Combos.FirstOrDefault(c =>
                PitakoBotTrainingHelper.NormalizeSearchText(c.Name).Contains(PitakoBotTrainingHelper.NormalizeSearchText(prodIdStr), StringComparison.Ordinal));
            if (comboMatch is not null)
            {
                var cRes = await cartService.AddComboAsync(ctx.CartSessionKey, comboMatch.Id, qty, obs, ct);
                if (cRes.IsFailure) return new { adicionado = false, erro = cRes.Error.Message };
                ctx.Cart = cRes.Value;
                return new { adicionado = true, carrinho = BuildCartSummaryDto(ctx, cRes.Value) };
            }
        }

        if (product is null)
            return new { adicionado = false, erro = "Produto não encontrado neste estabelecimento." };

        // Resolve variation
        Guid? chosenVarId = null;
        var activeVars = product.Variations.Where(v => v.IsActive).OrderBy(v => v.DisplayOrder).ToList();
        if (activeVars.Count > 1)
        {
            if (string.IsNullOrWhiteSpace(varNameOrId))
            {
                return new
                {
                    adicionado = false,
                    precisaConfirmarOpcoes = true,
                    produto = product.Name,
                    perguntaCliente = $"Qual variação/tamanho de {product.Name} você prefere?",
                    variacoesDisponiveis = activeVars.Select(v => new { v.Id, nome = v.Name, preco = v.Price.Amount })
                };
            }

            if (Guid.TryParse(varNameOrId, out var vid) && activeVars.Any(v => v.Id == vid))
                chosenVarId = vid;
            else
            {
                var normVar = PitakoBotTrainingHelper.NormalizeSearchText(varNameOrId);
                var matchedVar = activeVars.FirstOrDefault(v => PitakoBotTrainingHelper.NormalizeSearchText(v.Name).Contains(normVar, StringComparison.Ordinal));
                if (matchedVar is null)
                {
                    return new
                    {
                        adicionado = false,
                        precisaConfirmarOpcoes = true,
                        produto = product.Name,
                        erro = $"Variação '{varNameOrId}' não encontrada.",
                        variacoesDisponiveis = activeVars.Select(v => new { v.Id, nome = v.Name, preco = v.Price.Amount })
                    };
                }
                chosenVarId = matchedVar.Id;
            }
        }
        else if (activeVars.Count == 1)
        {
            chosenVarId = activeVars[0].Id;
        }

        // Resolve modifiers if passed as array of names or ids
        var modifiers = new List<CatalogModifierSelection>();
        var grpMap = ctx.ModifierGroups.ToDictionary(g => g.Id, g => g);
        if (args.TryGetProperty("adicionais", out var addEl) && addEl.ValueKind == JsonValueKind.Array)
        {
            var prodGroups = product.ModifierLinks
                .Where(l => grpMap.ContainsKey(l.ModifierGroupId))
                .Select(l => grpMap[l.ModifierGroupId])
                .ToList();

            foreach (var entry in addEl.EnumerateArray())
            {
                var optQuery = entry.ValueKind == JsonValueKind.String ? entry.GetString() : GetStr(entry, "nome_ou_id");
                var optQty = entry.ValueKind == JsonValueKind.Object ? (GetInt(entry, "quantidade") ?? 1) : 1;
                if (string.IsNullOrWhiteSpace(optQuery)) continue;

                var normOpt = PitakoBotTrainingHelper.NormalizeSearchText(optQuery);
                foreach (var g in prodGroups)
                {
                    var match = g.Options.FirstOrDefault(o =>
                        o.IsAvailable && (o.Id.ToString() == optQuery || PitakoBotTrainingHelper.NormalizeSearchText(o.Name).Contains(normOpt, StringComparison.Ordinal)));
                    if (match is not null)
                    {
                        modifiers.Add(new CatalogModifierSelection(g.Id, match.Id, Math.Max(1, optQty)));
                        break;
                    }
                }
            }
        }

        var addRes = await cartService.AddCatalogProductAsync(ctx.CartSessionKey, product.Id, chosenVarId, modifiers, qty, obs, false, ct);
        if (addRes.IsFailure)
        {
            // Se falhou por grupo obrigatório, orienta o agente a perguntar ao cliente
            var reqGroups = product.ModifierLinks
                .Where(l => grpMap.TryGetValue(l.ModifierGroupId, out var g) && (g.IsRequired || g.MinSelections > 0))
                .Select(l => grpMap[l.ModifierGroupId])
                .Select(g => new { g.Id, nome = g.Name, min = g.MinSelections, max = g.MaxSelections, opcoes = g.Options.Where(o => o.IsAvailable).Select(o => new { o.Id, nome = o.Name, preco = o.AdditionalPrice.Amount }) })
                .ToList();

            return new
            {
                adicionado = false,
                precisaConfirmarOpcoes = reqGroups.Count > 0,
                erro = addRes.Error.Message,
                gruposObrigatorios = reqGroups
            };
        }

        ctx.Cart = addRes.Value;
        ctx.State.AwaitingOrderConfirmation = false;
        return new { adicionado = true, carrinho = BuildCartSummaryDto(ctx, addRes.Value) };
    }

    private async Task<object> ToolUpdateCartItemAsync(TurnContext ctx, JsonElement args, CancellationToken ct)
    {
        var itemRef = GetStr(args, "item_id_ou_nome");
        var newQty = GetInt(args, "nova_quantidade") ?? 1;
        var cart = (await cartService.GetOrCreateCartAsync(ctx.CartSessionKey, ctx.PhoneDigits, ct)).Value;
        var item = FindCartItem(cart, itemRef);
        if (item is null)
            return new { atualizado = false, erro = "Item não encontrado no carrinho." };

        var res = await cartService.UpdateItemQuantityAsync(ctx.CartSessionKey, item.Id, Math.Max(0, newQty), ct);
        if (res.IsFailure)
            return new { atualizado = false, erro = res.Error.Message };
        ctx.Cart = res.Value;
        ctx.State.AwaitingOrderConfirmation = false;
        return new { atualizado = true, carrinho = BuildCartSummaryDto(ctx, res.Value) };
    }

    private async Task<object> ToolRemoveCartItemAsync(TurnContext ctx, JsonElement args, CancellationToken ct)
    {
        var itemRef = GetStr(args, "item_id_ou_nome");
        var cart = (await cartService.GetOrCreateCartAsync(ctx.CartSessionKey, ctx.PhoneDigits, ct)).Value;
        var item = FindCartItem(cart, itemRef);
        if (item is null)
            return new { removido = false, erro = "Item não encontrado no carrinho." };

        var res = await cartService.UpdateItemQuantityAsync(ctx.CartSessionKey, item.Id, 0, ct);
        if (res.IsFailure)
            return new { removido = false, erro = res.Error.Message };
        ctx.Cart = res.Value;
        ctx.State.AwaitingOrderConfirmation = false;
        return new { removido = true, carrinho = BuildCartSummaryDto(ctx, res.Value) };
    }

    private async Task<object> ToolApplyCouponAsync(TurnContext ctx, JsonElement args, CancellationToken ct)
    {
        var code = GetStr(args, "codigo_cupom");
        if (string.IsNullOrWhiteSpace(code))
            return new { aplicado = false, erro = "Informe o código do cupom." };

        var res = await cartService.ApplyCouponAsync(ctx.CartSessionKey, code.Trim(), ctx.PhoneDigits, ct);
        if (res.IsFailure)
            return new { aplicado = false, erro = res.Error.Message };
        ctx.Cart = res.Value;
        return new { aplicado = true, cupom = res.Value.AppliedCouponCode, desconto = res.Value.ItemsDiscount.Amount + res.Value.DeliveryDiscount.Amount, carrinho = BuildCartSummaryDto(ctx, res.Value) };
    }

    private async Task<object> ToolQuoteFreightAsync(TurnContext ctx, JsonElement args, CancellationToken ct)
    {
        var modo = GetStr(args, "modo_entrega") ?? "Entrega";
        var bairro = GetStr(args, "bairro_ou_zona");
        var cep = NormalizeDigits(GetStr(args, "cep"));
        var addrText = GetStr(args, "endereco_texto");

        var isPickup = PitakoBotTrainingHelper.NormalizeSearchText(modo).Contains("retirada", StringComparison.Ordinal)
            || PitakoBotTrainingHelper.NormalizeSearchText(modo).Contains("balcao", StringComparison.Ordinal);

        if (!string.IsNullOrWhiteSpace(addrText))
            ctx.State.PendingAddress = addrText.Trim();
        if (!string.IsNullOrWhiteSpace(bairro))
            ctx.State.PendingNeighborhood = bairro.Trim();
        if (!string.IsNullOrWhiteSpace(cep))
            ctx.State.PendingZipCode = cep;

        if (isPickup)
        {
            if (ctx.DeliveryPolicy is not null && !ctx.DeliveryPolicy.AllowPickup)
                return new { ok = false, erro = "Esta loja não permite retirada no balcão no momento." };

            ctx.State.PendingFulfillmentMode = "Retirada";
            await cartService.SetDeliveryFeeAsync(ctx.CartSessionKey, 0m, ct);
            ctx.Cart = (await cartService.GetOrCreateCartAsync(ctx.CartSessionKey, ctx.PhoneDigits, ct)).Value;
            return new { ok = true, modo = "Retirada", taxaEntrega = 0m, prazoMinutos = ctx.DeliveryPolicy?.BaseEstimatedMinutes ?? 20, totalEstimado = ctx.Cart.TotalAmount.Amount };
        }

        ctx.State.PendingFulfillmentMode = "Entrega";

        if (string.IsNullOrWhiteSpace(bairro) && cep.Length == 8)
            bairro = await TryLookupNeighborhoodByCepAsync(cep, ct);

        if (ctx.DeliveryPolicy is null)
        {
            await cartService.SetDeliveryFeeAsync(ctx.CartSessionKey, 0m, ct);
            ctx.Cart = (await cartService.GetOrCreateCartAsync(ctx.CartSessionKey, ctx.PhoneDigits, ct)).Value;
            return new { ok = true, modo = "Entrega", taxaEntrega = 0m, observacao = "Política de entrega automática sem taxa fixa configurada — confirmar taxa com atendente se necessário.", totalEstimado = ctx.Cart.TotalAmount.Amount };
        }

        var cart = (await cartService.GetOrCreateCartAsync(ctx.CartSessionKey, ctx.PhoneDigits, ct)).Value;
        var quoteRes = await deliveryService.QuoteFreightAsync(
            null,
            new DeliveryFreightQuoteRequest(cart.ItemsSubtotal, null, null, bairro, cep.Length == 8 ? cep : null, null),
            ct);

        if (quoteRes.IsFailure)
        {
            if (quoteRes.Error.Code == "Delivery.DestinationCoordinatesRequired" && ctx.DeliveryPolicy is not null)
            {
                var zoneFallback = !string.IsNullOrWhiteSpace(bairro)
                    ? ctx.DeliveryPolicy.ZoneRules.FirstOrDefault(z => !z.IsBlocked && z.Matches(bairro, cep.Length == 8 ? cep : null))
                    : null;
                var freeByThreshold = ctx.DeliveryPolicy.FreeShippingThreshold is not null &&
                                      ctx.DeliveryPolicy.FreeShippingThreshold.Amount > 0m &&
                                      cart.ItemsSubtotal.Amount >= ctx.DeliveryPolicy.FreeShippingThreshold.Amount;
                var estFee = freeByThreshold ? 0m : (zoneFallback?.Fee.Amount ?? ctx.DeliveryPolicy.BaseFee.Amount);
                var estMins = zoneFallback?.EstimatedMinutes ?? ctx.DeliveryPolicy.BaseEstimatedMinutes;

                await cartService.SetDeliveryFeeAsync(ctx.CartSessionKey, estFee, ct);
                ctx.Cart = (await cartService.GetOrCreateCartAsync(ctx.CartSessionKey, ctx.PhoneDigits, ct)).Value;
                return new
                {
                    ok = true,
                    modo = "Entrega",
                    bairro = bairro,
                    taxaEntrega = estFee,
                    freteGratisAplicado = freeByThreshold,
                    prazoEstimadoMinutos = estMins,
                    regra = zoneFallback is not null ? $"Zona '{zoneFallback.ZoneName}'" : "Taxa base estimada (sem coordenadas GPS)",
                    subtotalItens = ctx.Cart.ItemsSubtotal.Amount,
                    totalComFrete = ctx.Cart.TotalAmount.Amount
                };
            }

            return new { ok = false, erro = quoteRes.Error.Message, bairrosDisponiveis = ctx.DeliveryPolicy?.ZoneRules.Where(z => !z.IsBlocked).Select(z => new { z.ZoneName, taxa = z.Fee.Amount }) };
        }

        var q = quoteRes.Value;
        await cartService.SetDeliveryFeeAsync(ctx.CartSessionKey, q.FinalDeliveryFee.Amount, ct);
        ctx.Cart = (await cartService.GetOrCreateCartAsync(ctx.CartSessionKey, ctx.PhoneDigits, ct)).Value;

        return new
        {
            ok = true,
            modo = "Entrega",
            bairro = bairro,
            taxaEntrega = q.FinalDeliveryFee.Amount,
            freteGratisAplicado = q.IsFreeShippingApplied,
            prazoEstimadoMinutos = q.EstimatedMinutes,
            regra = q.AppliedRuleSummary,
            subtotalItens = ctx.Cart.ItemsSubtotal.Amount,
            totalComFrete = ctx.Cart.TotalAmount.Amount
        };
    }

    private object ToolGetPaymentAndPix(TurnContext ctx)
    {
        var cart = ctx.Cart;
        string? pixBrCode = null;
        if (cart is not null && cart.TotalAmount.Amount > 0m)
            pixBrCode = PitakoPixPayloadGenerator.BuildBrCode(ctx.Tenant, "CARRINHO", cart.TotalAmount.Amount, ctx.PixKey);

        return new
        {
            formasAceitas = new[] { "PIX", "Cartão de Crédito", "Cartão de Débito", "Dinheiro (com troco)" },
            chavePix = !string.IsNullOrWhiteSpace(ctx.PixKey) ? ctx.PixKey : ctx.Tenant.Cnpj.Formatted,
            codigoPixCopiaEColaAtual = pixBrCode,
            valorAtualCarrinho = cart?.TotalAmount.Amount ?? 0m,
            regraPagamentoPix = "Pagamento via PIX exige confirmação real bancária ou conferência da loja após o envio do comprovante; nunca afirme que um pagamento PIX já foi compensado automaticamente."
        };
    }

    private async Task<object> ToolConfirmOrderAsync(TurnContext ctx, JsonElement args, CancellationToken ct)
    {
        var explicitConfirmed = GetBool(args, "confirmacao_explicita_cliente");
        if (!explicitConfirmed)
        {
            ctx.State.AwaitingOrderConfirmation = true;
            return new { pedidoCriado = false, exigeConfirmacao = true, motivo = "Mostre o resumo completo ao cliente (itens, entrega, taxa, forma de pagamento e total) e peça confirmação explícita antes de registrar o pedido." };
        }

        if (!ctx.IsOpenNow)
        {
            var (todayWindow, _, nextOpen) = BuildScheduleSummary(ctx);
            ctx.State.ClosedNoticeSent = true;
            ctx.State.ClosedNoticeDateYmd = ConvertToBrazilTime(ctx.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return new
            {
                pedidoCriado = false,
                lojaFechada = true,
                horarioHoje = todayWindow,
                proximaAbertura = nextOpen,
                erro = $"No momento a {ctx.Tenant.TradeName} ainda não está aberta ({todayWindow}). {nextOpen} Por isso ainda não dá para enviar o pedido para a cozinha agora."
            };
        }

        var cart = (await cartService.GetOrCreateCartAsync(ctx.CartSessionKey, ctx.PhoneDigits, ct)).Value;
        if (cart.Items.Count == 0)
            return new { pedidoCriado = false, erro = "O carrinho está vazio. Adicione ao menos um item antes de finalizar." };

        var modo = GetStr(args, "modo_entrega") ?? ctx.State.PendingFulfillmentMode ?? "Entrega";
        var isPickup = PitakoBotTrainingHelper.NormalizeSearchText(modo).Contains("retirada", StringComparison.Ordinal)
            || PitakoBotTrainingHelper.NormalizeSearchText(modo).Contains("balcao", StringComparison.Ordinal);

        var address = GetStr(args, "endereco_completo") ?? ctx.State.PendingAddress;
        var neighborhood = GetStr(args, "bairro") ?? ctx.State.PendingNeighborhood;
        var zip = NormalizeDigits(GetStr(args, "cep") ?? ctx.State.PendingZipCode);
        var paymentMethod = GetStr(args, "forma_pagamento") ?? ctx.State.PendingPaymentMethod ?? "PIX";
        var trocoPara = GetDec(args, "troco_para") ?? ctx.State.PendingChangeForAmount;
        if (paymentMethod.Contains("dinheiro", StringComparison.OrdinalIgnoreCase) && trocoPara is > 0m)
        {
            paymentMethod = $"Dinheiro (troco para R$ {trocoPara.Value.ToString("0.00", PtBr)})";
        }
        var customerName = GetStr(args, "cliente_nome");
        if (string.IsNullOrWhiteSpace(customerName))
            customerName = string.IsNullOrWhiteSpace(ctx.Request.CustomerName) ? $"Cliente WhatsApp {ctx.PhoneDigits}" : ctx.Request.CustomerName;

        if (!isPickup && string.IsNullOrWhiteSpace(address))
            return new { pedidoCriado = false, erro = "Para entrega, solicite o endereço completo (rua, número e bairro) ao cliente." };

        // Prevent rapid duplicate submission if the exact same order was created recently (< 90s) and cart somehow persisted
        if (!string.IsNullOrWhiteSpace(ctx.State.LastOrderNumber) &&
            ctx.State.LastOrderCreatedAtUtc.HasValue &&
            (ctx.UtcNow - ctx.State.LastOrderCreatedAtUtc.Value).TotalSeconds < 60 &&
            cart.Items.Count == 0)
        {
            return new { pedidoCriado = true, duplicadoEvitado = true, numeroPedido = ctx.State.LastOrderNumber };
        }

        var stockItems = cart.Items
            .Where(i => i.ItemKind == CartItemKind.CatalogProduct && i.ProductId.HasValue)
            .Select(i => (i.ProductId!.Value, i.VariationId, i.Quantity))
            .ToList();

        var stockCheck = await catalogService.CheckCatalogStockAvailabilityAsync(stockItems, ct);
        if (stockCheck.IsFailure)
            return new { pedidoCriado = false, erro = stockCheck.Error.Message };

        var actor = User.CreateEstablishmentUser(
            ctx.Tenant.Id,
            "Vendedor WhatsApp IA",
            $"whatsapp-agent@{ctx.Tenant.Slug}.local",
            "PitakoAgentActor!2026",
            EstablishmentRole.Manager).Value;

        var idempotencyKey = $"wa-{ctx.Tenant.Id:N}-{ctx.PhoneDigits}-{cart.Id:N}-{cart.Items.Sum(i => i.Quantity)}-{decimal.Round(cart.ItemsSubtotal.Amount, 2)}";

        var needsPrecomputedKmFallback = !isPickup &&
            ctx.DeliveryPolicy?.CalculationMode is FreightCalculationMode.FixedPlusPerKm or FreightCalculationMode.DistanceTiered;

        var checkoutRes = await orderService.CheckoutCartAsync(
            actor,
            new CheckoutCartRequest(
                CartSessionKey: ctx.CartSessionKey,
                Channel: OrderChannel.WhatsApp,
                FulfillmentMode: isPickup ? FulfillmentMode.CounterPickup : FulfillmentMode.Delivery,
                CustomerName: customerName.Trim(),
                CustomerPhone: ctx.PhoneDigits,
                StoreUnitId: null,
                DeliveryAddressSummary: isPickup ? "Retirada no Balcão" : address!.Trim(),
                Neighborhood: neighborhood,
                ZipCode: zip.Length == 8 ? zip : null,
                PrecomputedDistanceKm: needsPrecomputedKmFallback ? 0m : null,
                IdempotencyKey: idempotencyKey,
                PaymentMethod: paymentMethod.Trim(),
                LgpdConsentAccepted: true,
                AllowFallbackZeroFreightIfNoPolicy: true,
                IsTestOrder: false),
            ct);

        if (checkoutRes.IsFailure)
            return new { pedidoCriado = false, erro = checkoutRes.Error.Message };

        var order = checkoutRes.Value;
        ctx.CreatedOrderNumber = order.OrderNumber;
        ctx.CreatedOrderTotal = order.TotalAmount.Amount;
        ctx.CreatedOrderDeliveryFee = order.NetDeliveryFee.Amount;
        ctx.CreatedOrderDiscount = order.ItemsDiscount.Amount + order.DeliveryDiscount.Amount;
        ctx.State.AwaitingOrderConfirmation = false;
        ctx.State.PendingVariationProductId = null;
        ctx.State.PendingFulfillmentMode = null;
        ctx.State.PendingAddress = null;
        ctx.State.PendingNeighborhood = null;
        ctx.State.PendingZipCode = null;
        ctx.State.PendingPaymentMethod = null;
        ctx.State.PendingChangeForAmount = null;
        ctx.State.LastOrderNumber = order.OrderNumber;
        ctx.State.LastOrderCreatedAtUtc = ctx.UtcNow;
        ctx.State.HasPriorCompletedSession = true;

        await catalogService.ValidateAndDecrementCatalogStockAsync(stockItems, ct);
        await cartService.ClearCartAsync(ctx.CartSessionKey, ct);

        var isPix = paymentMethod.Contains("pix", StringComparison.OrdinalIgnoreCase);
        var pixCode = isPix ? PitakoPixPayloadGenerator.BuildBrCode(ctx.Tenant, order.OrderNumber, order.TotalAmount.Amount, ctx.PixKey) : null;

        return new
        {
            pedidoCriado = true,
            numeroPedido = order.OrderNumber,
            status = TranslateOrderStatus(order.Status),
            total = order.TotalAmount.Amount,
            taxaEntrega = order.NetDeliveryFee.Amount,
            formaPagamento = order.PaymentMethod,
            pagamentoConfirmado = order.IsPaymentConfirmed,
            chavePix = isPix ? (!string.IsNullOrWhiteSpace(ctx.PixKey) ? ctx.PixKey : ctx.Tenant.Cnpj.Formatted) : null,
            pixCopiaECola = pixCode,
            linkAcompanhamento = $"{ctx.MenuUrl}?pedido={Uri.EscapeDataString(order.OrderNumber)}"
        };
    }

    private async Task<object> ToolGetOrderStatusAsync(TurnContext ctx, JsonElement args, CancellationToken ct)
    {
        var orderNum = GetStr(args, "numero_pedido");
        Order? order = null;

        if (!string.IsNullOrWhiteSpace(orderNum))
        {
            var found = await orderRepo.FindByOrderNumberAsync(orderNum.Trim(), ct);
            var hasVerifiedPhone = !string.IsNullOrWhiteSpace(ctx.PhoneDigits) &&
                                   !string.Equals(ctx.PhoneDigits, "anon", StringComparison.OrdinalIgnoreCase);
            if (found is not null &&
                hasVerifiedPhone &&
                NormalizeDigits(found.CustomerPhone).EndsWith(ctx.PhoneDigits.Length >= 8 ? ctx.PhoneDigits[^8..] : ctx.PhoneDigits, StringComparison.Ordinal))
            {
                order = found;
            }
        }
        else
        {
            order = ctx.CustomerOrders.FirstOrDefault();
        }

        if (order is null)
            return new { encontrado = false, mensagem = "Não encontrei pedido recente vinculado ao seu número." };

        return new
        {
            encontrado = true,
            numeroPedido = order.OrderNumber,
            status = TranslateOrderStatus(order.Status),
            total = order.TotalAmount.Amount,
            formaPagamento = order.PaymentMethod,
            pagamentoConfirmado = order.IsPaymentConfirmed,
            itens = order.Items.Select(i => $"{i.Quantity}x {i.ItemTitle}"),
            linkAcompanhamento = $"{ctx.MenuUrl}?pedido={Uri.EscapeDataString(order.OrderNumber)}"
        };
    }

    private object ToolRequestHumanHandoff(TurnContext ctx, JsonElement args)
    {
        var reason = GetStr(args, "motivo") ?? "Solicitado pelo cliente no WhatsApp";
        ctx.RequestedHumanHandoff = true;
        ctx.HandoffReason = reason;
        return new
        {
            transferido = true,
            motivo = reason,
            instrucao = "Avise o cliente que a equipe humana da loja foi chamada e que ele pode digitar VOLTAR ou SAIR a qualquer momento para retornar ao autoatendimento."
        };
    }

    // ==================== MENU VISUAL INTERATIVO (PNG + OPÇÕES 1..6 E 0) ====================

    private async Task<string?> TryHandleDeterministicMenuRoutingAsync(TurnContext ctx, bool hasEffectiveAi, CancellationToken ct)
    {
        var msg = ctx.Request.MessageText.Trim();
        var norm = PitakoBotTrainingHelper.NormalizeSearchText(msg);
        var words = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var greeting = PitakoBotTrainingHelper.GetBrazilGreeting(ctx.UtcNow);
        var menuLink = $"{ctx.MenuUrl}?origem=whatsapp";

        // 0. Voltar ao Menu Principal ("0", "menu", "opcoes", "voltar", "inicio")
        var wantsMainMenu = norm is "0" or "opcao 0" or "numero 0" or "menu" or "opcoes"
            or "voltar" or "voltar ao menu" or "voltar pro menu" or "inicio"
            or "menu principal" or "voltar pro bot" or "voltar ao bot";
        if (wantsMainMenu)
        {
            ctx.State.PendingVariationProductId = null;
            ctx.State.AwaitingOrderConfirmation = false;
            ctx.State.ViewedMenuInSession = true;
            ctx.State.MenuViewedAtUtc ??= ctx.UtcNow;
            await DispatchMenuCardPngAsync(ctx, ct);
            var customG = (ctx.Training.WelcomeGreeting ?? string.Empty).Trim();
            var intro = !string.IsNullOrWhiteSpace(customG)
                ? $"{greeting}! Aqui é o {ctx.AttendantName}. Você retornou para o atendimento automático da *{ctx.Tenant.TradeName}*! {customG}"
                : $"{greeting}! Aqui é o {ctx.AttendantName}. Você retornou para o atendimento automático da *{ctx.Tenant.TradeName}*.";
            return $"{intro}\n\n📲 *Cardápio Digital:* {menuLink}\n\nEscolha uma opção de *1 a 6* no cartão acima ou me diga o que deseja pedir! _(Digite *0* a qualquer momento para voltar ao menu.)_";
        }

        // Mantém seleção numérica de variação/tamanho de produto quando já está em fluxo guiado
        if (ctx.State.PendingVariationProductId.HasValue && int.TryParse(norm, out _))
            return null;

        // Saudação pura ("oi", "olá", "bom dia", "boa tarde", "boa noite"):
        // Quando a IA estiver ativa, NÃO intercepta — deixa o agente conversacional responder naturalmente como {nome_atendente} da {nome_loja}!
        var greetingTokens = new HashSet<string>(["oi", "ola", "bom", "boa", "eai", "tudo", "opa", "salve", "hello"], StringComparer.Ordinal);
        var fillerTokens = new HashSet<string>(["dia", "tarde", "noite", "bem", "td", "blz", "joia"], StringComparer.Ordinal);
        var isPureGreeting = words.Length is > 0 and <= 4
            && words.Any(greetingTokens.Contains)
            && words.All(w => greetingTokens.Contains(w) || fillerTokens.Contains(w));
        if (isPureGreeting && !hasEffectiveAi)
        {
            await DispatchMenuCardPngAsync(ctx, ct);
            var returningWelcome = ctx.IsKnownReturningCustomer && !ctx.State.ReturningCustomerWelcomed
                ? " Que bom ter você de volta!"
                : string.Empty;
            ctx.State.ReturningCustomerWelcomed = ctx.IsKnownReturningCustomer || ctx.State.ReturningCustomerWelcomed;
            var customG = (ctx.Training.WelcomeGreeting ?? string.Empty).Trim();
            var intro = !string.IsNullOrWhiteSpace(customG)
                ? $"{greeting}! Sou o {ctx.AttendantName}, da *{ctx.Tenant.TradeName}*.{returningWelcome} {customG}"
                : $"{greeting}! Tudo bem? Sou o {ctx.AttendantName}, da *{ctx.Tenant.TradeName}*.{returningWelcome}";
            return $"{intro}\n\n📲 *Cardápio Digital:* {menuLink}\n\nEscolha uma opção de *1 a 6* no cartão acima ou me diga como posso te ajudar hoje! _(Digite *0* a qualquer momento para voltar ao menu.)_";
        }

        var optionNum = norm switch
        {
            "1" or "opcao 1" or "numero 1" or "fazer pedido" or "cardapio digital" => 1,
            "2" or "opcao 2" or "numero 2" or "combos e promocoes" or "combos e promocoes da semana" or "promocoes da semana" => 2,
            "3" or "opcao 3" or "numero 3" or "rastrear pedido" or "rastrear meu pedido" => 3,
            "4" or "opcao 4" or "numero 4" or "horario endereco e pagamentos" or "horario endereco e pix" => 4,
            "5" or "opcao 5" or "numero 5" or "falar com atendente" or "ouvidoria" or "falar com atendente ouvidoria" => 5,
            "6" or "opcao 6" or "numero 6" or "encerrar" or "encerrar atendimento" => 6,
            _ => 0
        };

        return optionNum switch
        {
            1 => BuildOption1MenuReply(ctx, menuLink),
            2 => BuildOption2CombosAndPromosReply(ctx, menuLink),
            3 => await BuildOption3TrackOrderReplyAsync(ctx, menuLink, ct),
            4 => BuildOption4HoursAddressPaymentsReply(ctx, menuLink),
            5 => BuildOption5HumanHandoffReply(ctx),
            6 => BuildOption6CloseSessionReply(ctx, menuLink),
            _ => null
        };
    }

    private async Task DispatchMenuCardPngAsync(TurnContext ctx, CancellationToken ct)
    {
        var cardRelativeUrl = $"/api/v1/public/store/{ctx.Tenant.Slug}/whatsapp-menu-card.png";
        if (!ctx.SentImageUrls.Contains(cardRelativeUrl, StringComparer.OrdinalIgnoreCase))
            ctx.SentImageUrls.Add(cardRelativeUrl);

        if (!ctx.Request.SendMediaViaBridge ||
            string.IsNullOrWhiteSpace(ctx.Request.BridgeUrl) ||
            string.IsNullOrWhiteSpace(ctx.Request.BridgeApiKey) ||
            string.IsNullOrWhiteSpace(ctx.Request.BridgeInstanceName))
        {
            return;
        }

        try
        {
            var pngBytes = await PitakoWhatsAppMenuCardRenderer.RenderStoreMenuCardPngAsync(
                ctx.Tenant,
                ctx.Branding,
                settingRepo,
                ct);
            var base64Png = Convert.ToBase64String(pngBytes);
            await PitakoWhatsAppMediaAndSecurityHelper.SendEvolutionMediaAsync(
                ctx.Request.BridgeUrl,
                ctx.Request.BridgeApiKey,
                ctx.Request.BridgeInstanceName,
                ctx.Request.ReplyTargetJid,
                base64Png,
                "image/png",
                $"menu-{ctx.Tenant.Slug}.png",
                $"✨ *{ctx.Tenant.TradeName}* — Escolha uma opção (1 a 6) ou digite *0* para voltar ao menu.",
                ct);
        }
        catch
        {
            // Não bloqueia resposta em texto caso a mídia falhe na bridge
        }
    }

    private string BuildOption1MenuReply(TurnContext ctx, string menuLink)
    {
        ctx.State.ViewedMenuInSession = true;
        ctx.State.MenuViewedAtUtc ??= ctx.UtcNow;

        var topProducts = ctx.Products
            .OrderByDescending(p => p.IsFeatured)
            .ThenByDescending(p => ctx.SalesCounts.TryGetValue(p.Id, out var c) ? c : 0)
            .ThenBy(p => p.DisplayOrder)
            .Take(6)
            .Select(FormatProductLine)
            .ToList();

        var catLine = ctx.Categories.Count > 0
            ? $"\n• *Categorias:* {string.Join(", ", ctx.Categories.Take(8).Select(c => c.Name))}"
            : string.Empty;
        var itemsBlock = topProducts.Count > 0
            ? $"\n\n✨ *Destaques de hoje:*\n{string.Join("\n", topProducts)}"
            : string.Empty;

        return $"🛒 *1 · Fazer Pedido / Cardápio Digital — {ctx.Tenant.TradeName}*{catLine}{itemsBlock}\n\n📲 *Acesse com fotos e monte seu carrinho:* {menuLink}\n\nFicou com alguma dúvida ou gostaria de pedir algum item por aqui? _(Digite *0* para voltar ao menu.)_";
    }

    private string BuildOption2CombosAndPromosReply(TurnContext ctx, string menuLink)
    {
        var lines = new List<string>();
        foreach (var c in ctx.Combos.Take(5))
            lines.Add($"• *Combo {c.Name}* — *R$ {c.ComboPrice.Amount.ToString("0.00", PtBr)}*");

        foreach (var p in ctx.Products.Where(p => p.PromotionalPrice is not null || (p.TagsCsv ?? string.Empty).Contains("promo", StringComparison.OrdinalIgnoreCase)).Take(5))
            lines.Add(FormatProductLine(p));

        var promoRules = ctx.Promotions
            .Take(3)
            .Select(pr => $"🏷️ *{pr.Name}* ({(pr.DiscountType == PromotionDiscountType.Percentage ? $"{pr.DiscountValue:0.##}% OFF" : $"R$ {pr.DiscountValue.ToString("0.00", PtBr)} OFF")})")
            .ToList();

        var couponPart = ctx.Coupons.Count > 0
            ? $"\n🎟️ *Cupons ativos:* {string.Join(", ", ctx.Coupons.Take(4).Select(c => $"`{c.Code}`"))}"
            : string.Empty;

        if (lines.Count == 0 && promoRules.Count == 0)
        {
            var featured = ctx.Products
                .OrderByDescending(p => p.IsFeatured)
                .ThenBy(p => p.PromotionalPrice?.Amount ?? p.BasePrice.Amount)
                .Take(4)
                .Select(FormatProductLine)
                .ToList();
            var fallbackItems = featured.Count > 0
                ? $"\n\nConfira nossas melhores opções de hoje:\n{string.Join("\n", featured)}"
                : string.Empty;
            return $"🏷️ *2 · Combos & Promoções — {ctx.Tenant.TradeName}*{couponPart}{fallbackItems}\n\n📲 Veja tudo atualizado no cardápio: {menuLink}\n\n_(Digite *0* para voltar ao menu.)_";
        }

        var ruleBlock = promoRules.Count > 0 ? $"\n{string.Join("\n", promoRules)}" : string.Empty;
        var itemsText = lines.Count > 0 ? $"\n\n{string.Join("\n", lines)}" : string.Empty;
        return $"🏷️ *2 · Combos & Promoções da Semana — {ctx.Tenant.TradeName}*{ruleBlock}{itemsText}{couponPart}\n\n📲 Peça agora pelo link {menuLink} ou me diga qual item deseja! _(Digite *0* para voltar ao menu.)_";
    }

    private async Task<string> BuildOption3TrackOrderReplyAsync(TurnContext ctx, string menuLink, CancellationToken ct)
    {
        var stObj = await ToolGetOrderStatusAsync(ctx, JsonSerializer.SerializeToElement(new { }), ct);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(stObj, JsonOpts));
        if (doc.RootElement.TryGetProperty("encontrado", out var found) && found.ValueKind == JsonValueKind.True)
        {
            var num = doc.RootElement.TryGetProperty("numeroPedido", out var np) ? np.GetString() : "#";
            var status = doc.RootElement.TryGetProperty("status", out var sp) ? sp.GetString() : "Em andamento";
            var tot = doc.RootElement.TryGetProperty("total", out var tp) && tp.TryGetDecimal(out var td) ? td : 0m;
            var payOk = doc.RootElement.TryGetProperty("pagamentoConfirmado", out var pp) && pp.ValueKind == JsonValueKind.True;
            var track = doc.RootElement.TryGetProperty("linkAcompanhamento", out var lp) ? lp.GetString() : menuLink;
            return $"📦 *3 · Rastreio do Pedido {num} — {ctx.Tenant.TradeName}*\n• *Status:* {status}\n• *Total:* R$ {tot.ToString("0.00", PtBr)}\n• *Pagamento:* {(payOk ? "Confirmado ✅" : "Aguardando confirmação / na entrega")}\n\n📲 *Acompanhe ao vivo:* {track}\n\n_(Digite *0* para voltar ao menu.)_";
        }

        return $"📦 *3 · Rastrear meu Pedido — {ctx.Tenant.TradeName}*\nNão encontrei pedido recente vinculado a este número no momento.\n\nSe tiver o código (ex: *#0001*), me envie aqui que eu consulto na hora, ou acesse: {menuLink}\n\n_(Digite *0* para voltar ao menu.)_";
    }

    private string BuildOption4HoursAddressPaymentsReply(TurnContext ctx, string menuLink)
    {
        var nowSp = TimeZoneInfo.ConvertTime(ctx.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "E. South America Standard Time" : "America/Sao_Paulo"));
        var dayIdx = (int)nowSp.DayOfWeek;
        var todaySched = ctx.OperatingSchedule.FirstOrDefault(s => s.DayOfWeek == dayIdx);
        var todayHours = todaySched is not null
            ? (todaySched.IsOpen ? $"{todaySched.OpenTime} às {todaySched.CloseTime}" : "Fechado hoje")
            : "Consulte na loja";

        var addr = !string.IsNullOrWhiteSpace(ctx.Tenant.Address)
            ? ctx.Tenant.Address.Trim()
            : "Atendimento online / retirada combinada pelo WhatsApp";

        var deliverySummary = ctx.DeliveryPolicy is not null
            ? $"Taxa base R$ {ctx.DeliveryPolicy.BaseFee.Amount.ToString("0.00", PtBr)} (raio até {ctx.DeliveryPolicy.MaxRadiusKm} km, prazo ~{ctx.DeliveryPolicy.BaseEstimatedMinutes} min)" +
              (ctx.DeliveryPolicy.FreeShippingThreshold is not null ? $" — *Frete grátis acima de R$ {ctx.DeliveryPolicy.FreeShippingThreshold.Amount.ToString("0.00", PtBr)}*" : string.Empty)
            : "Entrega e retirada no balcão disponíveis";

        var pixLine = !string.IsNullOrWhiteSpace(ctx.PixKey)
            ? $"Chave PIX da loja: `{ctx.PixKey}` (também com PIX automático ao fechar no link)"
            : "PIX automático na tela ao fechar no cardápio";

        return $"🕒 *4 · Horário, Endereço & Pagamentos — {ctx.Tenant.TradeName}*\n" +
               $"• *Status agora:* {(ctx.IsOpenNow ? "Aberta agora ✅" : $"Fechada no momento ({ctx.StatusDetail})")}\n" +
               $"• *Horário de hoje:* {todayHours}\n" +
               $"• *Endereço:* {addr}\n" +
               $"• *Entrega:* {deliverySummary}\n" +
               $"• *Pagamentos:* PIX, Cartão (Crédito/Débito) e Dinheiro\n" +
               $"• *PIX:* {pixLine}\n\n📲 *Cardápio Digital:* {menuLink}\n\n_(Digite *0* para voltar ao menu.)_";
    }

    private string BuildOption5HumanHandoffReply(TurnContext ctx)
    {
        ctx.State.PendingVariationProductId = null;
        ctx.State.AwaitingOrderConfirmation = false;
        ToolRequestHumanHandoff(ctx, JsonSerializer.SerializeToElement(new { motivo = "Opção 5 — Falar com Gerente / Atendente" }));
        return $"💬 Vou transferir você para o nosso gerente / equipe da *{ctx.Tenant.TradeName}*. Em instantes alguém continua por aqui com você!\n\n_(Se preferir sair da fila e voltar ao menu automático, digite *0* ou *VOLTAR*.)_";
    }

    private string BuildOption6CloseSessionReply(TurnContext ctx, string menuLink)
    {
        ctx.State.PendingVariationProductId = null;
        ctx.State.AwaitingOrderConfirmation = false;
        ctx.State.HasPriorCompletedSession = true;
        ctx.RequestedSessionClose = true;
        return $"👋 *Atendimento encerrado!*\nObrigado pelo contato com a *{ctx.Tenant.TradeName}*! Se precisar de mais alguma coisa, é só me chamar novamente ou acessar:\n📲 {menuLink}";
    }

    // ==================== MOTOR LOCAL DETERMINÍSTICO (FALLBACK SEM CHAVE / INDIPONÍVEL) ====================

    private async Task<string> RunLocalSalesFallbackAsync(TurnContext ctx, CancellationToken ct)
    {
        var msg = ctx.Request.MessageText.Trim();
        var norm = PitakoBotTrainingHelper.NormalizeSearchText(msg);
        var words = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var greeting = PitakoBotTrainingHelper.GetBrazilGreeting(ctx.UtcNow);
        var isReturningTurn = ctx.State.GreetedInSession || ctx.Request.RecentHistoryLines.Count > 0;
        var returningBanner = ctx.IsKnownReturningCustomer && !ctx.State.ReturningCustomerWelcomed
            ? " Que bom ter você de volta!"
            : string.Empty;
        var lead = isReturningTurn ? string.Empty : $"{greeting}! Sou o {ctx.AttendantName}, da *{ctx.Tenant.TradeName}*.{returningBanner} ";
        var link = $"{ctx.MenuUrl}?origem=whatsapp";
        var (todayWindow, weeklySchedule, nextOpen) = BuildScheduleSummary(ctx);

        // 0. Saudação pura natural (sem despejar menu 1..6 ou cardápio)
        var greetingTokens = new HashSet<string>(["oi", "ola", "bom", "boa", "eai", "tudo", "opa", "salve", "hello"], StringComparer.Ordinal);
        var fillerTokens = new HashSet<string>(["dia", "tarde", "noite", "bem", "td", "blz", "joia"], StringComparer.Ordinal);
        var isPureGreeting = words.Length is > 0 and <= 5
            && words.Any(greetingTokens.Contains)
            && words.All(w => greetingTokens.Contains(w) || fillerTokens.Contains(w));
        if (isPureGreeting)
        {
            if (ctx.IsKnownReturningCustomer)
                ctx.State.ReturningCustomerWelcomed = true;
            ctx.State.GreetedInSession = true;
            return $"{greeting}! Tudo bem? Sou o {ctx.AttendantName}, da *{ctx.Tenant.TradeName}*.{returningBanner} Como posso te ajudar hoje?";
        }

        // 0a. Encerramento amigável solicitado pelo cliente
        if (norm is "nao, obrigado" or "nao obrigado" or "so isso" or "obrigado" or "valeu" or "ate mais" or "tchau" &&
            !ctx.State.AwaitingOrderConfirmation && (ctx.Cart is null || ctx.Cart.Items.Count == 0))
        {
            ctx.State.HasPriorCompletedSession = true;
            ctx.RequestedSessionClose = true;
            return $"Por nada! Foi um prazer falar com você na *{ctx.Tenant.TradeName}*. Se precisar de mais alguma coisa, é só chamar por aqui! 😊";
        }

        // 0. Confirmação explícita quando há resumo aguardando confirmação
        if (ctx.State.AwaitingOrderConfirmation && IsPositiveConfirmation(norm))
        {
            var confirmJson = JsonSerializer.SerializeToElement(new { confirmacao_explicita_cliente = true });
            var resObj = await ToolConfirmOrderAsync(ctx, confirmJson, ct);
            using var resDoc = JsonDocument.Parse(JsonSerializer.Serialize(resObj, JsonOpts));
            if (resDoc.RootElement.TryGetProperty("pedidoCriado", out var okEl) && okEl.ValueKind == JsonValueKind.True)
            {
                var num = resDoc.RootElement.TryGetProperty("numeroPedido", out var np) ? np.GetString() : "#";
                var tot = resDoc.RootElement.TryGetProperty("total", out var tp) && tp.TryGetDecimal(out var td) ? td : 0m;
                var pixKey = resDoc.RootElement.TryGetProperty("chavePix", out var pk) ? pk.GetString() : null;
                var pixCode = resDoc.RootElement.TryGetProperty("pixCopiaECola", out var pc) ? pc.GetString() : null;
                var track = resDoc.RootElement.TryGetProperty("linkAcompanhamento", out var lp) ? lp.GetString() : link;

                var pixSection = !string.IsNullOrWhiteSpace(pixCode)
                    ? $"\n\n💠 *Dados para pagamento PIX (aguardando pagamento):*\n• Chave PIX: `{pixKey}`\n• PIX Copia e Cola:\n`{pixCode}`\n_(Assim que pagar, pode enviar o comprovante por aqui para nossa equipe conferir!)_"
                    : string.Empty;

                return $"Pedido confirmado e registrado com sucesso! 🎉 Já enviei para o preparo na cozinha.\n• *Número:* {num}\n• *Total:* R$ {tot.ToString("0.00", PtBr)}\n• *Status:* Recebido na cozinha/balcão{pixSection}\n\n📲 Acompanhe seu pedido em tempo real: {track}";
            }

            var err = resDoc.RootElement.TryGetProperty("erro", out var errEl) ? errEl.GetString() : "Faltam alguns dados para fechar.";
            return $"{lead}{err}";
        }

        // 0b. Cliente respondendo qual variação/tamanho deseja de um produto pendente
        if (ctx.State.PendingVariationProductId.HasValue)
        {
            var pendingProd = ctx.Products.FirstOrDefault(p => p.Id == ctx.State.PendingVariationProductId.Value);
            var activeVars = pendingProd?.Variations.Where(v => v.IsActive).OrderBy(v => v.DisplayOrder).ToList() ?? [];
            if (pendingProd is not null && activeVars.Count > 0)
            {
                var chosen = activeVars.FirstOrDefault(v => norm.Contains(PitakoBotTrainingHelper.NormalizeSearchText(v.Name), StringComparison.Ordinal));
                if (chosen is null && int.TryParse(norm, out var varIdx) && varIdx >= 1 && varIdx <= activeVars.Count)
                    chosen = activeVars[varIdx - 1];

                if (chosen is not null)
                {
                    ctx.State.PendingVariationProductId = null;
                    var varAdd = await ToolAddToCartAsync(ctx, JsonSerializer.SerializeToElement(new
                    {
                        produto_id_ou_nome = pendingProd.Id.ToString(),
                        quantidade = 1,
                        variacao_nome_ou_id = chosen.Id.ToString()
                    }), ct);
                    using var vDoc = JsonDocument.Parse(JsonSerializer.Serialize(varAdd, JsonOpts));
                    if (vDoc.RootElement.TryGetProperty("adicionado", out var adOk) && adOk.GetBoolean())
                    {
                        return $"Adicionei *1x {pendingProd.Name} ({chosen.Name})* ao seu carrinho! 🛒\n\n{FormatCartText(ctx.Cart)}\n\nQuer mais alguma coisa ou já podemos fechar? (Pode mandar endereço e pagamento ou dizer *fechar pedido*!)";
                    }
                }
            }
        }

        // 1. Foto de produto solicitada
        if (norm.Contains("foto", StringComparison.Ordinal) || norm.Contains("imagem", StringComparison.Ordinal))
        {
            var matched = FindBestMatchingProduct(ctx.Products, msg);
            if (matched is not null)
            {
                var photoRes = await ToolSendProductPhotoAsync(ctx, JsonSerializer.SerializeToElement(new { produto_id = matched.Id }), ct);
                using var doc = JsonDocument.Parse(JsonSerializer.Serialize(photoRes, JsonOpts));
                if (doc.RootElement.TryGetProperty("enviada", out var sentEl) && sentEl.GetBoolean())
                {
                    var p = matched.PromotionalPrice?.Amount ?? matched.BasePrice.Amount;
                    return $"Acabei de te enviar a foto do *{matched.Name}* (R$ {p.ToString("0.00", PtBr)})! 😋{(string.IsNullOrWhiteSpace(matched.Description) ? "" : $"\n{matched.Description}")}\n\nQuer que eu coloque no seu carrinho ou quer ver outro item?";
                }
                var pNoImg = matched.PromotionalPrice?.Amount ?? matched.BasePrice.Amount;
                return $"O item *{matched.Name}* (R$ {pNoImg.ToString("0.00", PtBr)}) está disponível, mas ainda não tem foto real cadastrada no momento. Você pode ver todos os detalhes em {link}!";
            }
        }

        // 2. Link direto da loja virtual
        if ((norm.Contains("link", StringComparison.Ordinal) || norm.Contains("site", StringComparison.Ordinal) || norm.Contains("loja virtual", StringComparison.Ordinal)) && !norm.Contains("pedi", StringComparison.Ordinal))
        {
            return $"{lead}Aqui está o link oficial da *{ctx.Tenant.TradeName}* para pedir com fotos e carrinho online:\n📲 {link}\n\nSe preferir montar seu pedido por aqui mesmo comigo, é só me dizer o que deseja! 😊";
        }

        // 3. Cliente nervoso / alterado ou consulta de pedido / demora ("cadê", "demora", "atrasado", "errado", "absurdo")
        var soundsUpset = norm.Contains("revolt", StringComparison.Ordinal) || norm.Contains("absurd", StringComparison.Ordinal)
            || norm.Contains("atras", StringComparison.Ordinal) || norm.Contains("faltou", StringComparison.Ordinal)
            || norm.Contains("errado", StringComparison.Ordinal) || norm.Contains("pessimo", StringComparison.Ordinal)
            || norm.Contains("vergonha", StringComparison.Ordinal) || norm.Contains("demorando", StringComparison.Ordinal);

        if (soundsUpset || norm.Contains("status", StringComparison.Ordinal) || norm.Contains("meu pedido", StringComparison.Ordinal)
            || norm.Contains("cade", StringComparison.Ordinal) || Regex.IsMatch(msg, @"#\d{3,6}"))
        {
            var m = Regex.Match(msg, @"#?(\d{3,6})");
            var args = m.Success ? JsonSerializer.SerializeToElement(new { numero_pedido = "#" + m.Groups[1].Value }) : JsonSerializer.SerializeToElement(new { });
            var stObj = await ToolGetOrderStatusAsync(ctx, args, ct);
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(stObj, JsonOpts));
            var calmPrefix = soundsUpset
                ? "Fica tranquilo(a), só um minutinho por favor que já verifiquei aqui para te ajudar. "
                : "Só um minutinho, por favor, vou ver aqui para você! ";
            if (doc.RootElement.TryGetProperty("encontrado", out var found) && found.ValueKind == JsonValueKind.True)
            {
                var num = doc.RootElement.TryGetProperty("numeroPedido", out var np) ? np.GetString() : "#";
                var status = doc.RootElement.TryGetProperty("status", out var sp) ? sp.GetString() : "Em andamento";
                var tot = doc.RootElement.TryGetProperty("total", out var tp) && tp.TryGetDecimal(out var td) ? td : 0m;
                var payOk = doc.RootElement.TryGetProperty("pagamentoConfirmado", out var pp) && pp.ValueKind == JsonValueKind.True;
                var track = doc.RootElement.TryGetProperty("linkAcompanhamento", out var lp) ? lp.GetString() : link;
                return $"{lead}{calmPrefix}\nSeu pedido *{num}* está com status: *{status}*\n• Total: R$ {tot.ToString("0.00", PtBr)}\n• Pagamento: {(payOk ? "Confirmado ✅" : "Aguardando confirmação / na entrega")}\n📲 Acompanhe: {track}\n\nSe preferir falar diretamente com nosso gerente para resolver mais rápido, basta pedir!";
            }
            if (soundsUpset)
            {
                return $"{lead}Fica tranquilo(a)! Só um minutinho, não encontrei um pedido recente vinculado a este número. Me informe o número do pedido (ex: #0001) ou me diga o que aconteceu para eu te ajudar — e se preferir, posso transferir para o nosso gerente agora mesmo.";
            }
            return $"{lead}Só um minutinho, consultei aqui e não encontrei pedido recente para este número na {ctx.Tenant.TradeName}. Se tiver o código do pedido (ex: #0001), me envie que eu confiro na hora!";
        }

        // 3b. Pergunta de localização / onde fica ou horário de funcionamento
        if (norm.Contains("onde fica", StringComparison.Ordinal) || norm.Contains("endereco da loja", StringComparison.Ordinal)
            || norm.Contains("qual o endereco", StringComparison.Ordinal) || norm.Contains("localizacao", StringComparison.Ordinal))
        {
            var addr = !string.IsNullOrWhiteSpace(ctx.Tenant.Address)
                ? ctx.Tenant.Address.Trim()
                : "atendimento online / delivery na região";
            return $"{lead}Só um minutinho, por favor, vou ver aqui! A *{ctx.Tenant.TradeName}* fica em *{addr}*.\n• Hoje funcionamos: *{todayWindow}*.\nPosso te ajudar com mais alguma dúvida ou enviar nosso cardápio?";
        }

        if (norm.Contains("horario", StringComparison.Ordinal) || norm.Contains("que horas abre", StringComparison.Ordinal)
            || norm.Contains("que horas fecha", StringComparison.Ordinal) || norm.Contains("esta aberto", StringComparison.Ordinal)
            || norm.Contains("ta aberto", StringComparison.Ordinal) || norm.Contains("funcionamento", StringComparison.Ordinal))
        {
            return $"{lead}Nosso horário de funcionamento na *{ctx.Tenant.TradeName}*:\n• *Hoje:* {todayWindow} ({(ctx.IsOpenNow ? "estamos abertos agora ✅" : "fechados no momento")})\n{weeklySchedule}\n\nComo posso te ajudar agora?";
        }

        // 3c. Pedido explícito de cardápio -> envio leve com respiro
        if (norm.Contains("cardapio", StringComparison.Ordinal) || norm.Contains("ver o menu", StringComparison.Ordinal) || norm == "menu")
        {
            ctx.State.ViewedMenuInSession = true;
            ctx.State.MenuViewedAtUtc ??= ctx.UtcNow;
            var catLine = ctx.Categories.Count > 0
                ? $"\n• *Categorias:* {string.Join(", ", ctx.Categories.Take(8).Select(c => c.Name))}"
                : string.Empty;
            var showcase = ctx.Products
                .OrderByDescending(p => ctx.SalesCounts.TryGetValue(p.Id, out var sc) ? sc : 0)
                .ThenBy(p => p.DisplayOrder)
                .ThenByDescending(p => p.IsFeatured)
                .ThenBy(p => p.Name)
                .Take(8)
                .Select(FormatProductLine)
                .ToList();
            var itemsBlock = showcase.Count > 0 ? $"\n\n{string.Join("\n", showcase)}" : string.Empty;
            var closedTip = !ctx.IsOpenNow && !ctx.State.ClosedNoticeSent
                ? $"\n\n_(Obs.: no momento ainda estamos fechados — hoje funcionamos {todayWindow}, mas já pode conferir tudo!)_"
                : string.Empty;
            return $"{lead}Legal, vou te mandar o cardápio da *{ctx.Tenant.TradeName}*!{catLine}{itemsBlock}\n\n📲 *Cardápio completo:* {link}{closedTip}\n\nFicou com alguma dúvida ou quer montar seu pedido por aqui?";
        }

        // 4. Pagamento / PIX (pergunta informativa explícita; durante fechamento vai direto pro resumo)
        var mentionsPaymentTopic = norm.Contains("pix", StringComparison.Ordinal)
            || norm.Contains("pagamento", StringComparison.Ordinal)
            || norm.Contains("pagar", StringComparison.Ordinal)
            || norm.Contains("pago", StringComparison.Ordinal);
        var isExplicitPaymentQuestion = mentionsPaymentTopic
            && (norm.Contains("qual", StringComparison.Ordinal) || norm.Contains("quais", StringComparison.Ordinal) || norm.Contains("chave", StringComparison.Ordinal) || norm.Contains("como pago", StringComparison.Ordinal) || norm.Contains("formas de pagamento", StringComparison.Ordinal) || norm.Contains("forma de pagamento", StringComparison.Ordinal))
            && !norm.Contains("fechar", StringComparison.Ordinal) && !norm.Contains("finalizar", StringComparison.Ordinal) && !norm.Contains("concluir", StringComparison.Ordinal)
            && !norm.Contains("pagando", StringComparison.Ordinal) && !norm.Contains("rua ", StringComparison.Ordinal) && !norm.Contains("entrega", StringComparison.Ordinal) && !norm.Contains("retirada", StringComparison.Ordinal);

        if ((isExplicitPaymentQuestion || ((norm == "pix" || norm.Contains("chave pix", StringComparison.Ordinal)) && (ctx.Cart is null || ctx.Cart.Items.Count == 0)))
            && !norm.Contains("cardapio", StringComparison.Ordinal) && !norm.Contains("quero ", StringComparison.Ordinal))
        {
            if (norm.Contains("pix", StringComparison.Ordinal))
                ctx.State.PendingPaymentMethod = "PIX";
            var pixInfo = ToolGetPaymentAndPix(ctx);
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(pixInfo, JsonOpts));
            var key = doc.RootElement.TryGetProperty("chavePix", out var kp) ? kp.GetString() : "Consulte no atendimento";
            var brCode = doc.RootElement.TryGetProperty("codigoPixCopiaEColaAtual", out var br) && br.ValueKind == JsonValueKind.String ? br.GetString() : null;
            var pixLine = !string.IsNullOrWhiteSpace(brCode) ? $"\n• PIX Copia e Cola do carrinho:\n`{brCode}`" : string.Empty;
            return $"{lead}Na *{ctx.Tenant.TradeName}* aceitamos *PIX, Cartão (Crédito/Débito) e Dinheiro* (com troco se precisar).\n• Chave PIX da loja: `{key}`{pixLine}\n\n_(Obs.: pagamentos via PIX passam por conferência da loja após o envio do comprovante.)_\n\nQuer adicionar itens ou fechar seu pedido?";
        }

        // 5. Cupom de desconto
        var couponMatch = Regex.Match(msg, @"(?:cupom|desconto|codigo)\s+([A-Za-z0-9_-]{3,20})", RegexOptions.IgnoreCase);
        if (couponMatch.Success)
        {
            var res = await ToolApplyCouponAsync(ctx, JsonSerializer.SerializeToElement(new { codigo_cupom = couponMatch.Groups[1].Value }), ct);
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(res, JsonOpts));
            if (doc.RootElement.TryGetProperty("aplicado", out var ok) && ok.ValueKind == JsonValueKind.True)
            {
                var desc = doc.RootElement.TryGetProperty("desconto", out var dp) && dp.TryGetDecimal(out var dDec) ? dDec : 0m;
                return $"Cupom *{couponMatch.Groups[1].Value.ToUpperInvariant()}* aplicado com sucesso! Desconto de R$ {desc.ToString("0.00", PtBr)}.\n\n{FormatCartText(ctx.Cart)}";
            }
            var err = doc.RootElement.TryGetProperty("erro", out var ep) ? ep.GetString() : "Cupom inválido";
            return $"Não consegui aplicar esse cupom: {err}";
        }

        // 6. Atualização / remoção do carrinho
        if ((norm.Contains("remove", StringComparison.Ordinal) || norm.Contains("tira", StringComparison.Ordinal) || norm.Contains("exclui", StringComparison.Ordinal)) && ctx.Cart?.Items.Count > 0)
        {
            var matchedItem = FindCartItem(ctx.Cart, msg);
            if (matchedItem is not null)
            {
                await ToolRemoveCartItemAsync(ctx, JsonSerializer.SerializeToElement(new { item_id_ou_nome = matchedItem.Id.ToString() }), ct);
                return $"Prontinho, removi *{matchedItem.ItemTitle}* do seu carrinho!\n\n{FormatCartText(ctx.Cart)}";
            }
        }

        var qtyUpdMatch = Regex.Match(norm, @"(?:muda|altera|aumenta|diminui|atualiza|coloca|deixa)\s+.*?(?:para|pra|em)?\s*(\d+)\b");
        if (qtyUpdMatch.Success && ctx.Cart?.Items.Count > 0)
        {
            var newQty = int.Parse(qtyUpdMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var targetItem = FindCartItem(ctx.Cart, msg) ?? ctx.Cart.Items.Last();
            await ToolUpdateCartItemAsync(ctx, JsonSerializer.SerializeToElement(new { item_id_ou_nome = targetItem.Id.ToString(), nova_quantidade = newQty }), ct);
            return $"Quantidade de *{targetItem.ItemTitle}* atualizada para *{newQty}*!\n\n{FormatCartText(ctx.Cart)}";
        }

        // 7. Ver carrinho
        if (norm.Contains("ver carrinho", StringComparison.Ordinal) || norm.Contains("meu carrinho", StringComparison.Ordinal) || norm == "carrinho")
        {
            return $"{lead}{FormatCartText(ctx.Cart)}";
        }

        // 8. Calcular frete explícito ("qual o frete", "cep", etc.)
        var isExplicitFreightQuestion = (norm.Contains("frete", StringComparison.Ordinal) || norm.Contains("taxa de entrega", StringComparison.Ordinal) || norm.Contains("valor da entrega", StringComparison.Ordinal) || Regex.IsMatch(norm, @"\b\d{5}-?\d{3}\b"))
            && !norm.Contains("fechar", StringComparison.Ordinal) && !norm.Contains("finalizar", StringComparison.Ordinal);
        if (isExplicitFreightQuestion)
        {
            var cepM = Regex.Match(norm, @"\b(\d{5}-?\d{3})\b");
            var isPickup = norm.Contains("retirar", StringComparison.Ordinal) || norm.Contains("retirada", StringComparison.Ordinal);
            var bairroGuess = ExtractBairroGuess(msg, ctx.DeliveryPolicy);
            var freightRes = await ToolQuoteFreightAsync(ctx, JsonSerializer.SerializeToElement(new
            {
                modo_entrega = isPickup ? "Retirada" : "Entrega",
                bairro_ou_zona = bairroGuess,
                cep = cepM.Success ? cepM.Groups[1].Value : null,
                endereco_texto = (!isPickup && (norm.Contains("rua", StringComparison.Ordinal) || norm.Contains("av", StringComparison.Ordinal) || norm.Contains("bairro", StringComparison.Ordinal))) ? msg : null
            }), ct);
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(freightRes, JsonOpts));
            if (doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True)
            {
                var fee = doc.RootElement.TryGetProperty("taxaEntrega", out var fp) && fp.TryGetDecimal(out var fDec) ? fDec : 0m;
                var mins = doc.RootElement.TryGetProperty("prazoEstimadoMinutos", out var pm) && pm.TryGetInt32(out var pmVal) ? pmVal : 35;
                var total = doc.RootElement.TryGetProperty("totalComFrete", out var tc) && tc.TryGetDecimal(out var tDec) ? tDec : (ctx.Cart?.TotalAmount.Amount ?? 0m);
                var modeLabel = isPickup ? "Retirada no balcão (Grátis)" : (fee == 0m ? "Frete Grátis! 🎉" : $"R$ {fee.ToString("0.00", PtBr)}");
                return $"Calculado para você:\n• *Modalidade:* {(isPickup ? "Retirada" : "Entrega")}\n• *Taxa:* {modeLabel}\n• *Prazo estimado:* ~{mins} min\n• *Total atual do carrinho:* R$ {total.ToString("0.00", PtBr)}\n\nQuer finalizar o pedido ou adicionar mais alguma coisa?";
            }
            var ferr = doc.RootElement.TryGetProperty("erro", out var er) ? er.GetString() : "Não consegui calcular a taxa para esse local.";
            return $"{lead}{ferr}";
        }

        // 9. Fluxo natural de fechamento do pedido (aceita "fechar pedido" OU envio direto de entrega/retirada/endereço/pagamento quando há itens no carrinho!)
        var wantsAdd = norm.StartsWith("quero ", StringComparison.Ordinal)
            || norm.StartsWith("vou querer", StringComparison.Ordinal)
            || norm.StartsWith("vou levar", StringComparison.Ordinal)
            || norm.StartsWith("adiciona", StringComparison.Ordinal)
            || norm.StartsWith("coloca", StringComparison.Ordinal)
            || norm.StartsWith("bota", StringComparison.Ordinal)
            || norm.StartsWith("me ve ", StringComparison.Ordinal)
            || norm.StartsWith("me manda", StringComparison.Ordinal)
            || norm.StartsWith("manda ", StringComparison.Ordinal)
            || norm.StartsWith("pode ser ", StringComparison.Ordinal)
            || norm.StartsWith("gostaria ", StringComparison.Ordinal)
            || norm.Contains("no carrinho", StringComparison.Ordinal)
            || Regex.IsMatch(norm, @"^\d+\s+[a-z]");

        var hasCheckoutKeywords = norm.Contains("fechar pedido", StringComparison.Ordinal)
            || norm.Contains("finalizar", StringComparison.Ordinal)
            || norm.Contains("concluir pedido", StringComparison.Ordinal)
            || norm.Contains("pode fechar", StringComparison.Ordinal)
            || (ctx.Cart?.Items.Count > 0 && !wantsAdd &&
                (norm.Contains("entrega", StringComparison.Ordinal) || norm.Contains("retirada", StringComparison.Ordinal) || norm.Contains("retirar", StringComparison.Ordinal)
                 || norm.Contains("balcao", StringComparison.Ordinal) || norm.Contains("rua ", StringComparison.Ordinal) || norm.Contains("av ", StringComparison.Ordinal)
                 || norm.Contains("avenida ", StringComparison.Ordinal) || norm.Contains("bairro ", StringComparison.Ordinal)
                 || norm.Contains("pix", StringComparison.Ordinal) || norm.Contains("cartao", StringComparison.Ordinal) || norm.Contains("credito", StringComparison.Ordinal)
                 || norm.Contains("debito", StringComparison.Ordinal) || norm.Contains("dinheiro", StringComparison.Ordinal)));

        if (hasCheckoutKeywords)
        {
            if (!ctx.IsOpenNow)
            {
                ctx.State.ClosedNoticeSent = true;
                ctx.State.ClosedNoticeDateYmd = ConvertToBrazilTime(ctx.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                return $"{lead}No momento a *{ctx.Tenant.TradeName}* ainda não está aberta ({todayWindow}). {nextOpen} Por isso ainda não consigo enviar seu pedido para a cozinha agora, mas posso tirar dúvidas sobre o cardápio!";
            }

            if (ctx.Cart is null || ctx.Cart.Items.Count == 0)
                return $"{lead}Seu carrinho ainda está vazio! Me diga qual produto você quer adicionar primeiro ou acesse: {link}";

            CaptureAddressAndPaymentFromText(ctx, msg);

            // Calcula frete automaticamente se já informou retirada ou bairro/endereço
            if (ctx.State.PendingFulfillmentMode == "Retirada")
            {
                await ToolQuoteFreightAsync(ctx, JsonSerializer.SerializeToElement(new { modo_entrega = "Retirada" }), ct);
            }
            else if (ctx.State.PendingFulfillmentMode == "Entrega" && (!string.IsNullOrWhiteSpace(ctx.State.PendingAddress) || !string.IsNullOrWhiteSpace(ctx.State.PendingNeighborhood)))
            {
                var bairroGuess = ctx.State.PendingNeighborhood ?? ExtractBairroGuess(ctx.State.PendingAddress ?? msg, ctx.DeliveryPolicy);
                if (!string.IsNullOrWhiteSpace(bairroGuess))
                    ctx.State.PendingNeighborhood = bairroGuess;
                await ToolQuoteFreightAsync(ctx, JsonSerializer.SerializeToElement(new
                {
                    modo_entrega = "Entrega",
                    bairro_ou_zona = bairroGuess,
                    cep = ctx.State.PendingZipCode,
                    endereco_texto = ctx.State.PendingAddress
                }), ct);
            }

            if (string.IsNullOrWhiteSpace(ctx.State.PendingFulfillmentMode))
                return $"Para fechar seu pedido, me informe se será *Entrega* (com endereço completo e bairro) ou *Retirada no balcão*, e como prefere pagar (*PIX, Cartão ou Dinheiro*).";

            if (ctx.State.PendingFulfillmentMode == "Entrega" && string.IsNullOrWhiteSpace(ctx.State.PendingAddress))
                return $"Anotado que será para Entrega! Agora me envie seu *endereço completo (rua, número e bairro)* para calcularmos certinho.";

            if (string.IsNullOrWhiteSpace(ctx.State.PendingPaymentMethod))
                return $"Anotado ({ctx.State.PendingFulfillmentMode}{(string.IsNullOrWhiteSpace(ctx.State.PendingAddress) ? "" : $": {ctx.State.PendingAddress}")})! Agora qual será a *forma de pagamento*? (*PIX, Cartão ou Dinheiro*)";

            ctx.State.AwaitingOrderConfirmation = true;
            var changeNote = ctx.State.PendingPaymentMethod == "Dinheiro" && ctx.State.PendingChangeForAmount is > 0m
                ? $" (troco para R$ {ctx.State.PendingChangeForAmount.Value.ToString("0.00", PtBr)})"
                : string.Empty;
            return $"Confira o resumo do seu pedido:\n{FormatCartText(ctx.Cart)}\n• *Modalidade:* {ctx.State.PendingFulfillmentMode}{(string.IsNullOrWhiteSpace(ctx.State.PendingAddress) ? "" : $" — {ctx.State.PendingAddress}")}\n• *Pagamento:* {ctx.State.PendingPaymentMethod}{changeNote}\n\nÉ só isso ou deseja mais alguma coisa? Se estiver tudo certinho, responda *CONFIRMO* que já mando para o preparo na cozinha! ✅";
        }

        // 10. Adicionar produto ao carrinho por pedido direto ou menção afirmativa de item
        var isQuestion = msg.Contains('?') || norm.StartsWith("quanto", StringComparison.Ordinal) || norm.StartsWith("tem ", StringComparison.Ordinal) || norm.StartsWith("quais", StringComparison.Ordinal) || norm.StartsWith("qual ", StringComparison.Ordinal);
        if (wantsAdd || (!isQuestion && FindBestMatchingProduct(ctx.Products, msg) is not null))
        {
            var matchedProd = FindBestMatchingProduct(ctx.Products, msg);
            if (matchedProd is not null)
            {
                var qtyM = Regex.Match(norm, @"\b(\d+)\s*(?:x|un|copo|unidade|garrafa|lata)?\b");
                var qty = qtyM.Success ? int.Parse(qtyM.Groups[1].Value, CultureInfo.InvariantCulture) : 1;
                var varName = matchedProd.Variations.FirstOrDefault(v => v.IsActive && norm.Contains(PitakoBotTrainingHelper.NormalizeSearchText(v.Name), StringComparison.Ordinal))?.Name;

                var addRes = await ToolAddToCartAsync(ctx, JsonSerializer.SerializeToElement(new
                {
                    produto_id_ou_nome = matchedProd.Id.ToString(),
                    quantidade = qty,
                    variacao_nome_ou_id = varName
                }), ct);

                using var addDoc = JsonDocument.Parse(JsonSerializer.Serialize(addRes, JsonOpts));
                if (addDoc.RootElement.TryGetProperty("adicionado", out var adOk) && adOk.GetBoolean())
                {
                    ctx.State.PendingVariationProductId = null;
                    return $"Adicionei *{qty}x {matchedProd.Name}*{(string.IsNullOrWhiteSpace(varName) ? "" : $" ({varName})")} ao seu carrinho! 🛒\n\n{FormatCartText(ctx.Cart)}\n\nQuer adicionar mais algo ou já deseja fechar? Pode me mandar se é *Entrega (com endereço) ou Retirada* e a forma de pagamento (*PIX, Cartão ou Dinheiro*)!";
                }
                if (addDoc.RootElement.TryGetProperty("precisaConfirmarOpcoes", out var needOpt) && needOpt.GetBoolean())
                {
                    ctx.State.PendingVariationProductId = matchedProd.Id;
                    var varList = matchedProd.Variations.Where(v => v.IsActive).OrderBy(v => v.DisplayOrder)
                        .Select(v => $"• {v.Name} — R$ {v.Price.Amount.ToString("0.00", PtBr)}")
                        .ToList();
                    var varText = varList.Count > 0 ? "\n" + string.Join("\n", varList) : "";
                    return $"Boa escolha em *{matchedProd.Name}*! Antes de colocar no carrinho, qual opção/tamanho você prefere?{varText}";
                }
            }
        }

        // 11. Consultar categoria específica ou listar categorias + cardápio
        var matchedCat = ctx.Categories.FirstOrDefault(c =>
            norm.Contains(PitakoBotTrainingHelper.NormalizeSearchText(c.Name), StringComparison.Ordinal));
        if (matchedCat is not null && FindBestMatchingProduct(ctx.Products, msg) is null)
        {
            ctx.State.LastCategoryName = matchedCat.Name;
            var catProducts = ctx.Products.Where(p => p.CategoryId == matchedCat.Id).Take(8).ToList();
            if (catProducts.Count > 0)
            {
                var lines = string.Join("\n", catProducts.Select(FormatProductLine));
                return $"{lead}Na categoria *{matchedCat.Name}* da *{ctx.Tenant.TradeName}*, temos:\n{lines}\n\nQual deles você mais gostou ou quer ver a foto/adicionar no carrinho?";
            }
        }

        // 12. Mais vendidos / Orçamento / Recomendações
        if (norm.Contains("mais vendido", StringComparison.Ordinal) || norm.Contains("campeao", StringComparison.Ordinal) || norm.Contains("sai mais", StringComparison.Ordinal))
        {
            var top = ctx.Products
                .OrderByDescending(p => ctx.SalesCounts.TryGetValue(p.Id, out var c) ? c : 0)
                .ThenByDescending(p => p.IsFeatured)
                .Take(5)
                .ToList();
            var lines = string.Join("\n", top.Select(FormatProductLine));
            return $"{lead}Os queridinhos que mais saem aqui na *{ctx.Tenant.TradeName}* hoje são:\n{lines}\n\nQual desses você quer experimentar? Posso enviar a foto ou colocar no seu carrinho!";
        }

        var budgetM = Regex.Match(norm, @"(?:tenho|ate|no maximo|orcamento(?: de)?|com)\s*(?:r\$\s*)?(\d+(?:[.,]\d{1,2})?)");
        if (budgetM.Success && decimal.TryParse(budgetM.Groups[1].Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var budget))
        {
            decimal EffMin(Product pr) => pr.PromotionalPrice?.Amount ?? (pr.Variations.Any(v => v.IsActive) ? pr.Variations.Where(v => v.IsActive).Min(v => v.Price.Amount) : pr.BasePrice.Amount);
            var fitting = ctx.Products.Where(p => EffMin(p) <= budget).OrderByDescending(EffMin).Take(5).ToList();
            if (fitting.Count > 0)
            {
                var lines = string.Join("\n", fitting.Select(FormatProductLine));
                return $"{lead}Com até *R$ {budget.ToString("0.00", PtBr)}*, eu te recomendo estas excelentes opções:\n{lines}\n\nQual dessas combina mais com o que você está com vontade?";
            }
        }

        // 13. Motor legado rico do PITAKO (cardápio, promoções, mais baratos, saudação acolhedora, FAQ)
        var baseBot = PitakoBotTrainingHelper.GenerateSmartBotReply(
            msg,
            ctx.Tenant,
            ctx.IsOpenNow,
            ctx.StatusDetail,
            ctx.Products,
            ctx.Coupons,
            ctx.Training,
            ctx.UtcNow,
            ctx.Categories,
            ctx.ModifierGroups,
            ctx.DeliveryPolicy,
            ctx.CustomerOrders.FirstOrDefault(),
            ctx.MenuUrl,
            isReturningTurn);

        return baseBot.ReplyText;
    }

    private string BuildAgentSystemPrompt(TurnContext ctx)
    {
        var greeting = PitakoBotTrainingHelper.GetBrazilGreeting(ctx.UtcNow);
        var (todayWindow, weeklySummary, nextOpen) = BuildScheduleSummary(ctx);
        var isFirstTurnOfSession = !ctx.State.GreetedInSession && ctx.Request.RecentHistoryLines.Count == 0;

        var sb = new StringBuilder();
        sb.AppendLine($"Você se chama {ctx.AttendantName} e é o(a) atendente virtual oficial da loja \"{ctx.Tenant.TradeName}\" (segmento: {ctx.Tenant.SegmentCode}).");
        sb.AppendLine($"Tom: {ctx.Training.AssistantPersona}. Cargo: {ctx.Training.EmployeeRoleTitle}.");
        sb.AppendLine($"Cumprimento pelo horário de São Paulo (America/Sao_Paulo): \"{greeting}\".");
        sb.AppendLine($"Estado da sessão: jaCumprimentou={ctx.State.GreetedInSession}, primeiraMensagem={!ctx.State.GreetedInSession && ctx.Request.RecentHistoryLines.Count == 0}, clienteRecorrente={ctx.IsKnownReturningCustomer}, jaBoasVindasRecorrente={ctx.State.ReturningCustomerWelcomed}, avisoLojaFechadaJaEnviado={ctx.State.ClosedNoticeSent}.");
        sb.AppendLine();
        sb.AppendLine("REGRAS INQUEBRÁVEIS DE ATENDIMENTO E VENDAS:");
        sb.AppendLine($"1. ABERTURA NATURAL: {(isFirstTurnOfSession ? $"Esta é a primeira mensagem! Cumprimente com \"{greeting}\", apresente-se como {ctx.AttendantName} da {ctx.Tenant.TradeName} e pergunte como pode ajudar hoje, SEM despejar cardápio nem menu numerado 1..6 antes de o cliente pedir." : "A conversa já está em andamento: NÃO repita \"Bom dia/Boa tarde/Boa noite\" nem se apresente de novo; continue naturalmente.")}");
        if (ctx.IsKnownReturningCustomer && !ctx.State.ReturningCustomerWelcomed)
            sb.AppendLine("2. CLIENTE RECORRENTE: Este cliente já comprou ou conversou aqui antes! Diga de forma natural \"Que bom ter você de volta!\" apenas nesta vez. Só mencione promoções se ele pedir ou se fizer sentido natural.");
        else if (!ctx.IsKnownReturningCustomer)
            sb.AppendLine("2. PRIMEIRA VISITA: Acolha naturalmente como primeiro contato. Só mostre promoções se o cliente perguntar ou se encaixar naturalmente.");
        else
            sb.AppendLine("2. CLIENTE RECORRENTE JÁ ACOLHIDO: Não repita \"Que bom ter você de volta!\". Aja normalmente e só mostre promoções se ele pedir.");

        sb.AppendLine($"3. DADOS REAIS E FERRAMENTAS: Use SEMPRE as ferramentas (tools) para consultar categorias, produtos, variações/tamanhos, adicionais, fotos, carrinho, frete, cupons, PIX, pedidos e transbordo. NUNCA invente preço, promoção, cupom, combo, taxa ou status de pedido.");
        sb.AppendLine($"4. HORÁRIO E LOJA FECHADA: Agora a loja está {(ctx.IsOpenNow ? "ABERTA" : $"FECHADA ({ctx.StatusDetail})")}. Horário de hoje: {todayWindow}. {nextOpen}");
        if (!ctx.IsOpenNow)
        {
            sb.AppendLine(ctx.State.ClosedNoticeSent
                ? "   - A loja está FECHADA, mas você JÁ avisou nesta sessão. Se o cliente conversar ou tirar dúvidas ou mudar de assunto, leve normalmente SEM ficar repetindo que está fechada! Se pedir cardápio, mostre o cardápio. Só reforce que não dá para enviar para a cozinha se ele insistir em fechar pedido."
                : "   - A loja está FECHADA no momento: se o cliente apenas conversar ou tirar dúvidas, leve a conversa normalmente; se pedir o cardápio, envie o cardápio; se tentar fazer pedido, informe naturalmente que ainda não está aberta, diga o horário de abertura e até que horas funciona hoje, e NUNCA envie pedido para a cozinha.");
        }
        sb.AppendLine($"5. CARDÁPIO LEVE: Quando pedirem o cardápio, responda de forma leve (ex: \"Legal, vou te mandar o nosso cardápio!\"), apresente categorias/opções reais com o link {ctx.MenuUrl}?origem=whatsapp e pergunte se ficou alguma dúvida ou se gostaria de fazer um pedido.");
        sb.AppendLine("6. MONTAGEM DE PEDIDO REAL + KANBAN: Deixe o cliente pedir naturalmente, valide tamanho/adicionais/observações, confirme entrega (endereço/bairro) ou retirada, forma de pagamento (e troco se dinheiro). Antes de chamar confirmar_e_registrar_pedido(confirmacao_explicita_cliente=true), mostre o resumo completo e pergunte se é só isso ou deseja mais alguma coisa. Só após confirmação explícita do cliente (e com loja aberta), registre o pedido e avise que já foi enviado para o preparo na cozinha.");
        sb.AppendLine("7. LOCALIZAÇÃO E STATUS/DEMORA: Se perguntarem onde fica a loja ou o status/demora do pedido, diga naturalmente algo como \"Só um minutinho, por favor, vou ver aqui\", consulte os dados reais (endereço / consultar_status_pedido) e responda com exatidão.");
        sb.AppendLine("8. CLIENTE NERVOSO OU ALTERADO: Acolha com calma, peça para ficar tranquilo(a) e entenda o contexto (especialmente consultando o pedido) para ajudar a resolver.");
        sb.AppendLine("9. GERENTE / HUMANO: Se o cliente pedir gerente, responsável ou atendimento humano, diga naturalmente \"Vou transferir você para o nosso gerente\" e chame transferir_para_atendente_humano.");
        sb.AppendLine("10. PALAVRÕES / OFENSAS: Nunca discuta, revide ou dê sermão; responda de forma curta, firme e cordial deixando claro o limite da loja.");
        sb.AppendLine($"11. EMOJIS COM MODERAÇÃO E CONTEXTO: {PitakoBotTrainingHelper.EmojiStylePromptRule}");
        if (!string.IsNullOrWhiteSpace(ctx.Training.EmployeeDirectives))
            sb.AppendLine($"Diretrizes da loja: {ctx.Training.EmployeeDirectives}");
        if (!string.IsNullOrWhiteSpace(ctx.Training.StoreKnowledgeNotes))
            sb.AppendLine($"Notas da loja: {ctx.Training.StoreKnowledgeNotes}");

        sb.AppendLine();
        sb.AppendLine("--- DADOS REAIS DA LOJA NO CONTEXTO ---");
        sb.AppendLine($"• Endereço cadastrado: {(string.IsNullOrWhiteSpace(ctx.Tenant.Address) ? "Atendimento delivery/retirada na região" : ctx.Tenant.Address)}");
        sb.AppendLine($"• Telefone/WhatsApp: {ctx.Tenant.ContactPhone ?? "Não informado"}");
        sb.AppendLine($"• Funcionamento semanal:\n{weeklySummary}");
        if (ctx.Combos.Count > 0)
            sb.AppendLine($"• Combos ativos ({ctx.Combos.Count}): {string.Join(", ", ctx.Combos.Take(10).Select(c => $"{c.Name} (R$ {c.ComboPrice.Amount:0.00})"))}");
        if (ctx.Promotions.Count > 0)
            sb.AppendLine($"• Promoções ativas ({ctx.Promotions.Count}): {string.Join(", ", ctx.Promotions.Take(8).Select(p => $"{p.Name} ({(p.DiscountType == PromotionDiscountType.Percentage ? $"{p.DiscountValue:0.##}%" : $"R$ {p.DiscountValue:0.00}")})"))}");
        if (ctx.Coupons.Count > 0)
            sb.AppendLine($"• Cupons ativos ({ctx.Coupons.Count}): {string.Join(", ", ctx.Coupons.Take(8).Select(c => $"{c.Code} (mín. R$ {c.MinimumOrderAmount.Amount:0.00})"))}");
        if (ctx.DeliveryPolicy is not null)
            sb.AppendLine($"• Delivery: taxa base R$ {ctx.DeliveryPolicy.BaseFee.Amount:0.00}, pedido mínimo R$ {ctx.DeliveryPolicy.MinimumOrderAmount.Amount:0.00}, retirada no balcão {(ctx.DeliveryPolicy.AllowPickup ? "disponível (grátis)" : "indisponível")}{(ctx.DeliveryPolicy.FreeShippingThreshold is not null ? $", frete grátis acima de R$ {ctx.DeliveryPolicy.FreeShippingThreshold.Amount:0.00}" : "")}.");
        sb.AppendLine("• Formas de pagamento aceitas: PIX, Cartão (Crédito/Débito) e Dinheiro (com troco se precisar).");

        if (ctx.Cart is not null && ctx.Cart.Items.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("CARRINHO ATUAL DO CLIENTE:");
            foreach (var it in ctx.Cart.Items)
                sb.AppendLine($"- {it.Quantity}x {it.ItemTitle} ({it.CustomizationSummaryText}) = R$ {it.LineSubtotal.Amount:0.00} [itemId={it.Id}]");
            sb.AppendLine($"Total atual do carrinho: R$ {ctx.Cart.TotalAmount.Amount:0.00}");
        }

        if (!string.IsNullOrWhiteSpace(ctx.State.PendingFulfillmentMode) || !string.IsNullOrWhiteSpace(ctx.State.PendingAddress) || !string.IsNullOrWhiteSpace(ctx.State.PendingPaymentMethod))
        {
            sb.AppendLine($"Rascunho pendente: modalidade={ctx.State.PendingFulfillmentMode ?? "?"}, endereco={ctx.State.PendingAddress ?? "?"}, pagamento={ctx.State.PendingPaymentMethod ?? "?"}{(ctx.State.PendingChangeForAmount is > 0 ? $", trocoPara=R$ {ctx.State.PendingChangeForAmount:0.00}" : "")}.");
        }

        return sb.ToString();
    }

    private GroundedTenantKnowledgeSnapshot BuildGroundingSnapshot(TurnContext ctx)
    {
        var catMap = ctx.Categories.ToDictionary(c => c.Id, c => c.Name);
        var items = new List<GroundedMenuItem>();
        foreach (var p in ctx.Products)
        {
            items.Add(new GroundedMenuItem(p.Name, p.BasePrice.Amount, p.CanReceiveOrders(), catMap.GetValueOrDefault(p.CategoryId)));
            if (p.PromotionalPrice is not null)
                items.Add(new GroundedMenuItem($"{p.Name} (Promo)", p.PromotionalPrice.Amount, p.CanReceiveOrders()));
            foreach (var v in p.Variations.Where(v => v.IsActive))
                items.Add(new GroundedMenuItem($"{p.Name} {v.Name}", v.Price.Amount, true));
        }
        foreach (var g in ctx.ModifierGroups)
        {
            foreach (var o in g.Options.Where(o => o.IsAvailable))
                items.Add(new GroundedMenuItem(o.Name, o.AdditionalPrice.Amount, true));
        }
        foreach (var c in ctx.Combos)
            items.Add(new GroundedMenuItem(c.Name, c.ComboPrice.Amount, true));
        foreach (var pr in ctx.Promotions)
            items.Add(new GroundedMenuItem(pr.Name, pr.DiscountValue, true));
        foreach (var cp in ctx.Coupons)
        {
            items.Add(new GroundedMenuItem($"Cupom {cp.Code}", cp.DiscountValue, true));
            if (cp.MinimumOrderAmount.Amount > 0m)
                items.Add(new GroundedMenuItem($"Cupom Min {cp.Code}", cp.MinimumOrderAmount.Amount, true));
        }
        foreach (var cup in ctx.AcaiCupSizes)
            items.Add(new GroundedMenuItem(cup.Name, cup.BasePrice.Amount, true));
        foreach (var ad in ctx.AcaiPaidAddons)
            items.Add(new GroundedMenuItem(ad.Name, ad.AdditionalPrice.Amount, true));

        if (ctx.DeliveryPolicy is not null)
        {
            items.Add(new GroundedMenuItem("Frete Base", ctx.DeliveryPolicy.BaseFee.Amount, true));
            items.Add(new GroundedMenuItem("Pedido Minimo", ctx.DeliveryPolicy.MinimumOrderAmount.Amount, true));
            if (ctx.DeliveryPolicy.FreeShippingThreshold is not null)
                items.Add(new GroundedMenuItem("Frete Gratis Acima", ctx.DeliveryPolicy.FreeShippingThreshold.Amount, true));
            foreach (var z in ctx.DeliveryPolicy.ZoneRules)
                items.Add(new GroundedMenuItem($"Zona {z.ZoneName}", z.Fee.Amount, true));
        }
        if (ctx.Cart is not null)
        {
            items.Add(new GroundedMenuItem("CartSubtotal", ctx.Cart.ItemsSubtotal.Amount, true));
            items.Add(new GroundedMenuItem("CartDelivery", ctx.Cart.DeliveryFee.Amount, true));
            items.Add(new GroundedMenuItem("CartItemsDiscount", ctx.Cart.ItemsDiscount.Amount, true));
            items.Add(new GroundedMenuItem("CartDeliveryDiscount", ctx.Cart.DeliveryDiscount.Amount, true));
            items.Add(new GroundedMenuItem("CartTotalDiscount", ctx.Cart.ItemsDiscount.Amount + ctx.Cart.DeliveryDiscount.Amount, true));
            items.Add(new GroundedMenuItem("CartTotal", ctx.Cart.TotalAmount.Amount, true));
            foreach (var ci in ctx.Cart.Items)
            {
                items.Add(new GroundedMenuItem(ci.ItemTitle, ci.UnitPrice.Amount, true));
                items.Add(new GroundedMenuItem(ci.ItemTitle, ci.LineSubtotal.Amount, true));
            }
        }

        if (ctx.CreatedOrderTotal.HasValue)
            items.Add(new GroundedMenuItem("CreatedOrderTotal", ctx.CreatedOrderTotal.Value, true));
        if (ctx.CreatedOrderDeliveryFee.HasValue)
            items.Add(new GroundedMenuItem("CreatedOrderDelivery", ctx.CreatedOrderDeliveryFee.Value, true));
        if (ctx.CreatedOrderDiscount.HasValue)
            items.Add(new GroundedMenuItem("CreatedOrderDiscount", ctx.CreatedOrderDiscount.Value, true));

        // Permite citar de volta valores informados explicitamente pelo cliente (ex.: "Tenho R$ 50,00")
        foreach (Match m in Regex.Matches(ctx.Request.MessageText ?? string.Empty, @"R\$\s*(\d+(?:[.,]\d{2}))", RegexOptions.IgnoreCase))
        {
            if (decimal.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var userVal))
                items.Add(new GroundedMenuItem("UserBudget", userVal, true));
        }

        GroundedOrderFact? orderFact = null;
        if (!string.IsNullOrWhiteSpace(ctx.CreatedOrderNumber))
        {
            var matchedCreated = ctx.CustomerOrders.FirstOrDefault(o => o.OrderNumber == ctx.CreatedOrderNumber);
            orderFact = matchedCreated is not null
                ? new GroundedOrderFact(matchedCreated.OrderNumber, TranslateOrderStatus(matchedCreated.Status), matchedCreated.TotalAmount.Amount)
                : new GroundedOrderFact(ctx.CreatedOrderNumber, "Recebido", ctx.CreatedOrderTotal ?? ctx.Cart?.TotalAmount.Amount ?? 0m);
        }
        else if (ctx.CustomerOrders.FirstOrDefault() is { } lastOrd)
        {
            orderFact = new GroundedOrderFact(lastOrd.OrderNumber, TranslateOrderStatus(lastOrd.Status), lastOrd.TotalAmount.Amount);
        }

        return new GroundedTenantKnowledgeSnapshot(
            ctx.Tenant.Id,
            ctx.Tenant.TradeName,
            ctx.StatusDetail,
            ctx.MenuUrl,
            items,
            ctx.Coupons.Select(c => c.Code).ToList(),
            orderFact);
    }

    private static Product? FindBestMatchingProduct(IReadOnlyList<Product> products, string? query)
    {
        var norm = PitakoBotTrainingHelper.NormalizeSearchText(query);
        if (string.IsNullOrWhiteSpace(norm))
            return null;

        var words = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 3 && w is not ("foto" or "imagem" or "quero" or "vou" or "levar" or "manda" or "enviar" or "adiciona" or "coloca" or "bota" or "pode" or "ser" or "gostaria" or "carrinho" or "quanto" or "custa" or "favor"))
            .ToList();

        Product? best = null;
        var bestScore = 0;
        foreach (var p in products)
        {
            var pNorm = PitakoBotTrainingHelper.NormalizeSearchText(p.Name);
            if (norm.Contains(pNorm, StringComparison.Ordinal))
            {
                var score = 100 + pNorm.Length;
                if (score > bestScore) { best = p; bestScore = score; }
                continue;
            }
            if (words.Count > 0)
            {
                var pWords = pNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var hits = 0;
                foreach (var qw in words)
                {
                    if (pNorm.Contains(qw, StringComparison.Ordinal) || pWords.Any(pw => IsFuzzyWordMatch(qw, pw)))
                        hits++;
                }
                if (hits > 0)
                {
                    var score = hits * 20;
                    if (score > bestScore) { best = p; bestScore = score; }
                }
            }
        }
        return bestScore >= 20 ? best : null;
    }

    private static bool IsFuzzyWordMatch(string a, string b)
    {
        if (a == b) return true;
        if (a.Length < 4 || b.Length < 4) return false;
        var maxDist = Math.Max(a.Length, b.Length) >= 7 ? 2 : 1;
        if (Math.Abs(a.Length - b.Length) > maxDist) return false;
        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length] <= maxDist;
    }

    private static ShoppingCartItem? FindCartItem(ShoppingCart cart, string? refText)
    {
        if (Guid.TryParse(refText, out var id))
            return cart.Items.FirstOrDefault(i => i.Id == id);
        var norm = PitakoBotTrainingHelper.NormalizeSearchText(refText);
        if (string.IsNullOrWhiteSpace(norm))
            return cart.Items.LastOrDefault();
        return cart.Items.FirstOrDefault(i =>
            PitakoBotTrainingHelper.NormalizeSearchText(i.ItemTitle).Contains(norm, StringComparison.Ordinal) ||
            norm.Contains(PitakoBotTrainingHelper.NormalizeSearchText(i.ItemTitle), StringComparison.Ordinal));
    }

    private static string? ExtractBairroGuess(string rawText, DeliveryPolicy? policy)
    {
        if (policy is not null)
        {
            var normMsg = PitakoBotTrainingHelper.NormalizeSearchText(rawText);
            var matchedZone = policy.ZoneRules.FirstOrDefault(z => normMsg.Contains(PitakoBotTrainingHelper.NormalizeSearchText(z.ZoneName), StringComparison.Ordinal));
            if (matchedZone is not null)
                return matchedZone.ZoneName;
        }
        var m = Regex.Match(rawText, @"bairro\s+([A-Za-zÀ-ÿ0-9\s]{3,30})", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static void CaptureAddressAndPaymentFromText(TurnContext ctx, string msg)
    {
        var norm = PitakoBotTrainingHelper.NormalizeSearchText(msg);
        if (norm.Contains("retirada", StringComparison.Ordinal) || norm.Contains("retirar", StringComparison.Ordinal) || norm.Contains("balcao", StringComparison.Ordinal))
            ctx.State.PendingFulfillmentMode = "Retirada";
        else if (norm.Contains("entrega", StringComparison.Ordinal) || norm.Contains("entregar", StringComparison.Ordinal) || norm.Contains("rua ", StringComparison.Ordinal) || norm.Contains("av ", StringComparison.Ordinal))
            ctx.State.PendingFulfillmentMode = "Entrega";

        if (norm.Contains("rua ", StringComparison.Ordinal) || norm.Contains("av ", StringComparison.Ordinal) || norm.Contains("avenida ", StringComparison.Ordinal)
            || norm.Contains("alameda ", StringComparison.Ordinal) || norm.Contains("travessa ", StringComparison.Ordinal)
            || Regex.IsMatch(norm, @"\bn[oº]?\s*\d+") || Regex.IsMatch(norm, @",\s*\d{1,5}\b"))
        {
            ctx.State.PendingAddress = msg.Trim();
            if (string.IsNullOrWhiteSpace(ctx.State.PendingFulfillmentMode))
                ctx.State.PendingFulfillmentMode = "Entrega";
        }

        if (norm.Contains("pix", StringComparison.Ordinal))
            ctx.State.PendingPaymentMethod = "PIX";
        else if (norm.Contains("credito", StringComparison.Ordinal) || norm.Contains("crédito", StringComparison.Ordinal))
            ctx.State.PendingPaymentMethod = "Cartão de Crédito";
        else if (norm.Contains("debito", StringComparison.Ordinal) || norm.Contains("débito", StringComparison.Ordinal) || norm.Contains("cartao", StringComparison.Ordinal))
            ctx.State.PendingPaymentMethod = "Cartão";
        else if (norm.Contains("dinheiro", StringComparison.Ordinal))
        {
            ctx.State.PendingPaymentMethod = "Dinheiro";
            var trocoM = Regex.Match(norm, @"troco\s+(?:para|pra|de)\s*(?:r\$\s*)?(\d+(?:[.,]\d{1,2})?)");
            if (trocoM.Success && decimal.TryParse(trocoM.Groups[1].Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var trocoVal))
                ctx.State.PendingChangeForAmount = trocoVal;
        }
    }

    private static bool IsPositiveConfirmation(string norm) =>
        norm is "sim" or "s" or "confirmo" or "confirmar" or "ok" or "pode fechar" or "fechar" or "pode confirmar" or "tudo certo" or "pode enviar"
        || norm.StartsWith("sim ", StringComparison.Ordinal)
        || norm.Contains("pode confirmar", StringComparison.Ordinal)
        || norm.Contains("confirmo", StringComparison.Ordinal);

    private string FormatProductLine(Product p)
    {
        var minVar = p.Variations.Where(v => v.IsActive).OrderBy(v => v.Price.Amount).FirstOrDefault();
        var price = p.PromotionalPrice?.Amount ?? minVar?.Price.Amount ?? p.BasePrice.Amount;
        return p.PromotionalPrice is not null
            ? $"• *{p.Name}* — de R$ {p.BasePrice.Amount.ToString("0.00", PtBr)} por *R$ {p.PromotionalPrice.Amount.ToString("0.00", PtBr)}*"
            : $"• *{p.Name}* — R$ {price.ToString("0.00", PtBr)}";
    }

    private string FormatCartText(ShoppingCart? cart)
    {
        if (cart is null || cart.Items.Count == 0)
            return "Seu carrinho está vazio no momento.";

        var sb = new StringBuilder("🛒 *Seu carrinho atual:*\n");
        foreach (var it in cart.Items)
            sb.AppendLine($"• {it.Quantity}x {it.ItemTitle} — R$ {it.LineSubtotal.Amount.ToString("0.00", PtBr)}");
        if (cart.ItemsDiscount.Amount > 0m)
            sb.AppendLine($"• Desconto cupom ({cart.AppliedCouponCode}): -R$ {cart.ItemsDiscount.Amount.ToString("0.00", PtBr)}");
        if (cart.DeliveryFee.Amount > 0m)
            sb.AppendLine($"• Entrega: R$ {cart.DeliveryFee.Amount.ToString("0.00", PtBr)}");
        sb.AppendLine($"• *Total:* R$ {cart.TotalAmount.Amount.ToString("0.00", PtBr)}");
        return sb.ToString().TrimEnd();
    }

    private static object BuildCartSummaryDto(TurnContext ctx, ShoppingCart cart) => new
    {
        itens = cart.Items.Select(i => new
        {
            itemId = i.Id,
            produtoId = i.ProductId,
            titulo = i.ItemTitle,
            detalhes = i.CustomizationSummaryText,
            quantidade = i.Quantity,
            precoUnitario = i.UnitPrice.Amount,
            subtotal = i.LineSubtotal.Amount
        }),
        subtotalItens = cart.ItemsSubtotal.Amount,
        cupom = cart.AppliedCouponCode,
        descontoItens = cart.ItemsDiscount.Amount,
        taxaEntrega = cart.DeliveryFee.Amount,
        descontoEntrega = cart.DeliveryDiscount.Amount,
        totalFinal = cart.TotalAmount.Amount,
        modalidadePendente = ctx.State.PendingFulfillmentMode,
        enderecoPendente = ctx.State.PendingAddress,
        pagamentoPendente = ctx.State.PendingPaymentMethod
    };

    private static async Task<string?> TryLookupNeighborhoodByCepAsync(string cepDigits, CancellationToken ct)
    {
        if (cepDigits.Length != 8) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://viacep.com.br/ws/{cepDigits}/json/");
            using var resp = await PitakoWhatsAppMediaAndSecurityHelper.GetSharedHttp().SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("bairro", out var bEl))
            {
                var bairro = bEl.GetString()?.Trim();
                return string.IsNullOrWhiteSpace(bairro) ? null : bairro;
            }
        }
        catch { }
        return null;
    }

    private static string TranslateOrderStatus(OrderStatus st) => st switch
    {
        OrderStatus.Received => "Recebido",
        OrderStatus.Accepted => "Aceito pela loja",
        OrderStatus.InPreparation => "Em preparo",
        OrderStatus.Ready => "Pronto para retirada/entrega",
        OrderStatus.Dispatched => "Saiu para entrega",
        OrderStatus.Completed => "Entregue / Concluído",
        OrderStatus.Cancelled => "Cancelado",
        _ => st.ToString()
    };

    private static async Task<(string? PixKey, bool AutoOpenCloseBySchedule)> LoadStoreOpsSummaryAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        CancellationToken ct)
    {
        var setting = await repo.FindByKeyAsync($"store_ops:{tenantId:N}", ct);
        if (setting is null || string.IsNullOrWhiteSpace(setting.Value))
            return (null, true);
        try
        {
            using var doc = JsonDocument.Parse(setting.Value);
            string? pixKey = null;
            var autoSchedule = true;
            if (doc.RootElement.TryGetProperty("pixKey", out var pEl) && pEl.ValueKind == JsonValueKind.String)
            {
                var v = pEl.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(v)) pixKey = v;
            }
            if (doc.RootElement.TryGetProperty("autoOpenCloseBySchedule", out var aEl) &&
                (aEl.ValueKind == JsonValueKind.False || aEl.ValueKind == JsonValueKind.True))
            {
                autoSchedule = aEl.GetBoolean();
            }
            return (pixKey, autoSchedule);
        }
        catch
        {
            return (null, true);
        }
    }

    private static string NormalizeDigits(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? string.Empty : new string(raw.Where(char.IsDigit).ToArray());

    private static string SerializeResult(object data) => JsonSerializer.Serialize(data, JsonOpts);

    private static JsonDocument SafeParseJson(string raw)
    {
        try { return JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw); }
        catch { return JsonDocument.Parse("{}"); }
    }

    private static string? GetStr(JsonElement el, string prop) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static int? GetInt(JsonElement el, string prop) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v) ? v : null;

    private static decimal? GetDec(JsonElement el, string prop) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var v) ? v : null;

    private static bool GetBool(JsonElement el, string prop) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.True;

    private static object[] BuildOpenAiToolSpecs()
    {
        var specs = BuildToolDefinitions();
        return specs.Select(s => new
        {
            type = "function",
            function = new
            {
                name = s.Name,
                description = s.Description,
                parameters = new
                {
                    type = "object",
                    properties = s.Properties,
                    required = s.Required
                }
            }
        }).ToArray<object>();
    }

    private static object[] BuildAnthropicToolSpecs()
    {
        var specs = BuildToolDefinitions();
        return specs.Select(s => new
        {
            name = s.Name,
            description = s.Description,
            input_schema = new
            {
                type = "object",
                properties = s.Properties,
                required = s.Required
            }
        }).ToArray<object>();
    }

    private static object[] BuildGeminiToolDeclarations()
    {
        var specs = BuildToolDefinitions();
        return specs.Select(s => new
        {
            name = s.Name,
            description = s.Description,
            parameters = new
            {
                type = "OBJECT",
                properties = s.Properties,
                required = s.Required
            }
        }).ToArray<object>();
    }

    private sealed record ToolSpec(string Name, string Description, Dictionary<string, object> Properties, string[] Required);

    private static List<ToolSpec> BuildToolDefinitions() =>
    [
        new("consultar_categorias", "Lista as categorias ativas do cardápio real da loja, status aberta/fechada e opções de Monte seu Açaí/combos.", new(), []),
        new("consultar_produtos", "Busca produtos reais do cardápio por categoria, palavra-chave, promoções, mais vendidos ou orçamento.", new()
        {
            ["categoria"] = new { type = "string", description = "Nome parcial ou exato da categoria." },
            ["busca"] = new { type = "string", description = "Termo de busca (nome, sabor, ingrediente)." },
            ["apenas_promocoes"] = new { type = "boolean", description = "Quando true, retorna apenas produtos em promoção." },
            ["mais_vendidos"] = new { type = "boolean", description = "Quando true, ordena pelos itens reais mais vendidos da loja." },
            ["orcamento_maximo"] = new { type = "number", description = "Orçamento máximo em reais informado pelo cliente." }
        }, []),
        new("enviar_foto_produto", "Envia a foto real cadastrada do produto para o cliente no WhatsApp.", new()
        {
            ["produto_id"] = new { type = "string", description = "GUID do produto (preferencial)." },
            ["produto_nome"] = new { type = "string", description = "Nome do produto caso não tenha o ID." },
            ["legenda"] = new { type = "string", description = "Legenda opcional curta." }
        }, []),
        new("obter_link_loja", "Retorna o link oficial clicável do cardápio digital desta loja.", new(), []),
        new("ver_carrinho", "Mostra itens, quantidades, descontos, taxa de entrega e total atual do carrinho deste cliente.", new(), []),
        new("adicionar_ao_carrinho", "Adiciona um produto ou combo ao carrinho do cliente, validando tamanho/variação e adicionais obrigatórios.", new()
        {
            ["produto_id_ou_nome"] = new { type = "string", description = "GUID ou nome do produto." },
            ["combo_id"] = new { type = "string", description = "GUID do combo quando for adicionar combo." },
            ["quantidade"] = new { type = "integer", description = "Quantidade desejada (padrão 1)." },
            ["variacao_nome_ou_id"] = new { type = "string", description = "Tamanho ou variação escolhida pelo cliente." },
            ["adicionais"] = new { type = "array", items = new { type = "string" }, description = "Lista com nomes ou IDs dos adicionais escolhidos." },
            ["observacoes"] = new { type = "string", description = "Observações do cliente." }
        }, ["produto_id_ou_nome"]),
        new("atualizar_item_carrinho", "Altera a quantidade de um item já presente no carrinho.", new()
        {
            ["item_id_ou_nome"] = new { type = "string", description = "ID ou nome do item no carrinho." },
            ["nova_quantidade"] = new { type = "integer", description = "Nova quantidade (>= 1)." }
        }, ["item_id_ou_nome", "nova_quantidade"]),
        new("remover_item_carrinho", "Remove um item do carrinho do cliente.", new()
        {
            ["item_id_ou_nome"] = new { type = "string", description = "ID ou nome do item a remover." }
        }, ["item_id_ou_nome"]),
        new("aplicar_cupom", "Valida e aplica um cupom de desconto real da loja no carrinho.", new()
        {
            ["codigo_cupom"] = new { type = "string", description = "Código do cupom informado pelo cliente." }
        }, ["codigo_cupom"]),
        new("calcular_frete", "Calcula frete e prazo usando a política real de delivery da loja ou configura retirada grátis.", new()
        {
            ["modo_entrega"] = new { type = "string", description = "'Entrega' ou 'Retirada'." },
            ["bairro_ou_zona"] = new { type = "string", description = "Bairro ou zona informada." },
            ["cep"] = new { type = "string", description = "CEP de entrega (8 dígitos)." },
            ["endereco_texto"] = new { type = "string", description = "Endereço completo informado pelo cliente." }
        }, ["modo_entrega"]),
        new("consultar_formas_pagamento_e_pix", "Retorna formas de pagamento aceitas, chave PIX real da loja e código PIX Copia e Cola atual.", new(), []),
        new("confirmar_e_registrar_pedido", "Registra o pedido definitivo do cliente na loja SOMENTE após confirmação explícita do cliente ao resumo.", new()
        {
            ["cliente_nome"] = new { type = "string", description = "Nome do cliente." },
            ["modo_entrega"] = new { type = "string", description = "'Entrega' ou 'Retirada'." },
            ["endereco_completo"] = new { type = "string", description = "Endereço completo quando Entrega." },
            ["bairro"] = new { type = "string", description = "Bairro quando Entrega." },
            ["cep"] = new { type = "string", description = "CEP quando Entrega." },
            ["forma_pagamento"] = new { type = "string", description = "PIX, Cartão de Crédito, Cartão de Débito ou Dinheiro." },
            ["troco_para"] = new { type = "number", description = "Valor para troco em reais quando pagamento em Dinheiro." },
            ["confirmacao_explicita_cliente"] = new { type = "boolean", description = "True SOMENTE quando o cliente já confirmou expressamente fechar o pedido." }
        }, ["confirmacao_explicita_cliente"]),
        new("consultar_status_pedido", "Consulta o status real de um pedido do cliente por número ou telefone.", new()
        {
            ["numero_pedido"] = new { type = "string", description = "Número do pedido (ex: #0001)." }
        }, []),
        new("transferir_para_atendente_humano", "Transfere a conversa atual para um atendente humano da loja.", new()
        {
            ["motivo"] = new { type = "string", description = "Motivo breve da transferência." }
        }, [])
    ];

    public sealed class AgentConversationState
    {
        public string? LastCategoryName { get; set; }
        public Guid? PendingVariationProductId { get; set; }
        public string? PendingFulfillmentMode { get; set; }
        public string? PendingAddress { get; set; }
        public string? PendingNeighborhood { get; set; }
        public string? PendingZipCode { get; set; }
        public string? PendingPaymentMethod { get; set; }
        public decimal? PendingChangeForAmount { get; set; }
        public bool AwaitingOrderConfirmation { get; set; }
        public string? LastOrderNumber { get; set; }
        public DateTimeOffset? LastOrderCreatedAtUtc { get; set; }
        public bool GreetedInSession { get; set; }
        public bool ReturningCustomerWelcomed { get; set; }
        public bool HasPriorCompletedSession { get; set; }
        public bool ClosedNoticeSent { get; set; }
        public string? ClosedNoticeDateYmd { get; set; }
        public bool ViewedMenuInSession { get; set; }
        public DateTimeOffset? MenuViewedAtUtc { get; set; }
        public DateTimeOffset? LastCustomerMessageAtUtc { get; set; }
        public DateTimeOffset? LastAgentReplyAtUtc { get; set; }
        public bool InactivityFollowUpSent { get; set; }
        public DateTimeOffset? InactivityFollowUpSentAtUtc { get; set; }
        public bool InactivityAutoClosed { get; set; }
        public DateTimeOffset? InactivityAutoClosedAtUtc { get; set; }
    }

    private sealed class TurnContext(
        SalesAgentTurnRequest request,
        Tenant tenant,
        string phoneDigits,
        string menuUrl,
        DateTimeOffset utcNow,
        BotTrainingBundleDto training,
        string attendantName,
        bool isKnownReturningCustomer,
        StoreBrandingSnapshot? branding,
        IReadOnlyList<StoreOperatingHoursEntry> operatingSchedule,
        bool isOpenNow,
        string statusDetail,
        List<Category> categories,
        List<Product> products,
        List<ModifierGroup> modifierGroups,
        List<Combo> combos,
        List<Promotion> promotions,
        IReadOnlyList<AcaiCupSize> acaiCupSizes,
        IReadOnlyList<AcaiBaseFlavor> acaiBaseFlavors,
        IReadOnlyList<AcaiFreeTopping> acaiFreeToppings,
        IReadOnlyList<AcaiPaidAddon> acaiPaidAddons,
        DeliveryPolicy? deliveryPolicy,
        List<Coupon> coupons,
        IReadOnlyDictionary<Guid, int> salesCounts,
        List<Order> customerOrders,
        string? pixKey,
        string cartSessionKey,
        ShoppingCart? cart,
        AgentConversationState state)
    {
        public SalesAgentTurnRequest Request { get; } = request;
        public Tenant Tenant { get; } = tenant;
        public string PhoneDigits { get; } = phoneDigits;
        public string MenuUrl { get; } = menuUrl;
        public DateTimeOffset UtcNow { get; } = utcNow;
        public BotTrainingBundleDto Training { get; } = training;
        public string AttendantName { get; } = attendantName;
        public bool IsKnownReturningCustomer { get; } = isKnownReturningCustomer;
        public StoreBrandingSnapshot? Branding { get; } = branding;
        public IReadOnlyList<StoreOperatingHoursEntry> OperatingSchedule { get; } = operatingSchedule;
        public bool IsOpenNow { get; } = isOpenNow;
        public string StatusDetail { get; } = statusDetail;
        public List<Category> Categories { get; } = categories;
        public List<Product> Products { get; } = products;
        public List<ModifierGroup> ModifierGroups { get; } = modifierGroups;
        public List<Combo> Combos { get; } = combos;
        public List<Promotion> Promotions { get; } = promotions;
        public IReadOnlyList<AcaiCupSize> AcaiCupSizes { get; } = acaiCupSizes;
        public IReadOnlyList<AcaiBaseFlavor> AcaiBaseFlavors { get; } = acaiBaseFlavors;
        public IReadOnlyList<AcaiFreeTopping> AcaiFreeToppings { get; } = acaiFreeToppings;
        public IReadOnlyList<AcaiPaidAddon> AcaiPaidAddons { get; } = acaiPaidAddons;
        public DeliveryPolicy? DeliveryPolicy { get; } = deliveryPolicy;
        public List<Coupon> Coupons { get; } = coupons;
        public IReadOnlyDictionary<Guid, int> SalesCounts { get; } = salesCounts;
        public List<Order> CustomerOrders { get; } = customerOrders;
        public string? PixKey { get; } = pixKey;
        public string CartSessionKey { get; } = cartSessionKey;
        public ShoppingCart? Cart { get; set; } = cart;
        public AgentConversationState State { get; } = state;
        public HashSet<string> SentPhotoProductIds { get; } = new();
        public List<string> SentImageUrls { get; } = new();
        public bool RequestedHumanHandoff { get; set; }
        public bool RequestedSessionClose { get; set; }
        public string? HandoffReason { get; set; }
        public string? CreatedOrderNumber { get; set; }
        public decimal? CreatedOrderTotal { get; set; }
        public decimal? CreatedOrderDeliveryFee { get; set; }
        public decimal? CreatedOrderDiscount { get; set; }
        public string? LastLlmFailureDetail { get; set; }
    }

    private static DateTimeOffset ConvertToBrazilTime(DateTimeOffset utcNow)
    {
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(
                OperatingSystem.IsWindows() ? "E. South America Standard Time" : "America/Sao_Paulo");
            return TimeZoneInfo.ConvertTime(utcNow, tz);
        }
        catch
        {
            return utcNow.ToOffset(TimeSpan.FromHours(-3));
        }
    }

    private static bool IsExplicitManagerOrHumanRequest(string? text)
    {
        var norm = PitakoBotTrainingHelper.NormalizeSearchText(text);
        if (string.IsNullOrWhiteSpace(norm)) return false;
        return norm.Contains("gerente", StringComparison.Ordinal)
            || norm.Contains("responsavel", StringComparison.Ordinal)
            || norm.Contains("falar com atendente", StringComparison.Ordinal)
            || norm.Contains("atendente humano", StringComparison.Ordinal)
            || norm.Contains("falar com humano", StringComparison.Ordinal)
            || norm.Contains("ouvidoria", StringComparison.Ordinal);
    }

    private static (string TodayWindow, string WeeklySummary, string NextOpen) BuildScheduleSummary(TurnContext ctx)
    {
        var nowSp = ConvertToBrazilTime(ctx.UtcNow);
        var todayIdx = (int)nowSp.DayOfWeek;
        string DayPt(int d) => d switch
        {
            0 => "Domingo",
            1 => "Segunda",
            2 => "Terça",
            3 => "Quarta",
            4 => "Quinta",
            5 => "Sexta",
            6 => "Sábado",
            _ => "Dia"
        };

        var todayEntry = ctx.OperatingSchedule.FirstOrDefault(s => s.DayOfWeek == todayIdx);
        var todayWindow = todayEntry is not null && todayEntry.IsOpen
            ? $"das {todayEntry.OpenTime} às {todayEntry.CloseTime}"
            : "fechada hoje";

        var nextOpen = string.Empty;
        if (!ctx.IsOpenNow)
        {
            for (var offset = 0; offset < 7; offset++)
            {
                var probeDay = (todayIdx + offset) % 7;
                var entry = ctx.OperatingSchedule.FirstOrDefault(s => s.DayOfWeek == probeDay && s.IsOpen);
                if (entry is null) continue;
                if (offset == 0 && TimeSpan.TryParse(entry.OpenTime, out var openTs) && nowSp.TimeOfDay < openTs)
                {
                    nextOpen = $"Hoje abrimos às {entry.OpenTime} e funcionamos até {entry.CloseTime}.";
                    break;
                }
                if (offset > 0)
                {
                    nextOpen = $"Abrimos {(offset == 1 ? "amanhã" : DayPt(probeDay))} das {entry.OpenTime} às {entry.CloseTime}.";
                    break;
                }
            }
        }

        var weeklyLines = ctx.OperatingSchedule
            .OrderBy(s => s.DayOfWeek)
            .Select(s => $"  - {DayPt(s.DayOfWeek)}: {(s.IsOpen ? $"{s.OpenTime} às {s.CloseTime}" : "Fechado")}");
        var weeklySummary = string.Join("\n", weeklyLines);
        return (todayWindow, weeklySummary, nextOpen);
    }

    private static void MarkTurnCompletionFlags(TurnContext ctx, string replyText, string todaySpYmd)
    {
        ctx.State.GreetedInSession = true;
        ctx.State.LastAgentReplyAtUtc = ctx.UtcNow;
        if (ctx.IsKnownReturningCustomer)
            ctx.State.ReturningCustomerWelcomed = true;

        var normReply = PitakoBotTrainingHelper.NormalizeSearchText(replyText);
        if (!ctx.IsOpenNow && (normReply.Contains("fechad", StringComparison.Ordinal) || normReply.Contains("ainda nao estamos abert", StringComparison.Ordinal) || normReply.Contains("abrimos as", StringComparison.Ordinal)))
        {
            ctx.State.ClosedNoticeSent = true;
            ctx.State.ClosedNoticeDateYmd = todaySpYmd;
        }
        if (normReply.Contains("cardapio", StringComparison.Ordinal) || replyText.Contains(ctx.MenuUrl, StringComparison.OrdinalIgnoreCase))
        {
            ctx.State.ViewedMenuInSession = true;
            ctx.State.MenuViewedAtUtc ??= ctx.UtcNow;
        }
        if (ctx.RequestedSessionClose)
        {
            ctx.State.HasPriorCompletedSession = true;
        }
    }
}
