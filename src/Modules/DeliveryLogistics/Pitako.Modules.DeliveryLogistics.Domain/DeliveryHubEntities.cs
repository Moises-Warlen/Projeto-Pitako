using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Modules.DeliveryLogistics.Domain;

/// <summary>
/// Configurações operacionais da Central Logística por estabelecimento (schema delivery, isolado por TenantId/RLS).
/// </summary>
public sealed class DeliveryHubSettings : TenantScopedEntity
{
    private DeliveryHubSettings()
    {
    }

    private DeliveryHubSettings(
        Guid id,
        Guid tenantId,
        bool autoDispatchEnabled,
        int slaTargetMinutes,
        bool autoSyncMarketplaces,
        bool requireDeliveryPin,
        bool requireDeliveryPhoto,
        bool whatsappNotifyOnDispatch) : base(id, tenantId)
    {
        AutoDispatchEnabled = autoDispatchEnabled;
        SlaTargetMinutes = Math.Clamp(slaTargetMinutes, 10, 180);
        AutoSyncMarketplaces = autoSyncMarketplaces;
        RequireDeliveryPin = requireDeliveryPin;
        RequireDeliveryPhoto = requireDeliveryPhoto;
        WhatsappNotifyOnDispatch = whatsappNotifyOnDispatch;
    }

    public bool AutoDispatchEnabled { get; private set; }
    public int SlaTargetMinutes { get; private set; }
    public bool AutoSyncMarketplaces { get; private set; }
    public bool RequireDeliveryPin { get; private set; }
    public bool RequireDeliveryPhoto { get; private set; }
    public bool WhatsappNotifyOnDispatch { get; private set; }

    public static DeliveryHubSettings CreateDefault(Guid tenantId) =>
        new(Guid.NewGuid(), tenantId, false, 35, true, true, false, true);

    public void Update(
        bool autoDispatchEnabled,
        int slaTargetMinutes,
        bool autoSyncMarketplaces,
        bool requireDeliveryPin,
        bool requireDeliveryPhoto,
        bool whatsappNotifyOnDispatch)
    {
        AutoDispatchEnabled = autoDispatchEnabled;
        SlaTargetMinutes = Math.Clamp(slaTargetMinutes, 10, 180);
        AutoSyncMarketplaces = autoSyncMarketplaces;
        RequireDeliveryPin = requireDeliveryPin;
        RequireDeliveryPhoto = requireDeliveryPhoto;
        WhatsappNotifyOnDispatch = whatsappNotifyOnDispatch;
    }
}

/// <summary>
/// Escala de trabalho e diária combinada para motoboy próprio do estabelecimento.
/// </summary>
public sealed class DeliveryShift : TenantScopedEntity
{
    private DeliveryShift()
    {
        CourierName = string.Empty;
        ShiftWindow = string.Empty;
        DailyRate = Money.Zero();
        DaysCsv = string.Empty;
    }

    private DeliveryShift(
        Guid id,
        Guid tenantId,
        Guid? courierId,
        string courierName,
        string shiftWindow,
        Money dailyRate,
        string daysCsv,
        bool active) : base(id, tenantId)
    {
        CourierId = courierId == Guid.Empty ? null : courierId;
        CourierName = courierName;
        ShiftWindow = shiftWindow;
        DailyRate = Money.Create(dailyRate.Amount, dailyRate.Currency).Value;
        DaysCsv = daysCsv;
        Active = active;
    }

    public Guid? CourierId { get; private set; }
    public string CourierName { get; private set; }
    public string ShiftWindow { get; private set; }
    public Money DailyRate { get; private set; }
    public string DaysCsv { get; private set; }
    public bool Active { get; private set; }

    public static Result<DeliveryShift> Create(
        Guid tenantId,
        Guid? courierId,
        string? courierName,
        string? shiftWindow,
        Money dailyRate,
        string? daysCsv,
        bool active = true)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<DeliveryShift>(Error.Validation("DeliveryShift.TenantRequired", "TenantId é obrigatório."));
        ArgumentNullException.ThrowIfNull(dailyRate);

        var name = string.IsNullOrWhiteSpace(courierName) ? "Motoboy Escala" : courierName.Trim();
        var window = string.IsNullOrWhiteSpace(shiftWindow) ? "18:00 - 23:30" : shiftWindow.Trim();
        var days = string.IsNullOrWhiteSpace(daysCsv) ? "Sex, Sáb, Dom" : daysCsv.Trim();

        return Result.Success(new DeliveryShift(Guid.NewGuid(), tenantId, courierId, name, window, dailyRate, days, active));
    }

    public void ToggleActive() => Active = !Active;
}

/// <summary>
/// Mensagem de comunicação operacional entre loja e entregador próprio.
/// </summary>
public sealed class DeliveryChatMessage : TenantScopedEntity
{
    private DeliveryChatMessage()
    {
        CourierName = string.Empty;
        SenderRole = string.Empty;
        Message = string.Empty;
    }

    private DeliveryChatMessage(
        Guid id,
        Guid tenantId,
        Guid? courierId,
        Guid? senderUserId,
        string courierName,
        string senderRole,
        string? orderNumber,
        string message,
        DateTimeOffset sentAtUtc) : base(id, tenantId)
    {
        CourierId = courierId == Guid.Empty ? null : courierId;
        SenderUserId = senderUserId == Guid.Empty ? null : senderUserId;
        CourierName = courierName;
        SenderRole = senderRole;
        OrderNumber = string.IsNullOrWhiteSpace(orderNumber) ? null : orderNumber.Trim();
        Message = message;
        SentAtUtc = sentAtUtc;
    }

    public Guid? CourierId { get; private set; }
    public Guid? SenderUserId { get; private set; }
    public string CourierName { get; private set; }
    public string SenderRole { get; private set; }
    public string? OrderNumber { get; private set; }
    public string Message { get; private set; }
    public DateTimeOffset SentAtUtc { get; private set; }

    public static Result<DeliveryChatMessage> Create(
        Guid tenantId,
        Guid? courierId,
        Guid? senderUserId,
        string? courierName,
        string? senderRole,
        string? orderNumber,
        string message,
        DateTimeOffset sentAtUtc)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<DeliveryChatMessage>(Error.Validation("DeliveryChat.TenantRequired", "TenantId é obrigatório."));
        if (string.IsNullOrWhiteSpace(message))
            return Result.Failure<DeliveryChatMessage>(Error.Validation("Chat.Empty", "Mensagem é obrigatória."));

        var trimmed = message.Trim();
        if (trimmed.Length > 1000)
            trimmed = trimmed[..1000];

        return Result.Success(new DeliveryChatMessage(
            Guid.NewGuid(),
            tenantId,
            courierId,
            senderUserId,
            string.IsNullOrWhiteSpace(courierName) ? "Motoboy" : courierName.Trim(),
            string.IsNullOrWhiteSpace(senderRole) ? "Loja / Despacho" : senderRole.Trim(),
            orderNumber,
            trimmed,
            sentAtUtc));
    }
}

/// <summary>
/// Registro de confirmação de entrega (PIN, localização opcional e comprovante opcional).
/// </summary>
public sealed class DeliveryConfirmation : TenantScopedEntity
{
    private DeliveryConfirmation()
    {
        OrderNumber = string.Empty;
        ConfirmationCode = string.Empty;
        Notes = string.Empty;
    }

    private DeliveryConfirmation(
        Guid id,
        Guid tenantId,
        Guid orderId,
        Guid? dispatchRunId,
        Guid? courierId,
        string orderNumber,
        string confirmationCode,
        bool pinVerified,
        string? photoUrl,
        double? latitude,
        double? longitude,
        string notes,
        DateTimeOffset confirmedAtUtc) : base(id, tenantId)
    {
        OrderId = orderId;
        DispatchRunId = dispatchRunId == Guid.Empty ? null : dispatchRunId;
        CourierId = courierId == Guid.Empty ? null : courierId;
        OrderNumber = orderNumber;
        ConfirmationCode = confirmationCode;
        PinVerified = pinVerified;
        PhotoUrl = string.IsNullOrWhiteSpace(photoUrl) ? null : photoUrl.Trim();
        Latitude = latitude;
        Longitude = longitude;
        Notes = notes;
        ConfirmedAtUtc = confirmedAtUtc;
    }

    public Guid OrderId { get; private set; }
    public Guid? DispatchRunId { get; private set; }
    public Guid? CourierId { get; private set; }
    public string OrderNumber { get; private set; }
    public string ConfirmationCode { get; private set; }
    public bool PinVerified { get; private set; }
    public string? PhotoUrl { get; private set; }
    public double? Latitude { get; private set; }
    public double? Longitude { get; private set; }
    public string Notes { get; private set; }
    public DateTimeOffset ConfirmedAtUtc { get; private set; }

    public static Result<DeliveryConfirmation> Create(
        Guid tenantId,
        Guid orderId,
        Guid? dispatchRunId,
        Guid? courierId,
        string orderNumber,
        string? confirmationCode,
        bool pinVerified,
        string? photoUrl,
        double? latitude,
        double? longitude,
        string? notes,
        DateTimeOffset confirmedAtUtc)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<DeliveryConfirmation>(Error.Validation("DeliveryConfirmation.TenantRequired", "TenantId é obrigatório."));
        if (orderId == Guid.Empty || string.IsNullOrWhiteSpace(orderNumber))
            return Result.Failure<DeliveryConfirmation>(Error.Validation("DeliveryConfirmation.OrderRequired", "Pedido é obrigatório."));

        return Result.Success(new DeliveryConfirmation(
            Guid.NewGuid(),
            tenantId,
            orderId,
            dispatchRunId,
            courierId,
            orderNumber.Trim().ToUpperInvariant(),
            string.IsNullOrWhiteSpace(confirmationCode) ? "BAIXA-DIRETA" : confirmationCode.Trim(),
            pinVerified,
            photoUrl,
            latitude,
            longitude,
            string.IsNullOrWhiteSpace(notes) ? "Entrega confirmada no painel logístico" : notes.Trim(),
            confirmedAtUtc));
    }
}

public enum DeliveryOccurrenceReason
{
    CustomerAbsent = 1,
    WrongAddress = 2,
    CustomerNoPin = 3,
    OrderRefused = 4,
    VehicleIssue = 5,
    AccessIssue = 6,
    CommunicationFailure = 7,
    Other = 8
}

public enum DeliveryOccurrenceResolution
{
    Pending = 1,
    RetryQueued = 2,
    ReturnedCancelled = 3,
    Resolved = 4
}

/// <summary>
/// Ocorrência registrada pelo entregador ou pela loja durante tentativa de entrega (Módulo G / Fase 9).
/// </summary>
public sealed class DeliveryOccurrence : TenantScopedEntity
{
    private DeliveryOccurrence()
    {
        OrderNumber = string.Empty;
        CourierName = string.Empty;
        ReasonLabel = string.Empty;
        Details = string.Empty;
    }

    private DeliveryOccurrence(
        Guid id,
        Guid tenantId,
        Guid orderId,
        Guid dispatchRunId,
        Guid stopId,
        Guid courierId,
        string orderNumber,
        string courierName,
        DeliveryOccurrenceReason reasonCode,
        string reasonLabel,
        string details,
        string? photoUrl,
        double? latitude,
        double? longitude,
        DateTimeOffset occurredAtUtc) : base(id, tenantId)
    {
        OrderId = orderId;
        DispatchRunId = dispatchRunId;
        StopId = stopId;
        CourierId = courierId;
        OrderNumber = orderNumber;
        CourierName = courierName;
        ReasonCode = reasonCode;
        ReasonLabel = reasonLabel;
        Details = details;
        PhotoUrl = string.IsNullOrWhiteSpace(photoUrl) ? null : photoUrl.Trim();
        Latitude = latitude;
        Longitude = longitude;
        ResolutionStatus = DeliveryOccurrenceResolution.Pending;
        OccurredAtUtc = occurredAtUtc;
    }

    public Guid OrderId { get; private set; }
    public Guid DispatchRunId { get; private set; }
    public Guid StopId { get; private set; }
    public Guid CourierId { get; private set; }
    public string OrderNumber { get; private set; }
    public string CourierName { get; private set; }
    public DeliveryOccurrenceReason ReasonCode { get; private set; }
    public string ReasonLabel { get; private set; }
    public string Details { get; private set; }
    public string? PhotoUrl { get; private set; }
    public double? Latitude { get; private set; }
    public double? Longitude { get; private set; }
    public DeliveryOccurrenceResolution ResolutionStatus { get; private set; }
    public DateTimeOffset OccurredAtUtc { get; private set; }
    public DateTimeOffset? ResolvedAtUtc { get; private set; }
    public string? ResolutionNotes { get; private set; }

    public static string DefaultLabelFor(DeliveryOccurrenceReason reason) => reason switch
    {
        DeliveryOccurrenceReason.CustomerAbsent => "Cliente ausente",
        DeliveryOccurrenceReason.WrongAddress => "Endereço incorreto",
        DeliveryOccurrenceReason.CustomerNoPin => "Cliente não informou o PIN",
        DeliveryOccurrenceReason.OrderRefused => "Pedido recusado",
        DeliveryOccurrenceReason.VehicleIssue => "Problema com veículo",
        DeliveryOccurrenceReason.AccessIssue => "Problema de acesso ao endereço",
        DeliveryOccurrenceReason.CommunicationFailure => "Falha de comunicação",
        _ => "Outra ocorrência"
    };

    public static Result<DeliveryOccurrence> Create(
        Guid tenantId,
        Guid orderId,
        Guid dispatchRunId,
        Guid stopId,
        Guid courierId,
        string orderNumber,
        string courierName,
        DeliveryOccurrenceReason reasonCode,
        string? customLabel,
        string? details,
        string? photoUrl,
        double? latitude,
        double? longitude,
        DateTimeOffset occurredAtUtc)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<DeliveryOccurrence>(Error.Validation("Occurrence.TenantRequired", "TenantId é obrigatório."));
        if (orderId == Guid.Empty || string.IsNullOrWhiteSpace(orderNumber))
            return Result.Failure<DeliveryOccurrence>(Error.Validation("Occurrence.OrderRequired", "Pedido é obrigatório."));

        var label = string.IsNullOrWhiteSpace(customLabel) ? DefaultLabelFor(reasonCode) : customLabel.Trim();
        var note = string.IsNullOrWhiteSpace(details) ? label : details.Trim();
        if (note.Length > 500) note = note[..500];

        return Result.Success(new DeliveryOccurrence(
            Guid.NewGuid(),
            tenantId,
            orderId,
            dispatchRunId,
            stopId,
            courierId,
            orderNumber.Trim().ToUpperInvariant(),
            string.IsNullOrWhiteSpace(courierName) ? "Entregador" : courierName.Trim(),
            reasonCode,
            label,
            note,
            photoUrl,
            latitude,
            longitude,
            occurredAtUtc));
    }

    public void Resolve(DeliveryOccurrenceResolution status, string? notes, DateTimeOffset utcNow)
    {
        ResolutionStatus = status;
        ResolutionNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        ResolvedAtUtc = utcNow;
    }
}

/// <summary>
/// Registro de auditoria imutável de transferência de pedido entre entregadores (Fase 5).
/// </summary>
public sealed class DeliveryTransferLog : TenantScopedEntity
{
    private DeliveryTransferLog()
    {
        OrderNumber = string.Empty;
        FromCourierName = string.Empty;
        ToCourierName = string.Empty;
        Reason = string.Empty;
    }

    public DeliveryTransferLog(
        Guid id,
        Guid tenantId,
        Guid orderId,
        string orderNumber,
        Guid fromRunId,
        Guid toRunId,
        Guid fromCourierId,
        Guid toCourierId,
        string fromCourierName,
        string toCourierName,
        Guid? actorUserId,
        string reason,
        DateTimeOffset transferredAtUtc) : base(id, tenantId)
    {
        OrderId = orderId;
        OrderNumber = orderNumber.Trim().ToUpperInvariant();
        FromRunId = fromRunId;
        ToRunId = toRunId;
        FromCourierId = fromCourierId;
        ToCourierId = toCourierId;
        FromCourierName = fromCourierName.Trim();
        ToCourierName = toCourierName.Trim();
        ActorUserId = actorUserId;
        Reason = string.IsNullOrWhiteSpace(reason) ? "Transferência operacional" : reason.Trim();
        TransferredAtUtc = transferredAtUtc;
    }

    public Guid OrderId { get; private set; }
    public string OrderNumber { get; private set; }
    public Guid FromRunId { get; private set; }
    public Guid ToRunId { get; private set; }
    public Guid FromCourierId { get; private set; }
    public Guid ToCourierId { get; private set; }
    public string FromCourierName { get; private set; }
    public string ToCourierName { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string Reason { get; private set; }
    public DateTimeOffset TransferredAtUtc { get; private set; }
}

public enum DeliveryAdjustmentKind
{
    Bonus = 1,
    Deduction = 2,
    Advance = 3
}

/// <summary>
/// Adicionais, descontos e adiantamentos financeiros por motoboy (Fase 10).
/// </summary>
public sealed class DeliveryFinancialAdjustment : TenantScopedEntity
{
    private DeliveryFinancialAdjustment()
    {
        Amount = Money.Zero();
        Description = string.Empty;
    }

    private DeliveryFinancialAdjustment(
        Guid id,
        Guid tenantId,
        Guid courierId,
        DeliveryAdjustmentKind kind,
        Money amount,
        string description,
        DateTimeOffset occurredAtUtc,
        Guid? createdByUserId) : base(id, tenantId)
    {
        CourierId = courierId;
        Kind = kind;
        Amount = Money.Create(amount.Amount, amount.Currency).Value;
        Description = description;
        OccurredAtUtc = occurredAtUtc;
        CreatedByUserId = createdByUserId;
    }

    public Guid CourierId { get; private set; }
    public DeliveryAdjustmentKind Kind { get; private set; }
    public Money Amount { get; private set; }
    public string Description { get; private set; }
    public DateTimeOffset OccurredAtUtc { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public Guid? SettlementId { get; private set; }

    public static Result<DeliveryFinancialAdjustment> Create(
        Guid tenantId,
        Guid courierId,
        DeliveryAdjustmentKind kind,
        Money amount,
        string description,
        DateTimeOffset occurredAtUtc,
        Guid? createdByUserId)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<DeliveryFinancialAdjustment>(Error.Validation("Adjustment.TenantRequired", "TenantId é obrigatório."));
        if (courierId == Guid.Empty)
            return Result.Failure<DeliveryFinancialAdjustment>(Error.Validation("Adjustment.CourierRequired", "Entregador é obrigatório."));
        ArgumentNullException.ThrowIfNull(amount);
        if (amount.Amount <= 0m)
            return Result.Failure<DeliveryFinancialAdjustment>(Error.Validation("Adjustment.AmountRequired", "Valor deve ser maior que zero."));
        if (string.IsNullOrWhiteSpace(description))
            return Result.Failure<DeliveryFinancialAdjustment>(Error.Validation("Adjustment.DescriptionRequired", "Descrição é obrigatória."));

        return Result.Success(new DeliveryFinancialAdjustment(
            Guid.NewGuid(),
            tenantId,
            courierId,
            kind,
            amount,
            description.Trim(),
            occurredAtUtc,
            createdByUserId));
    }

    public void AttachToSettlement(Guid settlementId) => SettlementId = settlementId;
}

public enum DeliverySettlementStatus
{
    Pending = 1,
    Paid = 2
}

/// <summary>
/// Fechamento financeiro consolidado por período e motoboy (Fase 10).
/// </summary>
public sealed class DeliveryCourierSettlement : TenantScopedEntity
{
    private DeliveryCourierSettlement()
    {
        CourierName = string.Empty;
        CommissionTotal = Money.Zero();
        ShiftsTotal = Money.Zero();
        BonusesTotal = Money.Zero();
        DeductionsTotal = Money.Zero();
        AdvancesTotal = Money.Zero();
        NetPayable = Money.Zero();
    }

    public DeliveryCourierSettlement(
        Guid id,
        Guid tenantId,
        Guid courierId,
        string courierName,
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        int deliveriesCount,
        decimal totalDistanceKm,
        Money commissionTotal,
        Money shiftsTotal,
        Money bonusesTotal,
        Money deductionsTotal,
        Money advancesTotal,
        Money netPayable,
        string? notes) : base(id, tenantId)
    {
        CourierId = courierId;
        CourierName = courierName.Trim();
        PeriodStartUtc = periodStartUtc;
        PeriodEndUtc = periodEndUtc;
        DeliveriesCount = deliveriesCount;
        TotalDistanceKm = decimal.Round(totalDistanceKm, 2, MidpointRounding.ToEven);
        CommissionTotal = Money.Create(commissionTotal.Amount, commissionTotal.Currency).Value;
        ShiftsTotal = Money.Create(shiftsTotal.Amount, shiftsTotal.Currency).Value;
        BonusesTotal = Money.Create(bonusesTotal.Amount, bonusesTotal.Currency).Value;
        DeductionsTotal = Money.Create(deductionsTotal.Amount, deductionsTotal.Currency).Value;
        AdvancesTotal = Money.Create(advancesTotal.Amount, advancesTotal.Currency).Value;
        NetPayable = Money.Create(netPayable.Amount, netPayable.Currency).Value;
        Status = DeliverySettlementStatus.Pending;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    public Guid CourierId { get; private set; }
    public string CourierName { get; private set; }
    public DateTimeOffset PeriodStartUtc { get; private set; }
    public DateTimeOffset PeriodEndUtc { get; private set; }
    public int DeliveriesCount { get; private set; }
    public decimal TotalDistanceKm { get; private set; }
    public Money CommissionTotal { get; private set; }
    public Money ShiftsTotal { get; private set; }
    public Money BonusesTotal { get; private set; }
    public Money DeductionsTotal { get; private set; }
    public Money AdvancesTotal { get; private set; }
    public Money NetPayable { get; private set; }
    public DeliverySettlementStatus Status { get; private set; }
    public DateTimeOffset? PaidAtUtc { get; private set; }
    public Guid? PaidByUserId { get; private set; }
    public string? Notes { get; private set; }

    public Result MarkPaid(Guid? actorUserId, string? notes, DateTimeOffset utcNow)
    {
        if (Status == DeliverySettlementStatus.Paid)
            return Result.Failure(Error.Conflict("Settlement.AlreadyPaid", "Fechamento já está marcado como pago."));

        Status = DeliverySettlementStatus.Paid;
        PaidAtUtc = utcNow;
        PaidByUserId = actorUserId;
        if (!string.IsNullOrWhiteSpace(notes))
            Notes = string.IsNullOrWhiteSpace(Notes) ? notes.Trim() : $"{Notes} | {notes.Trim()}";
        return Result.Success();
    }
}
