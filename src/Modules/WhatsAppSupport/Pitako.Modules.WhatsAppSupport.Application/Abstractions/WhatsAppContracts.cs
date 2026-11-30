using Pitako.Modules.WhatsAppSupport.Domain;
using Pitako.SharedKernel.Results;

namespace Pitako.Modules.WhatsAppSupport.Application.Abstractions;

public interface IWhatsAppChannelConfigRepository
{
    Task<WhatsAppChannelConfig?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<WhatsAppChannelConfig?> FindByPhoneNumberIdAsync(string phoneNumberId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WhatsAppChannelConfig>> ListAllAsync(CancellationToken cancellationToken = default);
    Task AddAsync(WhatsAppChannelConfig config, CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface ITraditionalMenuBotRuleRepository
{
    Task<IReadOnlyList<TraditionalMenuBotRule>> ListOrderedForChannelAsync(Guid channelConfigId, CancellationToken cancellationToken = default);
    Task AddAsync(TraditionalMenuBotRule rule, CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public enum ConversationPageTab
{
    AllOpen = 1,
    Waiting = 2,
    InService = 3,
    Archived = 4
}

public sealed record ConversationPageQuery(
    ConversationPageTab Tab = ConversationPageTab.AllOpen,
    string? Search = null,
    Guid? AgentUserId = null,
    DateTimeOffset? DateFromUtc = null,
    DateTimeOffset? DateToUtc = null,
    int Page = 1,
    int PageSize = 5);

public sealed record ConversationTabCounts(
    int AllOpen,
    int Waiting,
    int InService,
    int Archived);

public sealed record ConversationPageResult(
    IReadOnlyList<WhatsAppConversation> Items,
    int TotalCount,
    int Page,
    int PageSize,
    int TotalPages,
    ConversationTabCounts Counts);

public sealed record ConversationCleanupSummary(
    int DeletedCount,
    int SkippedOpenCount,
    int SkippedRetentionCount,
    IReadOnlyList<Guid> DeletedIds);

public interface IWhatsAppConversationRepository
{
    Task<WhatsAppConversation?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<WhatsAppConversation?> FindByCustomerPhoneAsync(Guid channelConfigId, string customerPhone, CancellationToken cancellationToken = default);
    Task<WhatsAppConversation?> FindMatchingForInboundAsync(Guid channelConfigId, string customerPhone, string? incomingText, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WhatsAppConversation>> ListByIdsAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default);
    Task<bool> ExistsExternalMessageIdAsync(string externalMessageId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WhatsAppConversation>> ListInboxAsync(CancellationToken cancellationToken = default);
    Task<ConversationPageResult> QueryPaginatedAsync(ConversationPageQuery query, CancellationToken cancellationToken = default);
    Task AddAsync(WhatsAppConversation conversation, CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface IWhatsAppSecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string ciphertext);
    string HashVerifyToken(string rawToken);
}

/// <summary>
/// Gateway oficial da Meta WhatsApp Business Cloud API (assinatura X-Hub-Signature-256 e envio de mensagens).
/// </summary>
public interface IWhatsAppCloudGateway
{
    bool VerifyPayloadSignature(string rawBody, string? xHubSignature256, string decryptedAppSecret);
    Task<Result<string>> SendTextMessageAsync(WhatsAppChannelConfig channel, string toPhone, string text, CancellationToken cancellationToken = default);
}

/// <summary>
/// Provedor estritamente isolado por tenant com dados verificados de cardápio, preços, cupons e pedidos do cliente.
/// </summary>
public interface ITenantKnowledgeProvider
{
    Task<GroundedTenantKnowledgeSnapshot?> GetSnapshotForCustomerAsync(Guid tenantId, string customerPhone, CancellationToken cancellationToken = default);
}

/// <summary>
/// Gateway para modelo de IA generativa respondendo exclusivamente a partir do snapshot verificado do tenant.
/// </summary>
public interface IAiAssistantGateway
{
    Task<Result<string>> GenerateGroundedReplyAsync(
        GroundedTenantKnowledgeSnapshot snapshot,
        string customerMessage,
        CancellationToken cancellationToken = default);
}

public sealed record InboxRealtimeNotification(
    Guid TenantId,
    Guid ConversationId,
    string CustomerPhone,
    WhatsAppConversationStatus Status,
    string LastPreview,
    DateTimeOffset OccurredAtUtc);

public interface IInboxRealtimeNotifier
{
    Task NotifyAsync(InboxRealtimeNotification notification, CancellationToken cancellationToken = default);
}
