using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pitako.Api.Realtime;
using Pitako.Api.Security;
using Pitako.Api.Services;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Application.Services;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Orders.Infrastructure.Persistence;
using Pitako.Modules.Reports.Application.Export;
using Pitako.Modules.Reports.Domain;
using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Application.Services;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Security.Infrastructure.Persistence;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Domain;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;

namespace Pitako.Api.Endpoints;

internal static class PitakoMasterEvolutionEndpoints
{
    internal sealed record IssueManualInvoiceReq(string ReferencePeriod, DateTimeOffset? DueDateUtc);
    internal sealed record MarkInvoicePaidReq(string? PaymentMethod, string? GatewayReference);
    internal sealed record OpenTicketReq(Guid CustomerAccountId, Guid? TenantId, string Subject, string Description, SupportTicketPriority Priority);
    internal sealed record ResolveTicketReq(string ResolutionNotes);
    internal sealed record SaveGatewaySettingsReq(string Provider, bool Enabled, string? ApiKey, string? WebhookSecret, bool SandboxMode, string? PixKeyFallback);
    internal sealed record ConfigureRecurringPaymentReq(string PaymentMode, string? GatewayCustomerId, string? CardTokenId, string? CardLast4, string? CardBrand);
    internal sealed record CreateSaasFinancialEntryReq(
        SaasFinancialKind Kind,
        SaasFinancialCategory Category,
        string Description,
        string CounterpartyName,
        decimal Amount,
        string? Currency,
        DateTimeOffset DueDateUtc,
        string? DocumentReference,
        Guid? CustomerAccountId,
        string? Notes,
        bool SettleImmediately,
        string? PaymentMethod);
    internal sealed record SettleSaasFinancialEntryReq(string PaymentMethod, DateTimeOffset? SettledAtUtc);
    internal sealed record CancelSaasFinancialEntryReq(string Reason);
    internal sealed record ExportMasterReportReq(
        string DatasetType,
        ReportExportFormat Format,
        DateTimeOffset? StartUtc,
        DateTimeOffset? EndUtc,
        string? PeriodPreset = null);

    internal static void MapMasterAndWebhookEvolutionEndpoints(RouteGroupBuilder v1)
    {
        var master = v1.MapGroup("/master");

        // =========================================================================
        // ETAPA 3 — FATURAS, NOTIFICAÇÕES & CHAMADOS
        // =========================================================================

        master.MapGet("/invoices", async (
            ApiSecurityGuard guard,
            ISubscriptionRepository subRepo,
            IMasterCustomerRepository custRepo,
            ICommercialPlanRepository planRepo,
            HttpContext http,
            CancellationToken ct,
            int page = 1,
            int pageSize = 20,
            InvoiceStatus? status = null,
            Guid? customerId = null,
            string? search = null) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;

            var subs = await subRepo.ListAllAsync(ct);
            var customers = (await custRepo.ListAllAsync(ct)).ToDictionary(c => c.Id);
            var plans = (await planRepo.ListAllAsync(false, ct)).ToDictionary(p => p.Id);

            var flat = new List<(Subscription Sub, SubscriptionInvoice Inv, MasterCustomerAccount? Cust, CommercialPlan? Plan)>();
            foreach (var sub in subs)
            {
                if (customerId.HasValue && sub.CustomerAccountId != customerId.Value)
                    continue;
                customers.TryGetValue(sub.CustomerAccountId, out var cust);
                plans.TryGetValue(sub.PlanId, out var plan);

                foreach (var inv in sub.Invoices)
                {
                    if (status.HasValue && inv.Status != status.Value)
                        continue;

                    if (!string.IsNullOrWhiteSpace(search))
                    {
                        var term = search.Trim();
                        var matchCust = cust?.Name.Contains(term, StringComparison.OrdinalIgnoreCase) == true ||
                                        cust?.BillingEmail.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
                        var matchInv = inv.ReferencePeriod.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                       (inv.PaymentGatewayReference?.Contains(term, StringComparison.OrdinalIgnoreCase) == true);
                        if (!matchCust && !matchInv)
                            continue;
                    }

                    flat.Add((sub, inv, cust, plan));
                }
            }

            var safePage = Math.Max(1, page);
            var safeSize = Math.Clamp(pageSize, 1, 100);
            var ordered = flat.OrderByDescending(x => x.Inv.DueDateUtc).ToList();
            var totalCount = ordered.Count;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)safeSize));
            var pageItems = ordered.Skip((safePage - 1) * safeSize).Take(safeSize).Select(x => new
            {
                id = x.Inv.Id,
                subscriptionId = x.Sub.Id,
                customerAccountId = x.Sub.CustomerAccountId,
                customerName = x.Cust?.Name ?? "Cliente PITAKO",
                customerEmail = x.Cust?.BillingEmail ?? "",
                planName = x.Plan?.Name ?? "Plano",
                referencePeriod = x.Inv.ReferencePeriod,
                amount = x.Inv.Amount.Amount,
                currency = x.Inv.Amount.Currency,
                dueDateUtc = x.Inv.DueDateUtc,
                status = x.Inv.Status.ToString(),
                paidAtUtc = x.Inv.PaidAtUtc,
                paymentMethod = x.Inv.PaymentMethod,
                paymentGatewayReference = x.Inv.PaymentGatewayReference,
                paymentGatewayProvider = x.Inv.PaymentGatewayProvider,
                externalPaymentUrl = x.Inv.ExternalPaymentUrl,
                pixCopyPaste = x.Inv.PixCopyPaste,
                boletoDigitableLine = x.Inv.BoletoDigitableLine,
                billingPaymentMode = x.Sub.BillingPaymentMode,
                recurringCardLast4 = x.Sub.RecurringCardLast4
            });

            return Results.Ok(new { items = pageItems, page = safePage, pageSize = safeSize, totalCount, totalPages });
        });

        master.MapPost("/subscriptions/{subscriptionId:guid}/issue-invoice", async (
            Guid subscriptionId,
            IssueManualInvoiceReq req,
            ApiSecurityGuard guard,
            MasterPlanAndSubscriptionService planSvc,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Create, ct);
            if (err is not null) return err;

            var period = string.IsNullOrWhiteSpace(req.ReferencePeriod) ? clock.UtcNow.ToString("yyyy-MM") : req.ReferencePeriod.Trim();
            var due = req.DueDateUtc ?? clock.UtcNow.AddDays(10);
            var res = await planSvc.IssueInvoiceAsync(user!, subscriptionId, period, due, ct);
            return res.IsFailure
                ? ApiSecurityGuard.ProblemFromError(res.Error)
                : Results.Ok(new { id = res.Value.Id, res.Value.ReferencePeriod, amount = res.Value.Amount.Amount, res.Value.DueDateUtc, status = res.Value.Status.ToString() });
        });

        master.MapPost("/invoices/{invoiceId:guid}/mark-paid", async (
            Guid invoiceId,
            MarkInvoicePaidReq? req,
            ApiSecurityGuard guard,
            MasterPlanAndSubscriptionService planSvc,
            ISubscriptionRepository subRepo,
            IMasterCustomerRepository customerRepo,
            ITenantRepository tenantRepo,
            SaasFinanceService saasFinanceSvc,
            PitakoEmailService emailSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Approve, ct);
            if (err is not null) return err;

            var subs = await subRepo.ListAllAsync(ct);
            var targetSub = subs.FirstOrDefault(s => s.Invoices.Any(i => i.Id == invoiceId));
            if (targetSub is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Invoice.NotFound", "Fatura SaaS não encontrada."));

            var payMethod = string.IsNullOrWhiteSpace(req?.PaymentMethod) ? "PIX / Manual" : req!.PaymentMethod!.Trim();
            var gatewayRef = string.IsNullOrWhiteSpace(req?.GatewayReference) ? $"INV-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}" : req!.GatewayReference!.Trim();

            var payRes = await planSvc.RegisterInvoicePaymentAsync(user!, targetSub.Id, invoiceId, gatewayRef, payMethod, ct);
            if (payRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(payRes.Error);

            var updatedSub = await subRepo.FindByIdAsync(targetSub.Id, ct);
            var paidInv = updatedSub?.Invoices.FirstOrDefault(i => i.Id == invoiceId);
            var cust = await customerRepo.FindByIdAsync(targetSub.CustomerAccountId, ct);

            if (paidInv is not null)
            {
                await saasFinanceSvc.ReconcilePaidInvoiceAsync(
                    paidInv,
                    cust?.Name ?? "Cliente PITAKO",
                    targetSub.CustomerAccountId,
                    user!.Id,
                    payMethod,
                    http.Connection.RemoteIpAddress?.ToString(),
                    ct);
            }

            var reactivatedStores = 0;
            if (updatedSub?.Status == SubscriptionStatus.Active)
            {
                var tenants = await tenantRepo.ListAllAsync(ct);
                foreach (var t in tenants.Where(x => x.CustomerAccountId == targetSub.CustomerAccountId && x.Status == TenantStatus.Suspended))
                {
                    t.Activate();
                    reactivatedStores++;
                }
                if (reactivatedStores > 0)
                    await tenantRepo.SaveChangesAsync(ct);
            }

            if (cust is not null && !string.IsNullOrWhiteSpace(cust.BillingEmail) && paidInv is not null)
            {
                await emailSvc.SendAsync(
                    cust.BillingEmail,
                    $"Pagamento confirmado — Fatura {paidInv.ReferencePeriod}",
                    $"Olá {cust.Name}!\n\nRecebemos o pagamento da fatura {paidInv.ReferencePeriod} no valor de R$ {paidInv.Amount.Amount:0.00} ({payMethod}).",
                    kind: "BillingPaymentConfirmed",
                    ct: ct);
            }

            return Results.Ok(new { success = true, invoiceId, reactivatedStores, subscriptionStatus = updatedSub?.Status.ToString() });
        });

        master.MapGet("/notifications", async (
            ApiSecurityGuard guard,
            IBillingNotificationRepository notifRepo,
            HttpContext http,
            CancellationToken ct,
            string? channel = null,
            bool? unreadOnly = null,
            int page = 1,
            int pageSize = 20) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;

            var safePage = Math.Max(1, page);
            var safeSize = Math.Clamp(pageSize, 1, 100);
            var (items, totalCount) = await notifRepo.ListPagedAsync(channel, unreadOnly, safePage, safeSize, ct);
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)safeSize));

            return Results.Ok(new
            {
                items = items.Select(n => new
                {
                    n.Id,
                    n.SubscriptionId,
                    n.InvoiceId,
                    n.CustomerAccountId,
                    n.NoticeKind,
                    n.Channel,
                    n.Recipient,
                    n.Subject,
                    n.BodyText,
                    n.DeliveryStatus,
                    n.IsRead,
                    n.SentAtUtc
                }),
                page = safePage,
                pageSize = safeSize,
                totalCount,
                totalPages
            });
        });

        master.MapPost("/notifications/{id:guid}/read", async (
            Guid id,
            ApiSecurityGuard guard,
            IBillingNotificationRepository notifRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var row = await notifRepo.FindByIdAsync(id, ct);
            if (row is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Notification.NotFound", "Notificação não encontrada."));

            row.MarkRead();
            await notifRepo.SaveChangesAsync(ct);
            return Results.Ok(new { success = true });
        });

        master.MapPost("/notifications/read-all", async (
            ApiSecurityGuard guard,
            IBillingNotificationRepository notifRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var (items, _) = await notifRepo.ListPagedAsync("InApp", unreadOnly: true, page: 1, pageSize: 100, ct);
            foreach (var n in items)
            {
                var tracked = await notifRepo.FindByIdAsync(n.Id, ct);
                tracked?.MarkRead();
            }
            if (items.Count > 0)
                await notifRepo.SaveChangesAsync(ct);

            return Results.Ok(new { marked = items.Count });
        });

        master.MapGet("/notification-center", async (
            ApiSecurityGuard guard,
            IBillingNotificationRepository notifRepo,
            ISubscriptionRepository subRepo,
            IMasterCustomerRepository custRepo,
            ISupportTicketRepository ticketRepo,
            IBillingWebhookEventRepository webhookRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;

            var utcNow = clock.UtcNow;
            var entries = new List<(string Id, Guid? NotificationRecordId, string Category, string Title, string Detail, DateTimeOffset OccurredAtUtc, bool IsRead, string TargetTab, string? TargetFilter)>();

            var (inAppItems, _) = await notifRepo.ListPagedAsync("InApp", unreadOnly: null, page: 1, pageSize: 15, ct);
            foreach (var n in inAppItems)
            {
                var cat = n.NoticeKind.Contains("Trial", StringComparison.OrdinalIgnoreCase) ||
                          n.NoticeKind.Contains("Expir", StringComparison.OrdinalIgnoreCase) ||
                          n.NoticeKind.Contains("Blocked", StringComparison.OrdinalIgnoreCase) ||
                          n.NoticeKind.Contains("Payment", StringComparison.OrdinalIgnoreCase)
                    ? "vencimento"
                    : "aviso";
                var tab = n.InvoiceId.HasValue ? "billing" : "customers";
                entries.Add((
                    $"inapp-{n.Id}",
                    n.Id,
                    cat,
                    n.Subject,
                    n.NoticeKind,
                    n.SentAtUtc,
                    n.IsRead,
                    tab,
                    n.NoticeKind.Contains("Blocked", StringComparison.OrdinalIgnoreCase) ? "delinquent" : null));
            }

            var customers = (await custRepo.ListAllAsync(ct)).ToDictionary(c => c.Id);
            var subs = await subRepo.ListAllAsync(ct);

            foreach (var sub in subs)
            {
                var custName = customers.TryGetValue(sub.CustomerAccountId, out var c) ? c.Name : "Cliente";
                if (sub.Status == SubscriptionStatus.Trialing)
                {
                    var trialEnd = sub.TrialEndsAtUtc ?? sub.CurrentPeriodEndUtc;
                    var days = (int)Math.Ceiling((trialEnd - utcNow).TotalDays);
                    if (days <= 3)
                    {
                        entries.Add((
                            $"trial-{sub.Id}",
                            null,
                            "vencimento",
                            days <= 0 ? $"Free Teste vencido: {custName}" : $"Free Teste vence em {days}d: {custName}",
                            $"Término em {trialEnd:dd/MM/yyyy}",
                            trialEnd,
                            false,
                            "customers",
                            "expiring"));
                    }
                }

                foreach (var inv in sub.Invoices.Where(i => i.Status is InvoiceStatus.Overdue or InvoiceStatus.Pending))
                {
                    var days = (int)Math.Ceiling((inv.DueDateUtc - utcNow).TotalDays);
                    if (inv.Status == InvoiceStatus.Overdue || days <= 7)
                    {
                        entries.Add((
                            $"inv-{inv.Id}",
                            null,
                            "vencimento",
                            inv.Status == InvoiceStatus.Overdue || days < 0
                                ? $"Fatura vencida ({inv.ReferencePeriod}): {custName}"
                                : $"Fatura vence em {Math.Max(0, days)}d ({inv.ReferencePeriod}): {custName}",
                            $"R$ {inv.Amount.Amount:0.00} · Venc. {inv.DueDateUtc:dd/MM/yyyy}",
                            inv.DueDateUtc,
                            false,
                            "billing",
                            inv.Status == InvoiceStatus.Overdue ? "Overdue" : "Pending"));
                    }
                }
            }

            var openTickets = await ticketRepo.ListOpenAsync(ct);
            foreach (var t in openTickets.OrderByDescending(x => x.CreatedAtUtc).Take(10))
            {
                var custName = customers.TryGetValue(t.CustomerAccountId, out var c) ? c.Name : "Cliente";
                entries.Add((
                    $"ticket-{t.Id}",
                    null,
                    "chamado",
                    $"Chamado aberto: {t.Subject}",
                    $"{custName} · Prioridade {t.Priority}",
                    t.CreatedAtUtc,
                    false,
                    "tickets",
                    "Open"));
            }

            var recentWebhooks = await webhookRepo.ListRecentAsync(10, ct);
            foreach (var w in recentWebhooks.Where(x => x.Status is BillingWebhookProcessingStatus.RejectedSignature or BillingWebhookProcessingStatus.Failed).Take(5))
            {
                entries.Add((
                    $"wh-{w.Id}",
                    null,
                    "webhook",
                    $"Falha/Alerta Webhook ({w.Provider})",
                    w.ErrorMessage ?? w.EventType,
                    w.ReceivedAtUtc,
                    false,
                    "billing",
                    null));
            }

            var ordered = entries
                .OrderBy(e => e.IsRead)
                .ThenByDescending(e => e.OccurredAtUtc)
                .Take(25)
                .Select(e => new
                {
                    id = e.Id,
                    notificationRecordId = e.NotificationRecordId,
                    category = e.Category,
                    title = e.Title,
                    detail = e.Detail,
                    occurredAtUtc = e.OccurredAtUtc,
                    isRead = e.IsRead,
                    targetTab = e.TargetTab,
                    targetFilter = e.TargetFilter
                })
                .ToList();

            var unreadCount = ordered.Count(x => !x.isRead);
            return Results.Ok(new { unreadCount, items = ordered });
        });

        master.MapGet("/tickets", async (
            ApiSecurityGuard guard,
            ISupportTicketRepository ticketRepo,
            IMasterCustomerRepository custRepo,
            HttpContext http,
            CancellationToken ct,
            SupportTicketStatus? status = null,
            SupportTicketPriority? priority = null,
            string? search = null,
            int page = 1,
            int pageSize = 20) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;

            var safePage = Math.Max(1, page);
            var safeSize = Math.Clamp(pageSize, 1, 100);
            var (items, totalCount) = await ticketRepo.ListPagedAsync(status, priority, search, safePage, safeSize, ct);
            var customers = (await custRepo.ListAllAsync(ct)).ToDictionary(c => c.Id);
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)safeSize));

            return Results.Ok(new
            {
                items = items.Select(t => new
                {
                    t.Id,
                    t.CustomerAccountId,
                    customerName = customers.TryGetValue(t.CustomerAccountId, out var c) ? c.Name : "Cliente",
                    t.TenantId,
                    t.Subject,
                    t.Description,
                    priority = t.Priority.ToString(),
                    status = t.Status.ToString(),
                    t.ResolutionNotes,
                    t.CreatedAtUtc,
                    t.ResolvedAtUtc
                }),
                page = safePage,
                pageSize = safeSize,
                totalCount,
                totalPages
            });
        });

        master.MapPost("/tickets", async (
            OpenTicketReq req,
            ApiSecurityGuard guard,
            MasterOperationsAndDashboardService ops,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Create, ct);
            if (err is not null) return err;

            var res = await ops.OpenSupportTicketAsync(user!, req.CustomerAccountId, req.TenantId, req.Subject, req.Description, req.Priority, ct);
            return res.IsFailure
                ? ApiSecurityGuard.ProblemFromError(res.Error)
                : Results.Ok(new { id = res.Value.Id, status = res.Value.Status.ToString(), res.Value.Subject });
        });

        master.MapPost("/tickets/{ticketId:guid}/resolve", async (
            Guid ticketId,
            ResolveTicketReq req,
            ApiSecurityGuard guard,
            MasterOperationsAndDashboardService ops,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var res = await ops.ResolveSupportTicketAsync(user!, ticketId, req.ResolutionNotes, ct);
            return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Ok(new { success = true });
        });

        // =========================================================================
        // ETAPA 4 — GATEWAY DE PAGAMENTOS SAAS & WEBHOOKS HMAC IDEMPOTENTES
        // =========================================================================

        master.MapGet("/billing-gateway-settings", async (
            ApiSecurityGuard guard,
            SaasBillingGatewayService gatewaySvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Administer, ct);
            if (err is not null) return err;

            var cfg = await gatewaySvc.GetSettingsAsync(ct);
            return Results.Ok(new
            {
                cfg.Provider,
                cfg.Enabled,
                cfg.SandboxMode,
                cfg.PixKeyFallback,
                hasApiKey = !string.IsNullOrWhiteSpace(cfg.ApiKey),
                maskedApiKey = string.IsNullOrWhiteSpace(cfg.ApiKey) ? null : "••••" + cfg.ApiKey[^Math.Min(4, cfg.ApiKey.Length)..],
                hasWebhookSecret = !string.IsNullOrWhiteSpace(cfg.WebhookSecret),
                maskedWebhookSecret = string.IsNullOrWhiteSpace(cfg.WebhookSecret) ? null : "••••" + cfg.WebhookSecret[^Math.Min(4, cfg.WebhookSecret.Length)..]
            });
        });

        master.MapPut("/billing-gateway-settings", async (
            SaveGatewaySettingsReq req,
            ApiSecurityGuard guard,
            SaasBillingGatewayService gatewaySvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Administer, ct);
            if (err is not null) return err;

            await gatewaySvc.SaveSettingsAsync(new SaasGatewaySettingsSnapshot(
                req.Provider,
                req.Enabled,
                req.ApiKey ?? string.Empty,
                req.WebhookSecret ?? string.Empty,
                req.SandboxMode,
                req.PixKeyFallback), ct);

            return Results.Ok(new { success = true });
        });

        master.MapGet("/billing/webhooks", async (
            ApiSecurityGuard guard,
            IBillingWebhookEventRepository webhookRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;

            var list = await webhookRepo.ListRecentAsync(50, ct);
            return Results.Ok(list.Select(w => new
            {
                w.Id,
                w.Provider,
                w.ExternalEventId,
                w.EventType,
                w.SignatureValid,
                status = w.Status.ToString(),
                w.InvoiceId,
                w.ErrorMessage,
                w.ReceivedAtUtc,
                w.ProcessedAtUtc
            }));
        });

        master.MapPut("/customers/{customerId:guid}/recurring-payment", async (
            Guid customerId,
            ConfigureRecurringPaymentReq req,
            ApiSecurityGuard guard,
            ISubscriptionRepository subRepo,
            ISaasFinanceRepository financeRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var sub = await subRepo.FindLatestByCustomerIdAsync(customerId, ct);
            if (sub is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Subscription.NotFound", "Assinatura do cliente não encontrada."));

            var utcNow = clock.UtcNow;
            var res = sub.ConfigureRecurringPayment(req.PaymentMode, req.GatewayCustomerId, req.CardTokenId, req.CardLast4, req.CardBrand, utcNow);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            await subRepo.SaveChangesAsync(ct);

            await financeRepo.AddAuditLogAsync(new SaasFinancialAuditLog(
                Guid.NewGuid(),
                "SubscriptionRecurringPayment",
                sub.Id,
                "Configured",
                user!.Id,
                null,
                JsonSerializer.Serialize(new { sub.BillingPaymentMode, sub.RecurringCardBrand, sub.RecurringCardLast4, hasToken = !string.IsNullOrWhiteSpace(sub.RecurringCardTokenId) }),
                $"Modo de cobrança recorrente alterado para {sub.BillingPaymentMode}",
                http.Connection.RemoteIpAddress?.ToString(),
                utcNow), ct);
            await financeRepo.SaveChangesAsync(ct);

            return Results.Ok(new
            {
                sub.Id,
                sub.BillingPaymentMode,
                sub.GatewayCustomerId,
                sub.RecurringCardLast4,
                sub.RecurringCardBrand
            });
        });

        master.MapPost("/invoices/{invoiceId:guid}/checkout", async (
            Guid invoiceId,
            ApiSecurityGuard guard,
            ISubscriptionRepository subRepo,
            IMasterCustomerRepository custRepo,
            ICommercialPlanRepository planRepo,
            ITenantRepository tenantRepo,
            SaasBillingGatewayService gatewaySvc,
            SaasFinanceService saasFinanceSvc,
            IClock clock,
            HttpContext http,
            CancellationToken ct,
            bool forcePix = false) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var subs = await subRepo.ListAllAsync(ct);
            var targetSub = subs.FirstOrDefault(s => s.Invoices.Any(i => i.Id == invoiceId));
            var inv = targetSub?.Invoices.FirstOrDefault(i => i.Id == invoiceId);
            if (targetSub is null || inv is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Invoice.NotFound", "Fatura SaaS não encontrada."));

            if (inv.Status == InvoiceStatus.Paid)
                return ApiSecurityGuard.ProblemFromError(Error.Conflict("Invoice.AlreadyPaid", "Fatura já está quitada."));

            var cust = await custRepo.FindByIdAsync(targetSub.CustomerAccountId, ct);
            var cfg = await gatewaySvc.GetSettingsAsync(ct);
            var effectiveMode = forcePix ? "PixOrBoleto" : targetSub.BillingPaymentMode;
            var chargeRes = await gatewaySvc.CreateChargeAsync(new SaasChargeRequest(
                inv.Id,
                targetSub.Id,
                targetSub.CustomerAccountId,
                cust?.Name ?? "Cliente PITAKO",
                cust?.DocumentNumber ?? "",
                cust?.BillingEmail ?? "financeiro@pitako.com.br",
                inv.Amount.Amount,
                inv.Amount.Currency,
                inv.DueDateUtc,
                $"Assinatura PITAKO {inv.ReferencePeriod}",
                effectiveMode,
                targetSub.GatewayCustomerId,
                forcePix ? null : targetSub.RecurringCardTokenId), cfg, ct);

            if (chargeRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(chargeRes.Error);

            var charge = chargeRes.Value;
            inv.AttachGatewayCharge(charge.Provider, charge.ExternalChargeId, charge.PaymentUrl, charge.PixCopyPaste, charge.BoletoDigitableLine);

            if (charge.ChargedImmediately)
            {
                var utcNow = clock.UtcNow;
                var payMethod = charge.PaymentMethod ?? $"Cartão Recorrente ({charge.Provider})";
                if (targetSub.RegisterPayment(inv.Id, utcNow, charge.ExternalChargeId, payMethod).IsSuccess)
                {
                    if (cust is not null && targetSub.Status == SubscriptionStatus.Active)
                        cust.Activate();
                    var plan = await planRepo.FindByIdAsync(targetSub.PlanId, ct);
                    if (plan is not null && inv.DueDateUtc >= targetSub.CurrentPeriodEndUtc.AddDays(-1))
                        targetSub.RenewPaidPeriod(plan.BillingCycle, utcNow);

                    await subRepo.SaveChangesAsync(ct);
                    await saasFinanceSvc.ReconcilePaidInvoiceAsync(
                        inv,
                        cust?.Name ?? "Cliente PITAKO",
                        targetSub.CustomerAccountId,
                        user!.Id,
                        payMethod,
                        http.Connection.RemoteIpAddress?.ToString(),
                        ct);

                    if (targetSub.Status == SubscriptionStatus.Active)
                    {
                        var tenants = await tenantRepo.ListAllAsync(ct);
                        var touched = 0;
                        foreach (var t in tenants.Where(x => x.CustomerAccountId == targetSub.CustomerAccountId && x.Status == TenantStatus.Suspended))
                        {
                            t.Activate();
                            touched++;
                        }
                        if (touched > 0)
                            await tenantRepo.SaveChangesAsync(ct);
                    }
                    return Results.Ok(charge);
                }
            }

            await subRepo.SaveChangesAsync(ct);
            return Results.Ok(charge);
        });

        // Webhook público autenticado criptograficamente com idempotência anti-replay
        v1.MapPost("/webhooks/saas-billing/{provider}", async (
            string provider,
            SaasBillingGatewayService gatewaySvc,
            IBillingWebhookEventRepository webhookRepo,
            IBillingNotificationRepository notifRepo,
            ISubscriptionRepository subRepo,
            IMasterCustomerRepository custRepo,
            ICommercialPlanRepository planRepo,
            ITenantRepository tenantRepo,
            SaasFinanceService saasFinanceSvc,
            ISecurityAuditRepository auditRepo,
            SecurityDbContext secDb,
            PitakoEmailService emailSvc,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            using var reader = new StreamReader(http.Request.Body, Encoding.UTF8);
            var rawBody = await reader.ReadToEndAsync(ct);
            var utcNow = clock.UtcNow;
            var payloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawBody ?? string.Empty))).ToLowerInvariant();
            var headers = http.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);

            var settings = await gatewaySvc.GetSettingsAsync(ct);
            var verified = await gatewaySvc.VerifyAndParseWebhookAsync(provider, rawBody ?? string.Empty, headers, settings, ct);

            if (!verified.SignatureValid)
            {
                var baseRejId = string.IsNullOrWhiteSpace(verified.ExternalEventId) ? payloadHash[..24] : verified.ExternalEventId;
                var uniqueRejId = $"{baseRejId}:rej:{Guid.NewGuid():N}";
                if (uniqueRejId.Length > 155) uniqueRejId = uniqueRejId[..155];
                await webhookRepo.AddAsync(new BillingWebhookEvent(
                    Guid.NewGuid(),
                    provider,
                    uniqueRejId,
                    payloadHash,
                    signatureValid: false,
                    verified.EventType,
                    BillingWebhookProcessingStatus.RejectedSignature,
                    null,
                    null,
                    verified.FailureReason,
                    utcNow,
                    null), ct);
                await webhookRepo.SaveChangesAsync(ct);

                await auditRepo.AddAsync(new SecurityAuditLog(
                    Guid.NewGuid(),
                    SecurityEventType.UnauthorizedMasterAccessAttempt,
                    UserScope.Saas,
                    null,
                    null,
                    null,
                    $"webhook:{provider}",
                    http.Connection.RemoteIpAddress?.ToString(),
                    false,
                    $"Webhook SaaS rejeitado por assinatura inválida ({provider}): {verified.FailureReason}",
                    utcNow), ct);
                await secDb.SaveChangesAsync(ct);

                return ApiSecurityGuard.ProblemFromError(Error.Unauthorized("BillingWebhook.InvalidSignature", verified.FailureReason ?? "Assinatura inválida."));
            }

            if (await webhookRepo.ExistsAsync(provider, verified.ExternalEventId, ct))
            {
                return Results.Ok(new { received = true, duplicateIgnored = true, externalEventId = verified.ExternalEventId });
            }

            Guid? matchedSubId = null;
            Guid? matchedInvId = verified.InvoiceId;
            var reactivatedStores = 0;

            if (verified.IsPaymentConfirmed)
            {
                var subs = await subRepo.ListAllAsync(ct);
                Subscription? targetSub = null;
                SubscriptionInvoice? targetInv = null;

                if (verified.InvoiceId.HasValue)
                {
                    targetSub = subs.FirstOrDefault(s => s.Invoices.Any(i => i.Id == verified.InvoiceId.Value));
                    targetInv = targetSub?.Invoices.FirstOrDefault(i => i.Id == verified.InvoiceId.Value);
                }

                if (targetInv is null && !string.IsNullOrWhiteSpace(verified.ExternalChargeId))
                {
                    targetSub = subs.FirstOrDefault(s => s.Invoices.Any(i =>
                        string.Equals(i.PaymentGatewayReference, verified.ExternalChargeId, StringComparison.OrdinalIgnoreCase)));
                    targetInv = targetSub?.Invoices.FirstOrDefault(i =>
                        string.Equals(i.PaymentGatewayReference, verified.ExternalChargeId, StringComparison.OrdinalIgnoreCase));
                }

                if (targetSub is not null && targetInv is not null)
                {
                    matchedSubId = targetSub.Id;
                    matchedInvId = targetInv.Id;

                    if (targetInv.Status != InvoiceStatus.Paid)
                    {
                        var gatewayRef = verified.ExternalChargeId ?? verified.ExternalEventId;
                        var payMethod = verified.PaymentMethod ?? provider;
                        var payRes = targetSub.RegisterPayment(targetInv.Id, utcNow, gatewayRef, payMethod);
                        if (payRes.IsSuccess)
                        {
                            var cust = await custRepo.FindByIdAsync(targetSub.CustomerAccountId, ct);
                            if (cust is not null && targetSub.Status == SubscriptionStatus.Active)
                                cust.Activate();

                            var plan = await planRepo.FindByIdAsync(targetSub.PlanId, ct);
                            if (plan is not null && targetInv.DueDateUtc >= targetSub.CurrentPeriodEndUtc.AddDays(-1))
                                targetSub.RenewPaidPeriod(plan.BillingCycle, utcNow);

                            await subRepo.SaveChangesAsync(ct);

                            await saasFinanceSvc.ReconcilePaidInvoiceAsync(
                                targetInv,
                                cust?.Name ?? "Cliente PITAKO",
                                targetSub.CustomerAccountId,
                                Guid.Empty,
                                payMethod,
                                http.Connection.RemoteIpAddress?.ToString(),
                                ct);

                            if (targetSub.Status == SubscriptionStatus.Active)
                            {
                                var tenants = await tenantRepo.ListAllAsync(ct);
                                foreach (var t in tenants.Where(x => x.CustomerAccountId == targetSub.CustomerAccountId && x.Status == TenantStatus.Suspended))
                                {
                                    t.Activate();
                                    reactivatedStores++;
                                }
                                if (reactivatedStores > 0)
                                    await tenantRepo.SaveChangesAsync(ct);
                            }

                            if (cust is not null && !string.IsNullOrWhiteSpace(cust.BillingEmail))
                            {
                                await emailSvc.SendAsync(
                                    cust.BillingEmail,
                                    $"Pagamento confirmado automaticamente — Fatura {targetInv.ReferencePeriod}",
                                    $"Olá {cust.Name}!\n\nRecebemos via {provider} a confirmação da fatura {targetInv.ReferencePeriod} (R$ {targetInv.Amount.Amount:0.00}).",
                                    kind: "BillingPaymentConfirmed",
                                    ct: ct);
                            }
                        }
                    }
                }
            }
            else if (verified.IsPaymentFailed)
            {
                var subs = await subRepo.ListAllAsync(ct);
                var targetSub = verified.InvoiceId.HasValue
                    ? subs.FirstOrDefault(s => s.Invoices.Any(i => i.Id == verified.InvoiceId.Value))
                    : !string.IsNullOrWhiteSpace(verified.ExternalChargeId)
                        ? subs.FirstOrDefault(s => s.Invoices.Any(i => string.Equals(i.PaymentGatewayReference, verified.ExternalChargeId, StringComparison.OrdinalIgnoreCase)))
                        : null;
                var targetInv = targetSub?.Invoices.FirstOrDefault(i =>
                    (verified.InvoiceId.HasValue && i.Id == verified.InvoiceId.Value) ||
                    (!string.IsNullOrWhiteSpace(verified.ExternalChargeId) && string.Equals(i.PaymentGatewayReference, verified.ExternalChargeId, StringComparison.OrdinalIgnoreCase)));

                if (targetSub is not null && targetInv is not null)
                {
                    matchedSubId = targetSub.Id;
                    matchedInvId = targetInv.Id;
                    var cust = await custRepo.FindByIdAsync(targetSub.CustomerAccountId, ct);
                    var custName = cust?.Name ?? "Cliente PITAKO";
                    var failBody = $"Olá {custName}!\n\nA tentativa de cobrança recorrente da fatura {targetInv.ReferencePeriod} (R$ {targetInv.Amount.Amount:0.00}) via {provider} não foi aprovada ({verified.EventType}).\n" +
                                   (!string.IsNullOrWhiteSpace(targetInv.PixCopyPaste) ? $"\nPIX alternativo: {targetInv.PixCopyPaste}" : "") +
                                   (!string.IsNullOrWhiteSpace(targetInv.ExternalPaymentUrl) ? $"\nLink alternativo: {targetInv.ExternalPaymentUrl}" : "");
                    if (cust is not null && !string.IsNullOrWhiteSpace(cust.BillingEmail))
                    {
                        await emailSvc.SendAsync(
                            cust.BillingEmail,
                            $"Falha na cobrança automática — Fatura {targetInv.ReferencePeriod}",
                            failBody,
                            kind: "BillingCardChargeFailed",
                            ct: ct);
                    }
                    await notifRepo.AddAsync(BillingNotificationRecord.CreateInAppNotice(
                        targetSub.Id, targetInv.Id, targetSub.CustomerAccountId, "BillingCardChargeFailed", utcNow.ToString("yyyyMMdd"),
                        $"{custName}: falha na cobrança recorrente ({verified.EventType})", failBody, utcNow), ct);
                    await notifRepo.SaveChangesAsync(ct);
                }
            }

            await webhookRepo.AddAsync(new BillingWebhookEvent(
                Guid.NewGuid(),
                provider,
                verified.ExternalEventId,
                payloadHash,
                signatureValid: true,
                verified.EventType,
                BillingWebhookProcessingStatus.Processed,
                matchedSubId,
                matchedInvId,
                verified.FailureReason,
                utcNow,
                utcNow), ct);
            await webhookRepo.SaveChangesAsync(ct);

            return Results.Ok(new
            {
                received = true,
                duplicateIgnored = false,
                externalEventId = verified.ExternalEventId,
                invoiceId = matchedInvId,
                reactivatedStores
            });
        }).RequireRateLimiting("webhook-ingress");

        // =========================================================================
        // ETAPA 5 — FINANCEIRO EXCLUSIVO DO SAAS (CR/CP, FLUXO, DRE & AUDITORIA)
        // =========================================================================

        master.MapGet("/finance/overview", async (
            ApiSecurityGuard guard,
            SaasFinanceService financeSvc,
            HttpContext http,
            CancellationToken ct,
            DateTimeOffset? startUtc = null,
            DateTimeOffset? endUtc = null,
            int months = 6) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            if (!user!.HasPermission(SystemModules.Finance, PermissionAction.View) &&
                !user.HasPermission(SystemModules.MasterPanel, PermissionAction.View))
            {
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("SaasFinance.ViewForbidden", "Permissão insuficiente para consultar financeiro do SaaS."));
            }

            var res = await financeSvc.GetCashFlowAndDreAsync(user, startUtc, endUtc, months, ct);
            return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Ok(res.Value);
        });

        master.MapGet("/finance/entries", async (
            ApiSecurityGuard guard,
            ISaasFinanceRepository financeRepo,
            HttpContext http,
            CancellationToken ct,
            SaasFinancialKind? kind = null,
            SaasEntryStatus? status = null,
            SaasFinancialCategory? category = null,
            string? search = null,
            DateTimeOffset? startDueUtc = null,
            DateTimeOffset? endDueUtc = null,
            int page = 1,
            int pageSize = 20) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            if (!user!.HasPermission(SystemModules.Finance, PermissionAction.View) &&
                !user.HasPermission(SystemModules.MasterPanel, PermissionAction.View))
            {
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("SaasFinance.ViewForbidden", "Permissão insuficiente para consultar lançamentos SaaS."));
            }

            var safePage = Math.Max(1, page);
            var safeSize = Math.Clamp(pageSize, 1, 100);
            var (items, totalCount) = await financeRepo.SearchEntriesAsync(kind, status, category, search, startDueUtc, endDueUtc, safePage, safeSize, ct);
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)safeSize));

            return Results.Ok(new
            {
                items = items.Select(e => new
                {
                    e.Id,
                    kind = e.Kind.ToString(),
                    category = e.Category.ToString(),
                    e.Description,
                    e.CounterpartyName,
                    e.DocumentReference,
                    amount = e.Amount.Amount,
                    currency = e.Amount.Currency,
                    e.DueDateUtc,
                    status = e.Status.ToString(),
                    e.SettledAtUtc,
                    e.PaymentMethod,
                    e.SourceInvoiceId,
                    e.CustomerAccountId,
                    e.Notes
                }),
                page = safePage,
                pageSize = safeSize,
                totalCount,
                totalPages
            });
        });

        master.MapPost("/finance/entries", async (
            CreateSaasFinancialEntryReq req,
            ApiSecurityGuard guard,
            SaasFinanceService financeSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            var res = await financeSvc.CreateEntryAsync(
                user!,
                req.Kind,
                req.Category,
                req.Description,
                req.CounterpartyName,
                req.Amount,
                req.Currency ?? "BRL",
                req.DueDateUtc,
                req.DocumentReference,
                req.CustomerAccountId,
                req.Notes,
                req.SettleImmediately,
                req.PaymentMethod,
                http.Connection.RemoteIpAddress?.ToString(),
                ct);

            return res.IsFailure
                ? ApiSecurityGuard.ProblemFromError(res.Error)
                : Results.Ok(new
                {
                    res.Value.Id,
                    kind = res.Value.Kind.ToString(),
                    category = res.Value.Category.ToString(),
                    status = res.Value.Status.ToString(),
                    amount = res.Value.Amount.Amount
                });
        });

        master.MapPost("/finance/entries/{entryId:guid}/settle", async (
            Guid entryId,
            SettleSaasFinancialEntryReq req,
            ApiSecurityGuard guard,
            SaasFinanceService financeSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            var res = await financeSvc.SettleEntryAsync(
                user!,
                entryId,
                req.PaymentMethod,
                req.SettledAtUtc,
                http.Connection.RemoteIpAddress?.ToString(),
                ct);

            return res.IsFailure
                ? ApiSecurityGuard.ProblemFromError(res.Error)
                : Results.Ok(new { success = true, status = res.Value.Status.ToString(), res.Value.SettledAtUtc });
        });

        master.MapPost("/finance/entries/{entryId:guid}/cancel", async (
            Guid entryId,
            CancelSaasFinancialEntryReq? req,
            ApiSecurityGuard guard,
            SaasFinanceService financeSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            var res = await financeSvc.CancelEntryAsync(
                user!,
                entryId,
                req?.Reason ?? "Cancelado pelo administrador financeiro",
                http.Connection.RemoteIpAddress?.ToString(),
                ct);

            return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Ok(new { success = true });
        });

        master.MapGet("/finance/audit-logs", async (
            ApiSecurityGuard guard,
            ISaasFinanceRepository financeRepo,
            HttpContext http,
            CancellationToken ct,
            string? entityType = null,
            int page = 1,
            int pageSize = 20) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            if (!user!.HasPermission(SystemModules.Finance, PermissionAction.View) &&
                !user.HasPermission(SystemModules.MasterPanel, PermissionAction.Administer))
            {
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("SaasFinance.AuditForbidden", "Permissão insuficiente para consultar auditoria financeira."));
            }

            var safePage = Math.Max(1, page);
            var safeSize = Math.Clamp(pageSize, 1, 100);
            var (items, totalCount) = await financeRepo.ListAuditLogsPagedAsync(entityType, safePage, safeSize, ct);
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)safeSize));

            return Results.Ok(new { items, page = safePage, pageSize = safeSize, totalCount, totalPages });
        });

        // =========================================================================
        // ETAPA 6 — BI, EXPORTAÇÕES AUDITADAS (PDF/XLSX/CSV) & LGPD SAAS
        // =========================================================================

        master.MapGet("/analytics", async (
            ApiSecurityGuard guard,
            SaasAnalyticsService analyticsSvc,
            ITenantRepository tenantRepo,
            OrdersDbContext ordersDb,
            HttpContext http,
            CancellationToken ct,
            string? periodPreset = "last_6_months",
            DateTimeOffset? startUtc = null,
            DateTimeOffset? endUtc = null,
            int months = 6,
            int storePage = 1,
            int storePageSize = 10,
            string? storeSearch = null) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;

            var effectivePreset = string.IsNullOrWhiteSpace(periodPreset) ? $"last_{Math.Clamp(months, 3, 24)}_months" : periodPreset;
            var res = await analyticsSvc.GetExecutiveAnalyticsAsync(user!, effectivePreset, startUtc, endUtc, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            var tenants = await tenantRepo.ListAllAsync(ct);
            var segmentCounts = tenants
                .GroupBy(t => t.SegmentCode)
                .Select(g => new { segmentCode = g.Key, count = g.Count(), activeCount = g.Count(x => x.Status == TenantStatus.Active) })
                .OrderByDescending(x => x.count)
                .ToList();

            var pStart = res.Value.PeriodStartUtc;
            var pEnd = res.Value.PeriodEndUtc;
            Dictionary<Guid, (int OrdersCount, double GrossVolume)> aggByTenant;
            if (ordersDb.Database.IsNpgsql())
            {
                var sqlAgg = await ordersDb.Orders
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(o => o.CreatedAtUtc >= pStart && o.CreatedAtUtc < pEnd)
                    .GroupBy(o => o.TenantId)
                    .Select(g => new
                    {
                        TenantId = g.Key,
                        OrdersCount = g.Count(),
                        GrossVolume = g.Sum(x => (double)x.TotalAmount.Amount)
                    })
                    .ToListAsync(ct);
                aggByTenant = sqlAgg.ToDictionary(x => x.TenantId, x => (x.OrdersCount, x.GrossVolume));
            }
            else
            {
                // SQLite nao traduz DateTimeOffset>= em WHERE; usa projecao minima e agrupa em memoria.
                var rawOrders = await ordersDb.Orders
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Select(o => new { o.TenantId, o.CreatedAtUtc, Gross = (double)o.TotalAmount.Amount })
                    .ToListAsync(ct);

                aggByTenant = rawOrders
                    .Where(o => o.CreatedAtUtc >= pStart && o.CreatedAtUtc < pEnd)
                    .GroupBy(o => o.TenantId)
                    .ToDictionary(
                        g => g.Key,
                        g => (g.Count(), g.Sum(x => x.Gross)));
            }
            var allUsage = tenants
                .Where(t => string.IsNullOrWhiteSpace(storeSearch) ||
                    t.TradeName.Contains(storeSearch.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    t.Slug.Contains(storeSearch.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    t.SegmentCode.Contains(storeSearch.Trim(), StringComparison.OrdinalIgnoreCase))
                .Select(t =>
                {
                    var hasStat = aggByTenant.TryGetValue(t.Id, out var stat);
                    return new
                    {
                        tenantId = t.Id,
                        t.TradeName,
                        t.Slug,
                        t.SegmentCode,
                        status = t.Status.ToString(),
                        ordersCount = hasStat ? stat.OrdersCount : 0,
                        grossOrdersVolume = !hasStat ? 0m : decimal.Round((decimal)stat.GrossVolume, 2)
                    };
                })
                .OrderByDescending(x => x.ordersCount)
                .ThenBy(x => x.TradeName)
                .ToList();

            var safePage = Math.Max(1, storePage);
            var safeSize = Math.Clamp(storePageSize, 1, 100);
            var totalStores = allUsage.Count;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalStores / (double)safeSize));
            var pagedUsage = allUsage.Skip((safePage - 1) * safeSize).Take(safeSize).ToList();

            return Results.Ok(new
            {
                summary = res.Value,
                segmentDistribution = segmentCounts,
                storeUsageMetrics = pagedUsage,
                storeUsageMetricsPaged = new
                {
                    items = pagedUsage,
                    page = safePage,
                    pageSize = safeSize,
                    totalCount = totalStores,
                    totalPages
                }
            });
        });

        master.MapPost("/reports/export", async (
            ExportMasterReportReq req,
            ApiSecurityGuard guard,
            SaasFinanceService financeSvc,
            SaasAnalyticsService analyticsSvc,
            ISaasFinanceRepository financeRepo,
            IMasterCustomerRepository custRepo,
            ISubscriptionRepository subRepo,
            ICommercialPlanRepository planRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            if (!user!.HasPermission(SystemModules.Reports, PermissionAction.Export) &&
                !user.HasPermission(SystemModules.MasterPanel, PermissionAction.Administer))
            {
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("MasterReport.ExportForbidden", "Permissão insuficiente para exportar relatórios executivos do Master."));
            }

            var utcNow = clock.UtcNow;
            var (resolvedPreset, start, end) = SaasAnalyticsService.ResolvePeriodWindow(utcNow, req.PeriodPreset, req.StartUtc, req.EndUtc);
            var dsKey = (req.DatasetType ?? "customers_portfolio").Trim().ToLowerInvariant();

            string title;
            List<string> cols;
            List<IReadOnlyList<string>> rows = [];

            switch (dsKey)
            {
                case "finance_dre":
                case "cash_flow":
                {
                    var cashRes = await financeSvc.GetCashFlowAndDreAsync(user, start, end, 6, ct);
                    if (cashRes.IsFailure) return ApiSecurityGuard.ProblemFromError(cashRes.Error);
                    var cf = cashRes.Value;
                    title = dsKey == "finance_dre" ? "DRE Executivo PITAKO SaaS" : "Fluxo de Caixa PITAKO SaaS";
                    cols = ["Linha / Rubrica", "Valor (BRL)"];
                    rows =
                    [
                        ["Receita Bruta Assinaturas", cf.Dre.GrossSubscriptionRevenue.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Outras Receitas", cf.Dre.OtherRevenue.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Receita Realizada Total", cf.Dre.TotalRevenue.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Impostos", cf.Dre.TaxesTotal.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Taxas de Gateway", cf.Dre.GatewayFeesTotal.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Infraestrutura Cloud", cf.Dre.CloudInfraTotal.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Folha / Equipe", cf.Dre.PayrollTotal.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Marketing", cf.Dre.MarketingTotal.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Outras Despesas", cf.Dre.OperationalExpensesTotal.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Lucro / Resultado Liquido", cf.Dre.NetProfit.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Contas a Receber em Aberto", cf.OpenReceivablesTotal.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Contas a Pagar em Aberto", cf.OpenPayablesTotal.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Saldo Projetado", cf.ProjectedBalance.ToString("0.00", CultureInfo.InvariantCulture)]
                    ];
                    break;
                }
                case "invoices":
                {
                    var subs = await subRepo.ListAllAsync(ct);
                    var customers = (await custRepo.ListAllAsync(ct)).ToDictionary(c => c.Id);
                    title = "Faturas e Mensalidades SaaS PITAKO";
                    cols = ["Cliente", "Periodo", "Valor", "Vencimento", "Status", "Metodo"];
                    foreach (var sub in subs)
                    {
                        var custName = customers.TryGetValue(sub.CustomerAccountId, out var c) ? c.Name : "Cliente";
                        foreach (var inv in sub.Invoices.OrderByDescending(i => i.DueDateUtc))
                        {
                            rows.Add([
                                custName,
                                inv.ReferencePeriod,
                                inv.Amount.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                                inv.DueDateUtc.ToString("yyyy-MM-dd"),
                                inv.Status.ToString(),
                                inv.PaymentMethod ?? "-"
                            ]);
                        }
                    }
                    break;
                }
                case "analytics_summary":
                {
                    var biRes = await analyticsSvc.GetExecutiveAnalyticsAsync(user, resolvedPreset, req.StartUtc, req.EndUtc, ct);
                    if (biRes.IsFailure) return ApiSecurityGuard.ProblemFromError(biRes.Error);
                    var bi = biRes.Value;
                    title = $"Indicadores BI Executivo PITAKO SaaS ({resolvedPreset})";
                    cols = ["Indicador", "Valor"];
                    rows =
                    [
                        ["MRR Contratado", bi.Mrr.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["ARR Projetado", bi.Arr.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["ARPU Medio", bi.Arpu.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Receita no Periodo", bi.PeriodRevenue.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Despesa no Periodo", bi.PeriodExpense.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Resultado no Periodo", bi.PeriodNetProfit.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Churn (%)", bi.ChurnRatePercent.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Inadimplencia (%)", bi.DelinquencyRatePercent.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Conversao Trial -> Pago (%)", bi.TrialToPaidConversionPercent.ToString("0.00", CultureInfo.InvariantCulture)],
                        ["Total Clientes", bi.TotalCustomers.ToString(CultureInfo.InvariantCulture)]
                    ];
                    break;
                }
                default:
                {
                    var customers = await custRepo.ListAllAsync(ct);
                    var subs = (await subRepo.ListAllAsync(ct))
                        .GroupBy(s => s.CustomerAccountId)
                        .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.StartedAtUtc).First());
                    var plans = (await planRepo.ListAllAsync(false, ct)).ToDictionary(p => p.Id);
                    title = "Carteira de Clientes e Assinaturas PITAKO";
                    cols = ["Cliente", "Documento", "E-mail", "Plano", "Status Assinatura", "Vencimento"];
                    foreach (var c in customers)
                    {
                        subs.TryGetValue(c.Id, out var sub);
                        var planName = sub is not null && plans.TryGetValue(sub.PlanId, out var p) ? p.Name : "-";
                        rows.Add([
                            c.Name,
                            c.DocumentNumber,
                            c.BillingEmail,
                            planName,
                            sub?.Status.ToString() ?? "None",
                            sub?.CurrentPeriodEndUtc.ToString("yyyy-MM-dd") ?? "-"
                        ]);
                    }
                    break;
                }
            }

            var dsResult = ReportDataset.CreateMasterSaaS(ReportCategory.StoreOperationalSummary, title, start, end, utcNow, cols, rows);
            if (dsResult.IsFailure)
                return ApiSecurityGuard.ProblemFromError(dsResult.Error);

            var exported = ReportFormatExporters.Export(dsResult.Value, req.Format);

            await financeRepo.AddAuditLogAsync(new SaasFinancialAuditLog(
                Guid.NewGuid(),
                "MasterReportExport",
                null,
                "Exported",
                user.Id,
                beforeJson: null,
                afterJson: JsonSerializer.Serialize(new { dsKey, format = req.Format.ToString(), exported.FileName, exported.Sha256Hex, exported.RowCount }),
                reason: $"Exportação auditada Master ({dsKey} / {req.Format}).",
                http.Connection.RemoteIpAddress?.ToString(),
                utcNow), ct);
            await financeRepo.SaveChangesAsync(ct);

            http.Response.Headers["X-Report-Sha256"] = exported.Sha256Hex;
            return Results.File(exported.ContentBytes, exported.MimeType, exported.FileName);
        });

        master.MapGet("/lgpd/customers/{customerId:guid}/export", async (
            Guid customerId,
            ApiSecurityGuard guard,
            IMasterCustomerRepository custRepo,
            ISubscriptionRepository subRepo,
            ITenantRepository tenantRepo,
            ISecurityAuditRepository auditRepo,
            SecurityDbContext secDb,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            if (!user!.HasPermission(SystemModules.DataLifecycle, PermissionAction.Export) &&
                !user.HasPermission(SystemModules.MasterPanel, PermissionAction.Administer))
            {
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Lgpd.ExportForbidden", "Permissão insuficiente para exportar dados pessoais LGPD."));
            }

            var cust = await custRepo.FindByIdAsync(customerId, ct);
            if (cust is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Customer.NotFound", "Cliente SaaS não encontrado."));

            var subs = (await subRepo.ListAllAsync(ct)).Where(s => s.CustomerAccountId == customerId).ToList();
            var tenants = (await tenantRepo.ListAllAsync(ct)).Where(t => t.CustomerAccountId == customerId).ToList();
            var utcNow = clock.UtcNow;

            await auditRepo.AddAsync(new SecurityAuditLog(
                Guid.NewGuid(),
                SecurityEventType.DataExported,
                UserScope.Saas,
                null,
                user.Id,
                null,
                cust.BillingEmail,
                http.Connection.RemoteIpAddress?.ToString(),
                true,
                $"Portabilidade LGPD exportada para titular SaaS {customerId}.",
                utcNow), ct);
            await secDb.SaveChangesAsync(ct);

            return Results.Ok(new
            {
                exportedAtUtc = utcNow,
                customer = new
                {
                    cust.Id,
                    cust.Name,
                    cust.DocumentNumber,
                    cust.BillingEmail,
                    cust.Phone,
                    status = cust.Status.ToString(),
                    cust.CreatedAtUtc
                },
                subscriptions = subs.Select(s => new
                {
                    s.Id,
                    status = s.Status.ToString(),
                    s.StartedAtUtc,
                    s.CurrentPeriodEndUtc,
                    invoices = s.Invoices.Select(i => new { i.Id, i.ReferencePeriod, amount = i.Amount.Amount, status = i.Status.ToString(), i.DueDateUtc, i.PaidAtUtc })
                }),
                establishments = tenants.Select(t => new { t.Id, t.TradeName, t.Slug, cnpj = t.Cnpj.Formatted, status = t.Status.ToString() })
            });
        });

        master.MapPost("/lgpd/customers/{customerId:guid}/anonymize", async (
            Guid customerId,
            ApiSecurityGuard guard,
            IMasterCustomerRepository custRepo,
            ISubscriptionRepository subRepo,
            ITenantRepository tenantRepo,
            ISaasFinanceRepository financeRepo,
            UserAuthorizationService userAuthService,
            PitakoRealtimeConnectionRegistry realtimeRegistry,
            ISecurityAuditRepository auditRepo,
            SecurityDbContext secDb,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, ct: ct);
            if (err is not null) return err;

            if (user!.SaasRole != SaasRole.MasterAdministrator &&
                !user.HasPermission(SystemModules.DataLifecycle, PermissionAction.Delete))
            {
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Lgpd.AnonymizeForbidden", "Somente Master Administrator ou operador LGPD autorizado pode anonimizar titular."));
            }

            var cust = await custRepo.FindByIdAsync(customerId, ct);
            if (cust is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Customer.NotFound", "Cliente SaaS não encontrado."));

            var utcNow = clock.UtcNow;
            var ip = http.Connection.RemoteIpAddress?.ToString();
            var originalEmail = cust.BillingEmail;

            cust.AnonymizeForLgpd(utcNow);
            await custRepo.SaveChangesAsync(ct);

            var subs = await subRepo.ListAllAsync(ct);
            foreach (var sub in subs.Where(s => s.CustomerAccountId == customerId && s.Status != SubscriptionStatus.Cancelled))
                sub.Cancel(utcNow);
            await subRepo.SaveChangesAsync(ct);

            var tenants = await tenantRepo.ListAllAsync(ct);
            var affectedTenants = tenants.Where(t => t.CustomerAccountId == customerId).ToList();
            foreach (var t in affectedTenants)
                t.Suspend();
            if (affectedTenants.Count > 0)
                await tenantRepo.SaveChangesAsync(ct);

            foreach (var t in affectedTenants)
            {
                await userAuthService.RevokeAllTenantSessionsAsync(t.Id, user.Id, "Anonimização LGPD do titular SaaS", deactivateUsers: true, ip, ct);
                await realtimeRegistry.DisconnectTenantAsync(t.Id, "Conta anonimizada por solicitação LGPD.", ct);
            }

            await auditRepo.AddAsync(new SecurityAuditLog(
                Guid.NewGuid(),
                SecurityEventType.DataAnonymized,
                UserScope.Saas,
                null,
                user.Id,
                null,
                originalEmail,
                ip,
                true,
                $"Anonimização LGPD aplicada ao cliente {customerId} ({affectedTenants.Count} loja(s) encerradas).",
                utcNow), ct);
            await secDb.SaveChangesAsync(ct);

            await financeRepo.AddAuditLogAsync(new SaasFinancialAuditLog(
                Guid.NewGuid(),
                "LgpdCustomerAnonymization",
                customerId,
                "Anonymized",
                user.Id,
                beforeJson: JsonSerializer.Serialize(new { originalEmail }),
                afterJson: JsonSerializer.Serialize(new { anonymizedName = cust.Name, cust.BillingEmail }),
                reason: "Solicitação LGPD executada preservando histórico contábil.",
                ip,
                utcNow), ct);
            await financeRepo.SaveChangesAsync(ct);

            return Results.Ok(new { success = true, customerId, affectedStores = affectedTenants.Count, anonymizedEmail = cust.BillingEmail });
        });

        master.MapGet("/security/alert-rules", async (
            ApiSecurityGuard guard,
            PitakoSecurityAlertService alertSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Security, PermissionAction.View, ct);
            if (err is not null) return err;

            return Results.Ok(await alertSvc.GetRulesViewAsync(true, null, ct));
        });

        master.MapPut("/security/alert-rules", async (
            SaveSecurityAlertRulesReq req,
            ApiSecurityGuard guard,
            PitakoSecurityAlertService alertSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Security, PermissionAction.Administer, ct);
            if (err is not null) return err;

            var (ok, errorMessage, view) = await alertSvc.SaveRulesAsync(
                true,
                null,
                req,
                user!,
                http.Connection.RemoteIpAddress?.ToString(),
                ct);
            return ok
                ? Results.Ok(view)
                : ApiSecurityGuard.ProblemFromError(Error.Validation("SecurityAlerts.Invalid", errorMessage ?? "Configuração inválida."));
        });

        master.MapPost("/security/alert-rules/test", async (
            ApiSecurityGuard guard,
            PitakoSecurityAlertService alertSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Security, PermissionAction.Administer, ct);
            if (err is not null) return err;

            return Results.Ok(await alertSvc.SendTestAlertAsync(
                true,
                null,
                user!,
                http.Connection.RemoteIpAddress?.ToString(),
                ct));
        });

        master.MapGet("/security/audit-logs", async (
            ApiSecurityGuard guard,
            ISecurityAuditRepository auditRepo,
            ITenantRepository tenantRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.Security, PermissionAction.View, ct);
            if (err is not null) return err;

            var (items, _) = await auditRepo.SearchAsync(page: 1, pageSize: 80, cancellationToken: ct);
            var tenants = (await tenantRepo.ListAllAsync(ct)).ToDictionary(t => t.Id, t => t.TradeName);

            return Results.Ok(items.Select(l => new
            {
                l.Id,
                l.OccurredAtUtc,
                eventType = l.EventType.ToString(),
                scope = l.Scope?.ToString() ?? "System",
                storeName = l.TenantId.HasValue && tenants.TryGetValue(l.TenantId.Value, out var name) ? name : "Plataforma Master",
                l.Email,
                ipAddress = l.IpAddress ?? "127.0.0.1",
                l.ActionDescription,
                l.Succeeded
            }));
        });
    }
}
