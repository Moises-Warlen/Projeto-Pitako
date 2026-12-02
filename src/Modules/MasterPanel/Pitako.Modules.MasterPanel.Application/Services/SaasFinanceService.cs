using System.Text.Json;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Security.Domain;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Modules.MasterPanel.Application.Services;

public sealed record SaasDreSummary(
    decimal GrossSubscriptionRevenue,
    decimal OtherRevenue,
    decimal TotalRevenue,
    decimal TaxesTotal,
    decimal GatewayFeesTotal,
    decimal CloudInfraTotal,
    decimal PayrollTotal,
    decimal MarketingTotal,
    decimal OperationalExpensesTotal,
    decimal TotalExpenses,
    decimal NetProfit);

public sealed record SaasMonthlyFinancialPoint(
    string MonthKey,
    string Label,
    decimal RealizedInflow,
    decimal RealizedOutflow,
    decimal NetCashFlow);

public sealed record SaasCashFlowSummary(
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc,
    decimal RealizedInflow,
    decimal RealizedOutflow,
    decimal NetCashFlow,
    decimal OpenReceivablesTotal,
    decimal OverdueReceivablesTotal,
    decimal OpenPayablesTotal,
    decimal OverduePayablesTotal,
    decimal ProjectedBalance,
    SaasDreSummary Dre,
    IReadOnlyList<SaasMonthlyFinancialPoint> MonthlySeries);

/// <summary>
/// Serviço financeiro exclusivo da operadora PITAKO (CR/CP, Fluxo de Caixa, DRE SaaS e Conciliação de Faturas),
/// completamente isolado do módulo financeiro das lojas clientes.
/// </summary>
public sealed class SaasFinanceService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private readonly ISaasFinanceRepository _financeRepo;
    private readonly IClock _clock;

    public SaasFinanceService(ISaasFinanceRepository financeRepo, IClock clock)
    {
        _financeRepo = financeRepo;
        _clock = clock;
    }

    public async Task<Result<SaasFinancialEntry>> CreateEntryAsync(
        User actor,
        SaasFinancialKind kind,
        SaasFinancialCategory category,
        string description,
        string counterpartyName,
        decimal amount,
        string currency,
        DateTimeOffset dueDateUtc,
        string? documentReference = null,
        Guid? customerAccountId = null,
        string? notes = null,
        bool settleImmediately = false,
        string? paymentMethod = null,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        var guard = MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.Create, SystemModules.Finance);
        if (guard.IsFailure && MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.Administer).IsFailure)
            return Result.Failure<SaasFinancialEntry>(guard.Error);

        var moneyRes = Money.Create(amount, string.IsNullOrWhiteSpace(currency) ? "BRL" : currency);
        if (moneyRes.IsFailure)
            return Result.Failure<SaasFinancialEntry>(moneyRes.Error);

        var entryRes = SaasFinancialEntry.Create(
            kind,
            category,
            description,
            counterpartyName,
            moneyRes.Value,
            dueDateUtc,
            documentReference,
            sourceInvoiceId: null,
            customerAccountId: customerAccountId,
            notes: notes);

        if (entryRes.IsFailure)
            return entryRes;

        var entry = entryRes.Value;
        var utcNow = _clock.UtcNow;
        if (dueDateUtc < utcNow && !settleImmediately)
            entry.RefreshOverdue(utcNow);

        await _financeRepo.AddEntryAsync(entry, cancellationToken);

        if (settleImmediately)
        {
            var settleRes = entry.Settle(utcNow, paymentMethod ?? "PIX / Transferência");
            if (settleRes.IsFailure)
                return Result.Failure<SaasFinancialEntry>(settleRes.Error);

            await _financeRepo.AddCashFlowAsync(settleRes.Value.Ledger, cancellationToken);
        }

        await _financeRepo.AddAuditLogAsync(new SaasFinancialAuditLog(
            Guid.NewGuid(),
            nameof(SaasFinancialEntry),
            entry.Id,
            settleImmediately ? "CreatedAndSettled" : "Created",
            actor.Id,
            beforeJson: null,
            afterJson: SerializeEntry(entry),
            reason: $"Lançamento SaaS {kind} criado manualmente ({category}).",
            ipAddress,
            utcNow), cancellationToken);

        await _financeRepo.SaveChangesAsync(cancellationToken);
        return Result.Success(entry);
    }

    public async Task<Result<SaasFinancialEntry>> SettleEntryAsync(
        User actor,
        Guid entryId,
        string paymentMethod,
        DateTimeOffset? settledAtUtc = null,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        var guard = MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.Approve, SystemModules.Finance);
        if (guard.IsFailure && MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.Administer).IsFailure)
            return Result.Failure<SaasFinancialEntry>(guard.Error);

        var entry = await _financeRepo.FindEntryByIdAsync(entryId, cancellationToken);
        if (entry is null)
            return Result.Failure<SaasFinancialEntry>(Error.NotFound("SaasFinance.EntryNotFound", "Título financeiro SaaS não encontrado."));

        var before = SerializeEntry(entry);
        var effectiveSettled = settledAtUtc ?? _clock.UtcNow;
        var settleRes = entry.Settle(effectiveSettled, paymentMethod);
        if (settleRes.IsFailure)
            return Result.Failure<SaasFinancialEntry>(settleRes.Error);

        await _financeRepo.AddCashFlowAsync(settleRes.Value.Ledger, cancellationToken);
        await _financeRepo.AddAuditLogAsync(new SaasFinancialAuditLog(
            Guid.NewGuid(),
            nameof(SaasFinancialEntry),
            entry.Id,
            "Settled",
            actor.Id,
            before,
            SerializeEntry(entry),
            $"Liquidação registrada via {entry.PaymentMethod}.",
            ipAddress,
            _clock.UtcNow), cancellationToken);

        await _financeRepo.SaveChangesAsync(cancellationToken);
        return Result.Success(entry);
    }

    public async Task<Result> CancelEntryAsync(
        User actor,
        Guid entryId,
        string reason,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        var guard = MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.Delete, SystemModules.Finance);
        if (guard.IsFailure && MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.Administer).IsFailure)
            return guard;

        var entry = await _financeRepo.FindEntryByIdAsync(entryId, cancellationToken);
        if (entry is null)
            return Result.Failure(Error.NotFound("SaasFinance.EntryNotFound", "Título financeiro SaaS não encontrado."));

        var before = SerializeEntry(entry);
        var utcNow = _clock.UtcNow;
        var cancelRes = entry.Cancel(utcNow, reason);
        if (cancelRes.IsFailure)
            return cancelRes;

        await _financeRepo.AddAuditLogAsync(new SaasFinancialAuditLog(
            Guid.NewGuid(),
            nameof(SaasFinancialEntry),
            entry.Id,
            "Cancelled",
            actor.Id,
            before,
            SerializeEntry(entry),
            string.IsNullOrWhiteSpace(reason) ? "Cancelamento administrativo" : reason.Trim(),
            ipAddress,
            utcNow), cancellationToken);

        await _financeRepo.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Concilia de forma idempotente (pela chave única SourceInvoiceId) uma fatura SaaS paga para
    /// o Contas a Receber liquidado e Fluxo de Caixa da operadora PITAKO.
    /// </summary>
    public async Task<bool> ReconcilePaidInvoiceAsync(
        SubscriptionInvoice invoice,
        string customerName,
        Guid customerAccountId,
        Guid actorUserId,
        string paymentMethod,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        if (invoice.Status != InvoiceStatus.Paid || invoice.Amount.Amount <= 0m)
            return false;

        var existing = await _financeRepo.FindEntryBySourceInvoiceIdAsync(invoice.Id, cancellationToken);
        if (existing is not null)
            return false;

        var utcNow = _clock.UtcNow;
        var paidAt = invoice.PaidAtUtc ?? utcNow;
        var created = SaasFinancialEntry.Create(
            SaasFinancialKind.Receivable,
            SaasFinancialCategory.SubscriptionMrr,
            $"Mensalidade SaaS {invoice.ReferencePeriod} — {customerName}",
            customerName,
            invoice.Amount,
            invoice.DueDateUtc,
            documentReference: invoice.PaymentGatewayReference,
            sourceInvoiceId: invoice.Id,
            customerAccountId: customerAccountId,
            notes: $"Conciliado automaticamente da fatura {invoice.Id}.");

        if (created.IsFailure)
            return false;

        var entry = created.Value;
        var settle = entry.Settle(paidAt, paymentMethod);
        if (settle.IsFailure)
            return false;

        await _financeRepo.AddEntryAsync(entry, cancellationToken);
        await _financeRepo.AddCashFlowAsync(settle.Value.Ledger, cancellationToken);
        await _financeRepo.AddAuditLogAsync(new SaasFinancialAuditLog(
            Guid.NewGuid(),
            nameof(SaasFinancialEntry),
            entry.Id,
            "InvoiceAutoReconciled",
            actorUserId,
            beforeJson: null,
            afterJson: SerializeEntry(entry),
            reason: $"Baixa automática da fatura {invoice.ReferencePeriod} ({paymentMethod}).",
            ipAddress,
            utcNow), cancellationToken);

        await _financeRepo.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<Result<SaasCashFlowSummary>> GetCashFlowAndDreAsync(
        User actor,
        DateTimeOffset? startUtc = null,
        DateTimeOffset? endUtc = null,
        int monthsSeries = 6,
        CancellationToken cancellationToken = default)
    {
        var guard = MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.View, SystemModules.Finance);
        if (guard.IsFailure && MasterActorGuard.EnsureMasterPermission(actor, PermissionAction.View).IsFailure)
            return Result.Failure<SaasCashFlowSummary>(guard.Error);

        var utcNow = _clock.UtcNow;
        var periodStart = startUtc ?? new DateTimeOffset(utcNow.Year, utcNow.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var periodEnd = endUtc ?? periodStart.AddMonths(1);

        var allEntries = await _financeRepo.ListAllEntriesAsync(cancellationToken);
        var cashFlow = await _financeRepo.ListCashFlowAsync(periodStart, periodEnd, cancellationToken);

        var realizedInflow = cashFlow.Where(c => c.Direction == SaasCashFlowDirection.Inflow).Sum(c => c.Amount.Amount);
        var realizedOutflow = cashFlow.Where(c => c.Direction == SaasCashFlowDirection.Outflow).Sum(c => c.Amount.Amount);

        var openReceivables = allEntries
            .Where(e => e.Kind == SaasFinancialKind.Receivable && e.Status is SaasEntryStatus.Open or SaasEntryStatus.Overdue)
            .ToList();
        var openPayables = allEntries
            .Where(e => e.Kind == SaasFinancialKind.Payable && e.Status is SaasEntryStatus.Open or SaasEntryStatus.Overdue)
            .ToList();

        var openRecTotal = openReceivables.Sum(e => e.Amount.Amount);
        var overdueRecTotal = openReceivables.Where(e => e.Status == SaasEntryStatus.Overdue || e.DueDateUtc < utcNow).Sum(e => e.Amount.Amount);
        var openPayTotal = openPayables.Sum(e => e.Amount.Amount);
        var overduePayTotal = openPayables.Where(e => e.Status == SaasEntryStatus.Overdue || e.DueDateUtc < utcNow).Sum(e => e.Amount.Amount);

        decimal SumCategory(SaasCashFlowDirection dir, SaasFinancialCategory cat) =>
            cashFlow.Where(c => c.Direction == dir && c.Category == cat).Sum(c => c.Amount.Amount);

        var grossSub = SumCategory(SaasCashFlowDirection.Inflow, SaasFinancialCategory.SubscriptionMrr)
            + SumCategory(SaasCashFlowDirection.Inflow, SaasFinancialCategory.SetupFee);
        var otherRev = realizedInflow - grossSub;
        var taxes = SumCategory(SaasCashFlowDirection.Outflow, SaasFinancialCategory.Taxes);
        var gatewayFees = SumCategory(SaasCashFlowDirection.Outflow, SaasFinancialCategory.GatewayFee);
        var cloudInfra = SumCategory(SaasCashFlowDirection.Outflow, SaasFinancialCategory.CloudInfra);
        var payroll = SumCategory(SaasCashFlowDirection.Outflow, SaasFinancialCategory.Payroll);
        var marketing = SumCategory(SaasCashFlowDirection.Outflow, SaasFinancialCategory.Marketing);
        var opsAndOther = realizedOutflow - (taxes + gatewayFees + cloudInfra + payroll + marketing);

        var dre = new SaasDreSummary(
            grossSub,
            otherRev,
            realizedInflow,
            taxes,
            gatewayFees,
            cloudInfra,
            payroll,
            marketing,
            opsAndOther,
            realizedOutflow,
            realizedInflow - realizedOutflow);

        var safeMonths = Math.Clamp(monthsSeries, 3, 24);
        var seriesStart = new DateTimeOffset(utcNow.Year, utcNow.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(-(safeMonths - 1));
        var fullHistory = await _financeRepo.ListCashFlowAsync(seriesStart, utcNow.AddMonths(1), cancellationToken);
        var monthlySeries = new List<SaasMonthlyFinancialPoint>(safeMonths);

        for (var i = 0; i < safeMonths; i++)
        {
            var mStart = seriesStart.AddMonths(i);
            var mEnd = mStart.AddMonths(1);
            var mRows = fullHistory.Where(c => c.OccurredAtUtc >= mStart && c.OccurredAtUtc < mEnd).ToList();
            var mIn = mRows.Where(c => c.Direction == SaasCashFlowDirection.Inflow).Sum(c => c.Amount.Amount);
            var mOut = mRows.Where(c => c.Direction == SaasCashFlowDirection.Outflow).Sum(c => c.Amount.Amount);
            monthlySeries.Add(new SaasMonthlyFinancialPoint(
                mStart.ToString("yyyy-MM"),
                mStart.ToString("MM/yyyy"),
                mIn,
                mOut,
                mIn - mOut));
        }

        var projected = (realizedInflow - realizedOutflow) + openRecTotal - openPayTotal;
        return Result.Success(new SaasCashFlowSummary(
            periodStart,
            periodEnd,
            realizedInflow,
            realizedOutflow,
            realizedInflow - realizedOutflow,
            openRecTotal,
            overdueRecTotal,
            openPayTotal,
            overduePayTotal,
            projected,
            dre,
            monthlySeries));
    }

    private static string SerializeEntry(SaasFinancialEntry entry) =>
        JsonSerializer.Serialize(new
        {
            entry.Id,
            kind = entry.Kind.ToString(),
            category = entry.Category.ToString(),
            entry.Description,
            entry.CounterpartyName,
            amount = entry.Amount.Amount,
            currency = entry.Amount.Currency,
            entry.DueDateUtc,
            status = entry.Status.ToString(),
            entry.SettledAtUtc,
            entry.PaymentMethod,
            entry.SourceInvoiceId
        }, JsonOpts);
}
