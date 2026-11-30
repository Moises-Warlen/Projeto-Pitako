using Pitako.Modules.DeliveryLogistics.Application.Abstractions;
using Pitako.Modules.DeliveryLogistics.Domain;
using Pitako.Modules.Security.Domain;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Modules.DeliveryLogistics.Application.Services;

public sealed record CourierRunsReport(
    Guid CourierId,
    string CourierName,
    int TotalRuns,
    int DeliveredStopsCount,
    int FailedStopsCount,
    decimal TotalEstimatedDistanceKm,
    Money TotalFreightFees,
    Money TotalCourierCommission);

/// <summary>
/// Caso de uso de entregadores, agrupamento e otimização de rotas, rastreamento GPS
/// em tempo real e relatório de corridas/comissões (Seção 20).
/// </summary>
public sealed class CourierDispatchAndGpsService
{
    private readonly IDeliveryCourierRepository _courierRepo;
    private readonly IDeliveryDispatchRunRepository _runRepo;
    private readonly ICourierGpsPingRepository _gpsRepo;
    private readonly ICourierGpsRealtimeNotifier _gpsNotifier;
    private readonly ITenantContext _tenantContext;
    private readonly IClock _clock;
    private readonly IDeliveryHubRepository? _hubRepo;

    public CourierDispatchAndGpsService(
        IDeliveryCourierRepository courierRepo,
        IDeliveryDispatchRunRepository runRepo,
        ICourierGpsPingRepository gpsRepo,
        ICourierGpsRealtimeNotifier gpsNotifier,
        ITenantContext tenantContext,
        IClock clock,
        IDeliveryHubRepository? hubRepo = null)
    {
        _courierRepo = courierRepo;
        _runRepo = runRepo;
        _gpsRepo = gpsRepo;
        _gpsNotifier = gpsNotifier;
        _tenantContext = tenantContext;
        _clock = clock;
        _hubRepo = hubRepo;
    }

    public async Task<Result<DeliveryCourier>> RegisterCourierAsync(
        User actor,
        string fullName,
        string phone,
        CourierVehicleType vehicleType,
        CourierCommissionMode commissionMode,
        decimal fixedCommissionAmount = 0m,
        decimal freightCommissionPercentage = 0m,
        Guid? linkedUserId = null,
        string? licensePlate = null,
        CancellationToken cancellationToken = default,
        string? documentNumber = null,
        string? photoUrl = null,
        decimal dailyRateAmount = 0m,
        decimal perKmRateAmount = 0m)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Create);
        if (guard.IsFailure)
            return Result.Failure<DeliveryCourier>(guard.Error);

        var fixedRes = Money.Create(fixedCommissionAmount);
        if (fixedRes.IsFailure)
            return Result.Failure<DeliveryCourier>(fixedRes.Error);

        var dailyRes = Money.Create(Math.Max(0m, dailyRateAmount));
        if (dailyRes.IsFailure)
            return Result.Failure<DeliveryCourier>(dailyRes.Error);

        var perKmRes = Money.Create(Math.Max(0m, perKmRateAmount));
        if (perKmRes.IsFailure)
            return Result.Failure<DeliveryCourier>(perKmRes.Error);

        var courierRes = DeliveryCourier.Create(
            guard.Value,
            fullName,
            phone,
            vehicleType,
            commissionMode,
            fixedRes.Value,
            freightCommissionPercentage,
            linkedUserId,
            licensePlate,
            documentNumber,
            photoUrl,
            dailyRes.Value,
            perKmRes.Value);

        if (courierRes.IsFailure)
            return courierRes;

        if (linkedUserId.HasValue && linkedUserId.Value != Guid.Empty)
        {
            var existingLinked = await _courierRepo.FindByLinkedUserIdAsync(linkedUserId.Value, cancellationToken);
            if (existingLinked is not null)
                existingLinked.UnlinkUser();
        }

        await _courierRepo.AddAsync(courierRes.Value, cancellationToken);
        await _courierRepo.SaveChangesAsync(cancellationToken);
        return courierRes;
    }

    public async Task<Result<DeliveryCourier>> UpdateCourierAsync(
        User actor,
        Guid courierId,
        string fullName,
        string phone,
        CourierVehicleType vehicleType,
        CourierCommissionMode commissionMode,
        decimal fixedCommissionAmount,
        decimal freightCommissionPercentage,
        Guid? linkedUserId,
        string? licensePlate,
        string? documentNumber,
        string? photoUrl,
        decimal dailyRateAmount,
        decimal perKmRateAmount,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Edit);
        if (guard.IsFailure)
            return Result.Failure<DeliveryCourier>(guard.Error);

        if (actor.EstablishmentRole == EstablishmentRole.Courier)
            return Result.Failure<DeliveryCourier>(Error.Forbidden("Delivery.Forbidden", "Entregador não pode editar cadastro de frota."));

        var courier = await _courierRepo.FindByIdAsync(courierId, cancellationToken);
        if (courier is null)
            return Result.Failure<DeliveryCourier>(Error.NotFound("Courier.NotFound", "Entregador não encontrado."));

        TenantGuard.EnsureOwnership(_tenantContext, courier);

        var fixedRes = Money.Create(fixedCommissionAmount);
        if (fixedRes.IsFailure) return Result.Failure<DeliveryCourier>(fixedRes.Error);
        var dailyRes = Money.Create(Math.Max(0m, dailyRateAmount));
        if (dailyRes.IsFailure) return Result.Failure<DeliveryCourier>(dailyRes.Error);
        var perKmRes = Money.Create(Math.Max(0m, perKmRateAmount));
        if (perKmRes.IsFailure) return Result.Failure<DeliveryCourier>(perKmRes.Error);

        var res = courier.UpdateProfile(
            fullName,
            phone,
            vehicleType,
            licensePlate,
            commissionMode,
            fixedRes.Value,
            freightCommissionPercentage,
            linkedUserId,
            documentNumber,
            photoUrl,
            dailyRes.Value,
            perKmRes.Value);

        if (res.IsFailure)
            return Result.Failure<DeliveryCourier>(res.Error);

        if (linkedUserId.HasValue && linkedUserId.Value != Guid.Empty)
        {
            var existingLinked = await _courierRepo.FindByLinkedUserIdAsync(linkedUserId.Value, cancellationToken);
            if (existingLinked is not null && existingLinked.Id != courier.Id)
                existingLinked.UnlinkUser();
        }

        await _courierRepo.SaveChangesAsync(cancellationToken);
        return Result.Success(courier);
    }

    public async Task<Result<DeliveryCourier>> SetCourierOperationalStateAsync(
        User actor,
        Guid courierId,
        string action,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Edit);
        if (guard.IsFailure)
            return Result.Failure<DeliveryCourier>(guard.Error);

        var courier = await _courierRepo.FindByIdAsync(courierId, cancellationToken);
        if (courier is null)
            return Result.Failure<DeliveryCourier>(Error.NotFound("Courier.NotFound", "Entregador não encontrado."));

        TenantGuard.EnsureOwnership(_tenantContext, courier);

        var normalized = (action ?? string.Empty).Trim().ToLowerInvariant();
        if (actor.EstablishmentRole == EstablishmentRole.Courier)
        {
            var ownershipErr = EnsureCourierSelfAccessIfCourierRole(actor, courier);
            if (ownershipErr is not null)
                return Result.Failure<DeliveryCourier>(ownershipErr);
            if (normalized is not ("available" or "offline"))
                return Result.Failure<DeliveryCourier>(Error.Forbidden("Delivery.Forbidden", "Entregador só pode alternar disponibilidade própria."));
        }

        if (normalized is "suspend" or "deactivate")
        {
            var activeRun = await _runRepo.FindActiveRunByCourierIdAsync(courier.Id, cancellationToken);
            if (activeRun is not null)
                return Result.Failure<DeliveryCourier>(Error.Conflict("Courier.HasActiveRun", "Não é possível suspender ou inativar motoboy com corrida ativa. Baixe ou transfira as paradas antes."));
        }

        switch (normalized)
        {
            case "available":
                courier.MarkAvailable();
                break;
            case "offline":
                courier.MarkOffline();
                break;
            case "suspend":
                courier.Suspend();
                break;
            case "deactivate":
                courier.Deactivate();
                break;
            case "reactivate":
                courier.Reactivate();
                break;
            default:
                return Result.Failure<DeliveryCourier>(Error.Validation("Courier.InvalidStateAction", "Ação de status inválida."));
        }

        await _courierRepo.SaveChangesAsync(cancellationToken);
        return Result.Success(courier);
    }

    public async Task<Result<DeliveryDispatchRun>> CreateAndOptimizeDispatchRunAsync(
        User actor,
        Guid courierId,
        double storeOriginLatitude,
        double storeOriginLongitude,
        IEnumerable<DispatchStopInput> stops,
        string? notes = null,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Create);
        if (guard.IsFailure)
            return Result.Failure<DeliveryDispatchRun>(guard.Error);

        var originRes = GeoCoordinate.Create(storeOriginLatitude, storeOriginLongitude);
        if (originRes.IsFailure)
            return Result.Failure<DeliveryDispatchRun>(originRes.Error);

        var courier = await _courierRepo.FindByIdAsync(courierId, cancellationToken);
        if (courier is null)
            return Result.Failure<DeliveryDispatchRun>(Error.NotFound("Courier.NotFound", "Entregador não encontrado."));

        TenantGuard.EnsureOwnership(_tenantContext, courier);

        var stopList = stops.ToList();
        var activeOrderIds = await _runRepo.ListActiveOrderIdsAsync(cancellationToken);
        var dup = stopList.FirstOrDefault(s => activeOrderIds.Contains(s.OrderId));
        if (dup is not null)
        {
            return Result.Failure<DeliveryDispatchRun>(Error.Conflict(
                "Dispatch.OrderAlreadyAssigned",
                $"O pedido {dup.OrderNumber} já está em outra rota ativa."));
        }

        if (stopList.Select(s => s.OrderId).Distinct().Count() != stopList.Count)
        {
            return Result.Failure<DeliveryDispatchRun>(Error.Validation(
                "Dispatch.DuplicateOrderInPayload",
                "Um pedido não pode aparecer duplicado no mesmo romaneio."));
        }

        var runCode = await GenerateNextRunCodeAsync(cancellationToken);

        var runRes = DeliveryDispatchRun.CreateOptimized(
            guard.Value,
            courier,
            runCode,
            originRes.Value,
            stopList,
            _clock.UtcNow,
            notes);

        if (runRes.IsFailure)
            return runRes;

        await _runRepo.AddAsync(runRes.Value, cancellationToken);
        await _runRepo.SaveChangesAsync(cancellationToken);
        return runRes;
    }

    private async Task<string> GenerateNextRunCodeAsync(CancellationToken cancellationToken)
    {
        var seq = await _runRepo.CountAllAsync(cancellationToken) + 1;
        var runCode = $"ROTA-{seq:D4}";
        for (var i = 0; i < 30; i++)
        {
            if (!await _runRepo.ExistsRunCodeAsync(runCode, cancellationToken))
                return runCode;
            seq++;
            runCode = $"ROTA-{seq:D4}";
        }
        return $"ROTA-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
    }

    public async Task<Result> StartRunAsync(User actor, Guid dispatchRunId, CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Edit);
        if (guard.IsFailure)
            return guard;

        var run = await _runRepo.FindByIdAsync(dispatchRunId, cancellationToken);
        if (run is null)
            return Result.Failure(Error.NotFound("Dispatch.NotFound", "Corrida não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, run);

        var courier = await _courierRepo.FindByIdAsync(run.CourierId, cancellationToken);
        if (courier is null)
            return Result.Failure(Error.NotFound("Courier.NotFound", "Entregador vinculado não encontrado."));

        var ownershipErr = EnsureCourierSelfAccessIfCourierRole(actor, courier);
        if (ownershipErr is not null)
            return Result.Failure(ownershipErr);

        var startRes = run.StartRoute(_clock.UtcNow);
        if (startRes.IsFailure)
            return startRes;

        await _runRepo.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<DeliveryDispatchRun>> ResolveStopAsync(
        User actor,
        Guid dispatchRunId,
        Guid stopId,
        bool delivered,
        string? notesOrFailureReason,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Edit);
        if (guard.IsFailure)
            return Result.Failure<DeliveryDispatchRun>(guard.Error);

        var run = await _runRepo.FindByIdAsync(dispatchRunId, cancellationToken);
        if (run is null)
            return Result.Failure<DeliveryDispatchRun>(Error.NotFound("Dispatch.NotFound", "Corrida não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, run);

        var courier = await _courierRepo.FindByIdAsync(run.CourierId, cancellationToken);
        if (courier is null)
            return Result.Failure<DeliveryDispatchRun>(Error.NotFound("Courier.NotFound", "Entregador não encontrado."));

        TenantGuard.EnsureOwnership(_tenantContext, courier);

        var ownershipErr = EnsureCourierSelfAccessIfCourierRole(actor, courier);
        if (ownershipErr is not null)
            return Result.Failure<DeliveryDispatchRun>(ownershipErr);

        var res = run.ResolveStop(stopId, delivered, notesOrFailureReason, courier, _clock.UtcNow);
        if (res.IsFailure)
            return Result.Failure<DeliveryDispatchRun>(res.Error);

        await _runRepo.SaveChangesAsync(cancellationToken);
        return Result.Success(run);
    }

    public async Task<Result<CourierGpsPing>> RecordGpsPingAsync(
        User actor,
        Guid courierId,
        double latitude,
        double longitude,
        Guid? activeDispatchRunId = null,
        decimal? speedKmh = null,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Edit);
        if (guard.IsFailure)
            return Result.Failure<CourierGpsPing>(guard.Error);

        var courier = await _courierRepo.FindByIdAsync(courierId, cancellationToken);
        if (courier is null)
            return Result.Failure<CourierGpsPing>(Error.NotFound("Courier.NotFound", "Entregador não encontrado."));

        TenantGuard.EnsureOwnership(_tenantContext, courier);

        var ownershipErr = EnsureCourierSelfAccessIfCourierRole(actor, courier);
        if (ownershipErr is not null)
            return Result.Failure<CourierGpsPing>(ownershipErr);

        var utcNow = _clock.UtcNow;
        var pingRes = CourierGpsPing.Create(guard.Value, courier.Id, latitude, longitude, utcNow, activeDispatchRunId, speedKmh);
        if (pingRes.IsFailure)
            return pingRes;

        var locRes = courier.UpdateLocation(latitude, longitude, utcNow);
        if (locRes.IsFailure)
            return Result.Failure<CourierGpsPing>(locRes.Error);

        await _gpsRepo.AddAsync(pingRes.Value, cancellationToken);
        await _gpsRepo.SaveChangesAsync(cancellationToken);

        await _gpsNotifier.NotifyLocationAsync(new CourierGpsRealtimeEvent(
            guard.Value,
            courier.Id,
            activeDispatchRunId,
            latitude,
            longitude,
            speedKmh,
            utcNow), cancellationToken);

        return pingRes;
    }

    public async Task<Result<CourierRunsReport>> GetCourierRunsReportAsync(
        User actor,
        Guid courierId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.View);
        if (guard.IsFailure)
            return Result.Failure<CourierRunsReport>(guard.Error);

        var courier = await _courierRepo.FindByIdAsync(courierId, cancellationToken);
        if (courier is null)
            return Result.Failure<CourierRunsReport>(Error.NotFound("Courier.NotFound", "Entregador não encontrado."));

        TenantGuard.EnsureOwnership(_tenantContext, courier);

        var ownershipErr = EnsureCourierSelfAccessIfCourierRole(actor, courier);
        if (ownershipErr is not null)
            return Result.Failure<CourierRunsReport>(ownershipErr);

        var runs = await _runRepo.ListByCourierPeriodAsync(courierId, fromUtc, toUtc, cancellationToken);

        var deliveredCount = runs.Sum(r => r.Stops.Count(s => s.Status == DeliveryStopStatus.Delivered));
        var failedCount = runs.Sum(r => r.Stops.Count(s => s.Status == DeliveryStopStatus.Failed));
        var totalKm = runs.Sum(r => r.TotalEstimatedDistanceKm);
        var currency = courier.FixedCommission.Currency;
        var totalFreights = Money.Create(runs.SelectMany(r => r.Stops).Where(s => s.Status == DeliveryStopStatus.Delivered).Sum(s => s.DeliveryFeeSnapshot.Amount), currency).Value;
        var totalCommission = Money.Create(runs.SelectMany(r => r.Stops).Where(s => s.Status == DeliveryStopStatus.Delivered).Sum(s => s.CourierCommission.Amount), currency).Value;

        return Result.Success(new CourierRunsReport(
            courier.Id,
            courier.FullName,
            runs.Count(r => r.Status != DispatchRunStatus.Cancelled),
            deliveredCount,
            failedCount,
            runs.Where(r => r.Status != DispatchRunStatus.Cancelled).Sum(r => r.TotalEstimatedDistanceKm),
            totalFreights,
            totalCommission));
    }

    public async Task<Result<DeliveryDispatchRun>> CancelRunAsync(
        User actor,
        Guid dispatchRunId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Cancel);
        if (guard.IsFailure)
            return Result.Failure<DeliveryDispatchRun>(guard.Error);

        var run = await _runRepo.FindByIdAsync(dispatchRunId, cancellationToken);
        if (run is null)
            return Result.Failure<DeliveryDispatchRun>(Error.NotFound("Dispatch.NotFound", "Corrida não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, run);

        var courier = await _courierRepo.FindByIdAsync(run.CourierId, cancellationToken);
        if (courier is null)
            return Result.Failure<DeliveryDispatchRun>(Error.NotFound("Courier.NotFound", "Entregador vinculado não encontrado."));

        TenantGuard.EnsureOwnership(_tenantContext, courier);

        var res = run.CancelRoute(courier, actor.Id, reason, _clock.UtcNow);
        if (res.IsFailure)
            return Result.Failure<DeliveryDispatchRun>(res.Error);

        await _runRepo.SaveChangesAsync(cancellationToken);
        return Result.Success(run);
    }

    public async Task<Result<(DeliveryDispatchRun OriginRun, DeliveryDispatchRun TargetRun, DeliveryRunStop MovedStop)>> TransferStopAsync(
        User actor,
        Guid sourceRunId,
        Guid stopId,
        Guid targetCourierId,
        double storeOriginLatitude,
        double storeOriginLongitude,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Edit);
        if (guard.IsFailure)
            return Result.Failure<(DeliveryDispatchRun, DeliveryDispatchRun, DeliveryRunStop)>(guard.Error);

        if (actor.EstablishmentRole == EstablishmentRole.Courier)
            return Result.Failure<(DeliveryDispatchRun, DeliveryDispatchRun, DeliveryRunStop)>(Error.Forbidden("Delivery.Forbidden", "Entregador não pode transferir pedidos entre motoboys."));

        var originRes = GeoCoordinate.Create(storeOriginLatitude, storeOriginLongitude);
        if (originRes.IsFailure)
            return Result.Failure<(DeliveryDispatchRun, DeliveryDispatchRun, DeliveryRunStop)>(originRes.Error);

        var sourceRun = await _runRepo.FindByIdAsync(sourceRunId, cancellationToken);
        if (sourceRun is null)
            return Result.Failure<(DeliveryDispatchRun, DeliveryDispatchRun, DeliveryRunStop)>(Error.NotFound("Dispatch.NotFound", "Corrida de origem não encontrada."));
        TenantGuard.EnsureOwnership(_tenantContext, sourceRun);

        if (sourceRun.CourierId == targetCourierId)
            return Result.Failure<(DeliveryDispatchRun, DeliveryDispatchRun, DeliveryRunStop)>(Error.Validation("Dispatch.SameCourierTransfer", "Selecione um motoboy diferente do atual."));

        var sourceCourier = await _courierRepo.FindByIdAsync(sourceRun.CourierId, cancellationToken);
        var targetCourier = await _courierRepo.FindByIdAsync(targetCourierId, cancellationToken);
        if (sourceCourier is null || targetCourier is null)
            return Result.Failure<(DeliveryDispatchRun, DeliveryDispatchRun, DeliveryRunStop)>(Error.NotFound("Courier.NotFound", "Entregador de origem ou destino não encontrado."));

        TenantGuard.EnsureOwnership(_tenantContext, sourceCourier);
        TenantGuard.EnsureOwnership(_tenantContext, targetCourier);

        if (!targetCourier.IsActive || targetCourier.Availability is CourierAvailabilityStatus.Offline or CourierAvailabilityStatus.Suspended)
            return Result.Failure<(DeliveryDispatchRun, DeliveryDispatchRun, DeliveryRunStop)>(Error.Conflict("Courier.Unavailable", $"Motoboy de destino '{targetCourier.FullName}' não está ativo/disponível."));

        var utcNow = _clock.UtcNow;
        var removeRes = sourceRun.RemovePendingStopForTransfer(stopId, originRes.Value, sourceCourier, utcNow, reason);
        if (removeRes.IsFailure)
            return Result.Failure<(DeliveryDispatchRun, DeliveryDispatchRun, DeliveryRunStop)>(removeRes.Error);

        var removedStop = removeRes.Value;
        var input = new DispatchStopInput(
            removedStop.OrderId,
            removedStop.OrderNumberSnapshot,
            removedStop.CustomerNameSnapshot,
            removedStop.DestinationAddress,
            removedStop.DestinationLatitude,
            removedStop.DestinationLongitude,
            removedStop.DeliveryFeeSnapshot);

        var existingTargetRun = await _runRepo.FindActiveRunByCourierIdAsync(targetCourier.Id, cancellationToken);
        DeliveryDispatchRun targetRun;
        DeliveryRunStop addedStop;

        if (existingTargetRun is not null)
        {
            var addRes = existingTargetRun.AddStopAndReoptimize(input, targetCourier, originRes.Value);
            if (addRes.IsFailure)
                return Result.Failure<(DeliveryDispatchRun, DeliveryDispatchRun, DeliveryRunStop)>(addRes.Error);
            targetRun = existingTargetRun;
            addedStop = addRes.Value;
        }
        else
        {
            var runCode = await GenerateNextRunCodeAsync(cancellationToken);
            var createRes = DeliveryDispatchRun.CreateOptimized(
                guard.Value,
                targetCourier,
                runCode,
                originRes.Value,
                [input],
                utcNow,
                $"Transferência da {sourceRun.RunCode}");
            if (createRes.IsFailure)
                return Result.Failure<(DeliveryDispatchRun, DeliveryDispatchRun, DeliveryRunStop)>(createRes.Error);

            targetRun = createRes.Value;
            if (sourceRun.Status == DispatchRunStatus.InTransit)
                targetRun.StartRoute(utcNow);
            await _runRepo.AddAsync(targetRun, cancellationToken);
            addedStop = targetRun.Stops.First();
        }

        if (_hubRepo is not null)
        {
            await _hubRepo.AddTransferLogAsync(new DeliveryTransferLog(
                Guid.NewGuid(),
                guard.Value,
                removedStop.OrderId,
                removedStop.OrderNumberSnapshot,
                sourceRun.Id,
                targetRun.Id,
                sourceCourier.Id,
                targetCourier.Id,
                sourceCourier.FullName,
                targetCourier.FullName,
                actor.Id,
                string.IsNullOrWhiteSpace(reason) ? "Transferência operacional" : reason.Trim(),
                utcNow), cancellationToken);
        }

        await _runRepo.SaveChangesAsync(cancellationToken);
        return Result.Success((sourceRun, targetRun, addedStop));
    }

    public async Task<Result<DeliveryDispatchRun>> ReorderRunStopsAsync(
        User actor,
        Guid runId,
        IReadOnlyList<Guid> orderedStopIds,
        double storeOriginLatitude,
        double storeOriginLongitude,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Edit);
        if (guard.IsFailure)
            return Result.Failure<DeliveryDispatchRun>(guard.Error);

        var originRes = GeoCoordinate.Create(storeOriginLatitude, storeOriginLongitude);
        if (originRes.IsFailure)
            return Result.Failure<DeliveryDispatchRun>(originRes.Error);

        var run = await _runRepo.FindByIdAsync(runId, cancellationToken);
        if (run is null)
            return Result.Failure<DeliveryDispatchRun>(Error.NotFound("Dispatch.NotFound", "Corrida não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, run);

        var courier = await _courierRepo.FindByIdAsync(run.CourierId, cancellationToken);
        if (courier is null)
            return Result.Failure<DeliveryDispatchRun>(Error.NotFound("Courier.NotFound", "Entregador não encontrado."));

        var res = run.ReorderPendingStops(orderedStopIds, originRes.Value, courier);
        if (res.IsFailure)
            return Result.Failure<DeliveryDispatchRun>(res.Error);

        await _runRepo.SaveChangesAsync(cancellationToken);
        return Result.Success(run);
    }

    private static Error? EnsureCourierSelfAccessIfCourierRole(User actor, DeliveryCourier courier)
    {
        if (actor.Scope == UserScope.Establishment &&
            actor.EstablishmentRole == EstablishmentRole.Courier &&
            courier.LinkedUserId != actor.Id)
        {
            return Error.Forbidden("Courier.CannotOperateAnotherCourier", "Entregador só pode atualizar sua própria rota e localização.");
        }

        return null;
    }

    private Result<Guid> ValidateTenantActor(User actor, PermissionAction action)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var currentTenantId = TenantGuard.EnsureResolved(_tenantContext);

        if (actor.Scope == UserScope.Establishment && actor.TenantId != currentTenantId)
            throw new CrossTenantAccessException(actor.TenantId, currentTenantId, "Tentativa de operar logística de outro estabelecimento.");

        if (!actor.HasPermission(SystemModules.Delivery, action))
            return Result.Failure<Guid>(Error.Forbidden("Delivery.Forbidden", "Permissão insuficiente para operar entregadores e logística."));

        return Result.Success(currentTenantId);
    }
}
