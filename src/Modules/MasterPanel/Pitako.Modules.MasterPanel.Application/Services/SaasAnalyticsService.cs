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

public sealed record SaasStatusMetric(
    string StatusKey,
    string Label,
    int Count);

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
    string PeriodPreset,
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc,
    string Granularity,
    decimal PeriodRevenue,
    decimal PeriodExpense,
    decimal PeriodNetProfit,
    int PeriodPaidInvoicesCount,
    int PeriodOverdueInvoicesCount,
    decimal PeriodOpenReceivables,
    decimal PeriodOpenPayables,
    IReadOnlyList<PlanPortfolioMetric> PlanBreakdown,
    IReadOnlyList<SaasMonthlyFinancialPoint> FinancialSeries,
    IReadOnlyList<SaasStatusMetric> StatusBreakdown);

/// <summary>
/// Serviço analítico e de Inteligência de Negócio (BI) da operadora PITAKO.
/// Calcula métricas SaaS (MRR, ARR, ARPU, Churn, Inadimplência, Conversão de Trial) e séries dinâmicas diárias/mensais por período.
/// </summary>
public sealed class SaasAnalyticsService
{
    private static readonly TimeZoneInfo SaoPauloTz = ResolveBrt();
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

    private static TimeZoneInfo ResolveBrt()
    {
        foreach (var id in new[] { "America/Sao_Paulo", "E. South America Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("BRT", TimeSpan.FromHours(-3), "BRT", "BRT");
    }

    public static (string NormalizedPreset, DateTimeOffset StartUtc, DateTimeOffset EndUtc) ResolvePeriodWindow(
        DateTimeOffset utcNow,
        string? periodPreset,
        DateTimeOffset? customStartUtc,
        DateTimeOffset? customEndUtc)
    {
        var brtNow = TimeZoneInfo.ConvertTime(utcNow, SaoPauloTz);
        var brtOffset = brtNow.Offset;
        var todayStartBrt = new DateTimeOffset(brtNow.Year, brtNow.Month, brtNow.Day, 0, 0, 0, brtOffset);
        var tomorrowStartBrt = todayStartBrt.AddDays(1);
        var monthStartBrt = new DateTimeOffset(brtNow.Year, brtNow.Month, 1, 0, 0, 0, brtOffset);

        var key = (periodPreset ?? "last_6_months").Trim().ToLowerInvariant();
        if (key == "custom" && customStartUtc.HasValue && customEndUtc.HasValue)
        {
            var s = customStartUtc.Value;
            var e = customEndUtc.Value < s ? s.AddDays(1) : customEndUtc.Value.AddDays(1);
            return ("custom", s.ToUniversalTime(), e.ToUniversalTime());
        }

        var (startBrt, endBrt) = key switch
        {
            "today" => (todayStartBrt, tomorrowStartBrt),
            "last_7_days" => (todayStartBrt.AddDays(-6), tomorrowStartBrt),
            "this_month" => (monthStartBrt, monthStartBrt.AddMonths(1)),
            "last_month" => (monthStartBrt.AddMonths(-1), monthStartBrt),
            "last_3_months" => (monthStartBrt.AddMonths(-2), monthStartBrt.AddMonths(1)),
            "this_year" => (new DateTimeOffset(brtNow.Year, 1, 1, 0, 0, 0, brtOffset), new DateTimeOffset(brtNow.Year + 1, 1, 1, 0, 0, 0, brtOffset)),
            "last_year" => (new DateTimeOffset(brtNow.Year - 1, 1, 1, 0, 0, 0, brtOffset), new DateTimeOffset(brtNow.Year, 1, 1, 0, 0, 0, brtOffset)),
            _ => (monthStartBrt.AddMonths(-5), monthStartBrt.AddMonths(1))
        };

        return (key, startBrt.ToUniversalTime(), endBrt.ToUniversalTime());
    }

    public async Task<Result<SaasExecutiveAnalyticsDto>> GetExecutiveAnalyticsAsync(
        User actor,
        int months = 6,
        CancellationToken cancellationToken = default) =>
        await GetExecutiveAnalyticsAsync(actor, $"last_{Math.Clamp(months, 3, 24)}_months", null, null, cancellationToken);

    public async Task<Result<SaasExecutiveAnalyticsDto>> GetExecutiveAnalyticsAsync(
        User actor,
        string? periodPreset,
        DateTimeOffset? customStartUtc,
        DateTimeOffset? customEndUtc,
        CancellationToken cancellationToken = default)
    {
        var guard = MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.View);
        if (guard.IsFailure)
            return Result.Failure<SaasExecutiveAnalyticsDto>(guard.Error);

        var utcNow = _clock.UtcNow;
        var (normPreset, periodStart, periodEnd) = ResolvePeriodWindow(utcNow, periodPreset, customStartUtc, customEndUtc);

        var customers = await _customerRepo.ListAllAsync(cancellationToken);
        var subscriptions = await _subRepo.ListAllAsync(cancellationToken);
        var plans = (await _planRepo.ListAllAsync(false, cancellationToken)).ToDictionary(p => p.Id);

        decimal mrr = 0m;
        var payingCount = 0;
        var trialingCount = 0;
        var delinquentSubs = 0;
        var cancelledOrSuspended = 0;
        var convertedFromTrialCount = 0;
        var paidInvoicesInPeriod = 0;
        var overdueInvoicesInPeriod = 0;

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

            foreach (var inv in sub.Invoices)
            {
                if (inv.Status == InvoiceStatus.Paid && inv.PaidAtUtc.HasValue &&
                    inv.PaidAtUtc.Value >= periodStart && inv.PaidAtUtc.Value < periodEnd)
                    paidInvoicesInPeriod++;
                else if (inv.Status == InvoiceStatus.Overdue &&
                         inv.DueDateUtc >= periodStart && inv.DueDateUtc < periodEnd)
                    overdueInvoicesInPeriod++;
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

        var ledger = await _financeRepo.ListCashFlowAsync(periodStart, periodEnd, cancellationToken);
        var periodRev = ledger.Where(x => x.Direction == SaasCashFlowDirection.Inflow).Sum(x => x.Amount.Amount);
        var periodExp = ledger.Where(x => x.Direction == SaasCashFlowDirection.Outflow).Sum(x => x.Amount.Amount);

        var allEntries = await _financeRepo.ListAllEntriesAsync(cancellationToken);
        var openRecPeriod = allEntries
            .Where(e => e.Kind == SaasFinancialKind.Receivable && e.Status is SaasEntryStatus.Open or SaasEntryStatus.Overdue && e.DueDateUtc >= periodStart && e.DueDateUtc < periodEnd)
            .Sum(e => e.Amount.Amount);
        var openPayPeriod = allEntries
            .Where(e => e.Kind == SaasFinancialKind.Payable && e.Status is SaasEntryStatus.Open or SaasEntryStatus.Overdue && e.DueDateUtc >= periodStart && e.DueDateUtc < periodEnd)
            .Sum(e => e.Amount.Amount);

        var totalDays = Math.Max(1, (int)Math.Ceiling((periodEnd - periodStart).TotalDays));
        var useDaily = totalDays <= 35;
        var series = new List<SaasMonthlyFinancialPoint>();

        if (useDaily)
        {
            var startBrt = TimeZoneInfo.ConvertTime(periodStart, SaoPauloTz).Date;
            var days = Math.Min(35, totalDays);
            for (var i = 0; i < days; i++)
            {
                var dBrt = new DateTimeOffset(startBrt.AddDays(i), TimeZoneInfo.ConvertTime(periodStart, SaoPauloTz).Offset);
                var dStartUtc = dBrt.ToUniversalTime();
                var dEndUtc = dBrt.AddDays(1).ToUniversalTime();
                var rows = ledger.Where(x => x.OccurredAtUtc >= dStartUtc && x.OccurredAtUtc < dEndUtc).ToList();
                var inflow = rows.Where(x => x.Direction == SaasCashFlowDirection.Inflow).Sum(x => x.Amount.Amount);
                var outflow = rows.Where(x => x.Direction == SaasCashFlowDirection.Outflow).Sum(x => x.Amount.Amount);
                series.Add(new SaasMonthlyFinancialPoint(dBrt.ToString("yyyy-MM-dd"), dBrt.ToString("dd/MM"), inflow, outflow, inflow - outflow));
            }
        }
        else
        {
            var startBrt = TimeZoneInfo.ConvertTime(periodStart, SaoPauloTz);
            var endBrt = TimeZoneInfo.ConvertTime(periodEnd.AddSeconds(-1), SaoPauloTz);
            var cur = new DateTimeOffset(startBrt.Year, startBrt.Month, 1, 0, 0, 0, startBrt.Offset);
            var endMonth = new DateTimeOffset(endBrt.Year, endBrt.Month, 1, 0, 0, 0, endBrt.Offset);
            while (cur <= endMonth && series.Count < 24)
            {
                var mStartUtc = cur.ToUniversalTime();
                var mEndUtc = cur.AddMonths(1).ToUniversalTime();
                var rows = ledger.Where(x => x.OccurredAtUtc >= mStartUtc && x.OccurredAtUtc < mEndUtc).ToList();
                var inflow = rows.Where(x => x.Direction == SaasCashFlowDirection.Inflow).Sum(x => x.Amount.Amount);
                var outflow = rows.Where(x => x.Direction == SaasCashFlowDirection.Outflow).Sum(x => x.Amount.Amount);
                series.Add(new SaasMonthlyFinancialPoint(cur.ToString("yyyy-MM"), cur.ToString("MM/yyyy"), inflow, outflow, inflow - outflow));
                cur = cur.AddMonths(1);
            }
        }

        var breakdown = planBuckets
            .Select(kv => new PlanPortfolioMetric(kv.Key, kv.Value.Name, kv.Value.ActiveCount, kv.Value.TrialCount, kv.Value.Mrr))
            .OrderByDescending(p => p.MonthlyMrrContribution)
            .ThenByDescending(p => p.ActiveOrPastDueCount)
            .ToList();

        var statusBreakdown = new List<SaasStatusMetric>
        {
            new("Active", "Ativas", subscriptions.Count(s => s.Status == SubscriptionStatus.Active)),
            new("Trialing", "Free Teste", trialingCount),
            new("PastDue", "Em Atraso", subscriptions.Count(s => s.Status == SubscriptionStatus.PastDue)),
            new("Suspended", "Suspensas", subscriptions.Count(s => s.Status == SubscriptionStatus.Suspended)),
            new("Cancelled", "Canceladas", subscriptions.Count(s => s.Status == SubscriptionStatus.Cancelled))
        };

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
            normPreset,
            periodStart,
            periodEnd,
            useDaily ? "daily" : "monthly",
            periodRev,
            periodExp,
            periodRev - periodExp,
            paidInvoicesInPeriod,
            overdueInvoicesInPeriod,
            openRecPeriod,
            openPayPeriod,
            breakdown,
            series,
            statusBreakdown));
    }
}
