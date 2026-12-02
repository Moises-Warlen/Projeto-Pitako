using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Security.Domain;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;

namespace Pitako.Modules.MasterPanel.Application.Services;

public sealed record PlanPortfolioMetric(
    Guid PlanId,
    string PlanName,
    int ActiveOrPastDueCount,
    int TrialCount,
    decimal MonthlyMrrContribution);

public sealed record SaasExecutiveAnalyticsDto(
    decimal Mrr,
    decimal Arr,
    decimal Arpu,
    decimal ChurnRatePercent,
    decimal DelinquencyRatePercent,
    decimal TrialToPaidConversionPercent,
    int TotalCustomers,
    int PayingCustomers,
    int TrialingCustomers,
    int CancelledOrSuspendedCustomers,
    IReadOnlyList<PlanPortfolioMetric> PlanBreakdown,
    IReadOnlyList<SaasMonthlyFinancialPoint> FinancialSeries);

/// <summary>
/// Serviço analítico e de Inteligência de Negócio (BI) da operadora PITAKO.
/// Calcula métricas SaaS (MRR, ARR, ARPU, Churn, Inadimplência, Conversão de Trial e série financeira).
/// </summary>
public sealed class SaasAnalyticsService
{
    private readonly IMasterCustomerRepository _customerRepo;
    private readonly ISubscriptionRepository _subRepo;
    private readonly ICommercialPlanRepository _planRepo;
    private readonly ISaasFinanceRepository _financeRepo;
    private readonly IClock _clock;

    public SaasAnalyticsService(
        IMasterCustomerRepository customerRepo,
        ISubscriptionRepository subRepo,
        ICommercialPlanRepository planRepo,
        ISaasFinanceRepository financeRepo,
        IClock clock)
    {
        _customerRepo = customerRepo;
        _subRepo = subRepo;
        _planRepo = planRepo;
        _financeRepo = financeRepo;
        _clock = clock;
    }

    public async Task<Result<SaasExecutiveAnalyticsDto>> GetExecutiveAnalyticsAsync(
        User actor,
        int months = 6,
        CancellationToken cancellationToken = default)
    {
        var guard = MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.View);
        if (guard.IsFailure)
            return Result.Failure<SaasExecutiveAnalyticsDto>(guard.Error);

        var utcNow = _clock.UtcNow;
        var customers = await _customerRepo.ListAllAsync(cancellationToken);
        var subscriptions = await _subRepo.ListAllAsync(cancellationToken);
        var plans = (await _planRepo.ListAllAsync(false, cancellationToken)).ToDictionary(p => p.Id);

        decimal mrr = 0m;
        var payingCount = 0;
        var trialingCount = 0;
        var delinquentSubs = 0;
        var cancelledOrSuspended = 0;
        var convertedFromTrialCount = 0;

        var planBuckets = new Dictionary<Guid, (string Name, int ActiveCount, int TrialCount, decimal Mrr)>();

        foreach (var sub in subscriptions)
        {
            plans.TryGetValue(sub.PlanId, out var plan);
            var planName = plan?.Name ?? "Plano Personalizado";
            if (!planBuckets.TryGetValue(sub.PlanId, out var bucket))
                bucket = (planName, 0, 0, 0m);

            var monthlyContribution = 0m;
            if (plan is not null && !plan.Code.Contains("enterprise", StringComparison.OrdinalIgnoreCase))
            {
                var factor = plan.BillingCycle switch
                {
                    BillingCycle.Quarterly => 3m,
                    BillingCycle.Semiannual => 6m,
                    BillingCycle.Annual => 12m,
                    _ => 1m
                };
                monthlyContribution = decimal.Round(plan.Price.Amount / factor, 2, MidpointRounding.ToEven);
            }

            if (sub.Status is SubscriptionStatus.Active or SubscriptionStatus.PastDue)
            {
                payingCount++;
                mrr += monthlyContribution;
                bucket.ActiveCount++;
                bucket.Mrr += monthlyContribution;

                if (sub.Status == SubscriptionStatus.PastDue || sub.Invoices.Any(i => i.Status == InvoiceStatus.Overdue))
                    delinquentSubs++;

                if (sub.Invoices.Any(i => i.Status == InvoiceStatus.Paid))
                    convertedFromTrialCount++;
            }
            else if (sub.Status == SubscriptionStatus.Trialing)
            {
                trialingCount++;
                bucket.TrialCount++;
            }
            else if (sub.Status is SubscriptionStatus.Suspended or SubscriptionStatus.Cancelled)
            {
                cancelledOrSuspended++;
                if (sub.Status == SubscriptionStatus.Suspended)
                    delinquentSubs++;
            }

            planBuckets[sub.PlanId] = bucket;
        }

        var arr = decimal.Round(mrr * 12m, 2, MidpointRounding.ToEven);
        var arpu = payingCount > 0 ? decimal.Round(mrr / payingCount, 2, MidpointRounding.ToEven) : 0m;

        var baseSubs = payingCount + cancelledOrSuspended;
        var churnRate = baseSubs > 0 ? decimal.Round((cancelledOrSuspended * 100m) / baseSubs, 2, MidpointRounding.ToEven) : 0m;
        var delinquencyBase = payingCount + subscriptions.Count(s => s.Status == SubscriptionStatus.Suspended);
        var delinquencyRate = delinquencyBase > 0 ? decimal.Round((delinquentSubs * 100m) / delinquencyBase, 2, MidpointRounding.ToEven) : 0m;

        var trialCohort = trialingCount + convertedFromTrialCount;
        var trialConversion = trialCohort > 0 ? decimal.Round((convertedFromTrialCount * 100m) / trialCohort, 2, MidpointRounding.ToEven) : 0m;

        var safeMonths = Math.Clamp(months, 3, 24);
        var seriesStart = new DateTimeOffset(utcNow.Year, utcNow.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(-(safeMonths - 1));
        var ledger = await _financeRepo.ListCashFlowAsync(seriesStart, utcNow.AddMonths(1), cancellationToken);
        var financialSeries = new List<SaasMonthlyFinancialPoint>(safeMonths);

        for (var i = 0; i < safeMonths; i++)
        {
            var mStart = seriesStart.AddMonths(i);
            var mEnd = mStart.AddMonths(1);
            var rows = ledger.Where(x => x.OccurredAtUtc >= mStart && x.OccurredAtUtc < mEnd).ToList();
            var inflow = rows.Where(x => x.Direction == SaasCashFlowDirection.Inflow).Sum(x => x.Amount.Amount);
            var outflow = rows.Where(x => x.Direction == SaasCashFlowDirection.Outflow).Sum(x => x.Amount.Amount);
            financialSeries.Add(new SaasMonthlyFinancialPoint(
                mStart.ToString("yyyy-MM"),
                mStart.ToString("MM/yyyy"),
                inflow,
                outflow,
                inflow - outflow));
        }

        var breakdown = planBuckets
            .Select(kv => new PlanPortfolioMetric(kv.Key, kv.Value.Name, kv.Value.ActiveCount, kv.Value.TrialCount, kv.Value.Mrr))
            .OrderByDescending(p => p.MonthlyMrrContribution)
            .ThenByDescending(p => p.ActiveOrPastDueCount)
            .ToList();

        return Result.Success(new SaasExecutiveAnalyticsDto(
            mrr,
            arr,
            arpu,
            churnRate,
            delinquencyRate,
            trialConversion,
            customers.Count,
            payingCount,
            trialingCount,
            cancelledOrSuspended,
            breakdown,
            financialSeries));
    }
}
