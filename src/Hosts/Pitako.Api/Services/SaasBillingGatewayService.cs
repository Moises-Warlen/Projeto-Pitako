using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pitako.Api.Security;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;

namespace Pitako.Api.Services;

public sealed class SaasBillingGatewayService(
    IGlobalSettingRepository settingRepo,
    IWhatsAppSecretProtector secretProtector,
    IClock clock,
    ILogger<SaasBillingGatewayService> logger) : ISaasBillingGateway
{
    public const string GatewaySettingKey = "saas_gateway:config";
    private const string EncryptedPrefix = "pitako-enc:";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient SharedHttp = PitakoUriSafetyValidator.CreateSsrfSafeHttpClient(
        TimeSpan.FromSeconds(15),
        allowLocalAddresses: false);

    private sealed record StoredGatewayConfig(
        string Provider,
        bool Enabled,
        string ApiKey,
        string WebhookSecret,
        bool SandboxMode,
        string? PixKeyFallback);

    public async Task<SaasGatewaySettingsSnapshot> GetSettingsAsync(CancellationToken ct = default)
    {
        var row = await settingRepo.FindByKeyAsync(GatewaySettingKey, ct);
        if (row is null || string.IsNullOrWhiteSpace(row.Value))
            return new SaasGatewaySettingsSnapshot("ManualPix", true, "", "", true, "financeiro@pitako.com.br");

        try
        {
            var cfg = JsonSerializer.Deserialize<StoredGatewayConfig>(row.Value, JsonOpts);
            if (cfg is null)
                return new SaasGatewaySettingsSnapshot("ManualPix", true, "", "", true, "financeiro@pitako.com.br");

            return new SaasGatewaySettingsSnapshot(
                string.IsNullOrWhiteSpace(cfg.Provider) ? "ManualPix" : cfg.Provider,
                cfg.Enabled,
                UnprotectIfNeeded(cfg.ApiKey),
                UnprotectIfNeeded(cfg.WebhookSecret),
                cfg.SandboxMode,
                string.IsNullOrWhiteSpace(cfg.PixKeyFallback) ? "financeiro@pitako.com.br" : cfg.PixKeyFallback);
        }
        catch
        {
            return new SaasGatewaySettingsSnapshot("ManualPix", true, "", "", true, "financeiro@pitako.com.br");
        }
    }

    public async Task SaveSettingsAsync(SaasGatewaySettingsSnapshot input, CancellationToken ct = default)
    {
        var current = await GetSettingsAsync(ct);
        var effectiveApiKey = string.IsNullOrWhiteSpace(input.ApiKey) || input.ApiKey.Contains("••••", StringComparison.Ordinal)
            ? current.ApiKey
            : input.ApiKey.Trim();
        var effectiveSecret = string.IsNullOrWhiteSpace(input.WebhookSecret) || input.WebhookSecret.Contains("••••", StringComparison.Ordinal)
            ? current.WebhookSecret
            : input.WebhookSecret.Trim();

        var stored = new StoredGatewayConfig(
            string.IsNullOrWhiteSpace(input.Provider) ? "ManualPix" : input.Provider.Trim(),
            input.Enabled,
            ProtectIfNonEmpty(effectiveApiKey),
            ProtectIfNonEmpty(effectiveSecret),
            input.SandboxMode,
            string.IsNullOrWhiteSpace(input.PixKeyFallback) ? "financeiro@pitako.com.br" : input.PixKeyFallback.Trim());

        var json = JsonSerializer.Serialize(stored, JsonOpts);
        var existing = await settingRepo.FindByKeyAsync(GatewaySettingKey, ct);
        if (existing is null)
        {
            var rec = new GlobalPlatformSetting(Guid.NewGuid(), GatewaySettingKey, json, "Gateway de Pagamentos SaaS PITAKO", true);
            rec.SetCreatedAudit(clock.UtcNow);
            await settingRepo.AddAsync(rec, ct);
        }
        else
        {
            existing.UpdateValue(json);
        }
        await settingRepo.SaveChangesAsync(ct);
    }

    public async Task<Result<SaasChargeResult>> CreateChargeAsync(
        SaasChargeRequest request,
        SaasGatewaySettingsSnapshot settings,
        CancellationToken cancellationToken = default)
    {
        if (!settings.Enabled)
            return Result.Failure<SaasChargeResult>(Error.Conflict("BillingGateway.Disabled", "Gateway de pagamento SaaS desabilitado nas configurações."));

        var provider = (settings.Provider ?? "ManualPix").Trim();
        if (provider.Equals("Asaas", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            return await CreateAsaasChargeAsync(request, settings, cancellationToken);
        }

        if (provider.Equals("MercadoPago", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            return await CreateMercadoPagoChargeAsync(request, settings, cancellationToken);
        }

        // Emissão interna de cobrança PIX/Link PITAKO quando provedor externo ainda não está com ApiKey configurada.
        var refCode = $"PTK-{request.InvoiceId:N}"[..16].ToUpperInvariant();
        var pixKey = string.IsNullOrWhiteSpace(settings.PixKeyFallback) ? "financeiro@pitako.com.br" : settings.PixKeyFallback.Trim();
        var amountStr = request.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var pixPayload = $"00020126580014BR.GOV.BCB.PIX0136{pixKey}520400005303986540{amountStr.Length:00}{amountStr}5802BR5913PITAKO SAAS6009SAO PAULO62120508{refCode[..8]}6304ABCD";
        var payUrl = $"/master?tab=billing&invoice={request.InvoiceId}";
        return Result.Success(new SaasChargeResult("ManualPix", refCode, payUrl, pixPayload, null));
    }

    public async Task<SaasWebhookVerificationResult> VerifyAndParseWebhookAsync(
        string provider,
        string rawBody,
        IReadOnlyDictionary<string, string> headers,
        SaasGatewaySettingsSnapshot settings,
        CancellationToken ct = default)
    {
        var baseRes = VerifyAndParseWebhook(provider, rawBody, headers, settings);
        if (!baseRes.SignatureValid)
            return baseRes;

        var normProvider = (provider ?? string.Empty).Trim().ToLowerInvariant();
        if (normProvider == "mercadopago" && TryGetHeader(headers, "x-signature", out var sigHeader))
        {
            // Se assinou apenas o manifesto MP (ts=...,v1=...) e não o rawBody inteiro,
            // consulta obrigatoriamente a API oficial do Mercado Pago para obter status e external_reference reais.
            var fullBodySigned = VerifyHmacHex(rawBody, settings.WebhookSecret, sigHeader);
            if (!fullBodySigned)
            {
                if (string.IsNullOrWhiteSpace(baseRes.ExternalChargeId))
                {
                    return new SaasWebhookVerificationResult(
                        false, baseRes.ExternalEventId, baseRes.EventType, false, null, null, null,
                        "Manifesto Mercado Pago sem payment data.id verificável.");
                }

                if (string.IsNullOrWhiteSpace(settings.ApiKey))
                {
                    return new SaasWebhookVerificationResult(
                        false, baseRes.ExternalEventId, baseRes.EventType, false, null, baseRes.ExternalChargeId, null,
                        "MercadoPago ApiKey obrigatória para revalidação autoritativa do webhook.");
                }

                try
                {
                    using var req = new HttpRequestMessage(
                        HttpMethod.Get,
                        $"https://api.mercadopago.com/v1/payments/{Uri.EscapeDataString(baseRes.ExternalChargeId)}");
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
                    using var resp = await SharedHttp.SendAsync(req, ct);
                    if (!resp.IsSuccessStatusCode)
                    {
                        return new SaasWebhookVerificationResult(
                            false, baseRes.ExternalEventId, baseRes.EventType, false, null, baseRes.ExternalChargeId, null,
                            $"Falha ao confirmar pagamento no Mercado Pago (HTTP {(int)resp.StatusCode}).");
                    }

                    var body = await resp.Content.ReadAsStringAsync(ct);
                    using var doc = JsonDocument.Parse(body);
                    var mpRoot = doc.RootElement;
                    var authStatus = TryGetString(mpRoot, "status") ?? string.Empty;
                    var authExtRef = TryGetString(mpRoot, "external_reference");
                    var authMethod = TryGetString(mpRoot, "payment_method_id") ?? baseRes.PaymentMethod;
                    Guid? authInvId = Guid.TryParse(authExtRef, out var invGuid) ? invGuid : null;

                    var confirmed = authStatus.Equals("approved", StringComparison.OrdinalIgnoreCase);
                    var failed = !confirmed && (authStatus.Equals("rejected", StringComparison.OrdinalIgnoreCase) ||
                                                authStatus.Equals("cancelled", StringComparison.OrdinalIgnoreCase));

                    return new SaasWebhookVerificationResult(
                        true,
                        baseRes.ExternalEventId,
                        baseRes.EventType,
                        confirmed,
                        authInvId,
                        baseRes.ExternalChargeId,
                        authMethod,
                        null,
                        failed);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Erro ao reconsultar pagamento Mercado Pago {ChargeId}", baseRes.ExternalChargeId);
                    return new SaasWebhookVerificationResult(
                        false, baseRes.ExternalEventId, baseRes.EventType, false, null, baseRes.ExternalChargeId, null,
                        "Não foi possível confirmar pagamento na API do Mercado Pago.");
                }
            }
        }

        return baseRes;
    }

    public SaasWebhookVerificationResult VerifyAndParseWebhook(
        string provider,
        string rawBody,
        IReadOnlyDictionary<string, string> headers,
        SaasGatewaySettingsSnapshot settings)
    {
        var normProvider = (provider ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(settings.WebhookSecret))
        {
            return new SaasWebhookVerificationResult(
                false, string.Empty, "missing_secret", false, null, null, null,
                "Segredo criptográfico de webhook do gateway SaaS não configurado.");
        }

        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return new SaasWebhookVerificationResult(
                false, string.Empty, "empty_body", false, null, null, null,
                "Corpo do webhook vazio.");
        }

        var signatureValid = normProvider switch
        {
            "asaas" => TryGetHeader(headers, "asaas-access-token", out var asaasToken) &&
                       FixedTimeEqualStrings(asaasToken, settings.WebhookSecret),
            "mercadopago" => VerifyMercadoPagoOrHmacSignature(headers, rawBody, settings.WebhookSecret, clock.UtcNow),
            _ => TryGetHeader(headers, "x-pitako-signature", out var sig) &&
                 VerifyHmacHex(rawBody, settings.WebhookSecret, sig)
        };

        if (!signatureValid)
        {
            return new SaasWebhookVerificationResult(
                false, ComputeSha256(rawBody)[..24], "invalid_signature", false, null, null, null,
                "Assinatura criptográfica do webhook inválida.");
        }

        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            var root = doc.RootElement;

            var eventType = TryGetString(root, "event")
                ?? TryGetString(root, "action")
                ?? TryGetString(root, "type")
                ?? "payment.unknown";

            var extEventId = TryGetString(root, "id")
                ?? TryGetString(root, "eventId")
                ?? ComputeSha256(rawBody);

            Guid? invoiceId = null;
            string? externalChargeId = null;
            string? paymentMethod = null;
            var confirmed = false;
            var failed = false;

            if (root.TryGetProperty("payment", out var payObj) && payObj.ValueKind == JsonValueKind.Object)
            {
                externalChargeId = TryGetString(payObj, "id");
                paymentMethod = TryGetString(payObj, "billingType");
                var extRef = TryGetString(payObj, "externalReference");
                if (Guid.TryParse(extRef, out var parsedInv))
                    invoiceId = parsedInv;
                var pStatus = TryGetString(payObj, "status") ?? string.Empty;
                confirmed = eventType.Contains("CONFIRMED", StringComparison.OrdinalIgnoreCase) ||
                            eventType.Contains("RECEIVED", StringComparison.OrdinalIgnoreCase) ||
                            pStatus.Equals("CONFIRMED", StringComparison.OrdinalIgnoreCase) ||
                            pStatus.Equals("RECEIVED", StringComparison.OrdinalIgnoreCase);
                failed = !confirmed && (
                    eventType.Contains("OVERDUE", StringComparison.OrdinalIgnoreCase) ||
                    eventType.Contains("REFUSED", StringComparison.OrdinalIgnoreCase) ||
                    eventType.Contains("FAILED", StringComparison.OrdinalIgnoreCase) ||
                    pStatus.Equals("OVERDUE", StringComparison.OrdinalIgnoreCase) ||
                    pStatus.Equals("REFUSED", StringComparison.OrdinalIgnoreCase));
            }
            else if (root.TryGetProperty("data", out var dataObj) && dataObj.ValueKind == JsonValueKind.Object)
            {
                externalChargeId = TryGetString(dataObj, "id") ?? TryGetString(dataObj, "chargeId");
                var extRef = TryGetString(dataObj, "external_reference") ?? TryGetString(dataObj, "invoiceId");
                if (Guid.TryParse(extRef, out var parsedInv))
                    invoiceId = parsedInv;
                paymentMethod = TryGetString(dataObj, "payment_method_id") ?? TryGetString(dataObj, "paymentMethod");
                var statusStr = TryGetString(dataObj, "status") ?? eventType;
                confirmed = statusStr.Equals("approved", StringComparison.OrdinalIgnoreCase) ||
                            statusStr.Contains("CONFIRMED", StringComparison.OrdinalIgnoreCase) ||
                            statusStr.Contains("PAID", StringComparison.OrdinalIgnoreCase);
                failed = !confirmed && (
                    statusStr.Equals("rejected", StringComparison.OrdinalIgnoreCase) ||
                    statusStr.Contains("FAILED", StringComparison.OrdinalIgnoreCase) ||
                    statusStr.Contains("REFUSED", StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                if (Guid.TryParse(TryGetString(root, "invoiceId") ?? TryGetString(root, "externalReference"), out var parsedInv))
                    invoiceId = parsedInv;
                externalChargeId = TryGetString(root, "chargeId") ?? TryGetString(root, "paymentId");
                paymentMethod = TryGetString(root, "paymentMethod") ?? "GatewayWebhook";
                var statusStr = TryGetString(root, "status") ?? eventType;
                confirmed = statusStr.Contains("CONFIRMED", StringComparison.OrdinalIgnoreCase) ||
                            statusStr.Contains("PAID", StringComparison.OrdinalIgnoreCase) ||
                            statusStr.Equals("approved", StringComparison.OrdinalIgnoreCase);
                failed = !confirmed && (
                    statusStr.Contains("FAILED", StringComparison.OrdinalIgnoreCase) ||
                    statusStr.Contains("REFUSED", StringComparison.OrdinalIgnoreCase) ||
                    statusStr.Equals("rejected", StringComparison.OrdinalIgnoreCase));
            }

            return new SaasWebhookVerificationResult(
                true,
                extEventId,
                eventType,
                confirmed,
                invoiceId,
                externalChargeId,
                paymentMethod ?? normProvider,
                null,
                failed);
        }
        catch (Exception ex)
        {
            return new SaasWebhookVerificationResult(
                true, ComputeSha256(rawBody)[..24], "malformed_json", false, null, null, null,
                ex.Message);
        }
    }

    private async Task<Result<SaasChargeResult>> CreateAsaasChargeAsync(
        SaasChargeRequest request,
        SaasGatewaySettingsSnapshot settings,
        CancellationToken ct)
    {
        try
        {
            var isCard = string.Equals(request.BillingPaymentMode, "RecurringCreditCard", StringComparison.OrdinalIgnoreCase) &&
                         !string.IsNullOrWhiteSpace(request.RecurringCardTokenId);
            var baseUrl = settings.SandboxMode ? "https://sandbox.asaas.com/api/v3" : "https://api.asaas.com/v3";
            using var msg = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/payments");
            msg.Headers.TryAddWithoutValidation("access_token", settings.ApiKey);
            object payload = isCard
                ? new
                {
                    customer = request.GatewayCustomerId,
                    billingType = "CREDIT_CARD",
                    creditCardToken = request.RecurringCardTokenId,
                    value = request.Amount,
                    dueDate = request.DueDateUtc.ToString("yyyy-MM-dd"),
                    description = request.Description,
                    externalReference = request.InvoiceId.ToString("D")
                }
                : new
                {
                    customer = string.IsNullOrWhiteSpace(request.GatewayCustomerId) ? null : request.GatewayCustomerId,
                    billingType = "UNDEFINED",
                    value = request.Amount,
                    dueDate = request.DueDateUtc.ToString("yyyy-MM-dd"),
                    description = request.Description,
                    externalReference = request.InvoiceId.ToString("D")
                };
            msg.Content = JsonContent.Create(payload);

            using var resp = await SharedHttp.SendAsync(msg, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return Result.Failure<SaasChargeResult>(new Error("BillingGateway.AsaasError", $"Asaas retornou {(int)resp.StatusCode}."));

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var status = TryGetString(root, "status") ?? string.Empty;
            var immediatePaid = isCard && (status.Equals("CONFIRMED", StringComparison.OrdinalIgnoreCase) ||
                                           status.Equals("RECEIVED", StringComparison.OrdinalIgnoreCase));
            return Result.Success(new SaasChargeResult(
                "Asaas",
                TryGetString(root, "id") ?? request.InvoiceId.ToString("N"),
                TryGetString(root, "invoiceUrl"),
                TryGetString(root, "pixQrCodeId"),
                TryGetString(root, "nossoNumero"),
                immediatePaid,
                immediatePaid ? "Cartão Recorrente (Asaas)" : null));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha ao chamar Asaas para fatura {InvoiceId}", request.InvoiceId);
            return Result.Failure<SaasChargeResult>(new Error("BillingGateway.NetworkError", "Não foi possível comunicar com o gateway Asaas."));
        }
    }

    private async Task<Result<SaasChargeResult>> CreateMercadoPagoChargeAsync(
        SaasChargeRequest request,
        SaasGatewaySettingsSnapshot settings,
        CancellationToken ct)
    {
        try
        {
            var isCard = string.Equals(request.BillingPaymentMode, "RecurringCreditCard", StringComparison.OrdinalIgnoreCase) &&
                         !string.IsNullOrWhiteSpace(request.RecurringCardTokenId);
            using var msg = new HttpRequestMessage(HttpMethod.Post, "https://api.mercadopago.com/v1/payments");
            msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
            msg.Headers.TryAddWithoutValidation("X-Idempotency-Key", request.InvoiceId.ToString("D"));
            object payload = isCard
                ? new
                {
                    transaction_amount = request.Amount,
                    description = request.Description,
                    token = request.RecurringCardTokenId,
                    installments = 1,
                    external_reference = request.InvoiceId.ToString("D"),
                    payer = string.IsNullOrWhiteSpace(request.GatewayCustomerId)
                        ? (object)new { email = request.CustomerEmail }
                        : new { id = request.GatewayCustomerId, email = request.CustomerEmail }
                }
                : new
                {
                    transaction_amount = request.Amount,
                    description = request.Description,
                    payment_method_id = "pix",
                    external_reference = request.InvoiceId.ToString("D"),
                    payer = new { email = request.CustomerEmail }
                };
            msg.Content = JsonContent.Create(payload);

            using var resp = await SharedHttp.SendAsync(msg, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return Result.Failure<SaasChargeResult>(new Error("BillingGateway.MercadoPagoError", $"Mercado Pago retornou {(int)resp.StatusCode}."));

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            string? qrCode = null;
            string? ticketUrl = null;
            if (root.TryGetProperty("point_of_interaction", out var poi) &&
                poi.TryGetProperty("transaction_data", out var td))
            {
                qrCode = TryGetString(td, "qr_code");
                ticketUrl = TryGetString(td, "ticket_url");
            }

            var status = TryGetString(root, "status") ?? string.Empty;
            var immediatePaid = isCard && status.Equals("approved", StringComparison.OrdinalIgnoreCase);

            return Result.Success(new SaasChargeResult(
                "MercadoPago",
                root.TryGetProperty("id", out var idEl) ? idEl.ToString() : request.InvoiceId.ToString("N"),
                ticketUrl,
                qrCode,
                null,
                immediatePaid,
                immediatePaid ? "Cartão Recorrente (Mercado Pago)" : null,
                isCard && !immediatePaid ? $"Status cartão: {status}" : null));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha ao chamar Mercado Pago para fatura {InvoiceId}", request.InvoiceId);
            return Result.Failure<SaasChargeResult>(new Error("BillingGateway.NetworkError", "Não foi possível comunicar com o gateway Mercado Pago."));
        }
    }

    public static string ComputeHmacHex(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    internal static bool VerifyMercadoPagoOrHmacSignature(
        IReadOnlyDictionary<string, string> headers,
        string rawBody,
        string secret,
        DateTimeOffset utcNow)
    {
        if (!TryGetHeader(headers, "x-signature", out var sigHeader))
            return false;

        if (VerifyHmacHex(rawBody, secret, sigHeader))
            return true;

        // Formato Mercado Pago "ts=...,v1=..." sobre payload ou template id
        var parts = sigHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? ts = null;
        string? v1 = null;
        foreach (var part in parts)
        {
            if (part.StartsWith("ts=", StringComparison.OrdinalIgnoreCase)) ts = part[3..];
            else if (part.StartsWith("v1=", StringComparison.OrdinalIgnoreCase)) v1 = part[3..];
        }

        if (string.IsNullOrWhiteSpace(v1) || string.IsNullOrWhiteSpace(ts))
            return false;

        // Janela máxima de replay: ±5 minutos (suporta ts em segundos ou milissegundos).
        if (!long.TryParse(ts, out var tsVal))
            return false;
        var tsSeconds = tsVal > 99_999_999_999L ? tsVal / 1000L : tsVal;
        var nowSeconds = utcNow.ToUnixTimeSeconds();
        if (Math.Abs(nowSeconds - tsSeconds) > 300)
            return false;

        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            var dataId = doc.RootElement.TryGetProperty("data", out var d) ? TryGetString(d, "id") : null;
            TryGetHeader(headers, "x-request-id", out var reqId);
            if (!string.IsNullOrWhiteSpace(dataId))
            {
                var manifest = $"id:{dataId};request-id:{reqId};ts:{ts};";
                if (VerifyHmacHex(manifest, secret, v1))
                    return true;
            }
        }
        catch
        {
            // Ignora parse se header era HMAC direto inválido
        }

        return false;
    }

    private static bool VerifyHmacHex(string payload, string secret, string signatureHeader)
    {
        var clean = signatureHeader.Trim();
        if (clean.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
            clean = clean["sha256=".Length..];
        var expected = ComputeHmacHex(payload, secret);
        return FixedTimeEqualStrings(clean.ToLowerInvariant(), expected);
    }

    private static bool FixedTimeEqualStrings(string a, string b)
    {
        var ba = Encoding.UTF8.GetBytes(a ?? string.Empty);
        var bb = Encoding.UTF8.GetBytes(b ?? string.Empty);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    internal static bool TryGetHeader(IReadOnlyDictionary<string, string> headers, string name, out string value)
    {
        foreach (var kv in headers)
        {
            if (kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
            {
                value = kv.Value.Trim();
                return true;
            }
        }
        value = string.Empty;
        return false;
    }

    internal static string? TryGetString(JsonElement el, string prop) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var val) && val.ValueKind != JsonValueKind.Null
            ? val.ToString()
            : null;

    private static string ComputeSha256(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private string ProtectIfNonEmpty(string value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed)) return string.Empty;
        return trimmed.StartsWith(EncryptedPrefix, StringComparison.Ordinal) ? trimmed : EncryptedPrefix + secretProtector.Protect(trimmed);
    }

    private string UnprotectIfNeeded(string value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed)) return string.Empty;
        if (!trimmed.StartsWith(EncryptedPrefix, StringComparison.Ordinal)) return trimmed;
        try { return secretProtector.Unprotect(trimmed[EncryptedPrefix.Length..]); } catch { return string.Empty; }
    }
}
