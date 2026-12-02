using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pitako.Api.Endpoints;
using Pitako.Api.Realtime;
using Pitako.Api.Services;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Application.Services;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Security.Application.Services;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Domain;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Time;

namespace Pitako.Api.Bootstrap;

public sealed record SaasBillingSweepSummary(
    int NewlyOverdueInvoices,
    int WarningsSentToday,
    int AutoBlockedSubscriptions,
    int AutoBlockedStores,
    int TrialExpiredBlocked,
    int IssuedRecurringInvoices = 0,
    int AutoChargesGenerated = 0,
    int AutoCardPaymentsSettled = 0);

/// <summary>
/// Executa varredura diária de assinaturas SaaS em fuso BRT (America/Sao_Paulo):
/// - Emissão pré-vencimento (D-10) idempotente de faturas recorrentes + geração automática no gateway (PIX/Link ou Cartão Tokenizado);
/// - Aviso diário por e-mail (com Link/PIX Copia-e-Cola) + in-app na régua (D-10, D-7, D-3, D-0 até o bloqueio);
/// - Vencido há D+N dias (carência da assinatura ou padrão 2d): bloqueia assinatura + lojas, revoga sessões/SignalR e envia e-mail;
/// - Plano Free Teste 7 dias: envia aviso diário e bloqueia automático ao expirar (renovável só pelo Admin Master).
/// </summary>
public sealed class SaasBillingLifecycleCoordinator(
    ISubscriptionRepository subRepo,
    IMasterCustomerRepository customerRepo,
    ICommercialPlanRepository planRepo,
    ITenantRepository tenantRepo,
    IGlobalSettingRepository settingRepo,
    IBillingNotificationRepository notificationRepo,
    ISaasBillingGateway gatewayService,
    SaasFinanceService saasFinanceSvc,
    UserAuthorizationService userAuthService,
    PitakoRealtimeConnectionRegistry realtimeRegistry,
    PitakoEmailService emailSvc,
    IConfiguration configuration,
    IClock clock)
{
    private static readonly TimeZoneInfo SaoPauloTimeZone = ResolveSaoPauloTimeZone();

    private static TimeZoneInfo ResolveSaoPauloTimeZone()
    {
        foreach (var id in new[] { "America/Sao_Paulo", "E. South America Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("BRT", TimeSpan.FromHours(-3), "Horário de Brasília (BRT)", "BRT");
    }

    private static DateTimeOffset ToBrt(DateTimeOffset utcNow) => TimeZoneInfo.ConvertTime(utcNow, SaoPauloTimeZone);

    public async Task<SaasBillingSweepSummary> RunSweepAsync(
        int gracePeriodDaysBeforeBlock = 2,
        CancellationToken ct = default) =>
        await RunSweepAsync(gracePeriodDaysBeforeBlock, blockExpiredTrials: true, ct);

    public async Task<SaasBillingSweepSummary> RunSweepAsync(
        int gracePeriodDaysBeforeBlock,
        bool blockExpiredTrials,
        CancellationToken ct = default)
    {
        if (string.Equals(configuration["Billing:AutoSweepEnabled"], "false", StringComparison.OrdinalIgnoreCase))
            return new SaasBillingSweepSummary(0, 0, 0, 0, 0, 0);

        var utcNow = clock.UtcNow;
        var brtNow = ToBrt(utcNow);
        var todayKey = brtNow.ToString("yyyyMMdd");
        var subs = await subRepo.ListAllAsync(ct);
        var customers = (await customerRepo.ListAllAsync(ct)).ToDictionary(c => c.Id);
        var plans = (await planRepo.ListAllAsync(false, ct)).ToDictionary(p => p.Id);
        var tenants = await tenantRepo.ListAllAsync(ct);
        var gatewayCfg = await gatewayService.GetSettingsAsync(ct);

        var newlyOverdue = 0;
        var issuedRecurring = 0;
        var autoChargesGenerated = 0;
        var autoCardSettled = 0;
        var warningsSent = 0;
        var blockedSubs = 0;
        var blockedStores = 0;
        var trialExpiredBlocked = 0;
        var suspendedTenantsToRevoke = new List<(Guid TenantId, string Reason)>();

        foreach (var sub in subs)
        {
            if (sub.Status is SubscriptionStatus.Cancelled)
                continue;

            customers.TryGetValue(sub.CustomerAccountId, out var cust);
            plans.TryGetValue(sub.PlanId, out var plan);
            var customerName = cust?.Name ?? "Cliente PITAKO";
            var customerEmail = cust?.BillingEmail;

            // Emissão automática pré-vencimento (D-10) com idempotência por período
            SubscriptionInvoice? newlyIssued = null;
            if (plan is not null && !plan.Code.Contains("enterprise", StringComparison.OrdinalIgnoreCase))
            {
                newlyIssued = sub.EnsureRecurringInvoiceForPeriod(plan, utcNow, leadDays: 10);
                if (newlyIssued is not null)
                    issuedRecurring++;
            }

            // Geração automática de cobrança no gateway (PIX/Link/Boleto D-10 ou débito automático no cartão no vencimento)
            if (sub.Status is SubscriptionStatus.Active or SubscriptionStatus.PastDue && gatewayCfg.Enabled)
            {
                foreach (var openInv in sub.Invoices.Where(i => i.Status is InvoiceStatus.Pending or InvoiceStatus.Overdue).OrderBy(i => i.DueDateUtc))
                {
                    var isCardSubscription =
                        string.Equals(sub.BillingPaymentMode, "RecurringCreditCard", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(sub.RecurringCardTokenId) &&
                        !string.IsNullOrWhiteSpace(gatewayCfg.ApiKey);
                    var shouldAttemptCardNow = isCardSubscription && openInv.DueDateUtc <= utcNow.AddDays(1);

                    if (shouldAttemptCardNow)
                    {
                        var cardCharge = await gatewayService.CreateChargeAsync(new SaasChargeRequest(
                            openInv.Id,
                            sub.Id,
                            sub.CustomerAccountId,
                            customerName,
                            cust?.DocumentNumber ?? "",
                            customerEmail ?? "financeiro@pitako.com.br",
                            openInv.Amount.Amount,
                            openInv.Amount.Currency,
                            openInv.DueDateUtc,
                            $"Assinatura PITAKO {openInv.ReferencePeriod}",
                            "RecurringCreditCard",
                            sub.GatewayCustomerId,
                            sub.RecurringCardTokenId), gatewayCfg, ct);

                        if (cardCharge.IsSuccess && cardCharge.Value.ChargedImmediately)
                        {
                            var payMethod = cardCharge.Value.PaymentMethod ?? $"Cartão Recorrente ({sub.RecurringCardBrand ?? "Gateway"})";
                            if (sub.RegisterPayment(openInv.Id, utcNow, cardCharge.Value.ExternalChargeId, payMethod).IsSuccess)
                            {
                                cust?.Activate();
                                if (plan is not null && openInv.DueDateUtc >= sub.CurrentPeriodEndUtc.AddDays(-1))
                                    sub.RenewPaidPeriod(plan.BillingCycle, utcNow);

                                await saasFinanceSvc.ReconcilePaidInvoiceAsync(
                                    openInv,
                                    customerName,
                                    sub.CustomerAccountId,
                                    Guid.Empty,
                                    payMethod,
                                    null,
                                    ct);

                                if (!string.IsNullOrWhiteSpace(customerEmail))
                                {
                                    await emailSvc.SendAsync(
                                        customerEmail,
                                        $"Pagamento recorrente confirmado — Fatura {openInv.ReferencePeriod}",
                                        $"Olá {customerName}!\n\nSua mensalidade do plano {plan?.Name ?? "PITAKO"} ({openInv.ReferencePeriod}, R$ {openInv.Amount.Amount:0.00}) foi cobrada automaticamente no cartão final {sub.RecurringCardLast4 ?? "••••"} e sua assinatura foi renovada.",
                                        kind: "BillingCardPaid",
                                        ct: ct);
                                }
                                await notificationRepo.AddAsync(BillingNotificationRecord.CreateInAppNotice(
                                    sub.Id, openInv.Id, sub.CustomerAccountId, "BillingCardPaid", todayKey,
                                    $"{customerName}: pagamento no cartão recorrente confirmado", openInv.ReferencePeriod, utcNow), ct);
                                autoCardSettled++;
                                continue;
                            }
                        }
                    }

                    // Se ainda não possui cobrança PIX/Link no gateway (ex: recém-emitida D-10 ou fallback se cartão não fechou), gera agora.
                    if (string.IsNullOrWhiteSpace(openInv.PaymentGatewayReference))
                    {
                        var pixCharge = await gatewayService.CreateChargeAsync(new SaasChargeRequest(
                            openInv.Id,
                            sub.Id,
                            sub.CustomerAccountId,
                            customerName,
                            cust?.DocumentNumber ?? "",
                            customerEmail ?? "financeiro@pitako.com.br",
                            openInv.Amount.Amount,
                            openInv.Amount.Currency,
                            openInv.DueDateUtc,
                            $"Assinatura PITAKO {openInv.ReferencePeriod}",
                            "PixOrBoleto",
                            sub.GatewayCustomerId,
                            null), gatewayCfg, ct);

                        if (pixCharge.IsSuccess)
                        {
                            var c = pixCharge.Value;
                            openInv.AttachGatewayCharge(c.Provider, c.ExternalChargeId, c.PaymentUrl, c.PixCopyPaste, c.BoletoDigitableLine);
                            autoChargesGenerated++;
                        }
                    }
                }
            }

            // Envia e-mail inicial D-10 assim que a fatura recorrente for emitida (já com PIX/Link anexado!)
            if (newlyIssued is not null &&
                newlyIssued.Status is InvoiceStatus.Pending or InvoiceStatus.Overdue &&
                await CanSendNoticeOnceAsync(sub.Id, "BillingInvoiceIssued", newlyIssued.ReferencePeriod, $"BILLING_ISSUED_{sub.Id}_{newlyIssued.ReferencePeriod}", ct))
            {
                var dueBrtIssued = ToBrt(newlyIssued.DueDateUtc);
                var bodySb = new StringBuilder();
                bodySb.AppendLine($"Olá {customerName}!");
                bodySb.AppendLine();
                bodySb.AppendLine($"Sua mensalidade da assinatura {plan?.Name ?? "PITAKO"} referente a {newlyIssued.ReferencePeriod} (R$ {newlyIssued.Amount.Amount:0.00}) foi gerada com vencimento em {dueBrtIssued:dd/MM/yyyy}.");
                AppendInvoicePaymentDetails(bodySb, newlyIssued, sub);
                var body = bodySb.ToString();

                if (!string.IsNullOrWhiteSpace(customerEmail))
                {
                    await emailSvc.SendAsync(
                        customerEmail,
                        $"Fatura {newlyIssued.ReferencePeriod} disponível — Vencimento {dueBrtIssued:dd/MM/yyyy}",
                        body,
                        kind: "BillingInvoiceIssued",
                        ct: ct);
                }

                await notificationRepo.AddAsync(BillingNotificationRecord.CreateInAppNotice(
                    sub.Id, newlyIssued.Id, sub.CustomerAccountId, "BillingInvoiceIssued", newlyIssued.ReferencePeriod,
                    $"{customerName}: fatura {newlyIssued.ReferencePeriod} emitida (D-10)", body, utcNow), ct);
                warningsSent++;
            }

            newlyOverdue += sub.RefreshOverdueInvoices(utcNow);

            // 1. Free Teste / Trialing
            if (sub.Status == SubscriptionStatus.Trialing)
            {
                var trialEnd = sub.TrialEndsAtUtc ?? sub.CurrentPeriodEndUtc;
                if (trialEnd <= utcNow)
                {
                    if (!blockExpiredTrials)
                        continue;

                    const string trialReason = "Período Free Teste de 7 dias expirado (renovável somente pelo Administrador Master).";
                    var suspendRes = sub.Suspend(trialReason, utcNow);
                    if (suspendRes.IsSuccess)
                    {
                        blockedSubs++;
                        trialExpiredBlocked++;
                        cust?.Suspend();
                        var newlySuspended = SuspendCustomerStores(tenants, sub.CustomerAccountId);
                        blockedStores += newlySuspended.Count;
                        foreach (var tid in newlySuspended)
                            suspendedTenantsToRevoke.Add((tid, trialReason));

                        var trialDateKey = $"{ToBrt(trialEnd):yyyyMMdd}";
                        if (await CanSendNoticeOnceAsync(sub.Id, "BillingTrialExpired", trialDateKey, $"BILLING_TRIAL_EXP_{sub.Id}_{trialDateKey}", ct))
                        {
                            var subject = "Seu período Free Teste de 7 dias expirou — Acesso suspenso";
                            var body = $"Olá {customerName}!\n\nSeu período de avaliação gratuita (Plano {plan?.Name ?? "Free Teste"}) encerrou em {ToBrt(trialEnd):dd/MM/yyyy} e o acesso foi bloqueado automaticamente.\n\nPara contratar um plano definitivo ou solicitar uma renovação excepcional do teste ao Administrador Master do SaaS, entre em contato com o suporte.";
                            if (!string.IsNullOrWhiteSpace(customerEmail))
                                await emailSvc.SendAsync(customerEmail, subject, body, kind: "BillingTrialExpired", ct: ct);

                            await notificationRepo.AddAsync(BillingNotificationRecord.CreateInAppNotice(
                                sub.Id, null, sub.CustomerAccountId, "BillingTrialExpired", trialDateKey,
                                $"{customerName}: Free Teste expirado e bloqueado", body, utcNow), ct);
                            sub.MarkDueNoticeSent($"TRIAL_EXP_{trialDateKey}", null, utcNow);
                            warningsSent++;
                        }
                    }
                    continue;
                }

                var daysLeftTrial = (int)Math.Ceiling((ToBrt(trialEnd).Date - brtNow.Date).TotalDays);
                if (daysLeftTrial <= 7 &&
                    await CanSendNoticeOnceAsync(sub.Id, "BillingExpiringWarning", todayKey, $"BILLING_DAILY_WARN_{sub.Id}_{todayKey}", ct))
                {
                    var subject = $"Aviso: faltam {Math.Max(1, daysLeftTrial)} dia(s) para expirar seu Free Teste";
                    var body = $"Olá {customerName}!\n\nFaltam {Math.Max(1, daysLeftTrial)} dia(s) para vencer seu período gratuito ({ToBrt(trialEnd):dd/MM/yyyy}).\n\nEscolha seu plano mensal, semestral ou anual com o time PITAKO para evitar interrupção do acesso.";
                    if (!string.IsNullOrWhiteSpace(customerEmail))
                        await emailSvc.SendAsync(customerEmail, subject, body, kind: "BillingExpiringWarning", ct: ct);

                    await notificationRepo.AddAsync(BillingNotificationRecord.CreateInAppNotice(
                        sub.Id, null, sub.CustomerAccountId, "BillingExpiringWarning", todayKey,
                        $"{customerName}: Free Teste vence em {Math.Max(1, daysLeftTrial)}d", body, utcNow), ct);
                    sub.MarkDueNoticeSent($"TRIAL_{todayKey}", null, utcNow);
                    warningsSent++;
                }
                continue;
            }

            // 2. Planos pagos ativos ou em atraso (Active / PastDue)
            if (sub.Status is SubscriptionStatus.Active or SubscriptionStatus.PastDue)
            {
                var oldestOpenInvoice = sub.Invoices
                    .Where(i => i.Status is InvoiceStatus.Overdue or InvoiceStatus.Pending)
                    .OrderBy(i => i.DueDateUtc)
                    .FirstOrDefault();

                var dueDate = oldestOpenInvoice?.DueDateUtc ?? sub.CurrentPeriodEndUtc;
                var effectiveGrace = sub.GracePeriodDays > 0 ? sub.GracePeriodDays : Math.Max(0, gracePeriodDaysBeforeBlock);
                var dueBrt = ToBrt(dueDate);

                if (dueDate.AddDays(effectiveGrace) <= utcNow)
                {
                    var blockReason = $"Bloqueio automático após {effectiveGrace} dias de vencimento em {dueBrt:dd/MM/yyyy}.";
                    var suspendRes = sub.Suspend(blockReason, utcNow);
                    if (suspendRes.IsSuccess)
                    {
                        blockedSubs++;
                        cust?.Suspend();
                        var newlySuspended = SuspendCustomerStores(tenants, sub.CustomerAccountId);
                        blockedStores += newlySuspended.Count;
                        foreach (var tid in newlySuspended)
                            suspendedTenantsToRevoke.Add((tid, blockReason));

                        var dueDateKey = $"{dueBrt:yyyyMMdd}";
                        if (await CanSendNoticeOnceAsync(sub.Id, "BillingAutoBlocked", dueDateKey, $"BILLING_BLOCKED_{sub.Id}_{dueDateKey}", ct))
                        {
                            var subject = "Acesso bloqueado automaticamente — Fatura vencida";
                            var body = $"Olá {customerName}!\n\nSua assinatura do plano {plan?.Name ?? "PITAKO"} venceu em {dueBrt:dd/MM/yyyy} e, após {effectiveGrace} dias sem confirmação de pagamento, o sistema bloqueou automaticamente o acesso às lojas.\n\nRegularize o pagamento junto ao financeiro do SaaS para reativação imediata.";
                            if (!string.IsNullOrWhiteSpace(customerEmail))
                                await emailSvc.SendAsync(customerEmail, subject, body, kind: "BillingAutoBlocked", ct: ct);

                            await notificationRepo.AddAsync(BillingNotificationRecord.CreateInAppNotice(
                                sub.Id, oldestOpenInvoice?.Id, sub.CustomerAccountId, "BillingAutoBlocked", dueDateKey,
                                $"{customerName}: bloqueado por inadimplência (D+{effectiveGrace})", body, utcNow), ct);
                            sub.MarkDueNoticeSent($"BLOCKED_{dueDateKey}", null, utcNow);
                            warningsSent++;
                        }
                    }
                    continue;
                }

                var daysUntilDue = (int)Math.Ceiling((dueBrt.Date - brtNow.Date).TotalDays);
                if (daysUntilDue <= 7 &&
                    await CanSendNoticeOnceAsync(sub.Id, "BillingExpiringWarning", todayKey, $"BILLING_DAILY_WARN_{sub.Id}_{todayKey}", ct))
                {
                    var noticeTag = daysUntilDue <= 0 ? "D-0" : daysUntilDue <= 3 ? "D-3" : "D-7";
                    var subject = daysUntilDue <= 0
                        ? "URGENTE: sua assinatura PITAKO venceu — pague hoje para evitar bloqueio"
                        : $"Aviso ({noticeTag}): faltam {Math.Max(1, daysUntilDue)} dia(s) para vencer sua assinatura PITAKO";

                    var bodySb = new StringBuilder();
                    bodySb.AppendLine(daysUntilDue <= 0
                        ? $"Olá {customerName}!\n\nSua assinatura do plano {plan?.Name ?? "PITAKO"} venceu em {dueBrt:dd/MM/yyyy}.\n\nSe o pagamento não for confirmado em até {effectiveGrace} dias após o vencimento, o sistema bloqueará o acesso automaticamente."
                        : $"Olá {customerName}!\n\nSua assinatura do plano {plan?.Name ?? "PITAKO"} vence em {dueBrt:dd/MM/yyyy} (faltam {daysUntilDue} dia(s)).\n\nRenove e confirme seu pagamento antes do vencimento para continuar operando sem bloqueios.");
                    AppendInvoicePaymentDetails(bodySb, oldestOpenInvoice, sub);
                    var body = bodySb.ToString();

                    if (!string.IsNullOrWhiteSpace(customerEmail))
                        await emailSvc.SendAsync(customerEmail, subject, body, kind: "BillingExpiringWarning", ct: ct);

                    await notificationRepo.AddAsync(BillingNotificationRecord.CreateInAppNotice(
                        sub.Id, oldestOpenInvoice?.Id, sub.CustomerAccountId, "BillingExpiringWarning", todayKey,
                        $"{customerName} [{noticeTag}]: {subject}", body, utcNow), ct);
                    sub.MarkDueNoticeSent($"{noticeTag}_{todayKey}", utcNow.AddDays(1), utcNow);
                    warningsSent++;
                }
            }
        }

        await subRepo.SaveChangesAsync(ct);
        if (blockedStores > 0)
            await tenantRepo.SaveChangesAsync(ct);
        await notificationRepo.SaveChangesAsync(ct);

        foreach (var (tid, reason) in suspendedTenantsToRevoke)
        {
            await userAuthService.RevokeAllTenantSessionsAsync(tid, actorUserId: null, reason, deactivateUsers: false, cancellationToken: ct);
            await realtimeRegistry.DisconnectTenantAsync(tid, reason, ct);
        }

        return new SaasBillingSweepSummary(
            newlyOverdue,
            warningsSent,
            blockedSubs,
            blockedStores,
            trialExpiredBlocked,
            issuedRecurring,
            autoChargesGenerated,
            autoCardSettled);
    }

    private static void AppendInvoicePaymentDetails(StringBuilder sb, SubscriptionInvoice? invoice, Subscription sub)
    {
        if (string.Equals(sub.BillingPaymentMode, "RecurringCreditCard", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(sub.RecurringCardTokenId))
        {
            sb.AppendLine();
            sb.AppendLine($"Modo configurado: Débito automático no cartão {sub.RecurringCardBrand ?? ""} final {sub.RecurringCardLast4 ?? "••••"} no dia do vencimento.");
        }

        if (invoice is null)
            return;

        if (!string.IsNullOrWhiteSpace(invoice.ExternalPaymentUrl))
        {
            sb.AppendLine();
            sb.AppendLine($"Link de pagamento: {invoice.ExternalPaymentUrl}");
        }
        if (!string.IsNullOrWhiteSpace(invoice.PixCopyPaste))
        {
            sb.AppendLine();
            sb.AppendLine($"PIX Copia-e-Cola: {invoice.PixCopyPaste}");
        }
        if (!string.IsNullOrWhiteSpace(invoice.BoletoDigitableLine))
        {
            sb.AppendLine();
            sb.AppendLine($"Boleto (Linha Digitável): {invoice.BoletoDigitableLine}");
        }
    }

    private static List<Guid> SuspendCustomerStores(IReadOnlyList<Tenant> tenants, Guid customerId)
    {
        var suspendedIds = new List<Guid>();
        foreach (var t in tenants)
        {
            if (t.CustomerAccountId == customerId && t.Status is TenantStatus.Trial or TenantStatus.Active)
            {
                t.Suspend();
                suspendedIds.Add(t.Id);
            }
        }
        return suspendedIds;
    }

    private async Task<bool> CanSendNoticeOnceAsync(
        Guid subscriptionId,
        string noticeKind,
        string dateKey,
        string legacySettingKey,
        CancellationToken ct)
    {
        if (await notificationRepo.ExistsNoticeAsync(subscriptionId, noticeKind, dateKey, "Email", ct))
            return false;

        if (await notificationRepo.FindByLegacyKeyAsync(legacySettingKey, ct) is not null)
            return false;

        if (await settingRepo.FindByKeyAsync(legacySettingKey, ct) is not null)
            return false;

        var marker = BillingNotificationRecord.CreateLegacyMarker(
            subscriptionId,
            noticeKind,
            dateKey,
            legacySettingKey,
            $"Marcador diário {noticeKind}",
            clock.UtcNow);
        await notificationRepo.AddAsync(marker, ct);
        return true;
    }
}

public sealed class SaasBillingBackgroundService(IServiceScopeFactory scopeFactory) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(18), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetMasterScope();
                var coordinator = scope.ServiceProvider.GetRequiredService<SaasBillingLifecycleCoordinator>();
                await coordinator.RunSweepAsync(2, stoppingToken);
            }
            catch
            {
                // Mantém o ciclo periódico resiliente sem derrubar o host
            }

            try
            {
                await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
