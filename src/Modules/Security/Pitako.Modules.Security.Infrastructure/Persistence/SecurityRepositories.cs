using Microsoft.EntityFrameworkCore;
using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Domain;

namespace Pitako.Modules.Security.Infrastructure.Persistence;

public sealed class EfUserRepository : IUserRepository
{
    private readonly SecurityDbContext _dbContext;

    public EfUserRepository(SecurityDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    private IQueryable<User> AggregateQuery() =>
        _dbContext.Users
            .Include(u => u.ModulePermissions)
            .Include(u => u.Sessions)
            .Include(u => u.PasswordResetTokens)
            .AsSplitQuery();

    public Task<User?> FindByEmailAsync(UserScope scope, Guid? tenantId, string normalizedEmail, CancellationToken cancellationToken = default) =>
        AggregateQuery().FirstOrDefaultAsync(
            u => u.Scope == scope && u.TenantId == tenantId && u.NormalizedEmail == normalizedEmail,
            cancellationToken);

    public Task<User?> FindByIdAsync(Guid userId, CancellationToken cancellationToken = default) =>
        AggregateQuery().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

    public Task<User?> FindByPasswordResetTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        AggregateQuery().FirstOrDefaultAsync(
            u => u.PasswordResetTokens.Any(t => t.TokenHash == tokenHash),
            cancellationToken);

    public Task<User?> FindBySessionIdAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        AggregateQuery().FirstOrDefaultAsync(
            u => u.Sessions.Any(s => s.Id == sessionId),
            cancellationToken);

    public Task<User?> FindByRefreshTokenHashAsync(string refreshTokenHash, CancellationToken cancellationToken = default) =>
        AggregateQuery().FirstOrDefaultAsync(
            u => u.Sessions.Any(s => s.RefreshTokenHash == refreshTokenHash),
            cancellationToken);

    public async Task<IReadOnlyList<User>> ListByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await AggregateQuery()
            .Where(u => u.Scope == UserScope.Establishment && u.TenantId == tenantId)
            .OrderBy(u => u.FullName)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<User>> ListSaasUsersAsync(CancellationToken cancellationToken = default) =>
        await AggregateQuery()
            .Where(u => u.Scope == UserScope.Saas)
            .OrderBy(u => u.FullName)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(User user, CancellationToken cancellationToken = default) =>
        await _dbContext.Users.AddAsync(user, cancellationToken);

    public void Remove(User user) =>
        _dbContext.Users.Remove(user);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        _dbContext.SaveChangesAsync(cancellationToken);
}

public sealed class EfSecurityAuditRepository : ISecurityAuditRepository
{
    private readonly SecurityDbContext _dbContext;
    private readonly ISecurityAuditNotificationSink? _notificationSink;

    public EfSecurityAuditRepository(SecurityDbContext dbContext, ISecurityAuditNotificationSink? notificationSink = null)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _notificationSink = notificationSink;
    }

    public async Task AddAsync(SecurityAuditLog auditLog, CancellationToken cancellationToken = default)
    {
        await _dbContext.SecurityAuditLogs.AddAsync(auditLog, cancellationToken);
        _notificationSink?.NotifyAuditRecorded(auditLog);
    }

    public async Task<IReadOnlyList<SecurityAuditLog>> ListByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var query = _dbContext.SecurityAuditLogs
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        return await ExecuteOrderedAuditQueryAsync(query, cancellationToken);
    }

    public async Task<IReadOnlyList<SecurityAuditLog>> ListSaasAsync(CancellationToken cancellationToken = default)
    {
        var query = _dbContext.SecurityAuditLogs
            .AsNoTracking()
            .Where(x => x.Scope == UserScope.Saas);

        return await ExecuteOrderedAuditQueryAsync(query, cancellationToken);
    }

    public async Task<(IReadOnlyList<SecurityAuditLog> Items, int TotalCount)> SearchAsync(
        UserScope? scope = null,
        Guid? tenantId = null,
        SecurityEventType? eventType = null,
        string? search = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var query = _dbContext.SecurityAuditLogs.AsNoTracking().AsQueryable();

        if (scope.HasValue)
            query = query.Where(x => x.Scope == scope.Value);

        if (tenantId.HasValue && tenantId.Value != Guid.Empty)
            query = query.Where(x => x.TenantId == tenantId.Value);

        if (eventType.HasValue)
            query = query.Where(x => x.EventType == eventType.Value);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(x =>
                (x.Email != null && x.Email.ToLower().Contains(term)) ||
                x.ActionDescription.ToLower().Contains(term) ||
                (x.IpAddress != null && x.IpAddress.ToLower().Contains(term)));
        }

        var safePageSize = Math.Clamp(pageSize, 1, 100);
        var safePage = Math.Max(1, page);
        var total = await query.CountAsync(cancellationToken);

        IReadOnlyList<SecurityAuditLog> items;
        if (_dbContext.Database.IsNpgsql())
        {
            items = await query
                .OrderByDescending(x => x.OccurredAtUtc)
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .ToListAsync(cancellationToken);
        }
        else
        {
            var allMatched = await query.ToListAsync(cancellationToken);
            items = allMatched
                .OrderByDescending(x => x.OccurredAtUtc)
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .ToList();
        }

        return (items, total);
    }

    private async Task<IReadOnlyList<SecurityAuditLog>> ExecuteOrderedAuditQueryAsync(
        IQueryable<SecurityAuditLog> query,
        CancellationToken cancellationToken)
    {
        if (_dbContext.Database.IsNpgsql())
            return await query.OrderByDescending(x => x.OccurredAtUtc).ToListAsync(cancellationToken);

        var items = await query.ToListAsync(cancellationToken);
        return items.OrderByDescending(x => x.OccurredAtUtc).ToList();
    }
}
