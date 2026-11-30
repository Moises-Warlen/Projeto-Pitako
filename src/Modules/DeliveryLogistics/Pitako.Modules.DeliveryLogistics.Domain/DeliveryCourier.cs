using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Modules.DeliveryLogistics.Domain;

public enum CourierVehicleType
{
    Motorcycle = 1,
    Bicycle = 2,
    Car = 3,
    OnFoot = 4
}

public enum CourierAvailabilityStatus
{
    Offline = 1,
    Available = 2,
    OnRoute = 3,
    Suspended = 4
}

public enum CourierCommissionMode
{
    FixedPerDelivery = 1,
    PercentageOfFreight = 2,
    FixedPlusPercentage = 3,
    PerKm = 4
}

/// <summary>
/// Entregador vinculado ao estabelecimento com veículo, regra de comissão,
/// disponibilidade operacional e última posição GPS conhecida (Seção 20).
/// </summary>
public sealed class DeliveryCourier : TenantScopedAggregateRoot
{
    private DeliveryCourier()
    {
        FullName = string.Empty;
        Phone = string.Empty;
        FixedCommission = Money.Zero();
        DailyRate = Money.Zero();
        PerKmRate = Money.Zero();
        IsActive = true;
    }

    private DeliveryCourier(
        Guid id,
        Guid tenantId,
        Guid? linkedUserId,
        string fullName,
        string phone,
        CourierVehicleType vehicleType,
        string? licensePlate,
        CourierCommissionMode commissionMode,
        Money fixedCommission,
        decimal freightCommissionPercentage,
        string? documentNumber = null,
        string? photoUrl = null,
        Money? dailyRate = null,
        Money? perKmRate = null) : base(id, tenantId)
    {
        LinkedUserId = linkedUserId;
        FullName = fullName;
        Phone = phone;
        VehicleType = vehicleType;
        LicensePlate = licensePlate;
        DocumentNumber = documentNumber;
        PhotoUrl = photoUrl;
        CommissionMode = commissionMode;
        FixedCommission = Money.Create(fixedCommission.Amount, fixedCommission.Currency).Value;
        FreightCommissionPercentage = decimal.Round(freightCommissionPercentage, 2, MidpointRounding.ToEven);
        DailyRate = dailyRate is not null ? Money.Create(dailyRate.Amount, dailyRate.Currency).Value : Money.Zero(fixedCommission.Currency);
        PerKmRate = perKmRate is not null ? Money.Create(perKmRate.Amount, perKmRate.Currency).Value : Money.Zero(fixedCommission.Currency);
        Availability = CourierAvailabilityStatus.Available;
        IsActive = true;
    }

    public Guid? LinkedUserId { get; private set; }
    public string FullName { get; private set; }
    public string Phone { get; private set; }
    public CourierVehicleType VehicleType { get; private set; }
    public string? LicensePlate { get; private set; }
    public string? DocumentNumber { get; private set; }
    public string? PhotoUrl { get; private set; }
    public CourierCommissionMode CommissionMode { get; private set; }
    public Money FixedCommission { get; private set; }
    public decimal FreightCommissionPercentage { get; private set; }
    public Money DailyRate { get; private set; }
    public Money PerKmRate { get; private set; }
    public CourierAvailabilityStatus Availability { get; private set; }
    public bool IsActive { get; private set; }
    public double? LastKnownLatitude { get; private set; }
    public double? LastKnownLongitude { get; private set; }
    public DateTimeOffset? LastLocationAtUtc { get; private set; }

    public static Result<DeliveryCourier> Create(
        Guid tenantId,
        string fullName,
        string phone,
        CourierVehicleType vehicleType,
        CourierCommissionMode commissionMode,
        Money fixedCommission,
        decimal freightCommissionPercentage = 0m,
        Guid? linkedUserId = null,
        string? licensePlate = null,
        string? documentNumber = null,
        string? photoUrl = null,
        Money? dailyRate = null,
        Money? perKmRate = null)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<DeliveryCourier>(Error.Validation("Courier.TenantRequired", "TenantId é obrigatório."));
        if (string.IsNullOrWhiteSpace(fullName))
            return Result.Failure<DeliveryCourier>(Error.Validation("Courier.NameRequired", "Nome do entregador é obrigatório."));
        if (string.IsNullOrWhiteSpace(phone))
            return Result.Failure<DeliveryCourier>(Error.Validation("Courier.PhoneRequired", "Telefone do entregador é obrigatório."));
        if (freightCommissionPercentage is < 0m or > 100m)
            return Result.Failure<DeliveryCourier>(Error.Validation("Courier.InvalidCommissionPct", "Percentual de comissão deve estar entre 0 e 100."));

        ArgumentNullException.ThrowIfNull(fixedCommission);

        return Result.Success(new DeliveryCourier(
            Guid.NewGuid(),
            tenantId,
            linkedUserId == Guid.Empty ? null : linkedUserId,
            fullName.Trim(),
            phone.Trim(),
            vehicleType,
            string.IsNullOrWhiteSpace(licensePlate) ? null : licensePlate.Trim().ToUpperInvariant(),
            commissionMode,
            fixedCommission,
            freightCommissionPercentage,
            string.IsNullOrWhiteSpace(documentNumber) ? null : documentNumber.Trim(),
            string.IsNullOrWhiteSpace(photoUrl) ? null : photoUrl.Trim(),
            dailyRate,
            perKmRate));
    }

    public Result UpdateProfile(
        string fullName,
        string phone,
        CourierVehicleType vehicleType,
        string? licensePlate,
        CourierCommissionMode commissionMode,
        Money fixedCommission,
        decimal freightCommissionPercentage,
        Guid? linkedUserId,
        string? documentNumber,
        string? photoUrl,
        Money? dailyRate,
        Money? perKmRate)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            return Result.Failure(Error.Validation("Courier.NameRequired", "Nome do entregador é obrigatório."));
        if (string.IsNullOrWhiteSpace(phone))
            return Result.Failure(Error.Validation("Courier.PhoneRequired", "Telefone do entregador é obrigatório."));
        if (freightCommissionPercentage is < 0m or > 100m)
            return Result.Failure(Error.Validation("Courier.InvalidCommissionPct", "Percentual de comissão deve estar entre 0 e 100."));

        ArgumentNullException.ThrowIfNull(fixedCommission);

        FullName = fullName.Trim();
        Phone = phone.Trim();
        VehicleType = vehicleType;
        LicensePlate = string.IsNullOrWhiteSpace(licensePlate) ? null : licensePlate.Trim().ToUpperInvariant();
        CommissionMode = commissionMode;
        FixedCommission = Money.Create(fixedCommission.Amount, fixedCommission.Currency).Value;
        FreightCommissionPercentage = decimal.Round(freightCommissionPercentage, 2, MidpointRounding.ToEven);
        LinkedUserId = linkedUserId == Guid.Empty ? null : linkedUserId;
        DocumentNumber = string.IsNullOrWhiteSpace(documentNumber) ? null : documentNumber.Trim();
        PhotoUrl = string.IsNullOrWhiteSpace(photoUrl) ? null : photoUrl.Trim();
        if (dailyRate is not null)
            DailyRate = Money.Create(dailyRate.Amount, dailyRate.Currency).Value;
        if (perKmRate is not null)
            PerKmRate = Money.Create(perKmRate.Amount, perKmRate.Currency).Value;

        return Result.Success();
    }

    public Money CalculateCommissionForStop(Money deliveryFee, decimal legDistanceKm = 0m)
    {
        ArgumentNullException.ThrowIfNull(deliveryFee);

        var amount = CommissionMode switch
        {
            CourierCommissionMode.FixedPerDelivery => FixedCommission.Amount,
            CourierCommissionMode.PercentageOfFreight => decimal.Round(deliveryFee.Amount * (FreightCommissionPercentage / 100m), 2, MidpointRounding.ToEven),
            CourierCommissionMode.FixedPlusPercentage => FixedCommission.Amount + decimal.Round(deliveryFee.Amount * (FreightCommissionPercentage / 100m), 2, MidpointRounding.ToEven),
            CourierCommissionMode.PerKm => FixedCommission.Amount + decimal.Round(Math.Max(0m, legDistanceKm) * PerKmRate.Amount, 2, MidpointRounding.ToEven),
            _ => 0m
        };

        return Money.Create(amount, deliveryFee.Currency).Value;
    }

    public bool CanAcceptDispatch() => IsActive && Availability == CourierAvailabilityStatus.Available;

    public void LinkUser(Guid userId)
    {
        if (userId != Guid.Empty)
            LinkedUserId = userId;
    }

    public void UnlinkUser() => LinkedUserId = null;

    public void MarkOnRoute() => Availability = CourierAvailabilityStatus.OnRoute;
    public void MarkAvailable() { if (IsActive) Availability = CourierAvailabilityStatus.Available; }
    public void MarkOffline() => Availability = CourierAvailabilityStatus.Offline;
    public void Suspend() => Availability = CourierAvailabilityStatus.Suspended;

    public void Deactivate()
    {
        IsActive = false;
        Availability = CourierAvailabilityStatus.Offline;
    }

    public void Reactivate()
    {
        IsActive = true;
        if (Availability is CourierAvailabilityStatus.Suspended or CourierAvailabilityStatus.Offline)
            Availability = CourierAvailabilityStatus.Available;
    }

    public Result UpdateLocation(double latitude, double longitude, DateTimeOffset recordedAtUtc)
    {
        var coordRes = GeoCoordinate.Create(latitude, longitude);
        if (coordRes.IsFailure)
            return coordRes;

        LastKnownLatitude = latitude;
        LastKnownLongitude = longitude;
        LastLocationAtUtc = recordedAtUtc;
        return Result.Success();
    }
}
