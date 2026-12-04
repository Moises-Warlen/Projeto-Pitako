using Pitako.MultiTenancy;
using Pitako.SharedKernel.Abstractions;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Modules.DeliveryLogistics.Domain;

public enum DispatchRunStatus
{
    Assigned = 1,
    InTransit = 2,
    Completed = 3,
    Cancelled = 4
}

public enum DeliveryStopStatus
{
    Pending = 1,
    Delivered = 2,
    Failed = 3,
    Cancelled = 4
}

public sealed record DispatchStopInput(
    Guid OrderId,
    string OrderNumber,
    string CustomerName,
    string DestinationAddress,
    double DestinationLatitude,
    double DestinationLongitude,
    Money DeliveryFee);

/// <summary>
/// Parada de entrega dentro de uma corrida agrupada com sequência otimizada e comissão apurada (Seção 20).
/// </summary>
public sealed class DeliveryRunStop : Entity<Guid>, ITenantScopedEntity
{
    private DeliveryRunStop()
    {
        OrderNumberSnapshot = string.Empty;
        CustomerNameSnapshot = string.Empty;
        DestinationAddress = string.Empty;
        DeliveryFeeSnapshot = Money.Zero();
        CourierCommission = Money.Zero();
    }

    internal DeliveryRunStop(
        Guid id,
        Guid tenantId,
        Guid deliveryDispatchRunId,
        Guid orderId,
        string orderNumberSnapshot,
        string customerNameSnapshot,
        string destinationAddress,
        double destinationLatitude,
        double destinationLongitude,
        int stopSequence,
        decimal legDistanceKm,
        Money deliveryFeeSnapshot,
        Money courierCommission) : base(id)
    {
        TenantId = tenantId;
        DeliveryDispatchRunId = deliveryDispatchRunId;
        OrderId = orderId;
        OrderNumberSnapshot = orderNumberSnapshot;
        CustomerNameSnapshot = customerNameSnapshot;
        DestinationAddress = destinationAddress;
        DestinationLatitude = destinationLatitude;
        DestinationLongitude = destinationLongitude;
        StopSequence = stopSequence;
        LegDistanceKm = decimal.Round(legDistanceKm, 2, MidpointRounding.ToEven);
        DeliveryFeeSnapshot = Money.Create(deliveryFeeSnapshot.Amount, deliveryFeeSnapshot.Currency).Value;
        CourierCommission = Money.Create(courierCommission.Amount, courierCommission.Currency).Value;
        Status = DeliveryStopStatus.Pending;
    }

    public Guid TenantId { get; private set; }
    public Guid DeliveryDispatchRunId { get; private set; }
    public Guid OrderId { get; private set; }
    public string OrderNumberSnapshot { get; private set; }
    public string CustomerNameSnapshot { get; private set; }
    public string DestinationAddress { get; private set; }
    public double DestinationLatitude { get; private set; }
    public double DestinationLongitude { get; private set; }
    public int StopSequence { get; private set; }
    public decimal LegDistanceKm { get; private set; }
    public Money DeliveryFeeSnapshot { get; private set; }
    public Money CourierCommission { get; private set; }
    public DeliveryStopStatus Status { get; private set; }
    public DateTimeOffset? CompletedAtUtc { get; private set; }
    public string? ResolutionNotes { get; private set; }

    internal void MarkDelivered(string? notes, DateTimeOffset utcNow)
    {
        Status = DeliveryStopStatus.Delivered;
        CompletedAtUtc = utcNow;
        ResolutionNotes = string.IsNullOrWhiteSpace(notes) ? "Entrega confirmada" : notes.Trim();
    }

    internal void MarkFailed(string reason, DateTimeOffset utcNow)
    {
        Status = DeliveryStopStatus.Failed;
        CompletedAtUtc = utcNow;
        ResolutionNotes = reason.Trim();
    }

    internal void MarkCancelled(DateTimeOffset utcNow, string? reason)
    {
        Status = DeliveryStopStatus.Cancelled;
        CompletedAtUtc = utcNow;
        ResolutionNotes = string.IsNullOrWhiteSpace(reason) ? "Parada cancelada/transferida" : reason.Trim();
    }

    internal void UpdateSequenceAndLeg(int sequence, decimal legDistanceKm, Money commission)
    {
        StopSequence = sequence;
        LegDistanceKm = decimal.Round(legDistanceKm, 2, MidpointRounding.ToEven);
        CourierCommission = Money.Create(commission.Amount, commission.Currency).Value;
    }

    public void AssignTenant(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId não pode ser vazio.", nameof(tenantId));
        if (TenantId != Guid.Empty && TenantId != tenantId)
            throw new CrossTenantAccessException(TenantId, tenantId, "Reatribuição de tenant não permitida em DeliveryRunStop.");
        TenantId = tenantId;
    }
}

/// <summary>
/// Registro histórico de posição GPS enviada pelo aplicativo do entregador (Seção 20).
/// </summary>
public sealed class CourierGpsPing : TenantScopedEntity
{
    private CourierGpsPing()
    {
    }

    private CourierGpsPing(
        Guid id,
        Guid tenantId,
        Guid courierId,
        Guid? activeDispatchRunId,
        double latitude,
        double longitude,
        decimal? speedKmh,
        DateTimeOffset recordedAtUtc) : base(id, tenantId)
    {
        CourierId = courierId;
        ActiveDispatchRunId = activeDispatchRunId;
        Latitude = latitude;
        Longitude = longitude;
        SpeedKmh = speedKmh;
        RecordedAtUtc = recordedAtUtc;
    }

    public Guid CourierId { get; private set; }
    public Guid? ActiveDispatchRunId { get; private set; }
    public double Latitude { get; private set; }
    public double Longitude { get; private set; }
    public decimal? SpeedKmh { get; private set; }
    public DateTimeOffset RecordedAtUtc { get; private set; }

    public static Result<CourierGpsPing> Create(
        Guid tenantId,
        Guid courierId,
        double latitude,
        double longitude,
        DateTimeOffset recordedAtUtc,
        Guid? activeDispatchRunId = null,
        decimal? speedKmh = null)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<CourierGpsPing>(Error.Validation("Gps.TenantRequired", "TenantId é obrigatório."));
        if (courierId == Guid.Empty)
            return Result.Failure<CourierGpsPing>(Error.Validation("Gps.CourierRequired", "CourierId é obrigatório."));

        var coordRes = GeoCoordinate.Create(latitude, longitude);
        if (coordRes.IsFailure)
            return Result.Failure<CourierGpsPing>(coordRes.Error);

        if (speedKmh.HasValue && speedKmh.Value < 0m)
            return Result.Failure<CourierGpsPing>(Error.Validation("Gps.NegativeSpeed", "Velocidade não pode ser negativa."));

        return Result.Success(new CourierGpsPing(
            Guid.NewGuid(),
            tenantId,
            courierId,
            activeDispatchRunId == Guid.Empty ? null : activeDispatchRunId,
            latitude,
            longitude,
            speedKmh,
            recordedAtUtc));
    }
}

/// <summary>
/// Corrida/saída logística agrupando 1 ou mais pedidos para um entregador,
/// com sequenciamento geodésico de rota (Nearest Neighbor) e apuração de comissão (Seção 20).
/// </summary>
public sealed class DeliveryDispatchRun : TenantScopedAggregateRoot
{
    private readonly List<DeliveryRunStop> _stops = new();

    private DeliveryDispatchRun()
    {
        RunCode = string.Empty;
        TotalCommission = Money.Zero();
    }

    private DeliveryDispatchRun(
        Guid id,
        Guid tenantId,
        Guid courierId,
        string runCode,
        decimal totalEstimatedDistanceKm,
        Money totalCommission,
        DateTimeOffset createdAtRunUtc,
        string? notes) : base(id, tenantId)
    {
        CourierId = courierId;
        RunCode = runCode;
        TotalEstimatedDistanceKm = decimal.Round(totalEstimatedDistanceKm, 2, MidpointRounding.ToEven);
        TotalCommission = Money.Create(totalCommission.Amount, totalCommission.Currency).Value;
        Status = DispatchRunStatus.Assigned;
        AssignedAtUtc = createdAtRunUtc;
        Notes = notes;
    }

    public Guid CourierId { get; private set; }
    public string RunCode { get; private set; }
    public DispatchRunStatus Status { get; private set; }
    public decimal TotalEstimatedDistanceKm { get; private set; }
    public Money TotalCommission { get; private set; }
    public DateTimeOffset AssignedAtUtc { get; private set; }
    public DateTimeOffset? DispatchedAtUtc { get; private set; }
    public DateTimeOffset? CompletedAtUtc { get; private set; }
    public DateTimeOffset? CancelledAtUtc { get; private set; }
    public Guid? CancelledByUserId { get; private set; }
    public string? CancellationReason { get; private set; }
    public string? Notes { get; private set; }

    public IReadOnlyCollection<DeliveryRunStop> Stops => _stops.AsReadOnly();

    /// <summary>
    /// Cria corrida agrupando pedidos próximos ordenados automaticamente pela heurística
    /// do vizinho mais próximo (Haversine) a partir do ponto de origem do estabelecimento.
    /// </summary>
    public static Result<DeliveryDispatchRun> CreateOptimized(
        Guid tenantId,
        DeliveryCourier courier,
        string runCode,
        GeoCoordinate storeOrigin,
        IEnumerable<DispatchStopInput> stops,
        DateTimeOffset utcNow,
        string? notes = null)
    {
        ArgumentNullException.ThrowIfNull(courier);
        ArgumentNullException.ThrowIfNull(storeOrigin);

        if (tenantId == Guid.Empty)
            return Result.Failure<DeliveryDispatchRun>(Error.Validation("Dispatch.TenantRequired", "TenantId é obrigatório."));
        if (courier.TenantId != tenantId)
            return Result.Failure<DeliveryDispatchRun>(Error.Forbidden("Dispatch.CrossTenantCourier", "Entregador pertence a outro estabelecimento."));
        if (!courier.CanAcceptDispatch())
            return Result.Failure<DeliveryDispatchRun>(Error.Conflict("Courier.Unavailable", $"Entregador '{courier.FullName}' não está disponível (status: {courier.Availability})."));
        if (string.IsNullOrWhiteSpace(runCode))
            return Result.Failure<DeliveryDispatchRun>(Error.Validation("Dispatch.RunCodeRequired", "Código da corrida é obrigatório."));

        var pending = stops.ToList();
        if (pending.Count == 0)
            return Result.Failure<DeliveryDispatchRun>(Error.Validation("Dispatch.EmptyStops", "Corrida exige ao menos 1 entrega."));

        foreach (var s in pending)
        {
            if (s.OrderId == Guid.Empty || string.IsNullOrWhiteSpace(s.OrderNumber) || string.IsNullOrWhiteSpace(s.DestinationAddress))
                return Result.Failure<DeliveryDispatchRun>(Error.Validation("Dispatch.InvalidStopData", "Dados do pedido e endereço são obrigatórios na parada."));

            var coordRes = GeoCoordinate.Create(s.DestinationLatitude, s.DestinationLongitude);
            if (coordRes.IsFailure)
                return Result.Failure<DeliveryDispatchRun>(coordRes.Error);
        }

        // Ordenação por vizinho mais próximo (Haversine) + refinamento 2-opt sem cruzamento de rota
        var runId = Guid.NewGuid();
        var optimizedInputs = OptimizeNearestNeighborWithTwoOpt(
            storeOrigin,
            pending,
            s => new GeoCoordinate(s.DestinationLatitude, s.DestinationLongitude));

        var current = storeOrigin;
        var orderedStops = new List<DeliveryRunStop>(optimizedInputs.Count);
        decimal totalDistanceKm = 0m;
        var totalCommission = Money.Zero(pending[0].DeliveryFee.Currency);
        var sequence = 1;

        foreach (var chosen in optimizedInputs)
        {
            var coord = new GeoCoordinate(chosen.DestinationLatitude, chosen.DestinationLongitude);
            var legKm = GeoDistanceCalculator.CalculateKilometers(current, coord);
            totalDistanceKm += legKm;
            var stopCommission = courier.CalculateCommissionForStop(chosen.DeliveryFee, legKm);
            totalCommission = totalCommission.Add(stopCommission);

            orderedStops.Add(new DeliveryRunStop(
                Guid.NewGuid(),
                tenantId,
                runId,
                chosen.OrderId,
                chosen.OrderNumber.Trim().ToUpperInvariant(),
                chosen.CustomerName.Trim(),
                chosen.DestinationAddress.Trim(),
                chosen.DestinationLatitude,
                chosen.DestinationLongitude,
                sequence++,
                legKm,
                chosen.DeliveryFee,
                stopCommission));

            current = coord;
        }

        var run = new DeliveryDispatchRun(
            runId,
            tenantId,
            courier.Id,
            runCode.Trim().ToUpperInvariant(),
            totalDistanceKm,
            totalCommission,
            utcNow,
            string.IsNullOrWhiteSpace(notes) ? null : notes.Trim());

        run._stops.AddRange(orderedStops);
        courier.MarkOnRoute();
        return Result.Success(run);
    }

    public Result StartRoute(DateTimeOffset utcNow)
    {
        if (Status != DispatchRunStatus.Assigned)
            return Result.Failure(Error.Conflict("Dispatch.CannotStart", $"Corrida em status '{Status}' não pode ser iniciada."));

        Status = DispatchRunStatus.InTransit;
        DispatchedAtUtc = utcNow;
        return Result.Success();
    }

    public Result ResolveStop(Guid stopId, bool delivered, string? notesOrReason, DeliveryCourier courier, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(courier);

        if (Status is DispatchRunStatus.Completed or DispatchRunStatus.Cancelled)
            return Result.Failure(Error.Conflict("Dispatch.TerminalStatus", "Corrida já encerrada."));

        var stop = _stops.FirstOrDefault(s => s.Id == stopId);
        if (stop is null)
            return Result.Failure(Error.NotFound("Dispatch.StopNotFound", "Parada não encontrada nesta corrida."));
        if (stop.Status != DeliveryStopStatus.Pending)
            return Result.Failure(Error.Conflict("Dispatch.StopAlreadyResolved", "Parada já foi finalizada."));

        if (delivered)
        {
            stop.MarkDelivered(notesOrReason, utcNow);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(notesOrReason))
                return Result.Failure(Error.Validation("Dispatch.FailureReasonRequired", "Motivo da ocorrência/falha na entrega é obrigatório."));
            stop.MarkFailed(notesOrReason, utcNow);
        }

        if (_stops.All(s => s.Status != DeliveryStopStatus.Pending))
        {
            Status = DispatchRunStatus.Completed;
            CompletedAtUtc = utcNow;
            if (courier.Availability == CourierAvailabilityStatus.OnRoute)
                courier.MarkAvailable();
        }

        return Result.Success();
    }

    public Result CancelRoute(DeliveryCourier courier, Guid? actorUserId, string reason, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(courier);

        if (Status is DispatchRunStatus.Completed or DispatchRunStatus.Cancelled)
            return Result.Failure(Error.Conflict("Dispatch.TerminalStatus", "Corrida já está concluída ou cancelada."));
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(Error.Validation("Dispatch.CancellationReasonRequired", "Motivo do cancelamento da rota é obrigatório."));

        Status = DispatchRunStatus.Cancelled;
        CancelledAtUtc = utcNow;
        CancelledByUserId = actorUserId == Guid.Empty ? null : actorUserId;
        CancellationReason = reason.Trim();

        foreach (var stop in _stops.Where(s => s.Status == DeliveryStopStatus.Pending))
            stop.MarkCancelled(utcNow, $"Rota cancelada: {CancellationReason}");

        if (courier.Availability == CourierAvailabilityStatus.OnRoute)
            courier.MarkAvailable();

        return Result.Success();
    }

    public Result<DeliveryRunStop> RemovePendingStopForTransfer(
        Guid stopId,
        GeoCoordinate storeOrigin,
        DeliveryCourier courier,
        DateTimeOffset utcNow,
        string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(storeOrigin);
        ArgumentNullException.ThrowIfNull(courier);

        if (Status is DispatchRunStatus.Completed or DispatchRunStatus.Cancelled)
            return Result.Failure<DeliveryRunStop>(Error.Conflict("Dispatch.TerminalStatus", "Não é possível transferir parada de corrida encerrada."));

        var stop = _stops.FirstOrDefault(s => s.Id == stopId);
        if (stop is null)
            return Result.Failure<DeliveryRunStop>(Error.NotFound("Dispatch.StopNotFound", "Parada não encontrada nesta corrida."));
        if (stop.Status != DeliveryStopStatus.Pending)
            return Result.Failure<DeliveryRunStop>(Error.Conflict("Dispatch.StopAlreadyResolved", "Somente paradas pendentes podem ser transferidas."));

        stop.MarkCancelled(utcNow, string.IsNullOrWhiteSpace(reason) ? "Transferida para outro motoboy" : reason.Trim());
        RecalculateRouteMetrics(storeOrigin, courier);

        if (_stops.All(s => s.Status != DeliveryStopStatus.Pending))
        {
            if (_stops.Any(s => s.Status == DeliveryStopStatus.Delivered))
            {
                Status = DispatchRunStatus.Completed;
                CompletedAtUtc = utcNow;
            }
            else
            {
                Status = DispatchRunStatus.Cancelled;
                CancelledAtUtc = utcNow;
                CancellationReason = string.IsNullOrWhiteSpace(reason) ? "Todas as paradas transferidas" : reason.Trim();
            }

            if (courier.Availability == CourierAvailabilityStatus.OnRoute)
                courier.MarkAvailable();
        }

        return Result.Success(stop);
    }

    public Result<DeliveryRunStop> AddStopAndReoptimize(
        DispatchStopInput newStop,
        DeliveryCourier targetCourier,
        GeoCoordinate storeOrigin)
    {
        ArgumentNullException.ThrowIfNull(newStop);
        ArgumentNullException.ThrowIfNull(targetCourier);
        ArgumentNullException.ThrowIfNull(storeOrigin);

        if (Status is DispatchRunStatus.Completed or DispatchRunStatus.Cancelled)
            return Result.Failure<DeliveryRunStop>(Error.Conflict("Dispatch.TerminalStatus", "Corrida de destino já está encerrada."));
        if (_stops.Any(s => s.OrderId == newStop.OrderId && s.Status == DeliveryStopStatus.Pending))
            return Result.Failure<DeliveryRunStop>(Error.Conflict("Dispatch.DuplicateOrderInRun", "Pedido já está pendente nesta rota."));

        var coordRes = GeoCoordinate.Create(newStop.DestinationLatitude, newStop.DestinationLongitude);
        if (coordRes.IsFailure)
            return Result.Failure<DeliveryRunStop>(coordRes.Error);

        var created = new DeliveryRunStop(
            Guid.NewGuid(),
            TenantId,
            Id,
            newStop.OrderId,
            newStop.OrderNumber.Trim().ToUpperInvariant(),
            newStop.CustomerName.Trim(),
            newStop.DestinationAddress.Trim(),
            newStop.DestinationLatitude,
            newStop.DestinationLongitude,
            _stops.Count + 1,
            0m,
            newStop.DeliveryFee,
            Money.Zero(newStop.DeliveryFee.Currency));

        _stops.Add(created);
        ReoptimizePendingStops(storeOrigin, targetCourier);
        return Result.Success(created);
    }

    public Result ReorderPendingStops(IReadOnlyList<Guid> orderedPendingStopIds, GeoCoordinate storeOrigin, DeliveryCourier courier)
    {
        ArgumentNullException.ThrowIfNull(orderedPendingStopIds);
        ArgumentNullException.ThrowIfNull(storeOrigin);
        ArgumentNullException.ThrowIfNull(courier);

        if (Status is DispatchRunStatus.Completed or DispatchRunStatus.Cancelled)
            return Result.Failure(Error.Conflict("Dispatch.TerminalStatus", "Corrida já encerrada."));

        var pending = _stops.Where(s => s.Status == DeliveryStopStatus.Pending).ToList();
        var pendingMap = pending.ToDictionary(s => s.Id);
        var reordered = new List<DeliveryRunStop>();

        foreach (var sid in orderedPendingStopIds)
        {
            if (pendingMap.Remove(sid, out var st))
                reordered.Add(st);
        }
        reordered.AddRange(pendingMap.Values.OrderBy(s => s.StopSequence));

        var done = _stops.Where(s => s.Status != DeliveryStopStatus.Pending).OrderBy(s => s.StopSequence).ToList();
        _stops.Clear();
        _stops.AddRange(done);
        _stops.AddRange(reordered);

        RecalculateRouteMetrics(storeOrigin, courier);
        return Result.Success();
    }

    private void ReoptimizePendingStops(GeoCoordinate storeOrigin, DeliveryCourier courier)
    {
        var nonPending = _stops.Where(s => s.Status != DeliveryStopStatus.Pending).OrderBy(s => s.StopSequence).ToList();
        var remaining = _stops.Where(s => s.Status == DeliveryStopStatus.Pending).ToList();

        var lastDone = nonPending.LastOrDefault(s => s.Status == DeliveryStopStatus.Delivered);
        var current = lastDone is not null
            ? new GeoCoordinate(lastDone.DestinationLatitude, lastDone.DestinationLongitude)
            : storeOrigin;

        var optimizedPending = OptimizeNearestNeighborWithTwoOpt(
            current,
            remaining,
            s => new GeoCoordinate(s.DestinationLatitude, s.DestinationLongitude));

        _stops.Clear();
        _stops.AddRange(nonPending);
        _stops.AddRange(optimizedPending);
        RecalculateRouteMetrics(storeOrigin, courier);
    }

    private static List<T> OptimizeNearestNeighborWithTwoOpt<T>(
        GeoCoordinate startOrigin,
        IReadOnlyList<T> items,
        Func<T, GeoCoordinate> coordSelector)
    {
        if (items.Count <= 1)
            return [.. items];

        var remaining = new List<T>(items);
        var ordered = new List<T>(items.Count);
        var current = startOrigin;

        while (remaining.Count > 0)
        {
            var bestIdx = 0;
            var bestKm = decimal.MaxValue;
            for (var i = 0; i < remaining.Count; i++)
            {
                var km = GeoDistanceCalculator.CalculateKilometers(current, coordSelector(remaining[i]));
                if (km < bestKm)
                {
                    bestKm = km;
                    bestIdx = i;
                }
            }
            var chosen = remaining[bestIdx];
            remaining.RemoveAt(bestIdx);
            ordered.Add(chosen);
            current = coordSelector(chosen);
        }

        if (ordered.Count <= 2)
            return ordered;

        var coords = ordered.Select(coordSelector).ToArray();
        for (var pass = 0; pass < 32; pass++)
        {
            var improved = false;
            for (var i = 0; i < ordered.Count - 1; i++)
            {
                var prevCoord = i == 0 ? startOrigin : coords[i - 1];
                for (var j = i + 1; j < ordered.Count; j++)
                {
                    var currentEdges = GeoDistanceCalculator.CalculateKilometers(prevCoord, coords[i]);
                    var swappedEdges = GeoDistanceCalculator.CalculateKilometers(prevCoord, coords[j]);

                    if (j + 1 < ordered.Count)
                    {
                        currentEdges += GeoDistanceCalculator.CalculateKilometers(coords[j], coords[j + 1]);
                        swappedEdges += GeoDistanceCalculator.CalculateKilometers(coords[i], coords[j + 1]);
                    }

                    if (swappedEdges + 0.0001m < currentEdges)
                    {
                        ReverseRange(ordered, i, j);
                        ReverseRange(coords, i, j);
                        improved = true;
                    }
                }
            }

            if (!improved)
                break;
        }

        return ordered;
    }

    private static void ReverseRange<T>(IList<T> list, int left, int right)
    {
        while (left < right)
        {
            (list[left], list[right]) = (list[right], list[left]);
            left++;
            right--;
        }
    }

    private void RecalculateRouteMetrics(GeoCoordinate storeOrigin, DeliveryCourier courier)
    {
        var current = storeOrigin;
        var seq = 1;
        decimal totalKm = 0m;
        var totalComm = Money.Zero(TotalCommission.Currency);

        foreach (var stop in _stops)
        {
            if (stop.Status == DeliveryStopStatus.Cancelled)
            {
                stop.UpdateSequenceAndLeg(seq++, 0m, Money.Zero(stop.DeliveryFeeSnapshot.Currency));
                continue;
            }

            var coord = new GeoCoordinate(stop.DestinationLatitude, stop.DestinationLongitude);
            var legKm = GeoDistanceCalculator.CalculateKilometers(current, coord);
            var comm = courier.CalculateCommissionForStop(stop.DeliveryFeeSnapshot, legKm);
            stop.UpdateSequenceAndLeg(seq++, legKm, comm);
            totalKm += legKm;
            totalComm = totalComm.Add(comm);
            current = coord;
        }

        TotalEstimatedDistanceKm = decimal.Round(totalKm, 2, MidpointRounding.ToEven);
        TotalCommission = Money.Create(totalComm.Amount, TotalCommission.Currency).Value;
    }
}
