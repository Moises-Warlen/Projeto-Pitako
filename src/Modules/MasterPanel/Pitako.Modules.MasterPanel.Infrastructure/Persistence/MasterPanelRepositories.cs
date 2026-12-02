using Microsoft.EntityFrameworkCore;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;

namespace Pitako.Modules.MasterPanel.Infrastructure.Persistence;

public sealed class EfCommercialPlanRepository(MasterPanelDbContext db) : ICommercialPlanRepository
{
    private IQueryable<CommercialPlan> FullQuery() =>
        db.CommercialPlans.Include(p => p.Modules).Include(p => p.Features);

    public Task<CommercialPlan?> FindByIdAsync(Guid planId, CancellationToken cancellationToken = default) =>
        FullQuery().FirstOrDefaultAsync(p => p.Id == planId, cancellationToken);

    public Task<CommercialPlan?> FindByCodeAsync(string code, CancellationToken cancellationToken = default) =>
        FullQuery().FirstOrDefaultAsync(p => p.Code == code.Trim().ToLowerInvariant(), cancellationToken);

    public async Task<IReadOnlyList<CommercialPlan>> ListAllAsync(bool onlyActive = false, CancellationToken cancellationToken = default)
    {
        var query = FullQuery();
        if (onlyActive)
            query = query.Where(p => p.IsActive);

        return await query.OrderBy(p => p.Name).ToListAsync(cancellationToken);
    }

    public async Task AddAsync(CommercialPlan plan, CancellationToken cancellationToken = default) =>
        await db.CommercialPlans.AddAsync(plan, cancellationToken);

    public void Remove(CommercialPlan plan) =>
        db.CommercialPlans.Remove(plan);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfMasterCustomerRepository(MasterPanelDbContext db) : IMasterCustomerRepository
{
    public Task<MasterCustomerAccount?> FindByIdAsync(Guid customerId, CancellationToken cancellationToken = default) =>
        db.Customers.FirstOrDefaultAsync(c => c.Id == customerId, cancellationToken);

    public async Task<IReadOnlyList<MasterCustomerAccount>> ListAllAsync(CancellationToken cancellationToken = default) =>
        await db.Customers.OrderBy(c => c.Name).ToListAsync(cancellationToken);

    public async Task<(IReadOnlyList<MasterCustomerAccount> Items, int TotalCount)> SearchPagedAsync(
        string? search,
        CustomerAccountStatus? status,
        IReadOnlyCollection<Guid>? customerIdsFilter,
        bool applyCustomerIdsFilter,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = db.Customers.AsNoTracking().AsQueryable();

        if (status.HasValue)
            query = query.Where(c => c.Status == status.Value);

        if (applyCustomerIdsFilter)
        {
            if (customerIdsFilter is null || customerIdsFilter.Count == 0)
                return ([], 0);
            query = query.Where(c => customerIdsFilter.Contains(c.Id));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var clean = search.Trim();
            var pattern = $"%{clean}%";
            var digits = new string(clean.Where(char.IsDigit).ToArray());
            if (digits.Length >= 2)
            {
                var digitPattern = $"%{digits}%";
                query = query.Where(c =>
                    EF.Functions.Like(c.Name, pattern) ||
                    EF.Functions.Like(c.BillingEmail, pattern) ||
                    EF.Functions.Like(c.DocumentNumber, digitPattern));
            }
            else
            {
                query = query.Where(c =>
                    EF.Functions.Like(c.Name, pattern) ||
                    EF.Functions.Like(c.BillingEmail, pattern) ||
                    EF.Functions.Like(c.DocumentNumber, pattern));
            }
        }

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(c => c.Name)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    public async Task AddAsync(MasterCustomerAccount customer, CancellationToken cancellationToken = default) =>
        await db.Customers.AddAsync(customer, cancellationToken);

    public void Remove(MasterCustomerAccount customer) =>
        db.Customers.Remove(customer);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfSubscriptionRepository(MasterPanelDbContext db) : ISubscriptionRepository
{
    private IQueryable<Subscription> FullQuery() =>
        db.Subscriptions.Include(s => s.Invoices);

    public Task<Subscription?> FindByIdAsync(Guid subscriptionId, CancellationToken cancellationToken = default) =>
        FullQuery().FirstOrDefaultAsync(s => s.Id == subscriptionId, cancellationToken);

    public async Task<Subscription?> FindLatestByCustomerIdAsync(Guid customerAccountId, CancellationToken cancellationToken = default)
    {
        var items = await FullQuery()
            .Where(s => s.CustomerAccountId == customerAccountId)
            .ToListAsync(cancellationToken);

        return items.OrderByDescending(s => s.StartedAtUtc).FirstOrDefault();
    }

    public async Task<IReadOnlyList<Subscription>> ListAllAsync(CancellationToken cancellationToken = default) =>
        await FullQuery().ToListAsync(cancellationToken);

    public async Task AddAsync(Subscription subscription, CancellationToken cancellationToken = default) =>
        await db.Subscriptions.AddAsync(subscription, cancellationToken);

    public void Remove(Subscription subscription) =>
        db.Subscriptions.Remove(subscription);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfSupportTicketRepository(MasterPanelDbContext db) : ISupportTicketRepository
{
    public Task<SupportTicket?> FindByIdAsync(Guid ticketId, CancellationToken cancellationToken = default) =>
        db.SupportTickets.FirstOrDefaultAsync(t => t.Id == ticketId, cancellationToken);

    public async Task<IReadOnlyList<SupportTicket>> ListOpenAsync(CancellationToken cancellationToken = default) =>
        await db.SupportTickets
            .Where(t => t.Status != SupportTicketStatus.Resolved && t.Status != SupportTicketStatus.Closed)
            .ToListAsync(cancellationToken);

    public async Task<(IReadOnlyList<SupportTicket> Items, int TotalCount)> ListPagedAsync(
        SupportTicketStatus? status,
        SupportTicketPriority? priority,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = db.SupportTickets.AsNoTracking().AsQueryable();
        if (status.HasValue)
            query = query.Where(t => t.Status == status.Value);
        if (priority.HasValue)
            query = query.Where(t => t.Priority == priority.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            query = query.Where(t =>
                EF.Functions.Like(t.Subject, pattern) ||
                EF.Functions.Like(t.Description, pattern));
        }

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        if (db.Database.IsNpgsql())
        {
            var total = await query.CountAsync(cancellationToken);
            var items = await query
                .OrderByDescending(t => t.CreatedAtUtc)
                .Skip((safePage - 1) * safeSize)
                .Take(safeSize)
                .ToListAsync(cancellationToken);
            return (items, total);
        }

        var all = await query.ToListAsync(cancellationToken);
        var ordered = all.OrderByDescending(t => t.CreatedAtUtc).ToList();
        return (ordered.Skip((safePage - 1) * safeSize).Take(safeSize).ToList(), ordered.Count);
    }

    public async Task AddAsync(SupportTicket ticket, CancellationToken cancellationToken = default) =>
        await db.SupportTickets.AddAsync(ticket, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfGlobalSettingRepository(MasterPanelDbContext db) : IGlobalSettingRepository
{
    public Task<GlobalPlatformSetting?> FindByKeyAsync(string key, CancellationToken cancellationToken = default) =>
        db.GlobalSettings.FirstOrDefaultAsync(s => s.Key == key.Trim().ToLowerInvariant(), cancellationToken);

    public async Task<IReadOnlyList<GlobalPlatformSetting>> ListByPrefixAsync(string keyPrefix, CancellationToken cancellationToken = default)
    {
        var norm = (keyPrefix ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(norm))
            return [];
        return await db.GlobalSettings
            .Where(s => s.Key.StartsWith(norm))
            .OrderBy(s => s.Key)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<GlobalPlatformSetting>> ListAllAsync(CancellationToken cancellationToken = default) =>
        await db.GlobalSettings.OrderBy(s => s.Key).ToListAsync(cancellationToken);

    public async Task AddAsync(GlobalPlatformSetting setting, CancellationToken cancellationToken = default) =>
        await db.GlobalSettings.AddAsync(setting, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfBillingNotificationRepository(MasterPanelDbContext db) : IBillingNotificationRepository
{
    public Task<BillingNotificationRecord?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.BillingNotifications.FirstOrDefaultAsync(n => n.Id == id, cancellationToken);

    public Task<BillingNotificationRecord?> FindByLegacyKeyAsync(string legacySettingKey, CancellationToken cancellationToken = default)
    {
        var norm = (legacySettingKey ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(norm))
            return Task.FromResult<BillingNotificationRecord?>(null);

        return db.BillingNotifications.FirstOrDefaultAsync(n => n.LegacySettingKey == norm, cancellationToken);
    }

    public Task<bool> ExistsNoticeAsync(
        Guid subscriptionId,
        string noticeKind,
        string noticeDateKey,
        string channel = "Email",
        CancellationToken cancellationToken = default) =>
        db.BillingNotifications.AnyAsync(
            n => n.SubscriptionId == subscriptionId &&
                 n.NoticeKind == noticeKind &&
                 n.NoticeDateKey == noticeDateKey &&
                 n.Channel == channel,
            cancellationToken);

    public async Task<IReadOnlyList<BillingNotificationRecord>> ListOutboxEmailsAsync(
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 500);
        var query = db.BillingNotifications
            .AsNoTracking()
            .Where(n => n.Channel == "Email" && n.DeliveryStatus != "RecordedLegacy");

        if (db.Database.IsNpgsql())
            return await query.OrderByDescending(n => n.SentAtUtc).Take(take).ToListAsync(cancellationToken);

        var items = await query.ToListAsync(cancellationToken);
        return items.OrderByDescending(n => n.SentAtUtc).Take(take).ToList();
    }

    public async Task<(IReadOnlyList<BillingNotificationRecord> Items, int TotalCount)> ListPagedAsync(
        string? channel,
        bool? unreadOnly,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = db.BillingNotifications
            .AsNoTracking()
            .Where(n => n.DeliveryStatus != "RecordedLegacy");

        if (!string.IsNullOrWhiteSpace(channel))
            query = query.Where(n => n.Channel == channel.Trim());

        if (unreadOnly == true)
            query = query.Where(n => !n.IsRead);

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        if (db.Database.IsNpgsql())
        {
            var total = await query.CountAsync(cancellationToken);
            var paged = await query
                .OrderByDescending(n => n.SentAtUtc)
                .Skip((safePage - 1) * safeSize)
                .Take(safeSize)
                .ToListAsync(cancellationToken);
            return (paged, total);
        }

        var all = await query.ToListAsync(cancellationToken);
        var ordered = all.OrderByDescending(n => n.SentAtUtc).ToList();
        return (ordered.Skip((safePage - 1) * safeSize).Take(safeSize).ToList(), ordered.Count);
    }

    public async Task AddAsync(BillingNotificationRecord record, CancellationToken cancellationToken = default) =>
        await db.BillingNotifications.AddAsync(record, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfBillingWebhookEventRepository(MasterPanelDbContext db) : IBillingWebhookEventRepository
{
    public Task<bool> ExistsAsync(string provider, string externalEventId, CancellationToken cancellationToken = default)
    {
        var prov = provider.Trim().ToLowerInvariant();
        var evtId = externalEventId.Trim();
        return db.BillingWebhookEvents.AnyAsync(
            e => e.Provider == prov && e.ExternalEventId == evtId && e.Status == BillingWebhookProcessingStatus.Processed,
            cancellationToken);
    }

    public async Task<IReadOnlyList<BillingWebhookEvent>> ListRecentAsync(int limit = 50, CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit, 1, 200);
        var query = db.BillingWebhookEvents.AsNoTracking();
        if (db.Database.IsNpgsql())
            return await query.OrderByDescending(e => e.ReceivedAtUtc).Take(take).ToListAsync(cancellationToken);

        var items = await query.ToListAsync(cancellationToken);
        return items.OrderByDescending(e => e.ReceivedAtUtc).Take(take).ToList();
    }

    public async Task AddAsync(BillingWebhookEvent webhookEvent, CancellationToken cancellationToken = default) =>
        await db.BillingWebhookEvents.AddAsync(webhookEvent, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfSaasFinanceRepository(MasterPanelDbContext db) : ISaasFinanceRepository
{
    public Task<SaasFinancialEntry?> FindEntryByIdAsync(Guid entryId, CancellationToken cancellationToken = default) =>
        db.SaasFinancialEntries.FirstOrDefaultAsync(e => e.Id == entryId, cancellationToken);

    public Task<SaasFinancialEntry?> FindEntryBySourceInvoiceIdAsync(Guid invoiceId, CancellationToken cancellationToken = default) =>
        db.SaasFinancialEntries.FirstOrDefaultAsync(e => e.SourceInvoiceId == invoiceId, cancellationToken);

    public async Task<(IReadOnlyList<SaasFinancialEntry> Items, int TotalCount)> SearchEntriesAsync(
        SaasFinancialKind? kind,
        SaasEntryStatus? status,
        SaasFinancialCategory? category,
        string? search,
        DateTimeOffset? startDueUtc,
        DateTimeOffset? endDueUtc,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = db.SaasFinancialEntries.AsNoTracking().AsQueryable();

        if (kind.HasValue)
            query = query.Where(e => e.Kind == kind.Value);
        if (status.HasValue)
            query = query.Where(e => e.Status == status.Value);
        if (category.HasValue)
            query = query.Where(e => e.Category == category.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            query = query.Where(e =>
                EF.Functions.Like(e.Description, pattern) ||
                EF.Functions.Like(e.CounterpartyName, pattern) ||
                (e.DocumentReference != null && EF.Functions.Like(e.DocumentReference, pattern)));
        }

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);

        if (db.Database.IsNpgsql())
        {
            if (startDueUtc.HasValue)
                query = query.Where(e => e.DueDateUtc >= startDueUtc.Value);
            if (endDueUtc.HasValue)
                query = query.Where(e => e.DueDateUtc <= endDueUtc.Value);

            var total = await query.CountAsync(cancellationToken);
            var paged = await query
                .OrderByDescending(e => e.DueDateUtc)
                .Skip((safePage - 1) * safeSize)
                .Take(safeSize)
                .ToListAsync(cancellationToken);
            return (paged, total);
        }

        var all = await query.ToListAsync(cancellationToken);
        var filtered = all.AsEnumerable();
        if (startDueUtc.HasValue)
            filtered = filtered.Where(e => e.DueDateUtc >= startDueUtc.Value);
        if (endDueUtc.HasValue)
            filtered = filtered.Where(e => e.DueDateUtc <= endDueUtc.Value);
        var ordered = filtered.OrderByDescending(e => e.DueDateUtc).ToList();
        return (ordered.Skip((safePage - 1) * safeSize).Take(safeSize).ToList(), ordered.Count);
    }

    public async Task<IReadOnlyList<SaasFinancialEntry>> ListAllEntriesAsync(CancellationToken cancellationToken = default) =>
        await db.SaasFinancialEntries.AsNoTracking().ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SaasCashFlowLedgerEntry>> ListCashFlowAsync(
        DateTimeOffset? startUtc,
        DateTimeOffset? endUtc,
        CancellationToken cancellationToken = default)
    {
        var query = db.SaasCashFlowLedgerEntries.AsNoTracking().AsQueryable();
        if (db.Database.IsNpgsql())
        {
            if (startUtc.HasValue)
                query = query.Where(c => c.OccurredAtUtc >= startUtc.Value);
            if (endUtc.HasValue)
                query = query.Where(c => c.OccurredAtUtc < endUtc.Value);
            return await query.OrderByDescending(c => c.OccurredAtUtc).ToListAsync(cancellationToken);
        }

        var all = await query.ToListAsync(cancellationToken);
        return all
            .Where(c => (!startUtc.HasValue || c.OccurredAtUtc >= startUtc.Value) &&
                        (!endUtc.HasValue || c.OccurredAtUtc < endUtc.Value))
            .OrderByDescending(c => c.OccurredAtUtc)
            .ToList();
    }

    public async Task AddEntryAsync(SaasFinancialEntry entry, CancellationToken cancellationToken = default) =>
        await db.SaasFinancialEntries.AddAsync(entry, cancellationToken);

    public async Task AddCashFlowAsync(SaasCashFlowLedgerEntry ledgerEntry, CancellationToken cancellationToken = default) =>
        await db.SaasCashFlowLedgerEntries.AddAsync(ledgerEntry, cancellationToken);

    public async Task AddAuditLogAsync(SaasFinancialAuditLog log, CancellationToken cancellationToken = default) =>
        await db.SaasFinancialAuditLogs.AddAsync(log, cancellationToken);

    public async Task<(IReadOnlyList<SaasFinancialAuditLog> Items, int TotalCount)> ListAuditLogsPagedAsync(
        string? entityType,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = db.SaasFinancialAuditLogs.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(entityType))
            query = query.Where(l => l.EntityType == entityType.Trim());

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        if (db.Database.IsNpgsql())
        {
            var total = await query.CountAsync(cancellationToken);
            var paged = await query
                .OrderByDescending(l => l.OccurredAtUtc)
                .Skip((safePage - 1) * safeSize)
                .Take(safeSize)
                .ToListAsync(cancellationToken);
            return (paged, total);
        }

        var all = await query.ToListAsync(cancellationToken);
        var ordered = all.OrderByDescending(l => l.OccurredAtUtc).ToList();
        return (ordered.Skip((safePage - 1) * safeSize).Take(safeSize).ToList(), ordered.Count);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}
