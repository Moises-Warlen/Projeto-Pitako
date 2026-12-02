using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Security.Domain;
using Pitako.SharedKernel.Results;

namespace Pitako.Modules.MasterPanel.Application.Abstractions;

public interface ICommercialPlanRepository
{
    Task<CommercialPlan?> FindByIdAsync(Guid planId, CancellationToken cancellationToken = default);
    Task<CommercialPlan?> FindByCodeAsync(string code, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CommercialPlan>> ListAllAsync(bool onlyActive = false, CancellationToken cancellationToken = default);
    Task AddAsync(CommercialPlan plan, CancellationToken cancellationToken = default);
    void Remove(CommercialPlan plan);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface IMasterCustomerRepository
{
    Task<MasterCustomerAccount?> FindByIdAsync(Guid customerId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MasterCustomerAccount>> ListAllAsync(CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<MasterCustomerAccount> Items, int TotalCount)> SearchPagedAsync(
        string? search,
        CustomerAccountStatus? status,
        IReadOnlyCollection<Guid>? customerIdsFilter,
        bool applyCustomerIdsFilter,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);
    Task AddAsync(MasterCustomerAccount customer, CancellationToken cancellationToken = default);
    void Remove(MasterCustomerAccount customer);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface ISubscriptionRepository
{
    Task<Subscription?> FindByIdAsync(Guid subscriptionId, CancellationToken cancellationToken = default);
    Task<Subscription?> FindLatestByCustomerIdAsync(Guid customerAccountId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Subscription>> ListAllAsync(CancellationToken cancellationToken = default);
    Task AddAsync(Subscription subscription, CancellationToken cancellationToken = default);
    void Remove(Subscription subscription);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface ISupportTicketRepository
{
    Task<SupportTicket?> FindByIdAsync(Guid ticketId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SupportTicket>> ListOpenAsync(CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<SupportTicket> Items, int TotalCount)> ListPagedAsync(
        SupportTicketStatus? status,
        SupportTicketPriority? priority,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);
    Task AddAsync(SupportTicket ticket, CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface IGlobalSettingRepository
{
    Task<GlobalPlatformSetting?> FindByKeyAsync(string key, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GlobalPlatformSetting>> ListByPrefixAsync(string keyPrefix, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GlobalPlatformSetting>> ListAllAsync(CancellationToken cancellationToken = default);
    Task AddAsync(GlobalPlatformSetting setting, CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface IBillingNotificationRepository
{
    Task<BillingNotificationRecord?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<BillingNotificationRecord?> FindByLegacyKeyAsync(string legacySettingKey, CancellationToken cancellationToken = default);
    Task<bool> ExistsNoticeAsync(Guid subscriptionId, string noticeKind, string noticeDateKey, string channel = "Email", CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BillingNotificationRecord>> ListOutboxEmailsAsync(int limit = 100, CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<BillingNotificationRecord> Items, int TotalCount)> ListPagedAsync(
        string? channel,
        bool? unreadOnly,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);
    Task AddAsync(BillingNotificationRecord record, CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface IBillingWebhookEventRepository
{
    Task<bool> ExistsAsync(string provider, string externalEventId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BillingWebhookEvent>> ListRecentAsync(int limit = 50, CancellationToken cancellationToken = default);
    Task AddAsync(BillingWebhookEvent webhookEvent, CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface ISaasFinanceRepository
{
    Task<SaasFinancialEntry?> FindEntryByIdAsync(Guid entryId, CancellationToken cancellationToken = default);
    Task<SaasFinancialEntry?> FindEntryBySourceInvoiceIdAsync(Guid invoiceId, CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<SaasFinancialEntry> Items, int TotalCount)> SearchEntriesAsync(
        SaasFinancialKind? kind,
        SaasEntryStatus? status,
        SaasFinancialCategory? category,
        string? search,
        DateTimeOffset? startDueUtc,
        DateTimeOffset? endDueUtc,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SaasFinancialEntry>> ListAllEntriesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SaasCashFlowLedgerEntry>> ListCashFlowAsync(
        DateTimeOffset? startUtc,
        DateTimeOffset? endUtc,
        CancellationToken cancellationToken = default);
    Task AddEntryAsync(SaasFinancialEntry entry, CancellationToken cancellationToken = default);
    Task AddCashFlowAsync(SaasCashFlowLedgerEntry ledgerEntry, CancellationToken cancellationToken = default);
    Task AddAuditLogAsync(SaasFinancialAuditLog log, CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<SaasFinancialAuditLog> Items, int TotalCount)> ListAuditLogsPagedAsync(
        string? entityType,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public sealed record SaasGatewaySettingsSnapshot(
    string Provider,
    bool Enabled,
    string ApiKey,
    string WebhookSecret,
    bool SandboxMode,
    string? PixKeyFallback);

public sealed record SaasChargeRequest(
    Guid InvoiceId,
    Guid SubscriptionId,
    Guid CustomerAccountId,
    string CustomerName,
    string CustomerDocument,
    string CustomerEmail,
    decimal Amount,
    string Currency,
    DateTimeOffset DueDateUtc,
    string Description,
    string? BillingPaymentMode = "PixOrBoleto",
    string? GatewayCustomerId = null,
    string? RecurringCardTokenId = null);

public sealed record SaasChargeResult(
    string Provider,
    string ExternalChargeId,
    string? PaymentUrl,
    string? PixCopyPaste,
    string? BoletoDigitableLine,
    bool ChargedImmediately = false,
    string? PaymentMethod = null,
    string? FailureMessage = null);

public sealed record SaasWebhookVerificationResult(
    bool SignatureValid,
    string ExternalEventId,
    string EventType,
    bool IsPaymentConfirmed,
    Guid? InvoiceId,
    string? ExternalChargeId,
    string? PaymentMethod,
    string? FailureReason,
    bool IsPaymentFailed = false);

public interface ISaasBillingGateway
{
    Task<SaasGatewaySettingsSnapshot> GetSettingsAsync(CancellationToken cancellationToken = default);

    Task<Result<SaasChargeResult>> CreateChargeAsync(
        SaasChargeRequest request,
        SaasGatewaySettingsSnapshot settings,
        CancellationToken cancellationToken = default);

    SaasWebhookVerificationResult VerifyAndParseWebhook(
        string provider,
        string rawBody,
        IReadOnlyDictionary<string, string> headers,
        SaasGatewaySettingsSnapshot settings);
}

/// <summary>
/// Guarda centralizada garantindo que apenas usuários SaaS autorizados operem o Painel Master (Seção 10).
/// </summary>
public static class MasterActorGuard
{
    public static Result EnsureMasterPermission(User actor, PermissionAction requiredAction, string moduleCode = SystemModules.MasterPanel)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (actor.Scope != UserScope.Saas)
            return Result.Failure(Error.Forbidden("MasterPanel.EstablishmentForbidden", "Usuários de estabelecimentos não podem acessar o Painel Master."));

        if (!actor.HasPermission(moduleCode, requiredAction))
            return Result.Failure(Error.Forbidden("MasterPanel.InsufficientPermission", "Permissão insuficiente no Painel Master para esta operação."));

        return Result.Success();
    }
}
