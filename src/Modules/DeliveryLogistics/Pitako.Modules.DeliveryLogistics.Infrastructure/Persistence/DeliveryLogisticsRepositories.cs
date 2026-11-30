using Microsoft.EntityFrameworkCore;
using Pitako.Modules.DeliveryLogistics.Application.Abstractions;
using Pitako.Modules.DeliveryLogistics.Domain;

namespace Pitako.Modules.DeliveryLogistics.Infrastructure.Persistence;

public sealed class EfDeliveryPolicyRepository(DeliveryLogisticsDbContext db) : IDeliveryPolicyRepository
{
    private IQueryable<DeliveryPolicy> FullQuery() =>
        db.DeliveryPolicies
            .Include(p => p.DistanceTiers)
            .Include(p => p.ZoneRules);

    public Task<DeliveryPolicy?> FindByIdAsync(Guid policyId, CancellationToken cancellationToken = default) =>
        FullQuery().FirstOrDefaultAsync(p => p.Id == policyId, cancellationToken);

    public async Task<DeliveryPolicy?> FindEffectivePolicyAsync(Guid? storeUnitId, CancellationToken cancellationToken = default)
    {
        if (storeUnitId.HasValue && storeUnitId.Value != Guid.Empty)
        {
            var unitPolicy = await FullQuery().FirstOrDefaultAsync(p => p.StoreUnitId == storeUnitId.Value, cancellationToken);
            if (unitPolicy is not null)
                return unitPolicy;
        }

        return await FullQuery()
            .OrderBy(p => p.StoreUnitId.HasValue ? 1 : 0)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task AddAsync(DeliveryPolicy policy, CancellationToken cancellationToken = default) =>
        await db.DeliveryPolicies.AddAsync(policy, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfDeliveryCourierRepository(DeliveryLogisticsDbContext db) : IDeliveryCourierRepository
{
    public Task<DeliveryCourier?> FindByIdAsync(Guid courierId, CancellationToken cancellationToken = default) =>
        db.Couriers.FirstOrDefaultAsync(c => c.Id == courierId, cancellationToken);

    public Task<DeliveryCourier?> FindByLinkedUserIdAsync(Guid userId, CancellationToken cancellationToken = default) =>
        db.Couriers.FirstOrDefaultAsync(c => c.LinkedUserId == userId && c.IsActive, cancellationToken);

    public async Task<IReadOnlyList<DeliveryCourier>> ListAllAsync(CancellationToken cancellationToken = default) =>
        await db.Couriers.AsNoTracking().OrderBy(c => c.FullName).ToListAsync(cancellationToken);

    public async Task AddAsync(DeliveryCourier courier, CancellationToken cancellationToken = default) =>
        await db.Couriers.AddAsync(courier, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfDeliveryDispatchRunRepository(DeliveryLogisticsDbContext db) : IDeliveryDispatchRunRepository
{
    private IQueryable<DeliveryDispatchRun> FullQuery() =>
        db.DispatchRuns.Include(r => r.Stops);

    public Task<DeliveryDispatchRun?> FindByIdAsync(Guid runId, CancellationToken cancellationToken = default) =>
        FullQuery().FirstOrDefaultAsync(r => r.Id == runId, cancellationToken);

    public Task<DeliveryDispatchRun?> FindActiveRunByCourierIdAsync(Guid courierId, CancellationToken cancellationToken = default) =>
        FullQuery().FirstOrDefaultAsync(
            r => r.CourierId == courierId && (r.Status == DispatchRunStatus.Assigned || r.Status == DispatchRunStatus.InTransit),
            cancellationToken);

    public Task<DeliveryDispatchRun?> FindActiveRunByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
        FullQuery().FirstOrDefaultAsync(
            r => (r.Status == DispatchRunStatus.Assigned || r.Status == DispatchRunStatus.InTransit) &&
                 r.Stops.Any(s => s.OrderId == orderId && s.Status == DeliveryStopStatus.Pending),
            cancellationToken);

    public async Task<HashSet<Guid>> ListActiveOrderIdsAsync(CancellationToken cancellationToken = default)
    {
        var ids = await db.RunStops
            .AsNoTracking()
            .Where(s => s.Status == DeliveryStopStatus.Pending)
            .Join(
                db.DispatchRuns.AsNoTracking().Where(r => r.Status == DispatchRunStatus.Assigned || r.Status == DispatchRunStatus.InTransit),
                s => s.DeliveryDispatchRunId,
                r => r.Id,
                (s, _) => s.OrderId)
            .Distinct()
            .ToListAsync(cancellationToken);
        return ids.ToHashSet();
    }

    public Task<bool> ExistsRunCodeAsync(string runCode, CancellationToken cancellationToken = default)
    {
        var normalized = runCode.Trim().ToUpperInvariant();
        return db.DispatchRuns.AsNoTracking().AnyAsync(r => r.RunCode == normalized, cancellationToken);
    }

    public Task<int> CountAllAsync(CancellationToken cancellationToken = default) =>
        db.DispatchRuns.CountAsync(cancellationToken);

    public async Task<IReadOnlyList<DeliveryDispatchRun>> ListRecentAsync(int limit = 30, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 250);
        if (db.Database.IsNpgsql())
        {
            return await FullQuery()
                .AsNoTracking()
                .OrderByDescending(r => r.AssignedAtUtc)
                .Take(take)
                .ToListAsync(cancellationToken);
        }

        var items = await FullQuery().AsNoTracking().ToListAsync(cancellationToken);
        return items.OrderByDescending(r => r.AssignedAtUtc).Take(take).ToList();
    }

    public async Task<IReadOnlyList<DeliveryDispatchRun>> ListByCourierPeriodAsync(
        Guid courierId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.IsNpgsql())
        {
            return await FullQuery()
                .AsNoTracking()
                .Where(r => r.CourierId == courierId && r.AssignedAtUtc >= fromUtc && r.AssignedAtUtc <= toUtc)
                .OrderByDescending(r => r.AssignedAtUtc)
                .ToListAsync(cancellationToken);
        }

        var items = await FullQuery()
            .AsNoTracking()
            .Where(r => r.CourierId == courierId)
            .ToListAsync(cancellationToken);

        return items
            .Where(r => r.AssignedAtUtc >= fromUtc && r.AssignedAtUtc <= toUtc)
            .OrderByDescending(r => r.AssignedAtUtc)
            .ToList();
    }

    public async Task<IReadOnlyList<DeliveryDispatchRun>> ListByPeriodAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.IsNpgsql())
        {
            return await FullQuery()
                .AsNoTracking()
                .Where(r => r.AssignedAtUtc >= fromUtc && r.AssignedAtUtc <= toUtc)
                .OrderByDescending(r => r.AssignedAtUtc)
                .ToListAsync(cancellationToken);
        }

        var items = await FullQuery().AsNoTracking().ToListAsync(cancellationToken);
        return items
            .Where(r => r.AssignedAtUtc >= fromUtc && r.AssignedAtUtc <= toUtc)
            .OrderByDescending(r => r.AssignedAtUtc)
            .ToList();
    }

    public async Task AddAsync(DeliveryDispatchRun run, CancellationToken cancellationToken = default) =>
        await db.DispatchRuns.AddAsync(run, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfCourierGpsPingRepository(DeliveryLogisticsDbContext db) : ICourierGpsPingRepository
{
    public async Task<IReadOnlyList<CourierGpsPing>> ListRecentByCourierAsync(
        Guid courierId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.IsNpgsql())
        {
            return await db.GpsPings
                .AsNoTracking()
                .Where(p => p.CourierId == courierId)
                .OrderByDescending(p => p.RecordedAtUtc)
                .Take(limit)
                .ToListAsync(cancellationToken);
        }

        var items = await db.GpsPings
            .AsNoTracking()
            .Where(p => p.CourierId == courierId)
            .ToListAsync(cancellationToken);

        return items
            .OrderByDescending(p => p.RecordedAtUtc)
            .Take(limit)
            .ToList();
    }

    public async Task AddAsync(CourierGpsPing ping, CancellationToken cancellationToken = default) =>
        await db.GpsPings.AddAsync(ping, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfDeliveryHubRepository(DeliveryLogisticsDbContext db) : IDeliveryHubRepository
{
    public Task<DeliveryHubSettings?> FindSettingsAsync(CancellationToken cancellationToken = default) =>
        db.HubSettings.FirstOrDefaultAsync(cancellationToken);

    public async Task AddSettingsAsync(DeliveryHubSettings settings, CancellationToken cancellationToken = default) =>
        await db.HubSettings.AddAsync(settings, cancellationToken);

    public async Task<IReadOnlyList<DeliveryShift>> ListShiftsAsync(CancellationToken cancellationToken = default) =>
        await db.Shifts.AsNoTracking().OrderBy(s => s.CourierName).ToListAsync(cancellationToken);

    public Task<DeliveryShift?> FindShiftByIdAsync(Guid shiftId, CancellationToken cancellationToken = default) =>
        db.Shifts.FirstOrDefaultAsync(s => s.Id == shiftId, cancellationToken);

    public async Task AddShiftAsync(DeliveryShift shift, CancellationToken cancellationToken = default) =>
        await db.Shifts.AddAsync(shift, cancellationToken);

    public void RemoveShift(DeliveryShift shift) =>
        db.Shifts.Remove(shift);

    public async Task<IReadOnlyList<DeliveryChatMessage>> ListRecentChatMessagesAsync(int limit = 60, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 200);
        if (db.Database.IsNpgsql())
        {
            return (await db.ChatMessages
                .AsNoTracking()
                .OrderByDescending(m => m.SentAtUtc)
                .Take(take)
                .ToListAsync(cancellationToken))
                .OrderBy(m => m.SentAtUtc)
                .ToList();
        }

        var items = await db.ChatMessages.AsNoTracking().ToListAsync(cancellationToken);
        return items.OrderByDescending(m => m.SentAtUtc).Take(take).OrderBy(m => m.SentAtUtc).ToList();
    }

    public async Task AddChatMessageAsync(DeliveryChatMessage message, CancellationToken cancellationToken = default) =>
        await db.ChatMessages.AddAsync(message, cancellationToken);

    public async Task<IReadOnlyList<DeliveryConfirmation>> ListRecentConfirmationsAsync(int limit = 50, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 200);
        if (db.Database.IsNpgsql())
        {
            return (await db.Confirmations
                .AsNoTracking()
                .OrderByDescending(c => c.ConfirmedAtUtc)
                .Take(take)
                .ToListAsync(cancellationToken))
                .OrderBy(c => c.ConfirmedAtUtc)
                .ToList();
        }

        var items = await db.Confirmations.AsNoTracking().ToListAsync(cancellationToken);
        return items.OrderByDescending(c => c.ConfirmedAtUtc).Take(take).OrderBy(c => c.ConfirmedAtUtc).ToList();
    }

    public async Task AddConfirmationAsync(DeliveryConfirmation confirmation, CancellationToken cancellationToken = default) =>
        await db.Confirmations.AddAsync(confirmation, cancellationToken);

    public async Task<IReadOnlyList<DeliveryOccurrence>> ListOccurrencesAsync(int limit = 60, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 200);
        if (db.Database.IsNpgsql())
        {
            return await db.Occurrences
                .AsNoTracking()
                .OrderByDescending(o => o.OccurredAtUtc)
                .Take(take)
                .ToListAsync(cancellationToken);
        }

        var items = await db.Occurrences.AsNoTracking().ToListAsync(cancellationToken);
        return items.OrderByDescending(o => o.OccurredAtUtc).Take(take).ToList();
    }

    public Task<DeliveryOccurrence?> FindOccurrenceByIdAsync(Guid occurrenceId, CancellationToken cancellationToken = default) =>
        db.Occurrences.FirstOrDefaultAsync(o => o.Id == occurrenceId, cancellationToken);

    public async Task AddOccurrenceAsync(DeliveryOccurrence occurrence, CancellationToken cancellationToken = default) =>
        await db.Occurrences.AddAsync(occurrence, cancellationToken);

    public async Task<IReadOnlyList<DeliveryTransferLog>> ListRecentTransferLogsAsync(int limit = 60, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 200);
        if (db.Database.IsNpgsql())
        {
            return await db.TransferLogs
                .AsNoTracking()
                .OrderByDescending(t => t.TransferredAtUtc)
                .Take(take)
                .ToListAsync(cancellationToken);
        }

        var items = await db.TransferLogs.AsNoTracking().ToListAsync(cancellationToken);
        return items.OrderByDescending(t => t.TransferredAtUtc).Take(take).ToList();
    }

    public async Task AddTransferLogAsync(DeliveryTransferLog log, CancellationToken cancellationToken = default) =>
        await db.TransferLogs.AddAsync(log, cancellationToken);

    public async Task<IReadOnlyList<DeliveryFinancialAdjustment>> ListAdjustmentsAsync(
        Guid? courierId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        CancellationToken cancellationToken = default)
    {
        var q = db.FinancialAdjustments.AsNoTracking();
        if (courierId.HasValue && courierId.Value != Guid.Empty)
            q = q.Where(a => a.CourierId == courierId.Value);

        if (db.Database.IsNpgsql())
        {
            if (fromUtc.HasValue) q = q.Where(a => a.OccurredAtUtc >= fromUtc.Value);
            if (toUtc.HasValue) q = q.Where(a => a.OccurredAtUtc <= toUtc.Value);
            return await q.OrderByDescending(a => a.OccurredAtUtc).ToListAsync(cancellationToken);
        }

        var list = await q.ToListAsync(cancellationToken);
        return list
            .Where(a => (!fromUtc.HasValue || a.OccurredAtUtc >= fromUtc.Value) && (!toUtc.HasValue || a.OccurredAtUtc <= toUtc.Value))
            .OrderByDescending(a => a.OccurredAtUtc)
            .ToList();
    }

    public async Task AddAdjustmentAsync(DeliveryFinancialAdjustment adjustment, CancellationToken cancellationToken = default) =>
        await db.FinancialAdjustments.AddAsync(adjustment, cancellationToken);

    public async Task<IReadOnlyList<DeliveryCourierSettlement>> ListSettlementsAsync(
        Guid? courierId = null,
        int limit = 60,
        CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 200);
        var q = db.CourierSettlements.AsNoTracking();
        if (courierId.HasValue && courierId.Value != Guid.Empty)
            q = q.Where(s => s.CourierId == courierId.Value);

        if (db.Database.IsNpgsql())
            return await q.OrderByDescending(s => s.PeriodEndUtc).Take(take).ToListAsync(cancellationToken);

        var items = await q.ToListAsync(cancellationToken);
        return items.OrderByDescending(s => s.PeriodEndUtc).Take(take).ToList();
    }

    public Task<DeliveryCourierSettlement?> FindSettlementByIdAsync(Guid settlementId, CancellationToken cancellationToken = default) =>
        db.CourierSettlements.FirstOrDefaultAsync(s => s.Id == settlementId, cancellationToken);

    public async Task AddSettlementAsync(DeliveryCourierSettlement settlement, CancellationToken cancellationToken = default) =>
        await db.CourierSettlements.AddAsync(settlement, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}
