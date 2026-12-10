using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Pitako.Api.Security;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Orders.Domain;
using Pitako.Modules.Tenants.Domain;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.SharedKernel.Time;

namespace Pitako.Api.Services;

public interface IMercadoPagoTransport
{
    Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct = default);
}

public sealed class SsrfSafeMercadoPagoTransport : IMercadoPagoTransport
{
    private static readonly HttpClient SharedHttp = PitakoUriSafetyValidator.CreateSsrfSafeHttpClient(
        TimeSpan.FromSeconds(15),
        allowLocalAddresses: false);

    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct = default) =>
        SharedHttp.SendAsync(request, ct);
}

public sealed record StoreMercadoPagoConfig(
    bool HasAccessToken,
    string AccessToken,
    string? PublicKey,
    string WebhookSecret,
    string? PointDeviceId,
    bool RequirePaymentBeforeKitchenForOnlineOrders,
    bool AutoOpenCashDrawerOnCashPayment);

public sealed record MpPixCreateResult(
    bool Ok,
    string? PaymentId,
    string? QrCode,
    string? QrCodeBase64,
    string? TicketUrl,
    string Status,
    string? ErrorMessage);

public sealed record MpPixStatusResult(
    bool Found,
    bool IsApproved,
    string Status,
    string? PaymentId,
    string? QrCode,
    string? QrCodeBase64,
    string? TicketUrl,
    string? ErrorMessage);

public sealed record MpCardPaymentResult(
    bool Ok,
    bool IsApproved,
    string Status,
    string? StatusDetail,
    string? PaymentId,
    string? ThreeDsUrl,
    string? ErrorMessage);

public sealed record MpWebhookResolution(
    bool SignatureValid,
    bool AuthoritativeApproved,
    bool FailedOrCancelled,
    string? PaymentId,
    Guid? OrderId,
    Guid? TabId,
    string? Kind,
    string Status,
    string? PaymentMethodId,
    string? ErrorMessage);

public sealed record MpPointDeviceDto(
    string Id,
    string? PosId,
    string? StoreId,
    string? OperatingMode);

public sealed record MpPointIntentCreateResult(
    bool Ok,
    string? IntentId,
    string? DeviceId,
    decimal Amount,
    string PaymentType,
    string Status,
    string? ErrorMessage);

public sealed record MpPointIntentStatusResult(
    bool Found,
    string IntentId,
    string State,
    bool IsApproved,
    bool IsTerminalFailure,
    string? MpPaymentId,
    string? Kind,
    Guid? OrderId,
    string? OrderNumber,
    Guid? TabId,
    decimal Amount,
    string PaymentType,
    string? ErrorMessage);

public sealed class PitakoMercadoPagoService(
    IGlobalSettingRepository settingRepo,
    IWhatsAppSecretProtector secretProtector,
    IMercadoPagoTransport transport,
    IClock clock,
    ILogger<PitakoMercadoPagoService> logger)
{
    public const string EncryptedPrefix = "pitako-enc:";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private sealed class StoredOpsProjection
    {
        public string? MercadoPagoAccessTokenEncrypted { get; set; }
        public string? MercadoPagoPublicKey { get; set; }
        public string? MercadoPagoWebhookSecretEncrypted { get; set; }
        public string? MercadoPagoPointDeviceId { get; set; }
        public bool? RequirePaymentBeforeKitchenForOnlineOrders { get; set; }
        public bool? AutoOpenCashDrawerOnCashPayment { get; set; }
    }

    public sealed class OrderPaymentGateState
    {
        public bool AwaitingPayment { get; set; }
        public string? PaymentId { get; set; }
        public string? QrCode { get; set; }
        public string? QrCodeBase64 { get; set; }
        public string? TicketUrl { get; set; }
        public string? PaymentMethod { get; set; }
        public decimal Amount { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }
    }

    private sealed class PaymentIndexEntry
    {
        public Guid TenantId { get; set; }
        public string Kind { get; set; } = "order";
        public Guid? OrderId { get; set; }
        public string? OrderNumber { get; set; }
        public Guid? TabId { get; set; }
    }

    private sealed class PointIntentIndexEntry
    {
        public Guid TenantId { get; set; }
        public string Kind { get; set; } = "pdv";
        public Guid? OrderId { get; set; }
        public string? OrderNumber { get; set; }
        public Guid? TabId { get; set; }
        public decimal Amount { get; set; }
        public string PaymentType { get; set; } = "credit_card";
        public string DeviceId { get; set; } = string.Empty;
        public string State { get; set; } = "OPEN";
        public bool Confirmed { get; set; }
        public string? MpPaymentId { get; set; }
        public DateTimeOffset CreatedAtUtc { get; set; }
    }

    public string ProtectSecret(string? raw)
    {
        var clean = (raw ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean)) return string.Empty;
        return clean.StartsWith(EncryptedPrefix, StringComparison.Ordinal)
            ? clean
            : EncryptedPrefix + secretProtector.Protect(clean);
    }

    public string UnprotectSecret(string? stored)
    {
        var clean = (stored ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean)) return string.Empty;
        if (!clean.StartsWith(EncryptedPrefix, StringComparison.Ordinal))
            return clean;
        try
        {
            return secretProtector.Unprotect(clean[EncryptedPrefix.Length..]);
        }
        catch
        {
            return string.Empty;
        }
    }

    public async Task<StoreMercadoPagoConfig> GetStoreConfigAsync(Guid tenantId, CancellationToken ct = default)
    {
        var row = await settingRepo.FindByKeyAsync($"store_ops:{tenantId:N}", ct);
        if (row is null || string.IsNullOrWhiteSpace(row.Value))
        {
            return new StoreMercadoPagoConfig(false, string.Empty, null, string.Empty, null, true, true);
        }

        try
        {
            var ops = JsonSerializer.Deserialize<StoredOpsProjection>(row.Value, JsonOpts);
            if (ops is null)
                return new StoreMercadoPagoConfig(false, string.Empty, null, string.Empty, null, true, true);

            var accessToken = UnprotectSecret(ops.MercadoPagoAccessTokenEncrypted);
            var webhookSecret = UnprotectSecret(ops.MercadoPagoWebhookSecretEncrypted);
            return new StoreMercadoPagoConfig(
                !string.IsNullOrWhiteSpace(accessToken),
                accessToken,
                string.IsNullOrWhiteSpace(ops.MercadoPagoPublicKey) ? null : ops.MercadoPagoPublicKey.Trim(),
                webhookSecret,
                string.IsNullOrWhiteSpace(ops.MercadoPagoPointDeviceId) ? null : ops.MercadoPagoPointDeviceId.Trim(),
                ops.RequirePaymentBeforeKitchenForOnlineOrders ?? true,
                ops.AutoOpenCashDrawerOnCashPayment ?? true);
        }
        catch
        {
            return new StoreMercadoPagoConfig(false, string.Empty, null, string.Empty, null, true, true);
        }
    }

    public async Task MarkOrderAwaitingPaymentAsync(
        Guid tenantId,
        Guid orderId,
        string? paymentMethod,
        decimal amount,
        CancellationToken ct = default)
    {
        var key = BuildGateKey(tenantId, orderId);
        var state = await GetOrderGateStateAsync(tenantId, orderId, ct) ?? new OrderPaymentGateState();
        state.AwaitingPayment = true;
        state.PaymentMethod = paymentMethod;
        state.Amount = amount;
        state.UpdatedAtUtc = clock.UtcNow;
        await UpsertSettingAsync(key, JsonSerializer.Serialize(state, JsonOpts), $"Trava pgto online pedido {orderId:N}", ct);
        await settingRepo.SaveChangesAsync(ct);
    }

    public async Task<OrderPaymentGateState?> GetOrderGateStateAsync(Guid tenantId, Guid orderId, CancellationToken ct = default)
    {
        var row = await settingRepo.FindByKeyAsync(BuildGateKey(tenantId, orderId), ct);
        if (row is null || string.IsNullOrWhiteSpace(row.Value))
            return null;
        try
        {
            return JsonSerializer.Deserialize<OrderPaymentGateState>(row.Value, JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    public async Task ClearOrderAwaitingPaymentAsync(Guid tenantId, Guid orderId, string? mpPaymentId = null, CancellationToken ct = default)
    {
        var state = await GetOrderGateStateAsync(tenantId, orderId, ct);
        if (state is null && string.IsNullOrWhiteSpace(mpPaymentId))
            return;
        state ??= new OrderPaymentGateState();
        state.AwaitingPayment = false;
        if (!string.IsNullOrWhiteSpace(mpPaymentId))
            state.PaymentId = mpPaymentId;
        state.UpdatedAtUtc = clock.UtcNow;
        await UpsertSettingAsync(BuildGateKey(tenantId, orderId), JsonSerializer.Serialize(state, JsonOpts), $"Pgto online confirmado pedido {orderId:N}", ct);
        await settingRepo.SaveChangesAsync(ct);
    }

    public async Task<HashSet<Guid>> ListAwaitingPaymentOrderIdsAsync(Guid tenantId, CancellationToken ct = default)
    {
        var prefix = $"mp_order_gate:{tenantId:N}:";
        var rows = await settingRepo.ListByPrefixAsync(prefix, ct);
        var res = new HashSet<Guid>();
        foreach (var row in rows)
        {
            if (row.Key.Length <= prefix.Length) continue;
            if (!Guid.TryParseExact(row.Key[prefix.Length..], "N", out var orderId)) continue;
            try
            {
                var st = JsonSerializer.Deserialize<OrderPaymentGateState>(row.Value, JsonOpts);
                if (st is { AwaitingPayment: true })
                    res.Add(orderId);
            }
            catch { }
        }
        return res;
    }

    public async Task<MpPixCreateResult> CreatePixPaymentForOrderAsync(
        Tenant tenant,
        Order order,
        string? customerEmail,
        string? webhookNotificationUrl,
        CancellationToken ct = default)
    {
        var cfg = await GetStoreConfigAsync(tenant.Id, ct);
        if (!cfg.HasAccessToken)
        {
            return new MpPixCreateResult(false, null, null, null, null, "unconfigured", "Mercado Pago Access Token não configurado na loja.");
        }

        var existing = await GetOrderGateStateAsync(tenant.Id, order.Id, ct);
        if (existing is { PaymentId.Length: > 0, QrCode.Length: > 0 })
        {
            return new MpPixCreateResult(
                true,
                existing.PaymentId,
                existing.QrCode,
                existing.QrCodeBase64,
                existing.TicketUrl,
                "pending",
                null);
        }

        var email = ResolveValidPayerEmail(customerEmail, tenant);
        var extRef = $"{tenant.Id:N}:{order.Id:N}";
        var amount = Math.Round(order.TotalAmount.Amount, 2, MidpointRounding.AwayFromZero);

        var bodyObj = new Dictionary<string, object?>
        {
            ["transaction_amount"] = amount,
            ["description"] = $"{tenant.TradeName} - Pedido {order.OrderNumber}",
            ["payment_method_id"] = "pix",
            ["external_reference"] = extRef,
            ["payer"] = new { email }
        };
        if (!string.IsNullOrWhiteSpace(webhookNotificationUrl) &&
            Uri.TryCreate(webhookNotificationUrl, UriKind.Absolute, out var nu) &&
            nu.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            bodyObj["notification_url"] = nu.ToString();
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.mercadopago.com/v1/payments");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.AccessToken);
            req.Headers.TryAddWithoutValidation("X-Idempotency-Key", $"ptk-pix-{order.Id:N}");
            req.Content = JsonContent.Create(bodyObj);

            using var resp = await transport.SendAsync(req, ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                logger.LogWarning("Mercado Pago PIX falhou ({Status}) para tenant {TenantId} pedido {OrderNumber}", (int)resp.StatusCode, tenant.Id, order.OrderNumber);
                return new MpPixCreateResult(false, null, null, null, null, "error", $"Mercado Pago retornou HTTP {(int)resp.StatusCode}.");
            }

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var paymentId = SaasBillingGatewayService.TryGetString(root, "id");
            var status = SaasBillingGatewayService.TryGetString(root, "status") ?? "pending";
            string? qr = null;
            string? qrBase64 = null;
            string? ticketUrl = null;
            if (root.TryGetProperty("point_of_interaction", out var poi) &&
                poi.TryGetProperty("transaction_data", out var td))
            {
                qr = SaasBillingGatewayService.TryGetString(td, "qr_code");
                qrBase64 = SaasBillingGatewayService.TryGetString(td, "qr_code_base64");
                ticketUrl = SaasBillingGatewayService.TryGetString(td, "ticket_url");
            }

            var gateState = existing ?? new OrderPaymentGateState { AwaitingPayment = cfg.RequirePaymentBeforeKitchenForOnlineOrders, Amount = amount, PaymentMethod = order.PaymentMethod };
            gateState.PaymentId = paymentId;
            gateState.QrCode = qr;
            gateState.QrCodeBase64 = qrBase64;
            gateState.TicketUrl = ticketUrl;
            gateState.UpdatedAtUtc = clock.UtcNow;
            await UpsertSettingAsync(BuildGateKey(tenant.Id, order.Id), JsonSerializer.Serialize(gateState, JsonOpts), $"PIX MP pedido {order.OrderNumber}", ct);

            if (!string.IsNullOrWhiteSpace(paymentId))
            {
                await SavePaymentIndexAsync(tenant.Id, paymentId, new PaymentIndexEntry
                {
                    TenantId = tenant.Id,
                    Kind = "order",
                    OrderId = order.Id,
                    OrderNumber = order.OrderNumber
                }, ct);
            }

            await settingRepo.SaveChangesAsync(ct);
            return new MpPixCreateResult(true, paymentId, qr, qrBase64, ticketUrl, status, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Erro ao criar PIX Mercado Pago para pedido {OrderNumber}", order.OrderNumber);
            return new MpPixCreateResult(false, null, null, null, null, "error", "Falha de comunicação ao gerar PIX no Mercado Pago.");
        }
    }

    public async Task<MpPixStatusResult> CheckOrderPixStatusAsync(Tenant tenant, Order order, CancellationToken ct = default)
    {
        var gate = await GetOrderGateStateAsync(tenant.Id, order.Id, ct);
        if (gate is null || string.IsNullOrWhiteSpace(gate.PaymentId))
            return new MpPixStatusResult(false, order.IsPaymentConfirmed, order.IsPaymentConfirmed ? "approved" : "pending", null, gate?.QrCode, gate?.QrCodeBase64, gate?.TicketUrl, null);

        var cfg = await GetStoreConfigAsync(tenant.Id, ct);
        if (!cfg.HasAccessToken)
            return new MpPixStatusResult(true, order.IsPaymentConfirmed, "unconfigured", gate.PaymentId, gate.QrCode, gate.QrCodeBase64, gate.TicketUrl, "Access Token Mercado Pago ausente.");

        var query = await QueryPaymentAsync(cfg.AccessToken, gate.PaymentId, ct);
        if (!query.Found)
            return new MpPixStatusResult(true, false, query.Status, gate.PaymentId, gate.QrCode, gate.QrCodeBase64, gate.TicketUrl, query.ErrorMessage);

        return new MpPixStatusResult(
            true,
            query.IsApproved,
            query.Status,
            gate.PaymentId,
            gate.QrCode,
            gate.QrCodeBase64,
            gate.TicketUrl,
            null);
    }

    public async Task<MpCardPaymentResult> CreateTokenizedCardPaymentForOrderAsync(
        Tenant tenant,
        Order order,
        string cardToken,
        string? paymentMethodId,
        int installments,
        string? payerEmail,
        string? payerDocNumber,
        string? webhookNotificationUrl,
        CancellationToken ct = default)
    {
        var cfg = await GetStoreConfigAsync(tenant.Id, ct);
        if (!cfg.HasAccessToken)
            return new MpCardPaymentResult(false, false, "unconfigured", null, null, null, "Mercado Pago Access Token não configurado na loja.");

        var cleanToken = (cardToken ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanToken) || cleanToken.Length < 8)
            return new MpCardPaymentResult(false, false, "invalid_token", null, null, null, "Token de cartão inválido.");

        var amount = Math.Round(order.TotalAmount.Amount, 2, MidpointRounding.AwayFromZero);
        var cleanDoc = new string((payerDocNumber ?? string.Empty).Where(char.IsDigit).ToArray());
        var payerObj = cleanDoc.Length is 11 or 14
            ? (object)new
            {
                email = ResolveValidPayerEmail(payerEmail, tenant),
                identification = new { type = cleanDoc.Length == 11 ? "CPF" : "CNPJ", number = cleanDoc }
            }
            : new { email = ResolveValidPayerEmail(payerEmail, tenant) };

        var body = new Dictionary<string, object?>
        {
            ["transaction_amount"] = amount,
            ["token"] = cleanToken,
            ["description"] = $"{tenant.TradeName} - Pedido {order.OrderNumber}",
            ["installments"] = Math.Clamp(installments, 1, 12),
            ["external_reference"] = $"{tenant.Id:N}:{order.Id:N}",
            ["payer"] = payerObj
        };
        if (!string.IsNullOrWhiteSpace(paymentMethodId))
            body["payment_method_id"] = paymentMethodId.Trim();
        if (!string.IsNullOrWhiteSpace(webhookNotificationUrl) &&
            Uri.TryCreate(webhookNotificationUrl, UriKind.Absolute, out var nu) &&
            nu.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            body["notification_url"] = nu.ToString();
        }

        try
        {
            var tokenDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(cleanToken)))[..12].ToLowerInvariant();
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.mercadopago.com/v1/payments");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.AccessToken);
            req.Headers.TryAddWithoutValidation("X-Idempotency-Key", $"ptk-card-{order.Id:N}-{tokenDigest}");
            req.Content = JsonContent.Create(body);

            using var resp = await transport.SendAsync(req, ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                logger.LogWarning("Mercado Pago Cartão falhou ({Status}) para pedido {OrderNumber}", (int)resp.StatusCode, order.OrderNumber);
                return new MpCardPaymentResult(false, false, "error", null, null, null, $"Operadora retornou HTTP {(int)resp.StatusCode}. Verifique os dados do cartão.");
            }

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var paymentId = SaasBillingGatewayService.TryGetString(root, "id");
            var status = SaasBillingGatewayService.TryGetString(root, "status") ?? "pending";
            var statusDetail = SaasBillingGatewayService.TryGetString(root, "status_detail");
            string? threeDsUrl = null;
            if (root.TryGetProperty("three_ds_info", out var tds))
                threeDsUrl = SaasBillingGatewayService.TryGetString(tds, "external_resource_url");

            if (!string.IsNullOrWhiteSpace(paymentId))
            {
                await SavePaymentIndexAsync(tenant.Id, paymentId, new PaymentIndexEntry
                {
                    TenantId = tenant.Id,
                    Kind = "order",
                    OrderId = order.Id,
                    OrderNumber = order.OrderNumber
                }, ct);
                await settingRepo.SaveChangesAsync(ct);
            }

            var approved = status.Equals("approved", StringComparison.OrdinalIgnoreCase);
            return new MpCardPaymentResult(true, approved, status, statusDetail, paymentId, threeDsUrl, approved ? null : $"Status cartão: {status} ({statusDetail ?? "pendente"})");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Erro ao processar cartão tokenizado Mercado Pago para pedido {OrderNumber}", order.OrderNumber);
            return new MpCardPaymentResult(false, false, "error", null, null, null, "Falha de comunicação com o gateway Mercado Pago.");
        }
    }

    public async Task<MpWebhookResolution> VerifyWebhookAndResolveOrderAsync(
        Tenant tenant,
        string rawBody,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken ct = default)
    {
        var cfg = await GetStoreConfigAsync(tenant.Id, ct);
        if (!cfg.HasAccessToken)
            return new MpWebhookResolution(false, false, false, null, null, null, null, "unconfigured", null, "Mercado Pago não configurado nesta loja.");

        if (!string.IsNullOrWhiteSpace(cfg.WebhookSecret))
        {
            var sigValid = SaasBillingGatewayService.VerifyMercadoPagoOrHmacSignature(headers, rawBody, cfg.WebhookSecret, clock.UtcNow);
            if (!sigValid)
                return new MpWebhookResolution(false, false, false, null, null, null, null, "invalid_signature", null, "Assinatura criptográfica inválida.");
        }

        string? paymentId = null;
        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            var root = doc.RootElement;
            if (root.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Object)
                paymentId = SaasBillingGatewayService.TryGetString(dataEl, "id");
            paymentId ??= SaasBillingGatewayService.TryGetString(root, "paymentId");
        }
        catch
        {
            return new MpWebhookResolution(false, false, false, null, null, null, null, "malformed_json", null, "JSON do webhook inválido.");
        }

        if (string.IsNullOrWhiteSpace(paymentId) || !IsSafePaymentIdentifier(paymentId))
            return new MpWebhookResolution(true, false, false, null, null, null, null, "ignored", null, "Webhook sem data.id de pagamento válido.");

        // Reconsulta obrigatória na API oficial do Mercado Pago para confirmar status real e evitar spoofing
        var query = await QueryPaymentAsync(cfg.AccessToken, paymentId, ct);
        if (!query.Found)
            return new MpWebhookResolution(true, false, false, paymentId, null, null, null, query.Status, null, query.ErrorMessage);

        Guid? orderId = null;
        Guid? tabId = null;
        string? kind = "order";

        if (TryParseTenantExternalReference(query.ExternalReference, out var refTenantId, out var refOrderId))
        {
            if (refTenantId != tenant.Id)
                return new MpWebhookResolution(false, false, false, paymentId, null, null, null, "tenant_mismatch", query.PaymentMethodId, "Referência pertence a outro estabelecimento.");
            orderId = refOrderId;
        }
        else
        {
            var idxRow = await settingRepo.FindByKeyAsync(BuildPaymentIndexKey(tenant.Id, paymentId), ct);
            if (idxRow is not null)
            {
                try
                {
                    var idx = JsonSerializer.Deserialize<PaymentIndexEntry>(idxRow.Value, JsonOpts);
                    if (idx is not null && idx.TenantId == tenant.Id)
                    {
                        orderId = idx.OrderId;
                        tabId = idx.TabId;
                        kind = idx.Kind;
                    }
                }
                catch { }
            }
        }

        var failed = query.Status.Equals("rejected", StringComparison.OrdinalIgnoreCase) ||
                     query.Status.Equals("cancelled", StringComparison.OrdinalIgnoreCase);

        return new MpWebhookResolution(
            true,
            query.IsApproved,
            failed,
            paymentId,
            orderId,
            tabId,
            kind,
            query.Status,
            query.PaymentMethodId,
            null);
    }

    public async Task<(bool Ok, IReadOnlyList<MpPointDeviceDto> Devices, string? ErrorMessage)> ListPointDevicesAsync(
        Guid tenantId,
        CancellationToken ct = default)
    {
        var cfg = await GetStoreConfigAsync(tenantId, ct);
        if (!cfg.HasAccessToken)
            return (false, [], "Configure o Mercado Pago Access Token da loja antes de buscar maquininhas Point.");

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.mercadopago.com/point/integration-api/devices?limit=50");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.AccessToken);
            using var resp = await transport.SendAsync(req, ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return (false, [], $"Mercado Pago Point retornou HTTP {(int)resp.StatusCode}.");

            using var doc = JsonDocument.Parse(raw);
            var list = new List<MpPointDeviceDto>();
            if (doc.RootElement.TryGetProperty("devices", out var devs) && devs.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in devs.EnumerateArray())
                {
                    var id = SaasBillingGatewayService.TryGetString(d, "id");
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    list.Add(new MpPointDeviceDto(
                        id,
                        SaasBillingGatewayService.TryGetString(d, "pos_id"),
                        SaasBillingGatewayService.TryGetString(d, "store_id"),
                        SaasBillingGatewayService.TryGetString(d, "operating_mode")));
                }
            }
            return (true, list, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Erro ao listar dispositivos Point do tenant {TenantId}", tenantId);
            return (false, [], "Não foi possível consultar dispositivos Mercado Pago Point.");
        }
    }

    public async Task<MpPointIntentCreateResult> CreatePointPaymentIntentAsync(
        Tenant tenant,
        string? deviceIdOverride,
        decimal amount,
        string paymentType,
        string? description,
        string kind,
        Guid? orderId,
        string? orderNumber,
        Guid? tabId,
        CancellationToken ct = default)
    {
        if (amount <= 0)
            return new MpPointIntentCreateResult(false, null, null, amount, paymentType, "invalid_amount", "Valor da cobrança deve ser maior que zero.");

        var cfg = await GetStoreConfigAsync(tenant.Id, ct);
        if (!cfg.HasAccessToken)
            return new MpPointIntentCreateResult(false, null, null, amount, paymentType, "unconfigured", "Mercado Pago Access Token não configurado na loja.");

        var deviceId = !string.IsNullOrWhiteSpace(deviceIdOverride) ? deviceIdOverride.Trim() : cfg.PointDeviceId;
        if (string.IsNullOrWhiteSpace(deviceId))
            return new MpPointIntentCreateResult(false, null, null, amount, paymentType, "missing_device", "Nenhuma maquininha Point selecionada em /admin -> Configurações.");

        var cents = (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero);
        var normType = NormalizePointPaymentType(paymentType);
        object paymentNode = normType switch
        {
            "debit_card" => new { type = "debit_card" },
            "qr" => new { type = "qr" },
            _ => new { type = "credit_card", installments = 1, installments_cost = "seller" }
        };

        var extRef = orderId.HasValue
            ? $"{tenant.Id:N}:{orderId.Value:N}"
            : tabId.HasValue
                ? $"{tenant.Id:N}:tab:{tabId.Value:N}"
                : $"{tenant.Id:N}:pdv:{clock.UtcNow.ToUnixTimeMilliseconds()}";

        var payload = new
        {
            amount = cents,
            description = string.IsNullOrWhiteSpace(description) ? $"{tenant.TradeName} - Cobrança" : description.Trim(),
            payment = paymentNode,
            additional_info = new
            {
                external_reference = extRef,
                print_on_terminal = false
            }
        };

        try
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Post,
                $"https://api.mercadopago.com/point/integration-api/devices/{Uri.EscapeDataString(deviceId)}/payment-intents");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.AccessToken);
            req.Headers.TryAddWithoutValidation("X-Idempotency-Key", $"ptk-point-{tenant.Id:N}-{clock.UtcNow.ToUnixTimeMilliseconds()}");
            req.Content = JsonContent.Create(payload);

            using var resp = await transport.SendAsync(req, ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                logger.LogWarning("MP Point Intent falhou ({Status}) para device {DeviceId}", (int)resp.StatusCode, deviceId);
                return new MpPointIntentCreateResult(false, null, deviceId, amount, normType, "error", $"Maquininha Point retornou HTTP {(int)resp.StatusCode}. Verifique se a maquininha está em modo PDV.");
            }

            using var doc = JsonDocument.Parse(raw);
            var intentId = SaasBillingGatewayService.TryGetString(doc.RootElement, "id");
            var state = SaasBillingGatewayService.TryGetString(doc.RootElement, "state") ?? "OPEN";
            if (string.IsNullOrWhiteSpace(intentId))
                return new MpPointIntentCreateResult(false, null, deviceId, amount, normType, "error", "Resposta da Point sem id de intenção.");

            var idx = new PointIntentIndexEntry
            {
                TenantId = tenant.Id,
                Kind = kind,
                OrderId = orderId,
                OrderNumber = orderNumber,
                TabId = tabId,
                Amount = amount,
                PaymentType = normType,
                DeviceId = deviceId,
                State = state,
                CreatedAtUtc = clock.UtcNow
            };
            await UpsertSettingAsync(BuildPointIndexKey(tenant.Id, intentId), JsonSerializer.Serialize(idx, JsonOpts), $"MP Point Intent {intentId}", ct);
            await settingRepo.SaveChangesAsync(ct);

            return new MpPointIntentCreateResult(true, intentId, deviceId, amount, normType, state, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Erro ao enviar cobrança para maquininha Point {DeviceId}", deviceId);
            return new MpPointIntentCreateResult(false, null, deviceId, amount, normType, "error", "Erro de rede ao comunicar com a maquininha Mercado Pago Point.");
        }
    }

    public async Task<MpPointIntentStatusResult> GetPointPaymentIntentStatusAsync(
        Guid tenantId,
        string intentId,
        CancellationToken ct = default)
    {
        var idxRow = await settingRepo.FindByKeyAsync(BuildPointIndexKey(tenantId, intentId), ct);
        if (idxRow is null || string.IsNullOrWhiteSpace(idxRow.Value))
            return new MpPointIntentStatusResult(false, intentId, "NOT_FOUND", false, false, null, null, null, null, null, 0m, "credit_card", "Cobrança Point não encontrada para esta loja.");

        PointIntentIndexEntry? idx = null;
        try { idx = JsonSerializer.Deserialize<PointIntentIndexEntry>(idxRow.Value, JsonOpts); } catch { }
        if (idx is null || idx.TenantId != tenantId)
            return new MpPointIntentStatusResult(false, intentId, "NOT_FOUND", false, false, null, null, null, null, null, 0m, "credit_card", "Cobrança Point não pertence a esta loja.");

        if (idx.Confirmed)
        {
            return new MpPointIntentStatusResult(true, intentId, "FINISHED", true, false, idx.MpPaymentId, idx.Kind, idx.OrderId, idx.OrderNumber, idx.TabId, idx.Amount, idx.PaymentType, null);
        }

        var cfg = await GetStoreConfigAsync(tenantId, ct);
        if (!cfg.HasAccessToken)
            return new MpPointIntentStatusResult(true, intentId, idx.State, false, false, idx.MpPaymentId, idx.Kind, idx.OrderId, idx.OrderNumber, idx.TabId, idx.Amount, idx.PaymentType, "Access Token ausente.");

        try
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://api.mercadopago.com/point/integration-api/payment-intents/{Uri.EscapeDataString(intentId)}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.AccessToken);

            using var resp = await transport.SendAsync(req, ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return new MpPointIntentStatusResult(true, intentId, idx.State, false, false, idx.MpPaymentId, idx.Kind, idx.OrderId, idx.OrderNumber, idx.TabId, idx.Amount, idx.PaymentType, $"Point HTTP {(int)resp.StatusCode}");

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var state = (SaasBillingGatewayService.TryGetString(root, "state") ?? idx.State).ToUpperInvariant();
            string? mpPaymentId = null;
            if (root.TryGetProperty("payment", out var payEl) && payEl.ValueKind == JsonValueKind.Object)
                mpPaymentId = SaasBillingGatewayService.TryGetString(payEl, "id");

            var isApproved = false;
            if (state == "FINISHED")
            {
                if (!string.IsNullOrWhiteSpace(mpPaymentId))
                {
                    var payQuery = await QueryPaymentAsync(cfg.AccessToken, mpPaymentId, ct);
                    isApproved = payQuery.IsApproved;
                }
                else
                {
                    isApproved = true;
                }
            }

            var isFailure = state is "CANCELED" or "CANCELLED" or "ABANDONED" or "ERROR";
            idx.State = state;
            idx.MpPaymentId = mpPaymentId ?? idx.MpPaymentId;
            if (isApproved) idx.Confirmed = true;
            await UpsertSettingAsync(BuildPointIndexKey(tenantId, intentId), JsonSerializer.Serialize(idx, JsonOpts), $"MP Point Intent {intentId}", ct);
            await settingRepo.SaveChangesAsync(ct);

            return new MpPointIntentStatusResult(
                true,
                intentId,
                state,
                isApproved,
                isFailure,
                idx.MpPaymentId,
                idx.Kind,
                idx.OrderId,
                idx.OrderNumber,
                idx.TabId,
                idx.Amount,
                idx.PaymentType,
                isFailure ? $"Transação Point encerrada: {state}" : null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Erro ao consultar status Point intent {IntentId}", intentId);
            return new MpPointIntentStatusResult(true, intentId, idx.State, false, false, idx.MpPaymentId, idx.Kind, idx.OrderId, idx.OrderNumber, idx.TabId, idx.Amount, idx.PaymentType, "Falha de comunicação com Mercado Pago Point.");
        }
    }

    public async Task MarkPointIntentConfirmedAsync(Guid tenantId, string intentId, CancellationToken ct = default)
    {
        var idxRow = await settingRepo.FindByKeyAsync(BuildPointIndexKey(tenantId, intentId), ct);
        if (idxRow is null || string.IsNullOrWhiteSpace(idxRow.Value)) return;
        try
        {
            var idx = JsonSerializer.Deserialize<PointIntentIndexEntry>(idxRow.Value, JsonOpts);
            if (idx is null || idx.TenantId != tenantId || idx.Confirmed) return;
            idx.Confirmed = true;
            idx.State = "FINISHED";
            idxRow.UpdateValue(JsonSerializer.Serialize(idx, JsonOpts));
            await settingRepo.SaveChangesAsync(ct);
        }
        catch { }
    }

    private sealed record MpPaymentQueryResult(bool Found, bool IsApproved, string Status, string? ExternalReference, string? PaymentMethodId, string? ErrorMessage);

    private async Task<MpPaymentQueryResult> QueryPaymentAsync(string accessToken, string paymentId, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://api.mercadopago.com/v1/payments/{Uri.EscapeDataString(paymentId)}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await transport.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return new MpPaymentQueryResult(false, false, "error", null, null, $"HTTP {(int)resp.StatusCode} ao consultar pagamento.");

            var raw = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var status = SaasBillingGatewayService.TryGetString(root, "status") ?? "pending";
            var extRef = SaasBillingGatewayService.TryGetString(root, "external_reference");
            var pm = SaasBillingGatewayService.TryGetString(root, "payment_method_id");
            return new MpPaymentQueryResult(true, status.Equals("approved", StringComparison.OrdinalIgnoreCase), status, extRef, pm, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Erro ao consultar pagamento {PaymentId} no Mercado Pago", paymentId);
            return new MpPaymentQueryResult(false, false, "error", null, null, "Erro de rede ao consultar pagamento.");
        }
    }

    private Task SavePaymentIndexAsync(Guid tenantId, string paymentId, PaymentIndexEntry entry, CancellationToken ct) =>
        UpsertSettingAsync(BuildPaymentIndexKey(tenantId, paymentId), JsonSerializer.Serialize(entry, JsonOpts), $"Índice MP Payment {paymentId}", ct);

    private async Task UpsertSettingAsync(string key, string value, string description, CancellationToken ct)
    {
        var existing = await settingRepo.FindByKeyAsync(key, ct);
        if (existing is null)
        {
            var item = new GlobalPlatformSetting(Guid.NewGuid(), key, value, description, true);
            item.SetCreatedAudit(clock.UtcNow);
            await settingRepo.AddAsync(item, ct);
        }
        else
        {
            existing.UpdateValue(value);
        }
    }

    private static string BuildGateKey(Guid tenantId, Guid orderId) => $"mp_order_gate:{tenantId:N}:{orderId:N}";
    private static string BuildPaymentIndexKey(Guid tenantId, string paymentId) => $"mp_payment_idx:{tenantId:N}:{paymentId.Trim()}";
    private static string BuildPointIndexKey(Guid tenantId, string intentId) => $"mp_point_idx:{tenantId:N}:{intentId.Trim()}";

    private static string NormalizePointPaymentType(string? paymentType)
    {
        var n = (paymentType ?? string.Empty).Trim().ToLowerInvariant();
        if (n.Contains("deb", StringComparison.Ordinal)) return "debit_card";
        if (n.Contains("pix", StringComparison.Ordinal) || n == "qr") return "qr";
        return "credit_card";
    }

    private static bool TryParseTenantExternalReference(string? extRef, out Guid tenantId, out Guid orderId)
    {
        tenantId = Guid.Empty;
        orderId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(extRef)) return false;
        var parts = extRef.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 2 &&
               Guid.TryParseExact(parts[0], "N", out tenantId) &&
               Guid.TryParseExact(parts[1], "N", out orderId);
    }

    private static string ResolveValidPayerEmail(string? rawEmail, Tenant tenant)
    {
        var clean = (rawEmail ?? string.Empty).Trim();
        if (clean.Contains('@', StringComparison.Ordinal) && clean.Contains('.', StringComparison.Ordinal))
            return clean;
        var tEmail = (tenant.ContactEmail ?? string.Empty).Trim();
        if (tEmail.Contains('@', StringComparison.Ordinal) && tEmail.Contains('.', StringComparison.Ordinal))
            return tEmail;
        return "pagamentos@pitako.app";
    }

    private static bool IsSafePaymentIdentifier(string value)
    {
        var v = value.Trim();
        if (v.Length is < 3 or > 64) return false;
        foreach (var ch in v)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '-' && ch != '_')
                return false;
        }
        return true;
    }
}
