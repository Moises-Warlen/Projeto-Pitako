using Pitako.SharedKernel.Abstractions;
using Pitako.SharedKernel.Results;

namespace Pitako.Modules.MasterPanel.Domain;

public enum SupportTicketStatus
{
    Open = 1,
    InProgress = 2,
    WaitingCustomer = 3,
    Resolved = 4,
    Closed = 5
}

public enum SupportTicketPriority
{
    Low = 1,
    Normal = 2,
    High = 3,
    Critical = 4
}

/// <summary>
/// Chamado de suporte gerenciado pelo Painel Master (Seção 8).
/// </summary>
public sealed class SupportTicket : AggregateRoot<Guid>, IAuditableEntity
{
    private SupportTicket()
    {
        Subject = string.Empty;
        Description = string.Empty;
    }

    private SupportTicket(
        Guid id,
        Guid customerAccountId,
        Guid? tenantId,
        string subject,
        string description,
        SupportTicketPriority priority) : base(id)
    {
        CustomerAccountId = customerAccountId;
        TenantId = tenantId;
        Subject = subject;
        Description = description;
        Priority = priority;
        Status = SupportTicketStatus.Open;
    }

    public Guid CustomerAccountId { get; private set; }
    public Guid? TenantId { get; private set; }
    public string Subject { get; private set; }
    public string Description { get; private set; }
    public SupportTicketPriority Priority { get; private set; }
    public SupportTicketStatus Status { get; private set; }
    public Guid? AssignedToSaasUserId { get; private set; }
    public string? ResolutionNotes { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }
    public DateTimeOffset? ResolvedAtUtc { get; private set; }

    public static Result<SupportTicket> Open(
        Guid customerAccountId,
        Guid? tenantId,
        string subject,
        string description,
        SupportTicketPriority priority = SupportTicketPriority.Normal)
    {
        if (customerAccountId == Guid.Empty)
            return Result.Failure<SupportTicket>(Error.Validation("Support.CustomerRequired", "Cliente SaaS é obrigatório."));

        if (string.IsNullOrWhiteSpace(subject))
            return Result.Failure<SupportTicket>(Error.Validation("Support.SubjectRequired", "Assunto é obrigatório."));

        if (string.IsNullOrWhiteSpace(description))
            return Result.Failure<SupportTicket>(Error.Validation("Support.DescriptionRequired", "Descrição é obrigatória."));

        return Result.Success(new SupportTicket(
            Guid.NewGuid(),
            customerAccountId,
            tenantId,
            subject.Trim(),
            description.Trim(),
            priority));
    }

    public void AssignTo(Guid saasUserId)
    {
        AssignedToSaasUserId = saasUserId;
        if (Status == SupportTicketStatus.Open)
            Status = SupportTicketStatus.InProgress;
    }

    public void Resolve(string notes, DateTimeOffset utcNow)
    {
        Status = SupportTicketStatus.Resolved;
        ResolutionNotes = notes?.Trim();
        ResolvedAtUtc = utcNow;
    }

    public void SetCreatedAudit(DateTimeOffset timestampUtc)
    {
        if (CreatedAtUtc == default)
            CreatedAtUtc = timestampUtc;
    }

    public void SetUpdatedAudit(DateTimeOffset timestampUtc) => UpdatedAtUtc = timestampUtc;
}

/// <summary>
/// Configuração global da plataforma PITAKO administrada exclusivamente pelo Painel Master.
/// </summary>
public sealed class GlobalPlatformSetting : Entity<Guid>, IAuditableEntity
{
    private GlobalPlatformSetting()
    {
        Key = string.Empty;
        Value = string.Empty;
    }

    public GlobalPlatformSetting(Guid id, string key, string value, string? description = null, bool isSecret = false)
        : base(id)
    {
        Key = key.Trim().ToLowerInvariant();
        Value = value;
        Description = description?.Trim();
        IsSecret = isSecret;
    }

    public string Key { get; private set; }
    public string Value { get; private set; }
    public string? Description { get; private set; }
    public bool IsSecret { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public void UpdateValue(string newValue, string? description = null)
    {
        Value = newValue;
        if (description is not null)
            Description = description.Trim();
    }

    public void SetCreatedAudit(DateTimeOffset timestampUtc)
    {
        if (CreatedAtUtc == default)
            CreatedAtUtc = timestampUtc;
    }

    public void SetUpdatedAudit(DateTimeOffset timestampUtc) => UpdatedAtUtc = timestampUtc;
}

/// <summary>
/// Registro estruturado e auditável de notificações de cobrança e e-mails transacionais da plataforma PITAKO,
/// substituindo o armazenamento em JSON dentro de global_settings.
/// </summary>
public sealed class BillingNotificationRecord : Entity<Guid>, IAuditableEntity
{
    private BillingNotificationRecord()
    {
        NoticeKind = string.Empty;
        Channel = string.Empty;
        Recipient = string.Empty;
        Subject = string.Empty;
        BodyText = string.Empty;
        DeliveryStatus = string.Empty;
    }

    private BillingNotificationRecord(
        Guid id,
        Guid? subscriptionId,
        Guid? invoiceId,
        Guid? customerAccountId,
        string noticeKind,
        string? noticeDateKey,
        string? legacySettingKey,
        string channel,
        string recipient,
        string subject,
        string bodyText,
        string deliveryStatus,
        string? errorDetail,
        int attempts,
        bool isLegacyMigrated,
        DateTimeOffset sentAtUtc) : base(id)
    {
        SubscriptionId = subscriptionId;
        InvoiceId = invoiceId;
        CustomerAccountId = customerAccountId;
        NoticeKind = noticeKind;
        NoticeDateKey = noticeDateKey;
        LegacySettingKey = legacySettingKey;
        Channel = channel;
        Recipient = recipient;
        Subject = subject;
        BodyText = bodyText;
        DeliveryStatus = deliveryStatus;
        ErrorDetail = errorDetail;
        Attempts = Math.Max(1, attempts);
        IsLegacyMigrated = isLegacyMigrated;
        IsRead = false;
        SentAtUtc = sentAtUtc;
    }

    public Guid? SubscriptionId { get; private set; }
    public Guid? InvoiceId { get; private set; }
    public Guid? CustomerAccountId { get; private set; }
    public string NoticeKind { get; private set; }
    public string? NoticeDateKey { get; private set; }
    public string? LegacySettingKey { get; private set; }
    public string Channel { get; private set; }
    public string Recipient { get; private set; }
    public string Subject { get; private set; }
    public string BodyText { get; private set; }
    public string DeliveryStatus { get; private set; }
    public string? ErrorDetail { get; private set; }
    public int Attempts { get; private set; }
    public bool IsLegacyMigrated { get; private set; }
    public bool IsRead { get; private set; }
    public DateTimeOffset SentAtUtc { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public static BillingNotificationRecord CreateTransactionalEmail(
        Guid id,
        string toEmail,
        string subject,
        string bodyText,
        string noticeKind,
        string deliveryStatus,
        string? errorDetail,
        DateTimeOffset sentAtUtc,
        Guid? subscriptionId = null,
        Guid? customerAccountId = null,
        string? noticeDateKey = null,
        string? legacySettingKey = null,
        bool isLegacyMigrated = false) =>
        new(
            id == Guid.Empty ? Guid.NewGuid() : id,
            subscriptionId,
            invoiceId: null,
            customerAccountId,
            string.IsNullOrWhiteSpace(noticeKind) ? "Transactional" : noticeKind.Trim(),
            string.IsNullOrWhiteSpace(noticeDateKey) ? null : noticeDateKey.Trim(),
            string.IsNullOrWhiteSpace(legacySettingKey) ? null : legacySettingKey.Trim().ToLowerInvariant(),
            "Email",
            (toEmail ?? string.Empty).Trim(),
            (subject ?? string.Empty).Trim(),
            bodyText ?? string.Empty,
            string.IsNullOrWhiteSpace(deliveryStatus) ? "DeliveredToOutbox" : deliveryStatus.Trim(),
            string.IsNullOrWhiteSpace(errorDetail) ? null : errorDetail.Trim(),
            attempts: 1,
            isLegacyMigrated: isLegacyMigrated,
            sentAtUtc: sentAtUtc);

    public static BillingNotificationRecord CreateLegacyMarker(
        Guid? subscriptionId,
        string noticeKind,
        string? noticeDateKey,
        string legacySettingKey,
        string? description,
        DateTimeOffset recordedAtUtc) =>
        new(
            Guid.NewGuid(),
            subscriptionId,
            invoiceId: null,
            customerAccountId: null,
            noticeKind.Trim(),
            string.IsNullOrWhiteSpace(noticeDateKey) ? null : noticeDateKey.Trim(),
            legacySettingKey.Trim().ToLowerInvariant(),
            "Email",
            string.Empty,
            string.IsNullOrWhiteSpace(description) ? "Aviso legado migrado" : description.Trim(),
            string.Empty,
            "RecordedLegacy",
            errorDetail: null,
            attempts: 1,
            isLegacyMigrated: true,
            sentAtUtc: recordedAtUtc);

    public static BillingNotificationRecord CreateInAppNotice(
        Guid? subscriptionId,
        Guid? invoiceId,
        Guid? customerAccountId,
        string noticeKind,
        string noticeDateKey,
        string subject,
        string bodyText,
        DateTimeOffset sentAtUtc) =>
        new(
            Guid.NewGuid(),
            subscriptionId,
            invoiceId,
            customerAccountId,
            string.IsNullOrWhiteSpace(noticeKind) ? "BillingNotice" : noticeKind.Trim(),
            string.IsNullOrWhiteSpace(noticeDateKey) ? null : noticeDateKey.Trim(),
            legacySettingKey: null,
            "InApp",
            "MasterPanel",
            (subject ?? string.Empty).Trim(),
            bodyText ?? string.Empty,
            "Unread",
            errorDetail: null,
            attempts: 1,
            isLegacyMigrated: false,
            sentAtUtc: sentAtUtc);

    public void UpdateDeliveryResult(string deliveryStatus, string? errorDetail, DateTimeOffset utcNow)
    {
        DeliveryStatus = string.IsNullOrWhiteSpace(deliveryStatus) ? DeliveryStatus : deliveryStatus.Trim();
        ErrorDetail = string.IsNullOrWhiteSpace(errorDetail) ? null : errorDetail.Trim();
        Attempts++;
        SentAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
    }

    public void MarkRead() => IsRead = true;

    public void SetCreatedAudit(DateTimeOffset timestampUtc)
    {
        if (CreatedAtUtc == default)
            CreatedAtUtc = timestampUtc;
    }

    public void SetUpdatedAudit(DateTimeOffset timestampUtc) => UpdatedAtUtc = timestampUtc;
}

public enum BillingWebhookProcessingStatus
{
    Processed = 1,
    DuplicateIgnored = 2,
    RejectedSignature = 3,
    Failed = 4
}

/// <summary>
/// Registro idempotente de eventos recebidos de gateways de pagamento SaaS (anti-replay e auditoria).
/// </summary>
public sealed class BillingWebhookEvent : Entity<Guid>
{
    private BillingWebhookEvent()
    {
        Provider = string.Empty;
        ExternalEventId = string.Empty;
        PayloadHash = string.Empty;
        EventType = string.Empty;
    }

    public BillingWebhookEvent(
        Guid id,
        string provider,
        string externalEventId,
        string payloadHash,
        bool signatureValid,
        string eventType,
        BillingWebhookProcessingStatus status,
        Guid? subscriptionId,
        Guid? invoiceId,
        string? errorMessage,
        DateTimeOffset receivedAtUtc,
        DateTimeOffset? processedAtUtc) : base(id)
    {
        Provider = provider.Trim().ToLowerInvariant();
        ExternalEventId = externalEventId.Trim();
        PayloadHash = payloadHash.Trim();
        SignatureValid = signatureValid;
        EventType = eventType.Trim();
        Status = status;
        SubscriptionId = subscriptionId;
        InvoiceId = invoiceId;
        ErrorMessage = string.IsNullOrWhiteSpace(errorMessage) ? null : errorMessage.Trim();
        ReceivedAtUtc = receivedAtUtc;
        ProcessedAtUtc = processedAtUtc;
    }

    public string Provider { get; private set; }
    public string ExternalEventId { get; private set; }
    public string PayloadHash { get; private set; }
    public bool SignatureValid { get; private set; }
    public string EventType { get; private set; }
    public BillingWebhookProcessingStatus Status { get; private set; }
    public Guid? SubscriptionId { get; private set; }
    public Guid? InvoiceId { get; private set; }
    public string? ErrorMessage { get; private set; }
    public DateTimeOffset ReceivedAtUtc { get; private set; }
    public DateTimeOffset? ProcessedAtUtc { get; private set; }
}
