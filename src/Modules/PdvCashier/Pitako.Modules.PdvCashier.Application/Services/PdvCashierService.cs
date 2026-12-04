using System.Text.Json;
using Pitako.Modules.PdvCashier.Application.Abstractions;
using Pitako.Modules.PdvCashier.Domain;
using Pitako.Modules.Security.Domain;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Modules.PdvCashier.Application.Services;

public sealed record SettlePdvSaleRequest(
    Guid CashRegisterSessionId,
    decimal GrossAmount,
    IReadOnlyList<PdvPaymentAllocationInput> Payments,
    Guid? OrderId = null,
    decimal DiscountAmount = 0m,
    string? DiscountReason = null,
    User? DiscountApprover = null,
    string? IdempotencyKey = null,
    string? CustomerName = null,
    string? CustomerCpf = null,
    string? OperatorName = null,
    string? ItemsSnapshotJson = null);

public sealed record PdvSalesHistoryQuery(
    string? PeriodPreset = "today",
    DateOnly? StartDate = null,
    DateOnly? EndDate = null,
    string? CustomerName = null,
    string? CustomerCpf = null,
    string? PaymentMethod = null,
    string? OperatorName = null,
    string? Status = null,
    int Page = 1,
    int PageSize = 10,
    string? Search = null);

public sealed record PdvSalesHistorySummaryDto(
    int TotalSales,
    decimal TotalRevenue,
    decimal AverageTicket,
    int CancelledCount,
    int? PreviousTotalSales,
    decimal? PreviousTotalRevenue,
    decimal? PreviousAverageTicket,
    int? PreviousCancelledCount,
    string PeriodLabel,
    DateOnly ResolvedStartDate,
    DateOnly ResolvedEndDate);

public sealed record PdvSaleHistoryPaymentDto(
    string Method,
    decimal Amount,
    decimal Tendered,
    decimal Change);

public sealed record PdvDailySalesPointDto(
    string Date,
    string Label,
    decimal Revenue,
    int SalesCount);

public sealed record PdvSaleHistoryItemDto(
    Guid Id,
    string ReceiptNumber,
    Guid CashRegisterSessionId,
    Guid? OrderId,
    DateTimeOffset SettledAtUtc,
    DateTimeOffset? CancelledAtUtc,
    string? CancellationReason,
    string Status,
    decimal GrossAmount,
    decimal DiscountAmount,
    decimal NetAmount,
    string CustomerName,
    string? CustomerCpf,
    string OperatorName,
    Guid OperatorUserId,
    string? ItemsSnapshotJson,
    IReadOnlyList<PdvSaleHistoryPaymentDto> Payments,
    string? SourceKind = null,
    string? ChannelLabel = null);

public sealed record PdvSalesHistoryResult(
    PdvSalesHistorySummaryDto Summary,
    IReadOnlyList<PdvSaleHistoryItemDto> Items,
    IReadOnlyList<string> Operators,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    IReadOnlyList<PdvDailySalesPointDto>? DailySeries = null,
    IReadOnlyList<string>? Customers = null);

public sealed record PdvHistoryWindow(
    DateOnly StartDate,
    DateOnly EndDate,
    DateOnly PrevStartDate,
    DateOnly PrevEndDate,
    string PeriodLabel,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    DateTimeOffset PrevStartUtc,
    DateTimeOffset PrevEndUtc,
    TimeSpan BrOffset);

public sealed record PdvSettlementResult(PdvSale Sale, PdvReceiptSnapshot Receipt, bool IsIdempotentReplay = false);

public sealed record CashRegisterClosingReport(
    Guid CashRegisterSessionId,
    string TerminalCode,
    Money OpeningBalance,
    Money ExpectedCashBalance,
    Money CountedCashBalance,
    Money CashVariance,
    IReadOnlyDictionary<PaymentMethod, Money> NetTotalsByPaymentMethod);

/// <summary>
/// Caso de uso operacional de PDV e Caixa: abertura, sangria, suprimento, recebimentos múltiplos,
/// troco, descontos com aprovação gerencial, cancelamentos autorizados e conferência de fechamento (Seção 23).
/// </summary>
public sealed class PdvCashierService
{
    private readonly ICashRegisterRepository _registerRepo;
    private readonly IPdvSaleRepository _saleRepo;
    private readonly ITenantContext _tenantContext;
    private readonly IClock _clock;

    public PdvCashierService(
        ICashRegisterRepository registerRepo,
        IPdvSaleRepository saleRepo,
        ITenantContext tenantContext,
        IClock clock)
    {
        _registerRepo = registerRepo;
        _saleRepo = saleRepo;
        _tenantContext = tenantContext;
        _clock = clock;
    }

    public async Task<Result<CashRegisterSession>> OpenSessionAsync(
        User actor,
        string terminalCode,
        decimal openingBalanceAmount,
        Guid? storeUnitId = null,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Create);
        if (guard.IsFailure)
            return Result.Failure<CashRegisterSession>(guard.Error);

        if (string.IsNullOrWhiteSpace(terminalCode))
            return Result.Failure<CashRegisterSession>(Error.Validation("CashRegister.TerminalRequired", "Código do terminal é obrigatório."));

        var normalizedTerminal = terminalCode.Trim().ToUpperInvariant();
        var alreadyOpen = await _registerRepo.FindOpenByTerminalAsync(normalizedTerminal, cancellationToken);
        if (alreadyOpen is not null)
            return Result.Failure<CashRegisterSession>(Error.Conflict("CashRegister.AlreadyOpen", $"Terminal '{normalizedTerminal}' já possui uma sessão aberta."));

        var moneyRes = Money.Create(openingBalanceAmount);
        if (moneyRes.IsFailure)
            return Result.Failure<CashRegisterSession>(moneyRes.Error);

        var sessionRes = CashRegisterSession.Open(guard.Value, normalizedTerminal, actor.Id, moneyRes.Value, _clock.UtcNow, storeUnitId);
        if (sessionRes.IsFailure)
            return sessionRes;

        await _registerRepo.AddAsync(sessionRes.Value, cancellationToken);
        await _registerRepo.SaveChangesAsync(cancellationToken);
        return sessionRes;
    }

    public async Task<Result<CashMovement>> RegisterCashSupplyAsync(
        User actor,
        Guid sessionId,
        decimal amount,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Edit);
        if (guard.IsFailure)
            return Result.Failure<CashMovement>(guard.Error);

        var session = await _registerRepo.FindByIdAsync(sessionId, cancellationToken);
        if (session is null)
            return Result.Failure<CashMovement>(Error.NotFound("CashRegister.NotFound", "Sessão de caixa não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, session);

        var moneyRes = Money.Create(amount);
        if (moneyRes.IsFailure)
            return Result.Failure<CashMovement>(moneyRes.Error);

        var res = session.RegisterCashSupply(moneyRes.Value, reason, actor.Id, _clock.UtcNow);
        if (res.IsFailure)
            return res;

        await _registerRepo.SaveChangesAsync(cancellationToken);
        return res;
    }

    public async Task<Result<CashMovement>> RegisterCashWithdrawalAsync(
        User actor,
        Guid sessionId,
        decimal amount,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Edit);
        if (guard.IsFailure)
            return Result.Failure<CashMovement>(guard.Error);

        var session = await _registerRepo.FindByIdAsync(sessionId, cancellationToken);
        if (session is null)
            return Result.Failure<CashMovement>(Error.NotFound("CashRegister.NotFound", "Sessão de caixa não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, session);

        var moneyRes = Money.Create(amount);
        if (moneyRes.IsFailure)
            return Result.Failure<CashMovement>(moneyRes.Error);

        var res = session.RegisterCashWithdrawal(moneyRes.Value, reason, actor.Id, _clock.UtcNow);
        if (res.IsFailure)
            return res;

        await _registerRepo.SaveChangesAsync(cancellationToken);
        return res;
    }

    public async Task<Result<PdvSettlementResult>> SettleSaleAsync(
        User actor,
        SettlePdvSaleRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var guard = ValidateTenantActor(actor, PermissionAction.Create);
        if (guard.IsFailure)
            return Result.Failure<PdvSettlementResult>(guard.Error);

        var normalizedKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        if (normalizedKey is not null)
        {
            var existingSale = await _saleRepo.FindByIdempotencyKeyAsync(normalizedKey, cancellationToken);
            if (existingSale is not null)
            {
                TenantGuard.EnsureOwnership(_tenantContext, existingSale);
                return Result.Success(new PdvSettlementResult(existingSale, existingSale.BuildReceiptSnapshot(), IsIdempotentReplay: true));
            }
        }

        var session = await _registerRepo.FindByIdAsync(request.CashRegisterSessionId, cancellationToken);
        if (session is null)
            return Result.Failure<PdvSettlementResult>(Error.NotFound("CashRegister.NotFound", "Sessão de caixa não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, session);

        var grossRes = Money.Create(request.GrossAmount);
        var discountRes = Money.Create(request.DiscountAmount);
        if (grossRes.IsFailure) return Result.Failure<PdvSettlementResult>(grossRes.Error);
        if (discountRes.IsFailure) return Result.Failure<PdvSettlementResult>(discountRes.Error);

        Guid? discountApproverId = null;
        if (discountRes.Value.Amount > 0m)
        {
            var approver = request.DiscountApprover ?? actor;
            if (approver.Scope == UserScope.Establishment && approver.TenantId != guard.Value)
                throw new CrossTenantAccessException(approver.TenantId, guard.Value, "Tentativa de autorizar desconto por usuário de outro estabelecimento.");

            if (!approver.HasPermission(SystemModules.Pdv, PermissionAction.Approve))
            {
                return Result.Failure<PdvSettlementResult>(Error.Forbidden(
                    "PdvSale.DiscountApprovalRequired",
                    "Desconto manual no PDV exige aprovação de gerente ou usuário com permissão de aprovação."));
            }

            discountApproverId = approver.Id;
        }

        var seq = await _saleRepo.CountAllAsync(cancellationToken) + 1;
        var receiptNumber = $"PDV-{seq:D6}";

        var saleRes = PdvSale.CreateAndSettle(
            session,
            request.OrderId,
            receiptNumber,
            grossRes.Value,
            discountRes.Value,
            request.DiscountReason,
            discountApproverId,
            request.Payments,
            actor.Id,
            _clock.UtcNow,
            normalizedKey,
            request.CustomerName,
            request.CustomerCpf,
            string.IsNullOrWhiteSpace(request.OperatorName) ? actor.FullName : request.OperatorName,
            request.ItemsSnapshotJson);

        if (saleRes.IsFailure)
            return Result.Failure<PdvSettlementResult>(saleRes.Error);

        await _saleRepo.AddAsync(saleRes.Value, cancellationToken);
        await _saleRepo.SaveChangesAsync(cancellationToken);

        return Result.Success(new PdvSettlementResult(saleRes.Value, saleRes.Value.BuildReceiptSnapshot()));
    }

    public async Task<Result<PdvSale>> CancelSaleAsync(
        User actor,
        Guid pdvSaleId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Cancel);
        if (guard.IsFailure)
            return Result.Failure<PdvSale>(guard.Error);

        var sale = await _saleRepo.FindByIdAsync(pdvSaleId, cancellationToken);
        if (sale is null)
            return Result.Failure<PdvSale>(Error.NotFound("PdvSale.NotFound", "Venda PDV não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, sale);

        var session = await _registerRepo.FindByIdAsync(sale.CashRegisterSessionId, cancellationToken);
        if (session is null)
            return Result.Failure<PdvSale>(Error.NotFound("CashRegister.NotFound", "Sessão de caixa vinculada não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, session);

        var cancelRes = sale.CancelAndReverseInSession(session, actor.Id, reason, _clock.UtcNow);
        if (cancelRes.IsFailure)
            return Result.Failure<PdvSale>(cancelRes.Error);

        await _saleRepo.SaveChangesAsync(cancellationToken);
        return Result.Success(sale);
    }

    public async Task<Result<CashRegisterClosingReport>> CloseSessionAsync(
        User actor,
        Guid sessionId,
        decimal countedCashAmount,
        string? closingNotes = null,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Edit);
        if (guard.IsFailure)
            return Result.Failure<CashRegisterClosingReport>(guard.Error);

        var session = await _registerRepo.FindByIdAsync(sessionId, cancellationToken);
        if (session is null)
            return Result.Failure<CashRegisterClosingReport>(Error.NotFound("CashRegister.NotFound", "Sessão de caixa não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, session);

        var countedRes = Money.Create(countedCashAmount);
        if (countedRes.IsFailure)
            return Result.Failure<CashRegisterClosingReport>(countedRes.Error);

        var closeRes = session.Close(countedRes.Value, actor.Id, closingNotes, _clock.UtcNow);
        if (closeRes.IsFailure)
            return Result.Failure<CashRegisterClosingReport>(closeRes.Error);

        await _registerRepo.SaveChangesAsync(cancellationToken);

        var totals = Enum.GetValues<PaymentMethod>()
            .ToDictionary(m => m, m => session.GetNetTotalByMethod(m));

        return Result.Success(new CashRegisterClosingReport(
            session.Id,
            session.TerminalCode,
            session.OpeningBalance,
            session.ExpectedCashBalance,
            session.CountedCashBalance!,
            session.CashVariance!,
            totals));
    }

    public async Task<Result<PdvSalesHistoryResult>> SearchSalesHistoryAsync(
        User actor,
        PdvSalesHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var guard = ValidateTenantActor(actor, PermissionAction.View);
        if (guard.IsFailure)
            return Result.Failure<PdvSalesHistoryResult>(guard.Error);

        var window = ResolvePeriodWindow(query.PeriodPreset, query.StartDate, query.EndDate, _clock.UtcNow);
        var allSales = await _saleRepo.ListAllForCurrentTenantAsync(cancellationToken);

        var items = allSales.Select(s => new PdvSaleHistoryItemDto(
            s.Id,
            s.ReceiptNumber,
            s.CashRegisterSessionId,
            s.OrderId,
            s.SettledAtUtc,
            s.CancelledAtUtc,
            s.CancellationReason,
            s.Status.ToString(),
            s.GrossAmount.Amount,
            s.DiscountAmount.Amount,
            s.NetAmount.Amount,
            string.IsNullOrWhiteSpace(s.CustomerName) ? "Consumidor" : s.CustomerName!,
            s.CustomerCpf,
            string.IsNullOrWhiteSpace(s.OperatorName) ? "Caixa" : s.OperatorName!,
            s.OperatorUserId,
            s.ItemsSnapshotJson,
            s.Payments.Select(p => new PdvSaleHistoryPaymentDto(
                p.Method.ToString(),
                p.AllocatedAmount.Amount,
                p.TenderedAmount.Amount,
                p.ChangeAmount.Amount)).ToList(),
            "PdvSale",
            !string.IsNullOrWhiteSpace(s.IdempotencyKey) && s.IdempotencyKey.StartsWith("dining-tab-close:", StringComparison.OrdinalIgnoreCase)
                ? "Salão"
                : "PDV Balcão")).ToList();

        return Result.Success(BuildSalesHistoryResult(items, query, window));
    }

    public static PdvHistoryWindow ResolvePeriodWindow(
        string? periodPreset,
        DateOnly? queryStart,
        DateOnly? queryEnd,
        DateTimeOffset utcNow)
    {
        var brOffset = TimeSpan.FromHours(-3);
        var nowBr = utcNow.ToOffset(brOffset);
        var todayBr = DateOnly.FromDateTime(nowBr.Date);
        var preset = string.IsNullOrWhiteSpace(periodPreset)
            ? "today"
            : periodPreset.Trim().ToLowerInvariant();

        DateOnly startDate;
        DateOnly endDate;
        DateOnly prevStartDate;
        DateOnly prevEndDate;
        string periodLabel;

        switch (preset)
        {
            case "this_week":
            case "week":
                endDate = todayBr;
                startDate = todayBr.AddDays(-(int)todayBr.DayOfWeek);
                prevEndDate = startDate.AddDays(-1);
                prevStartDate = prevEndDate.AddDays(-6);
                periodLabel = "Esta semana";
                break;
            case "last_7_days":
            case "7d":
                endDate = todayBr;
                startDate = todayBr.AddDays(-6);
                prevEndDate = startDate.AddDays(-1);
                prevStartDate = prevEndDate.AddDays(-6);
                periodLabel = "Últimos 7 dias";
                break;
            case "this_month":
            case "month":
                startDate = new DateOnly(todayBr.Year, todayBr.Month, 1);
                endDate = todayBr;
                var prevMonthLastDay = startDate.AddDays(-1);
                prevStartDate = new DateOnly(prevMonthLastDay.Year, prevMonthLastDay.Month, 1);
                prevEndDate = prevMonthLastDay;
                periodLabel = "Este mês";
                break;
            case "previous_month":
            case "last_month":
                var firstOfCurrentMonth = new DateOnly(todayBr.Year, todayBr.Month, 1);
                endDate = firstOfCurrentMonth.AddDays(-1);
                startDate = new DateOnly(endDate.Year, endDate.Month, 1);
                prevEndDate = startDate.AddDays(-1);
                prevStartDate = new DateOnly(prevEndDate.Year, prevEndDate.Month, 1);
                periodLabel = "Mês anterior";
                break;
            case "custom":
                startDate = queryStart ?? todayBr;
                endDate = queryEnd ?? startDate;
                if (endDate < startDate)
                    (startDate, endDate) = (endDate, startDate);
                var spanDays = Math.Max(1, endDate.DayNumber - startDate.DayNumber + 1);
                prevEndDate = startDate.AddDays(-1);
                prevStartDate = prevEndDate.AddDays(-(spanDays - 1));
                periodLabel = $"{startDate:dd/MM/yyyy} ~ {endDate:dd/MM/yyyy}";
                break;
            default:
                startDate = todayBr;
                endDate = todayBr;
                prevStartDate = todayBr.AddDays(-1);
                prevEndDate = todayBr.AddDays(-1);
                periodLabel = "Hoje";
                break;
        }

        var startUtc = new DateTimeOffset(startDate.ToDateTime(TimeOnly.MinValue), brOffset).ToUniversalTime();
        var endUtc = new DateTimeOffset(endDate.ToDateTime(new TimeOnly(23, 59, 59, 999)), brOffset).ToUniversalTime();
        var prevStartUtc = new DateTimeOffset(prevStartDate.ToDateTime(TimeOnly.MinValue), brOffset).ToUniversalTime();
        var prevEndUtc = new DateTimeOffset(prevEndDate.ToDateTime(new TimeOnly(23, 59, 59, 999)), brOffset).ToUniversalTime();

        return new PdvHistoryWindow(
            startDate,
            endDate,
            prevStartDate,
            prevEndDate,
            periodLabel,
            startUtc,
            endUtc,
            prevStartUtc,
            prevEndUtc,
            brOffset);
    }

    public static PdvSalesHistoryResult BuildSalesHistoryResult(
        IReadOnlyList<PdvSaleHistoryItemDto> allItems,
        PdvSalesHistoryQuery query,
        PdvHistoryWindow window)
    {
        static bool SnapshotContainsTerm(string? snapshotJson, string needle)
        {
            if (string.IsNullOrWhiteSpace(snapshotJson)) return false;
            try
            {
                using var doc = JsonDocument.Parse(snapshotJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.TryGetProperty("title", out var tProp) &&
                        tProp.ValueKind == JsonValueKind.String &&
                        (tProp.GetString() ?? string.Empty).Contains(needle, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                    if (el.TryGetProperty("detail", out var dProp) &&
                        dProp.ValueKind == JsonValueKind.String &&
                        (dProp.GetString() ?? string.Empty).Contains(needle, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                return snapshotJson.Contains(needle, StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        static bool MatchesAttributeFilters(PdvSaleHistoryItemDto s, PdvSalesHistoryQuery q)
        {
            if (!string.IsNullOrWhiteSpace(q.Search))
            {
                var needle = q.Search.Trim();
                var needleDigits = new string(needle.Where(char.IsDigit).ToArray());
                var cpfDigits = new string((s.CustomerCpf ?? string.Empty).Where(char.IsDigit).ToArray());
                var matchedSearch =
                    s.ReceiptNumber.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                    s.CustomerName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                    s.OperatorName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(s.ChannelLabel) && s.ChannelLabel.Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
                    (needleDigits.Length >= 3 && cpfDigits.Contains(needleDigits, StringComparison.Ordinal)) ||
                    SnapshotContainsTerm(s.ItemsSnapshotJson, needle);
                if (!matchedSearch)
                    return false;
            }

            if (!string.IsNullOrWhiteSpace(q.CustomerName) &&
                !q.CustomerName.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                var needle = q.CustomerName.Trim();
                if (!s.CustomerName.Contains(needle, StringComparison.OrdinalIgnoreCase) &&
                    !s.ReceiptNumber.Contains(needle, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(q.CustomerCpf))
            {
                var needleDigits = new string(q.CustomerCpf.Where(char.IsDigit).ToArray());
                var cpfDigits = new string((s.CustomerCpf ?? string.Empty).Where(char.IsDigit).ToArray());
                if (needleDigits.Length > 0 && !cpfDigits.Contains(needleDigits, StringComparison.Ordinal))
                    return false;
            }

            if (!string.IsNullOrWhiteSpace(q.OperatorName) &&
                !q.OperatorName.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (!s.OperatorName.Equals(q.OperatorName.Trim(), StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            if (!string.IsNullOrWhiteSpace(q.Status) &&
                !q.Status.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (!s.Status.Equals(q.Status.Trim(), StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            if (!string.IsNullOrWhiteSpace(q.PaymentMethod) &&
                !q.PaymentMethod.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (q.PaymentMethod.Equals("multi", StringComparison.OrdinalIgnoreCase))
                {
                    if (s.Payments.Count <= 1) return false;
                }
                else if (q.PaymentMethod.Equals("Card", StringComparison.OrdinalIgnoreCase))
                {
                    if (!s.Payments.Any(p => p.Method is "CreditCard" or "DebitCard"))
                        return false;
                }
                else if (!s.Payments.Any(p => p.Method.Equals(q.PaymentMethod.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }
            }

            return true;
        }

        var inPeriodAll = allItems
            .Where(s => s.SettledAtUtc >= window.StartUtc && s.SettledAtUtc <= window.EndUtc)
            .ToList();

        var prevPeriodAll = allItems
            .Where(s => s.SettledAtUtc >= window.PrevStartUtc && s.SettledAtUtc <= window.PrevEndUtc)
            .ToList();

        var filteredInPeriod = inPeriodAll
            .Where(s => MatchesAttributeFilters(s, query))
            .OrderByDescending(s => s.SettledAtUtc)
            .ToList();

        var filteredPrevPeriod = prevPeriodAll
            .Where(s => MatchesAttributeFilters(s, query))
            .ToList();

        var settledInPeriod = filteredInPeriod.Where(s => !s.Status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase)).ToList();
        var cancelledInPeriod = filteredInPeriod.Where(s => s.Status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase)).ToList();
        var totalSales = settledInPeriod.Count;
        var totalRevenue = decimal.Round(settledInPeriod.Sum(s => s.NetAmount), 2, MidpointRounding.ToEven);
        var averageTicket = totalSales > 0 ? decimal.Round(totalRevenue / totalSales, 2, MidpointRounding.ToEven) : 0m;
        var cancelledCount = cancelledInPeriod.Count;

        var prevSettled = filteredPrevPeriod.Where(s => !s.Status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase)).ToList();
        var prevCancelled = filteredPrevPeriod.Where(s => s.Status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase)).ToList();
        int? prevTotalSales = filteredPrevPeriod.Count > 0 ? prevSettled.Count : null;
        decimal? prevRevenue = filteredPrevPeriod.Count > 0 ? decimal.Round(prevSettled.Sum(s => s.NetAmount), 2, MidpointRounding.ToEven) : null;
        decimal? prevTicket = prevSettled.Count > 0 && prevRevenue.HasValue
            ? decimal.Round(prevRevenue.Value / prevSettled.Count, 2, MidpointRounding.ToEven)
            : null;
        int? prevCancelledCount = filteredPrevPeriod.Count > 0 ? prevCancelled.Count : null;

        // Build daily dynamic chart series across window (for single-day "Hoje", show trailing 7 real days so trend bar+line renders meaningfully).
        var chartStart = window.StartDate == window.EndDate
            ? window.EndDate.AddDays(-6)
            : window.StartDate;
        var chartEnd = window.EndDate;
        if (chartEnd.DayNumber - chartStart.DayNumber > 31)
            chartStart = chartEnd.AddDays(-30);

        var chartStartUtc = new DateTimeOffset(chartStart.ToDateTime(TimeOnly.MinValue), window.BrOffset).ToUniversalTime();
        var chartEndUtc = new DateTimeOffset(chartEnd.ToDateTime(new TimeOnly(23, 59, 59, 999)), window.BrOffset).ToUniversalTime();
        var countCancelledOnly = string.Equals(query.Status, "Cancelled", StringComparison.OrdinalIgnoreCase);

        var chartGrouped = allItems
            .Where(s => s.SettledAtUtc >= chartStartUtc && s.SettledAtUtc <= chartEndUtc)
            .Where(s => MatchesAttributeFilters(s, query))
            .Where(s => countCancelledOnly
                ? s.Status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase)
                : !s.Status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase))
            .GroupBy(s => DateOnly.FromDateTime(s.SettledAtUtc.ToOffset(window.BrOffset).Date))
            .ToDictionary(
                g => g.Key,
                g => (Revenue: decimal.Round(g.Sum(x => x.NetAmount), 2, MidpointRounding.ToEven), Count: g.Count()));

        var dailySeries = new List<PdvDailySalesPointDto>();
        for (var d = chartStart; d <= chartEnd; d = d.AddDays(1))
        {
            var entry = chartGrouped.TryGetValue(d, out var val) ? val : (Revenue: 0m, Count: 0);
            dailySeries.Add(new PdvDailySalesPointDto(
                d.ToString("yyyy-MM-dd"),
                $"{d:dd/MM}",
                entry.Revenue,
                entry.Count));
        }

        var operators = allItems
            .Select(s => s.OperatorName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var customers = allItems
            .Select(s => s.CustomerName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Take(100)
            .ToList();

        var pageSize = Math.Clamp(query.PageSize, 1, 50);
        var totalCount = filteredInPeriod.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        var page = Math.Clamp(query.Page, 1, totalPages);

        var pageItems = filteredInPeriod
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        return new PdvSalesHistoryResult(
            new PdvSalesHistorySummaryDto(
                totalSales,
                totalRevenue,
                averageTicket,
                cancelledCount,
                prevTotalSales,
                prevRevenue,
                prevTicket,
                prevCancelledCount,
                window.PeriodLabel,
                window.StartDate,
                window.EndDate),
            pageItems,
            operators,
            page,
            pageSize,
            totalCount,
            totalPages,
            dailySeries,
            customers);
    }

    private Result<Guid> ValidateTenantActor(User actor, PermissionAction action)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var currentTenantId = TenantGuard.EnsureResolved(_tenantContext);

        if (actor.Scope == UserScope.Establishment && actor.TenantId != currentTenantId)
            throw new CrossTenantAccessException(actor.TenantId, currentTenantId, "Tentativa de operar PDV/Caixa de outro estabelecimento.");

        if (!actor.HasPermission(SystemModules.Pdv, action))
            return Result.Failure<Guid>(Error.Forbidden("Pdv.Forbidden", "Permissão insuficiente para operar o PDV e Caixa."));

        return Result.Success(currentTenantId);
    }
}
