using Pitako.SharedKernel.Abstractions;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Modules.MasterPanel.Domain;

public enum SaasFinancialKind
{
    Receivable = 1,
    Payable = 2
}

public enum SaasFinancialCategory
{
    SubscriptionMrr = 1,
    SetupFee = 2,
    GatewayFee = 3,
    CloudInfra = 4,
    Taxes = 5,
    Payroll = 6,
    Marketing = 7,
    SupportAndOps = 8,
    OtherRevenue = 9,
    OtherExpense = 10
}

public enum SaasEntryStatus
{
    Open = 1,
    Settled = 2,
    Overdue = 3,
    Cancelled = 4
}

public enum SaasCashFlowDirection
{
    Inflow = 1,
    Outflow = 2
}

/// <summary>
/// Título financeiro exclusivo da empresa operadora do SaaS PITAKO (Contas a Receber e a Pagar),
/// sem vínculo de tenant das lojas clientes.
/// </summary>
public sealed class SaasFinancialEntry : AggregateRoot<Guid>, IAuditableEntity
{
    private SaasFinancialEntry()
    {
        Description = string.Empty;
        CounterpartyName = string.Empty;
        Amount = Money.Zero();
    }

    private SaasFinancialEntry(
        Guid id,
        SaasFinancialKind kind,
        SaasFinancialCategory category,
        string description,
        string counterpartyName,
        string? documentReference,
        Money amount,
        DateTimeOffset dueDateUtc,
        Guid? sourceInvoiceId,
        Guid? customerAccountId,
        string? notes) : base(id)
    {
        Kind = kind;
        Category = category;
        Description = description;
        CounterpartyName = counterpartyName;
        DocumentReference = documentReference;
        Amount = amount;
        DueDateUtc = dueDateUtc;
        Status = SaasEntryStatus.Open;
        SourceInvoiceId = sourceInvoiceId;
        CustomerAccountId = customerAccountId;
        Notes = notes;
    }

    public SaasFinancialKind Kind { get; private set; }
    public SaasFinancialCategory Category { get; private set; }
    public string Description { get; private set; }
    public string CounterpartyName { get; private set; }
    public string? DocumentReference { get; private set; }
    public Money Amount { get; private set; }
    public DateTimeOffset DueDateUtc { get; private set; }
    public SaasEntryStatus Status { get; private set; }
    public DateTimeOffset? SettledAtUtc { get; private set; }
    public string? PaymentMethod { get; private set; }
    public Guid? SourceInvoiceId { get; private set; }
    public Guid? CustomerAccountId { get; private set; }
    public string? Notes { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public static Result<SaasFinancialEntry> Create(
        SaasFinancialKind kind,
        SaasFinancialCategory category,
        string description,
        string counterpartyName,
        Money amount,
        DateTimeOffset dueDateUtc,
        string? documentReference = null,
        Guid? sourceInvoiceId = null,
        Guid? customerAccountId = null,
        string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(description))
            return Result.Failure<SaasFinancialEntry>(Error.Validation("SaasFinance.DescriptionRequired", "Descrição do lançamento é obrigatória."));

        if (string.IsNullOrWhiteSpace(counterpartyName))
            return Result.Failure<SaasFinancialEntry>(Error.Validation("SaasFinance.CounterpartyRequired", "Cliente/Fornecedor do lançamento é obrigatório."));

        if (amount.Amount <= 0m)
            return Result.Failure<SaasFinancialEntry>(Error.Validation("SaasFinance.AmountPositive", "O valor do lançamento deve ser maior que zero."));

        return Result.Success(new SaasFinancialEntry(
            Guid.NewGuid(),
            kind,
            category,
            description.Trim(),
            counterpartyName.Trim(),
            string.IsNullOrWhiteSpace(documentReference) ? null : documentReference.Trim(),
            amount,
            dueDateUtc,
            sourceInvoiceId,
            customerAccountId,
            string.IsNullOrWhiteSpace(notes) ? null : notes.Trim()));
    }

    public Result<(SaasCashFlowLedgerEntry Ledger, bool JustSettled)> Settle(
        DateTimeOffset settledAtUtc,
        string paymentMethod)
    {
        if (Status == SaasEntryStatus.Cancelled)
            return Result.Failure<(SaasCashFlowLedgerEntry, bool)>(Error.Conflict("SaasFinance.Cancelled", "Lançamento cancelado não pode ser baixado."));

        if (Status == SaasEntryStatus.Settled)
            return Result.Failure<(SaasCashFlowLedgerEntry, bool)>(Error.Conflict("SaasFinance.AlreadySettled", "Lançamento já está liquidado."));

        var cleanMethod = string.IsNullOrWhiteSpace(paymentMethod) ? "PIX / Manual" : paymentMethod.Trim();
        Status = SaasEntryStatus.Settled;
        SettledAtUtc = settledAtUtc;
        PaymentMethod = cleanMethod;
        UpdatedAtUtc = settledAtUtc;

        var direction = Kind == SaasFinancialKind.Receivable
            ? SaasCashFlowDirection.Inflow
            : SaasCashFlowDirection.Outflow;

        var ledger = new SaasCashFlowLedgerEntry(
            Guid.NewGuid(),
            Id,
            SourceInvoiceId,
            direction,
            Category,
            Description,
            Amount,
            settledAtUtc,
            cleanMethod);

        return Result.Success((ledger, true));
    }

    public Result Cancel(DateTimeOffset utcNow, string? reason = null)
    {
        if (Status == SaasEntryStatus.Settled)
            return Result.Failure(Error.Conflict("SaasFinance.SettledCannotCancel", "Lançamento já liquidado não pode ser cancelado."));

        if (Status == SaasEntryStatus.Cancelled)
            return Result.Success();

        Status = SaasEntryStatus.Cancelled;
        if (!string.IsNullOrWhiteSpace(reason))
            Notes = string.IsNullOrWhiteSpace(Notes) ? reason.Trim() : $"{Notes} | Cancelado: {reason.Trim()}";
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    public bool RefreshOverdue(DateTimeOffset utcNow)
    {
        if (Status == SaasEntryStatus.Open && DueDateUtc < utcNow)
        {
            Status = SaasEntryStatus.Overdue;
            UpdatedAtUtc = utcNow;
            return true;
        }
        return false;
    }

    public void SetCreatedAudit(DateTimeOffset timestampUtc)
    {
        if (CreatedAtUtc == default)
            CreatedAtUtc = timestampUtc;
    }

    public void SetUpdatedAudit(DateTimeOffset timestampUtc) => UpdatedAtUtc = timestampUtc;
}

/// <summary>
/// Razão imutável de fluxo de caixa realizado da empresa SaaS PITAKO.
/// </summary>
public sealed class SaasCashFlowLedgerEntry : Entity<Guid>
{
    private SaasCashFlowLedgerEntry()
    {
        Description = string.Empty;
        Amount = Money.Zero();
        PaymentMethod = string.Empty;
    }

    public SaasCashFlowLedgerEntry(
        Guid id,
        Guid? financialEntryId,
        Guid? invoiceId,
        SaasCashFlowDirection direction,
        SaasFinancialCategory category,
        string description,
        Money amount,
        DateTimeOffset occurredAtUtc,
        string paymentMethod) : base(id)
    {
        FinancialEntryId = financialEntryId;
        InvoiceId = invoiceId;
        Direction = direction;
        Category = category;
        Description = description.Trim();
        Amount = amount;
        OccurredAtUtc = occurredAtUtc;
        PaymentMethod = paymentMethod.Trim();
    }

    public Guid? FinancialEntryId { get; private set; }
    public Guid? InvoiceId { get; private set; }
    public SaasCashFlowDirection Direction { get; private set; }
    public SaasFinancialCategory Category { get; private set; }
    public string Description { get; private set; }
    public Money Amount { get; private set; }
    public DateTimeOffset OccurredAtUtc { get; private set; }
    public string PaymentMethod { get; private set; }
}

/// <summary>
/// Trilha imutável de auditoria das operações financeiras e exportações do SaaS PITAKO.
/// </summary>
public sealed class SaasFinancialAuditLog : Entity<Guid>
{
    private SaasFinancialAuditLog()
    {
        EntityType = string.Empty;
        Action = string.Empty;
        AfterJson = string.Empty;
        Reason = string.Empty;
    }

    public SaasFinancialAuditLog(
        Guid id,
        string entityType,
        Guid? entityId,
        string action,
        Guid actorUserId,
        string? beforeJson,
        string afterJson,
        string reason,
        string? ipAddress,
        DateTimeOffset occurredAtUtc) : base(id)
    {
        EntityType = entityType.Trim();
        EntityId = entityId;
        Action = action.Trim();
        ActorUserId = actorUserId;
        BeforeJson = beforeJson;
        AfterJson = afterJson;
        Reason = reason.Trim();
        IpAddress = string.IsNullOrWhiteSpace(ipAddress) ? null : ipAddress.Trim();
        OccurredAtUtc = occurredAtUtc;
    }

    public string EntityType { get; private set; }
    public Guid? EntityId { get; private set; }
    public string Action { get; private set; }
    public Guid ActorUserId { get; private set; }
    public string? BeforeJson { get; private set; }
    public string AfterJson { get; private set; }
    public string Reason { get; private set; }
    public string? IpAddress { get; private set; }
    public DateTimeOffset OccurredAtUtc { get; private set; }
}
