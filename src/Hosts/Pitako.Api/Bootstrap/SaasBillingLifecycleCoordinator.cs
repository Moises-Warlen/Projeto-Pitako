using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pitako.Api.Endpoints;
using Pitako.Api.Services;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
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
    int TrialExpiredBlocked);

/// <summary>
/// Executa varredura diária de assinaturas SaaS:
/// - Faltando 7 dias para vencer: envia aviso diário por e-mail até o vencimento;
/// - Vencido há 2 dias sem confirmação de pagamento: bloqueia assinatura + lojas e envia e-mail de bloqueio;
/// - Plano Free Teste 7 dias: envia aviso diário e bloqueia automático ao expirar (renovável só pelo Admin Master).
/// </summary>
public sealed class SaasBillingLifecycleCoordinator(
    ISubscriptionRepository subRepo,
    IMasterCustomerRepository customerRepo,
    ICommercialPlanRepository planRepo,
    ITenantRepository tenantRepo,
    IGlobalSettingRepository settingRepo,
    PitakoEmailService emailSvc,
    IClock clock)
{
    public async Task<SaasBillingSweepSummary> RunSweepAsync(int gracePeriodDaysBeforeBlock = 2, CancellationToken ct = default)
    {
        var utcNow = clock.UtcNow;
        var todayKey = utcNow.ToString("yyyyMMdd");
        var subs = await subRepo.ListAllAsync(ct);
        var customers = (await customerRepo.ListAllAsync(ct)).ToDictionary(c => c.Id);
        var plans = (await planRepo.ListAllAsync(false, ct)).ToDictionary(p => p.Id);
        var tenants = await tenantRepo.ListAllAsync(ct);

        var newlyOverdue = 0;
        var warningsSent = 0;
        var blockedSubs = 0;
        var blockedStores = 0;
        var trialExpiredBlocked = 0;

        foreach (var sub in subs)
        {
            if (sub.Status is SubscriptionStatus.Cancelled)
                continue;

            newlyOverdue += sub.RefreshOverdueInvoices(utcNow);
            customers.TryGetValue(sub.CustomerAccountId, out var cust);
            plans.TryGetValue(sub.PlanId, out var plan);
            var customerName = cust?.Name ?? "Cliente PITAKO";
            var customerEmail = cust?.BillingEmail;

            // 1. Free Teste / Trialing
            if (sub.Status == SubscriptionStatus.Trialing)
            {
                var trialEnd = sub.TrialEndsAtUtc ?? sub.CurrentPeriodEndUtc;
                if (trialEnd <= utcNow)
                {
                    var suspendRes = sub.Suspend("Período Free Teste de 7 dias expirado (renovável somente pelo Administrador Master).", utcNow);
                    if (suspendRes.IsSuccess)
                    {
                        blockedSubs++;
                        trialExpiredBlocked++;
                        cust?.Suspend();
                        blockedStores += SuspendCustomerStores(tenants, sub.CustomerAccountId);

                        if (!string.IsNullOrWhiteSpace(customerEmail) && await TryAcquireNoticeOnceAsync($"BILLING_TRIAL_EXP_{sub.Id}_{trialEnd:yyyyMMdd}", "Aviso expiração Free Teste", utcNow, ct))
                        {
                            await emailSvc.SendAsync(
                                customerEmail,
                                "Seu período Free Teste de 7 dias expirou — Acesso suspenso",
                                $"Olá {customerName}!\n\nSeu período de avaliação gratuita (Plano {plan?.Name ?? "Free Teste"}) encerrou em {trialEnd:dd/MM/yyyy} e o acesso foi bloqueado automaticamente.\n\nPara contratar um plano definitivo ou solicitar uma renovação excepcional do teste ao Administrador Master do SaaS, entre em contato com o suporte.",
                                kind: "BillingTrialExpired",
                                ct: ct);
                            warningsSent++;
                        }
                    }
                    continue;
                }

                var daysLeftTrial = Math.Ceiling((trialEnd - utcNow).TotalDays);
                if (daysLeftTrial <= 7 && !string.IsNullOrWhiteSpace(customerEmail) &&
                    await TryAcquireNoticeOnceAsync($"BILLING_DAILY_WARN_{sub.Id}_{todayKey}", "Aviso diário expiração teste", utcNow, ct))
                {
                    await emailSvc.SendAsync(
                        customerEmail,
                        $"Aviso: faltam {(int)Math.Max(1, daysLeftTrial)} dia(s) para expirar seu Free Teste",
                        $"Olá {customerName}!\n\nFaltam {(int)Math.Max(1, daysLeftTrial)} dia(s) para vencer seu período gratuito ({trialEnd:dd/MM/yyyy}).\n\nEscolha seu plano mensal, semestral ou anual com o time PITAKO para evitar interrupção do acesso.",
                        kind: "BillingExpiringWarning",
                        ct: ct);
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
                var graceDays = Math.Max(0, gracePeriodDaysBeforeBlock);

                if (dueDate.AddDays(graceDays) <= utcNow)
                {
                    var suspendRes = sub.Suspend($"Bloqueio automático após {graceDays} dias de vencimento em {dueDate:dd/MM/yyyy}.", utcNow);
                    if (suspendRes.IsSuccess)
                    {
                        blockedSubs++;
                        cust?.Suspend();
                        blockedStores += SuspendCustomerStores(tenants, sub.CustomerAccountId);

                        if (!string.IsNullOrWhiteSpace(customerEmail) &&
                            await TryAcquireNoticeOnceAsync($"BILLING_BLOCKED_{sub.Id}_{dueDate:yyyyMMdd}", "Aviso bloqueio automático 2d", utcNow, ct))
                        {
                            await emailSvc.SendAsync(
                                customerEmail,
                                "Acesso bloqueado automaticamente — Fatura vencida",
                                $"Olá {customerName}!\n\nSua assinatura do plano {plan?.Name ?? "PITAKO"} venceu em {dueDate:dd/MM/yyyy} e, após {graceDays} dias sem confirmação de pagamento, o sistema bloqueou automaticamente o acesso às lojas.\n\nRegularize o pagamento junto ao financeiro do SaaS para reativação imediata.",
                                kind: "BillingAutoBlocked",
                                ct: ct);
                            warningsSent++;
                        }
                    }
                    continue;
                }

                var daysUntilDue = Math.Ceiling((dueDate - utcNow).TotalDays);
                if (daysUntilDue <= 7 && !string.IsNullOrWhiteSpace(customerEmail) &&
                    await TryAcquireNoticeOnceAsync($"BILLING_DAILY_WARN_{sub.Id}_{todayKey}", "Aviso diário vencimento", utcNow, ct))
                {
                    var subject = daysUntilDue <= 0
                        ? "URGENTE: sua assinatura PITAKO venceu — pague hoje para evitar bloqueio"
                        : $"Aviso: faltam {(int)Math.Max(1, daysUntilDue)} dia(s) para vencer sua assinatura PITAKO";

                    var body = daysUntilDue <= 0
                        ? $"Olá {customerName}!\n\nSua assinatura do plano {plan?.Name ?? "PITAKO"} venceu em {dueDate:dd/MM/yyyy}.\n\nSe o pagamento não for confirmado em até {graceDays} dias após o vencimento, o sistema bloqueará o acesso automaticamente.\n\nEntre em contato para confirmar o pagamento."
                        : $"Olá {customerName}!\n\nSua assinatura do plano {plan?.Name ?? "PITAKO"} vence em {dueDate:dd/MM/yyyy} (faltam {(int)daysUntilDue} dia(s)).\n\nRenove e confirme seu pagamento antes do vencimento para continuar operando sem bloqueios.";

                    await emailSvc.SendAsync(customerEmail, subject, body, kind: "BillingExpiringWarning", ct: ct);
                    warningsSent++;
                }
            }
        }

        await subRepo.SaveChangesAsync(ct);
        if (blockedStores > 0)
            await tenantRepo.SaveChangesAsync(ct);
        await settingRepo.SaveChangesAsync(ct);

        return new SaasBillingSweepSummary(newlyOverdue, warningsSent, blockedSubs, blockedStores, trialExpiredBlocked);
    }

    private static int SuspendCustomerStores(IReadOnlyList<Tenant> tenants, Guid customerId)
    {
        var count = 0;
        foreach (var t in tenants)
        {
            if (t.CustomerAccountId == customerId && t.Status is TenantStatus.Trial or TenantStatus.Active)
            {
                t.Suspend();
                count++;
            }
        }
        return count;
    }

    private async Task<bool> TryAcquireNoticeOnceAsync(string key, string description, DateTimeOffset now, CancellationToken ct)
    {
        var existing = await settingRepo.FindByKeyAsync(key, ct);
        if (existing is not null)
            return false;

        var rec = new GlobalPlatformSetting(Guid.NewGuid(), key, now.ToString("O"), description, false);
        rec.SetCreatedAudit(now);
        await settingRepo.AddAsync(rec, ct);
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
