using Microsoft.EntityFrameworkCore;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Domain;

namespace Pitako.Modules.WhatsAppSupport.Infrastructure.Persistence;

public sealed class EfWhatsAppChannelConfigRepository(WhatsAppDbContext db) : IWhatsAppChannelConfigRepository
{
    public Task<WhatsAppChannelConfig?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Channels.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

    public Task<WhatsAppChannelConfig?> FindByPhoneNumberIdAsync(string phoneNumberId, CancellationToken cancellationToken = default) =>
        db.Channels.FirstOrDefaultAsync(c => c.PhoneNumberId == phoneNumberId, cancellationToken);

    public async Task<IReadOnlyList<WhatsAppChannelConfig>> ListAllAsync(CancellationToken cancellationToken = default) =>
        await db.Channels.AsNoTracking().OrderBy(c => c.DisplayPhoneNumber).ToListAsync(cancellationToken);

    public async Task AddAsync(WhatsAppChannelConfig config, CancellationToken cancellationToken = default) =>
        await db.Channels.AddAsync(config, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfTraditionalMenuBotRuleRepository(WhatsAppDbContext db) : ITraditionalMenuBotRuleRepository
{
    public async Task<IReadOnlyList<TraditionalMenuBotRule>> ListOrderedForChannelAsync(
        Guid channelConfigId,
        CancellationToken cancellationToken = default) =>
        await db.BotRules
            .Where(r => r.IsActive && r.ChannelConfigId == channelConfigId)
            .OrderBy(r => r.DisplayOrder)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(TraditionalMenuBotRule rule, CancellationToken cancellationToken = default) =>
        await db.BotRules.AddAsync(rule, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfWhatsAppConversationRepository(WhatsAppDbContext db) : IWhatsAppConversationRepository
{
    private static string NormalizeDigits(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? string.Empty : new string(raw.Where(char.IsDigit).ToArray());

    private static bool PhonesMatch(string storedPhone, string targetDigits)
    {
        var s = NormalizeDigits(storedPhone);
        if (string.IsNullOrEmpty(s) || string.IsNullOrEmpty(targetDigits))
            return string.Equals(storedPhone, targetDigits, StringComparison.OrdinalIgnoreCase);
        if (s == targetDigits)
            return true;
        // Normaliza DDD+número com/sem código do país 55
        if (s.StartsWith("55", StringComparison.Ordinal) && s.Length >= 12 && s[2..] == targetDigits)
            return true;
        if (targetDigits.StartsWith("55", StringComparison.Ordinal) && targetDigits.Length >= 12 && targetDigits[2..] == s)
            return true;
        return false;
    }

    public Task<WhatsAppConversation?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Conversations
            .Include(c => c.Messages)
            .FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted, cancellationToken);

    public async Task<WhatsAppConversation?> FindByCustomerPhoneAsync(
        Guid channelConfigId,
        string customerPhone,
        CancellationToken cancellationToken = default)
    {
        var digits = NormalizeDigits(customerPhone);
        var exact = await db.Conversations
            .Include(c => c.Messages)
            .Where(c => c.ChannelConfigId == channelConfigId && !c.IsDeleted && c.CustomerPhone == digits)
            .ToListAsync(cancellationToken);

        if (exact.Count > 0)
        {
            return exact
                .OrderByDescending(c => !c.IsArchived && c.Status != WhatsAppConversationStatus.Resolved)
                .ThenByDescending(c => c.LastInteractionAtUtc)
                .First();
        }

        // Busca flexível com/sem prefixo 55 quando não houve match exato
        if (digits.Length >= 8)
        {
            var suffix = digits[^8..];
            var candidates = await db.Conversations
                .Include(c => c.Messages)
                .Where(c => c.ChannelConfigId == channelConfigId && !c.IsDeleted && c.CustomerPhone.EndsWith(suffix))
                .ToListAsync(cancellationToken);

            var matched = candidates
                .Where(c => PhonesMatch(c.CustomerPhone, digits))
                .OrderByDescending(c => !c.IsArchived && c.Status != WhatsAppConversationStatus.Resolved)
                .ThenByDescending(c => c.LastInteractionAtUtc)
                .FirstOrDefault();

            if (matched is not null)
                return matched;
        }

        return null;
    }

    public async Task<WhatsAppConversation?> FindMatchingForInboundAsync(
        Guid channelConfigId,
        string customerPhone,
        string? incomingText,
        CancellationToken cancellationToken = default)
    {
        var digits = NormalizeDigits(customerPhone);
        var suffix = digits.Length >= 8 ? digits[^8..] : digits;
        var candidates = await db.Conversations
            .Include(c => c.Messages)
            .Where(c => c.ChannelConfigId == channelConfigId && !c.IsDeleted &&
                        (c.CustomerPhone == digits || (suffix.Length >= 8 && c.CustomerPhone.EndsWith(suffix))))
            .ToListAsync(cancellationToken);

        var phoneMatches = candidates.Where(c => PhonesMatch(c.CustomerPhone, digits)).ToList();
        if (phoneMatches.Count == 0)
            return null;

        var desiredSubject = WhatsAppConversation.ExtractSubjectKey(incomingText);
        if (!string.IsNullOrWhiteSpace(desiredSubject))
        {
            var subjectMatch = phoneMatches
                .Where(c => string.Equals(c.SubjectKey, desiredSubject, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => !c.IsArchived && c.Status != WhatsAppConversationStatus.Resolved)
                .ThenByDescending(c => c.LastInteractionAtUtc)
                .FirstOrDefault();
            if (subjectMatch is not null)
                return subjectMatch;
        }

        return phoneMatches
            .OrderByDescending(c => !c.IsArchived && c.Status != WhatsAppConversationStatus.Resolved)
            .ThenByDescending(c => c.LastInteractionAtUtc)
            .First();
    }

    public async Task<IReadOnlyList<WhatsAppConversation>> ListByIdsAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0)
            return Array.Empty<WhatsAppConversation>();
        return await db.Conversations
            .Include(c => c.Messages)
            .Where(c => ids.Contains(c.Id) && !c.IsDeleted)
            .ToListAsync(cancellationToken);
    }

    public Task<bool> ExistsExternalMessageIdAsync(string externalMessageId, CancellationToken cancellationToken = default) =>
        db.Messages.AnyAsync(m => m.ExternalMessageId == externalMessageId, cancellationToken);

    public async Task<IReadOnlyList<WhatsAppConversation>> ListInboxAsync(CancellationToken cancellationToken = default)
    {
        if (db.Database.IsNpgsql())
        {
            return await db.Conversations
                .Include(c => c.Messages)
                .Where(c => !c.IsDeleted)
                .AsNoTracking()
                .OrderByDescending(c => c.LastInteractionAtUtc)
                .ToListAsync(cancellationToken);
        }

        var list = await db.Conversations
            .Include(c => c.Messages)
            .Where(c => !c.IsDeleted)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        return list.OrderByDescending(c => c.LastInteractionAtUtc).ToList();
    }

    public async Task<ConversationPageResult> QueryPaginatedAsync(ConversationPageQuery query, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 50);

        var baseQuery = db.Conversations.AsNoTracking().Where(c => !c.IsDeleted);

        // Contadores globais por aba (sem filtro da aba ativa, para manter badges sempre atualizados)
        var allOpenCount = await baseQuery.CountAsync(c => !c.IsArchived, cancellationToken);
        var waitingCount = await baseQuery.CountAsync(c => !c.IsArchived && c.Status == WhatsAppConversationStatus.WaitingHuman, cancellationToken);
        var inServiceCount = await baseQuery.CountAsync(c => !c.IsArchived && (c.Status == WhatsAppConversationStatus.AssignedHuman || c.Status == WhatsAppConversationStatus.OpenBot), cancellationToken);
        var archivedCount = await baseQuery.CountAsync(c => c.IsArchived, cancellationToken);
        var counts = new ConversationTabCounts(allOpenCount, waitingCount, inServiceCount, archivedCount);

        IQueryable<WhatsAppConversation> filtered = query.Tab switch
        {
            ConversationPageTab.Waiting => baseQuery.Where(c => !c.IsArchived && c.Status == WhatsAppConversationStatus.WaitingHuman),
            ConversationPageTab.InService => baseQuery.Where(c => !c.IsArchived && (c.Status == WhatsAppConversationStatus.AssignedHuman || c.Status == WhatsAppConversationStatus.OpenBot)),
            ConversationPageTab.Archived => baseQuery.Where(c => c.IsArchived),
            _ => baseQuery.Where(c => !c.IsArchived)
        };

        if (query.AgentUserId.HasValue && query.AgentUserId.Value != Guid.Empty)
        {
            var agentId = query.AgentUserId.Value;
            filtered = filtered.Where(c => c.AssignedAgentUserId == agentId || c.ResolvedByUserId == agentId);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToLower();
            var termDigits = NormalizeDigits(term);
            filtered = filtered.Where(c =>
                c.CustomerName.ToLower().Contains(term) ||
                c.CustomerPhone.ToLower().Contains(term) ||
                (termDigits.Length >= 3 && c.CustomerPhone.Contains(termDigits)) ||
                c.LastMessagePreview.ToLower().Contains(term) ||
                c.Messages.Any(m => m.ContentText.ToLower().Contains(term)));
        }

        // DateTimeOffset range filter: traduz em SQL no Postgres; em SQLite (dev) filtramos junto com a projeção leve de IDs+datas
        if (db.Database.IsNpgsql())
        {
            if (query.DateFromUtc.HasValue)
            {
                var from = query.DateFromUtc.Value;
                filtered = query.Tab == ConversationPageTab.Archived
                    ? filtered.Where(c => (c.ResolvedAtUtc ?? c.LastInteractionAtUtc) >= from)
                    : filtered.Where(c => c.LastInteractionAtUtc >= from);
            }
            if (query.DateToUtc.HasValue)
            {
                var to = query.DateToUtc.Value;
                filtered = query.Tab == ConversationPageTab.Archived
                    ? filtered.Where(c => (c.ResolvedAtUtc ?? c.LastInteractionAtUtc) <= to)
                    : filtered.Where(c => c.LastInteractionAtUtc <= to);
            }

            var totalCount = await filtered.CountAsync(cancellationToken);
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
            if (page > totalPages) page = totalPages;

            var items = await filtered
                .Include(c => c.Messages)
                .OrderByDescending(c => c.LastInteractionAtUtc)
                .ThenByDescending(c => c.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(cancellationToken);

            return new ConversationPageResult(items, totalCount, page, pageSize, totalPages, counts);
        }

        // Caminho SQLite (EF Core SQLite não traduz ORDER BY DateTimeOffset em SQL): projeta só Id + timestamps antes de paginar as mensagens
        var lightRows = await filtered
            .Select(c => new { c.Id, c.LastInteractionAtUtc, c.ResolvedAtUtc })
            .ToListAsync(cancellationToken);

        var filteredLight = lightRows.AsEnumerable();
        if (query.DateFromUtc.HasValue)
        {
            var from = query.DateFromUtc.Value;
            filteredLight = filteredLight.Where(x => (query.Tab == ConversationPageTab.Archived ? (x.ResolvedAtUtc ?? x.LastInteractionAtUtc) : x.LastInteractionAtUtc) >= from);
        }
        if (query.DateToUtc.HasValue)
        {
            var to = query.DateToUtc.Value;
            filteredLight = filteredLight.Where(x => (query.Tab == ConversationPageTab.Archived ? (x.ResolvedAtUtc ?? x.LastInteractionAtUtc) : x.LastInteractionAtUtc) <= to);
        }

        var orderedIds = filteredLight
            .OrderByDescending(x => x.LastInteractionAtUtc)
            .ThenByDescending(x => x.Id)
            .Select(x => x.Id)
            .ToList();

        var sqliteTotalCount = orderedIds.Count;
        var sqliteTotalPages = Math.Max(1, (int)Math.Ceiling(sqliteTotalCount / (double)pageSize));
        if (page > sqliteTotalPages) page = sqliteTotalPages;

        var pageIds = orderedIds.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        if (pageIds.Count == 0)
            return new ConversationPageResult(Array.Empty<WhatsAppConversation>(), sqliteTotalCount, page, pageSize, sqliteTotalPages, counts);

        var loaded = await db.Conversations
            .Include(c => c.Messages)
            .Where(c => pageIds.Contains(c.Id))
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var orderedItems = pageIds
            .Select(id => loaded.FirstOrDefault(c => c.Id == id))
            .Where(c => c is not null)
            .Cast<WhatsAppConversation>()
            .ToList();

        return new ConversationPageResult(orderedItems, sqliteTotalCount, page, pageSize, sqliteTotalPages, counts);
    }

    public async Task AddAsync(WhatsAppConversation conversation, CancellationToken cancellationToken = default) =>
        await db.Conversations.AddAsync(conversation, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}
