using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Security.Domain;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;

namespace Pitako.Modules.MasterPanel.Application.Services;

public sealed record MasterDashboardIndicators(
    int TotalCustomers,
    int ActiveSubscriptions,
    int TrialingSubscriptions,
    int PastDueSubscriptions,
    int SuspendedSubscriptions,
    decimal MonthlyRecurringRevenueEstimate,
    decimal PaidRevenueTotal,
    int OverdueInvoicesCount,
    int OpenSupportTicketsCount,
    decimal ContractedMrr = 0m,
    int PostPaidPlansCount = 0,
    int TotalEstablishments = 0,
    string? PeriodPreset = null,
    DateTimeOffset? PeriodStartUtc = null,
    DateTimeOffset? PeriodEndUtc = null);

/// <summary>
/// Serviço de suporte, configurações globais e indicadores executivos do Painel Master (Seção 8).
/// </summary>
public sealed class MasterOperationsAndDashboardService
{
    private readonly IMasterCustomerRepository _customerRepo;
    private readonly ISubscriptionRepository _subscriptionRepo;
    private readonly ICommercialPlanRepository _planRepo;
    private readonly ISupportTicketRepository _ticketRepo;
    private readonly IGlobalSettingRepository _settingRepo;
    private readonly IClock _clock;

    public MasterOperationsAndDashboardService(
        IMasterCustomerRepository customerRepo,
        ISubscriptionRepository subscriptionRepo,
        ICommercialPlanRepository planRepo,
        ISupportTicketRepository ticketRepo,
        IGlobalSettingRepository settingRepo,
        IClock clock)
    {
        _customerRepo = customerRepo;
        _subscriptionRepo = subscriptionRepo;
        _planRepo = planRepo;
        _ticketRepo = ticketRepo;
        _settingRepo = settingRepo;
        _clock = clock;
    }

    public async Task<Result<SupportTicket>> OpenSupportTicketAsync(
        User actor,
        Guid customerAccountId,
        Guid? tenantId,
        string subject,
        string description,
        SupportTicketPriority priority = SupportTicketPriority.Normal,
        CancellationToken cancellationToken = default)
    {
        var guard = MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.Create);
        if (guard.IsFailure)
            return Result.Failure<SupportTicket>(guard.Error);

        var ticketResult = SupportTicket.Open(customerAccountId, tenantId, subject, description, priority);
        if (ticketResult.IsFailure)
            return ticketResult;

        await _ticketRepo.AddAsync(ticketResult.Value, cancellationToken);
        await _ticketRepo.SaveChangesAsync(cancellationToken);
        return ticketResult;
    }

    public async Task<Result> ResolveSupportTicketAsync(
        User actor,
        Guid ticketId,
        string resolutionNotes,
        CancellationToken cancellationToken = default)
    {
        var guard = MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.Edit);
        if (guard.IsFailure)
            return guard;

        var ticket = await _ticketRepo.FindByIdAsync(ticketId, cancellationToken);
        if (ticket is null)
            return Result.Failure(Error.NotFound("Support.TicketNotFound", "Chamado não encontrado."));

        ticket.AssignTo(actor.Id);
        ticket.Resolve(resolutionNotes, _clock.UtcNow);
        await _ticketRepo.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<GlobalPlatformSetting>> UpsertGlobalSettingAsync(
        User actor,
        string key,
        string value,
        string? description = null,
        bool isSecret = false,
        CancellationToken cancellationToken = default)
    {
        var guard = MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.Administer);
        if (guard.IsFailure)
            return Result.Failure<GlobalPlatformSetting>(guard.Error);

        if (string.IsNullOrWhiteSpace(key))
            return Result.Failure<GlobalPlatformSetting>(Error.Validation("Settings.KeyRequired", "Chave de configuração é obrigatória."));

        var normalizedKey = key.Trim().ToLowerInvariant();
        var existing = await _settingRepo.FindByKeyAsync(normalizedKey, cancellationToken);
        if (existing is not null)
        {
            existing.UpdateValue(value, description);
            await _settingRepo.SaveChangesAsync(cancellationToken);
            return Result.Success(existing);
        }

        var created = new GlobalPlatformSetting(Guid.NewGuid(), normalizedKey, value, description, isSecret);
        await _settingRepo.AddAsync(created, cancellationToken);
        await _settingRepo.SaveChangesAsync(cancellationToken);
        return Result.Success(created);
    }

    public async Task<Result<MasterDashboardIndicators>> GetOverviewIndicatorsAsync(
        User actor,
        CancellationToken cancellationToken = default) =>
        await GetOverviewIndicatorsByPeriodAsync(actor, "all", null, null, null, cancellationToken);

    public async Task<Result<MasterDashboardIndicators>> GetOverviewIndicatorsByPeriodAsync(
        User actor,
        string? periodPreset,
        DateTimeOffset? customStartUtc,
        DateTimeOffset? customEndUtc,
        IReadOnlyList<DateTimeOffset>? establishmentCreatedDates = null,
        CancellationToken cancellationToken = default)
    {
        var guard = MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.View);
        if (guard.IsFailure)
            return Result.Failure<MasterDashboardIndicators>(guard.Error);

        var customers = await _customerRepo.ListAllAsync(cancellationToken);
        var subscriptions = await _subscriptionRepo.ListAllAsync(cancellationToken);
        var plans = (await _planRepo.ListAllAsync(onlyActive: false, cancellationToken)).ToDictionary(p => p.Id);
        var openTickets = await _ticketRepo.ListOpenAsync(cancellationToken);

        var isAllPeriods = string.IsNullOrWhiteSpace(periodPreset) ||
                           periodPreset.Trim().Equals("all", StringComparison.OrdinalIgnoreCase);

        DateTimeOffset? periodStart = null;
        DateTimeOffset? periodEnd = null;
        var effectivePreset = "all";

        if (!isAllPeriods)
        {
            var resolved = SaasAnalyticsService.ResolvePeriodWindow(_clock.UtcNow, periodPreset, customStartUtc, customEndUtc);
            effectivePreset = resolved.NormalizedPreset;
            periodStart = resolved.StartUtc;
            periodEnd = resolved.EndUtc;
        }

        static bool InRange(DateTimeOffset dt, DateTimeOffset? start, DateTimeOffset? end) =>
            (!start.HasValue || dt >= start.Value) && (!end.HasValue || dt < end.Value);

        var filteredCustomersCount = isAllPeriods
            ? customers.Count
            : customers.Count(c => InRange(c.CreatedAtUtc, periodStart, periodEnd));

        var filteredEstablishmentsCount = establishmentCreatedDates is null
            ? 0
            : isAllPeriods
                ? establishmentCreatedDates.Count
                : establishmentCreatedDates.Count(d => InRange(d, periodStart, periodEnd));

        var filteredOpenTicketsCount = isAllPeriods
            ? openTickets.Count
            : openTickets.Count(t => InRange(t.CreatedAtUtc, periodStart, periodEnd));

        decimal mrrEstimate = 0m;
        decimal contractedMrr = 0m;
        var postPaidPlansCount = 0;
        decimal paidTotal = 0m;
        var overdueCount = 0;
        var activeSubs = 0;
        var trialingSubs = 0;
        var pastDueSubs = 0;
        var suspendedSubs = 0;

        foreach (var sub in subscriptions)
        {
            var subMatchesPeriod = isAllPeriods ||
                                   InRange(sub.StartedAtUtc, periodStart, periodEnd) ||
                                   sub.Invoices.Any(i =>
                                       (i.PaidAtUtc.HasValue && InRange(i.PaidAtUtc.Value, periodStart, periodEnd)) ||
                                       InRange(i.DueDateUtc, periodStart, periodEnd));

            if (subMatchesPeriod)
            {
                switch (sub.Status)
                {
                    case SubscriptionStatus.Active: activeSubs++; break;
                    case SubscriptionStatus.Trialing: trialingSubs++; break;
                    case SubscriptionStatus.PastDue: pastDueSubs++; break;
                    case SubscriptionStatus.Suspended: suspendedSubs++; break;
                }

                if (sub.Status is SubscriptionStatus.Active or SubscriptionStatus.PastDue && plans.TryGetValue(sub.PlanId, out var plan))
                {
                    var isPostPaid = plan.Code.Contains("enterprise", StringComparison.OrdinalIgnoreCase);
                    if (isPostPaid)
                    {
                        postPaidPlansCount++;
                    }
                    else
                    {
                        var monthlyFactor = plan.BillingCycle switch
                        {
                            BillingCycle.Quarterly => 3m,
                            BillingCycle.Semiannual => 6m,
                            BillingCycle.Annual => 12m,
                            _ => 1m
                        };
                        var monthlyValue = decimal.Round(plan.Price.Amount / monthlyFactor, 2, MidpointRounding.ToEven);
                        contractedMrr += monthlyValue;
                        mrrEstimate += monthlyValue;
                    }
                }
            }

            foreach (var inv in sub.Invoices)
            {
                if (inv.Status == InvoiceStatus.Paid)
                {
                    if (isAllPeriods || (inv.PaidAtUtc.HasValue && InRange(inv.PaidAtUtc.Value, periodStart, periodEnd)))
                        paidTotal += inv.Amount.Amount;
                }
                else if (inv.Status == InvoiceStatus.Overdue)
                {
                    if (isAllPeriods || InRange(inv.DueDateUtc, periodStart, periodEnd))
                        overdueCount++;
                }
            }
        }

        return Result.Success(new MasterDashboardIndicators(
            filteredCustomersCount,
            activeSubs,
            trialingSubs,
            pastDueSubs,
            suspendedSubs,
            mrrEstimate,
            paidTotal,
            overdueCount,
            filteredOpenTicketsCount,
            contractedMrr,
            postPaidPlansCount,
            filteredEstablishmentsCount,
            effectivePreset,
            periodStart,
            periodEnd));
    }
}
