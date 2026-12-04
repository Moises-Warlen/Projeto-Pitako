using System.Text.Json;
using Pitako.Api.Endpoints;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Domain;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Domain;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Time;

namespace Pitako.Api.Services;

public sealed record InactivitySweepSummary(int FollowUpsSent, int SessionsClosed);

/// <summary>
/// Worker multiempresa em segundo plano que envia 1 único follow-up leve (4 min) após visualização
/// do cardápio/interação sem resposta e encerra conversas ociosas (~20 min), usando flags anti-repetição.
/// </summary>
public sealed class WhatsAppInactivityWorkerService(
    IServiceScopeFactory scopeFactory,
    IClock clock,
    ILogger<WhatsAppInactivityWorkerService> logger) : BackgroundService
{
    private static readonly TimeSpan FollowUpThreshold = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan AutoCloseThreshold = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan ScanWindowLimit = TimeSpan.FromDays(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessInactivitySweepAsync(scopeFactory, clock.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Erro no ciclo de acompanhamento/encerramento de inatividade do WhatsApp.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public static async Task<InactivitySweepSummary> ProcessInactivitySweepAsync(
        IServiceScopeFactory scopeFactory,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        using var rootScope = scopeFactory.CreateScope();
        var tenantRepo = rootScope.ServiceProvider.GetRequiredService<ITenantRepository>();
        var tenants = (await tenantRepo.ListAllAsync(ct))
            .Where(t => t.Status is TenantStatus.Trial or TenantStatus.Active)
            .ToList();

        var followUps = 0;
        var closed = 0;

        foreach (var tenant in tenants)
        {
            if (ct.IsCancellationRequested)
                break;

            using var tenantScope = scopeFactory.CreateScope();
            var sp = tenantScope.ServiceProvider;
            var setter = sp.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenant.Id, TenantResolutionSource.BackgroundJob);

            var channelRepo = sp.GetRequiredService<IWhatsAppChannelConfigRepository>();
            var convRepo = sp.GetRequiredService<IWhatsAppConversationRepository>();
            var settingRepo = sp.GetRequiredService<IGlobalSettingRepository>();
            var protector = sp.GetRequiredService<IWhatsAppSecretProtector>();
            var config = sp.GetRequiredService<IConfiguration>();
            var inboxNotifier = sp.GetRequiredService<IInboxRealtimeNotifier>();

            var channels = await channelRepo.ListAllAsync(ct);
            var channel = channels.FirstOrDefault();
            if (channel is null || !channel.IsActive || channel.AutoReplyMode == WhatsAppAutoReplyMode.HumanOnly)
                continue;

            if (!await IsAiBotEnabledAsync(settingRepo, tenant.Id, ct))
                continue;

            var inbox = await convRepo.ListInboxAsync(ct);
            var candidates = inbox
                .Where(c => !c.IsDeleted &&
                            !c.IsArchived &&
                            c.Status == WhatsAppConversationStatus.OpenBot &&
                            (utcNow - c.LastInteractionAtUtc) >= FollowUpThreshold &&
                            (utcNow - c.LastInteractionAtUtc) <= ScanWindowLimit)
                .ToList();

            if (candidates.Count == 0)
                continue;

            var training = await PitakoBotTrainingHelper.LoadTrainingAsync(settingRepo, tenant.Id, ct, tenant, null);
            var attendantName = PitakoBotTrainingHelper.ResolveEffectiveAttendantName(training.AttendantName, null, tenant.TradeName);
            var (bridgeCfg, bridgeKey, _) = await PitakoBotTrainingHelper.LoadBridgeConfigAsync(
                settingRepo, protector, config, tenant.Id, tenant.Slug, ct);
            var hasBridge = !string.IsNullOrWhiteSpace(bridgeCfg.BridgeUrl) && !string.IsNullOrWhiteSpace(bridgeKey);

            foreach (var conv in candidates)
            {
                var convLock = PitakoWhatsAppSalesAgentService.GetConversationLock(tenant.Id, conv.CustomerPhone);
                await convLock.WaitAsync(ct);
                try
                {
                    var freshConv = await convRepo.FindByIdAsync(conv.Id, ct);
                    if (freshConv is null || freshConv.IsDeleted || freshConv.IsArchived || freshConv.Status != WhatsAppConversationStatus.OpenBot)
                        continue;

                    var lastInbound = freshConv.Messages
                        .Where(m => m.Direction == WhatsAppMessageDirection.Inbound)
                        .MaxBy(m => m.SentAtUtc)?.SentAtUtc;
                    var lastOutbound = freshConv.Messages
                        .Where(m => m.Direction != WhatsAppMessageDirection.Inbound)
                        .MaxBy(m => m.SentAtUtc)?.SentAtUtc;

                    // Só dispara inatividade se nós enviamos a última mensagem e estamos aguardando resposta do cliente
                    if (!lastInbound.HasValue || !lastOutbound.HasValue || lastOutbound.Value < lastInbound.Value)
                        continue;

                    var state = await PitakoWhatsAppSalesAgentService.LoadAgentStateAsync(settingRepo, tenant.Id, freshConv.CustomerPhone, ct);
                    var idleSinceCustomer = utcNow - lastInbound.Value;
                    var idleSinceOutbound = utcNow - lastOutbound.Value;

                    if (idleSinceCustomer >= AutoCloseThreshold && !state.InactivityAutoClosed)
                    {
                        var closeText = $"Obrigado pelo contato com a *{tenant.TradeName}*! Como ficamos um tempinho sem resposta, vou encerrar este atendimento por aqui. Se precisar de qualquer coisa ou quiser pedir mais tarde, é só me chamar novamente! 😊";
                        var (delivered, errDetail) = await TryDeliverBridgeTextAsync(hasBridge, bridgeCfg, bridgeKey, freshConv.CustomerPhone, closeText, ct);

                        freshConv.RecordOutbound(
                            WhatsAppMessageDirection.OutboundTraditionalBot,
                            null,
                            closeText,
                            delivered,
                            delivered ? null : errDetail,
                            groundedByFacts: true,
                            utcNow);
                        freshConv.Resolve(utcNow, null, $"{attendantName} (Inatividade)", autoArchive: true);
                        await convRepo.SaveChangesAsync(ct);

                        state.InactivityAutoClosed = true;
                        state.InactivityAutoClosedAtUtc = utcNow;
                        state.HasPriorCompletedSession = true;
                        state.LastAgentReplyAtUtc = utcNow;
                        await PitakoWhatsAppSalesAgentService.SaveAgentStateAsync(settingRepo, tenant.Id, freshConv.CustomerPhone, state, utcNow, ct);

                        await inboxNotifier.NotifyAsync(new InboxRealtimeNotification(
                            tenant.Id, freshConv.Id, freshConv.CustomerPhone, freshConv.Status, freshConv.LastMessagePreview, utcNow), ct);
                        closed++;
                    }
                    else if (idleSinceOutbound >= FollowUpThreshold &&
                             idleSinceCustomer < AutoCloseThreshold &&
                             !state.InactivityFollowUpSent)
                    {
                        var viewedMenu = state.ViewedMenuInSession || freshConv.Messages.Any(m =>
                            m.Direction != WhatsAppMessageDirection.Inbound &&
                            (m.ContentText.Contains("cardápio", StringComparison.OrdinalIgnoreCase) ||
                             m.ContentText.Contains("/loja/", StringComparison.OrdinalIgnoreCase)));

                        var followUpText = viewedMenu
                            ? "Olha, eu vi que você olhou o nosso cardápio 😊 Ficou alguma dúvida ou gostaria de alguma informação para fazer seu pedido?"
                            : $"Oi! Só passando rapidinho por aqui para saber se ficou com alguma dúvida ou se posso te ajudar em algo na *{tenant.TradeName}* 😊";

                        var (delivered, errDetail) = await TryDeliverBridgeTextAsync(hasBridge, bridgeCfg, bridgeKey, freshConv.CustomerPhone, followUpText, ct);

                        freshConv.RecordOutbound(
                            WhatsAppMessageDirection.OutboundTraditionalBot,
                            null,
                            followUpText,
                            delivered,
                            delivered ? null : errDetail,
                            groundedByFacts: true,
                            utcNow);
                        await convRepo.SaveChangesAsync(ct);

                        state.InactivityFollowUpSent = true;
                        state.InactivityFollowUpSentAtUtc = utcNow;
                        state.LastAgentReplyAtUtc = utcNow;
                        await PitakoWhatsAppSalesAgentService.SaveAgentStateAsync(settingRepo, tenant.Id, freshConv.CustomerPhone, state, utcNow, ct);

                        await inboxNotifier.NotifyAsync(new InboxRealtimeNotification(
                            tenant.Id, freshConv.Id, freshConv.CustomerPhone, freshConv.Status, freshConv.LastMessagePreview, utcNow), ct);
                        followUps++;
                    }
                }
                finally
                {
                    convLock.Release();
                }
            }
        }

        return new InactivitySweepSummary(followUps, closed);
    }

    private static async Task<bool> IsAiBotEnabledAsync(IGlobalSettingRepository settingRepo, Guid tenantId, CancellationToken ct)
    {
        var raw = await settingRepo.FindByKeyAsync($"wa_ops:{tenantId:N}", ct);
        if (raw is null || string.IsNullOrWhiteSpace(raw.Value))
            return true;
        try
        {
            using var doc = JsonDocument.Parse(raw.Value);
            if (doc.RootElement.TryGetProperty("aiEnabled", out var el) &&
                (el.ValueKind == JsonValueKind.False || el.ValueKind == JsonValueKind.True))
            {
                return el.GetBoolean();
            }
        }
        catch { }
        return true;
    }

    private static async Task<(bool Delivered, string? Detail)> TryDeliverBridgeTextAsync(
        bool hasBridge,
        WhatsAppBridgeConfig cfg,
        string? bridgeKey,
        string customerPhone,
        string text,
        CancellationToken ct)
    {
        if (!hasBridge || string.IsNullOrWhiteSpace(bridgeKey))
            return (true, null);

        var (sent, detail) = await PitakoBotTrainingHelper.SendEvolutionTextAsync(
            cfg.BridgeUrl,
            bridgeKey,
            cfg.InstanceName,
            customerPhone,
            text,
            ct);
        return (sent, detail);
    }
}
