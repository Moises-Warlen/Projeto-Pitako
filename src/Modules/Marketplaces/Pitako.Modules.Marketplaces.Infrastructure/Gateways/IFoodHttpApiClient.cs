using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pitako.Modules.Marketplaces.Application.Abstractions;
using Pitako.Modules.Marketplaces.Domain;
using Pitako.SharedKernel.Results;

namespace Pitako.Modules.Marketplaces.Infrastructure.Gateways;

/// <summary>
/// Implementação oficial HTTP da Merchant API do iFood (https://merchant-api.ifood.com.br):
/// OAuth2 client_credentials com cache de token, leitura de merchants autorizados,
/// polling/acknowledgment de eventos, hidratação completa de pedidos e ações de ciclo de vida.
/// </summary>
public sealed class IFoodHttpApiClient : IIFoodPlatformClient
{
    public const string DefaultBaseUrl = "https://merchant-api.ifood.com.br";

    private sealed record CachedToken(string AccessToken, DateTimeOffset ExpiresAtUtc);

    private readonly Func<HttpClient> _httpFactory;
    private readonly string _baseUrl;
    private readonly ConcurrentDictionary<string, CachedToken> _tokenCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _tokenLocks = new(StringComparer.Ordinal);

    public IFoodHttpApiClient(Func<HttpClient> httpFactory, string? baseUrl = null)
    {
        _httpFactory = httpFactory ?? throw new ArgumentNullException(nameof(httpFactory));
        _baseUrl = string.IsNullOrWhiteSpace(baseUrl)
            ? DefaultBaseUrl
            : baseUrl.Trim().TrimEnd('/');
    }

    public Task<Result<string>> AuthenticateAsync(string clientId, string clientSecret, CancellationToken cancellationToken = default) =>
        GetOrRefreshAccessTokenAsync(clientId, clientSecret, forceRefresh: true, cancellationToken);

    public async Task<Result<IReadOnlyList<IFoodMerchantSummary>>> ListMerchantsAsync(
        string clientId,
        string clientSecret,
        CancellationToken cancellationToken = default)
    {
        var tokenRes = await GetOrRefreshAccessTokenAsync(clientId, clientSecret, forceRefresh: false, cancellationToken);
        if (tokenRes.IsFailure)
            return Result.Failure<IReadOnlyList<IFoodMerchantSummary>>(tokenRes.Error);

        using var req = CreateAuthorizedRequest(HttpMethod.Get, "/merchant/v1.0/merchants", tokenRes.Value);
        using var client = _httpFactory();
        using var resp = await client.SendAsync(req, cancellationToken);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);

        if (!resp.IsSuccessStatusCode)
        {
            return Result.Failure<IReadOnlyList<IFoodMerchantSummary>>(BuildHttpError("IFood.ListMerchantsFailed", resp.StatusCode, body));
        }

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "[]" : body);
            var list = new List<IFoodMerchantSummary>();
            var arr = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray()
                : doc.RootElement.TryGetProperty("merchants", out var mProp) && mProp.ValueKind == JsonValueKind.Array
                    ? mProp.EnumerateArray()
                    : Enumerable.Empty<JsonElement>();

            foreach (var elem in arr)
            {
                var id = ReadStr(elem, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;
                var name = ReadStr(elem, "name") ?? ReadStr(elem, "corporateName") ?? id;
                var corp = ReadStr(elem, "corporateName");
                var status = ReadStr(elem, "status");
                list.Add(new IFoodMerchantSummary(id, name, corp, status));
            }

            return Result.Success<IReadOnlyList<IFoodMerchantSummary>>(list);
        }
        catch (JsonException ex)
        {
            return Result.Failure<IReadOnlyList<IFoodMerchantSummary>>(Error.Validation("IFood.InvalidMerchantsJson", ex.Message));
        }
    }

    public async Task<Result<IFoodMerchantSummary>> GetMerchantByIdAsync(
        string clientId,
        string clientSecret,
        string merchantId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(merchantId))
            return Result.Failure<IFoodMerchantSummary>(Error.Validation("IFood.MerchantRequired", "Merchant ID é obrigatório."));

        var tokenRes = await GetOrRefreshAccessTokenAsync(clientId, clientSecret, forceRefresh: false, cancellationToken);
        if (tokenRes.IsFailure)
            return Result.Failure<IFoodMerchantSummary>(tokenRes.Error);

        using var req = CreateAuthorizedRequest(HttpMethod.Get, $"/merchant/v1.0/merchants/{Uri.EscapeDataString(merchantId.Trim())}", tokenRes.Value);
        using var client = _httpFactory();
        using var resp = await client.SendAsync(req, cancellationToken);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);

        if (!resp.IsSuccessStatusCode)
            return Result.Failure<IFoodMerchantSummary>(BuildHttpError("IFood.GetMerchantFailed", resp.StatusCode, body));

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            var root = doc.RootElement;
            var id = ReadStr(root, "id") ?? merchantId.Trim();
            var name = ReadStr(root, "name") ?? ReadStr(root, "corporateName") ?? id;
            var corp = ReadStr(root, "corporateName");
            var status = ReadStr(root, "status");
            return Result.Success(new IFoodMerchantSummary(id, name, corp, status));
        }
        catch (JsonException ex)
        {
            return Result.Failure<IFoodMerchantSummary>(Error.Validation("IFood.InvalidMerchantJson", ex.Message));
        }
    }

    public async Task<Result<IReadOnlyList<IFoodPolledEvent>>> PollEventsAsync(
        string clientId,
        string clientSecret,
        IReadOnlyList<string>? merchantIds = null,
        CancellationToken cancellationToken = default)
    {
        var tokenRes = await GetOrRefreshAccessTokenAsync(clientId, clientSecret, forceRefresh: false, cancellationToken);
        if (tokenRes.IsFailure)
            return Result.Failure<IReadOnlyList<IFoodPolledEvent>>(tokenRes.Error);

        using var req = CreateAuthorizedRequest(HttpMethod.Get, "/events/v1.0/events:polling", tokenRes.Value);
        if (merchantIds is { Count: > 0 })
        {
            req.Headers.TryAddWithoutValidation("x-polling-merchants", string.Join(",", merchantIds.Where(m => !string.IsNullOrWhiteSpace(m))));
        }

        using var client = _httpFactory();
        using var resp = await client.SendAsync(req, cancellationToken);
        if (resp.StatusCode == HttpStatusCode.NoContent)
            return Result.Success<IReadOnlyList<IFoodPolledEvent>>([]);

        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (!resp.IsSuccessStatusCode)
            return Result.Failure<IReadOnlyList<IFoodPolledEvent>>(BuildHttpError("IFood.PollingFailed", resp.StatusCode, body));

        if (string.IsNullOrWhiteSpace(body))
            return Result.Success<IReadOnlyList<IFoodPolledEvent>>([]);

        try
        {
            using var doc = JsonDocument.Parse(body);
            var events = ParseEventsFromJsonElement(doc.RootElement);
            return Result.Success<IReadOnlyList<IFoodPolledEvent>>(events);
        }
        catch (JsonException ex)
        {
            return Result.Failure<IReadOnlyList<IFoodPolledEvent>>(Error.Validation("IFood.InvalidPollingJson", ex.Message));
        }
    }

    public async Task<Result> AcknowledgeEventsAsync(
        string clientId,
        string clientSecret,
        IReadOnlyList<string> eventIds,
        CancellationToken cancellationToken = default)
    {
        var ids = eventIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Take(100).ToList();
        if (ids.Count == 0)
            return Result.Success();

        var tokenRes = await GetOrRefreshAccessTokenAsync(clientId, clientSecret, forceRefresh: false, cancellationToken);
        if (tokenRes.IsFailure)
            return Result.Failure(tokenRes.Error);

        var arrayPayload = ids.Select(id => new { id }).ToArray();
        using var req = CreateAuthorizedRequest(HttpMethod.Post, "/events/v1.0/events/acknowledgment", tokenRes.Value);
        req.Content = JsonContent.Create(arrayPayload);

        using var client = _httpFactory();
        using var resp = await client.SendAsync(req, cancellationToken);
        if (resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.Accepted)
            return Result.Success();

        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        return Result.Failure(BuildHttpError("IFood.AckFailed", resp.StatusCode, body));
    }

    public async Task<Result<IFoodOrderHydrationDto>> GetOrderDetailsAsync(
        string clientId,
        string clientSecret,
        string orderId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(orderId))
            return Result.Failure<IFoodOrderHydrationDto>(Error.Validation("IFood.OrderIdRequired", "OrderId é obrigatório."));

        var tokenRes = await GetOrRefreshAccessTokenAsync(clientId, clientSecret, forceRefresh: false, cancellationToken);
        if (tokenRes.IsFailure)
            return Result.Failure<IFoodOrderHydrationDto>(tokenRes.Error);

        using var req = CreateAuthorizedRequest(HttpMethod.Get, $"/order/v1.0/orders/{Uri.EscapeDataString(orderId.Trim())}", tokenRes.Value);
        using var client = _httpFactory();
        using var resp = await client.SendAsync(req, cancellationToken);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);

        if (!resp.IsSuccessStatusCode)
            return Result.Failure<IFoodOrderHydrationDto>(BuildHttpError("IFood.OrderFetchFailed", resp.StatusCode, body));

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            var extId = ReadStr(root, "id") ?? orderId.Trim();
            var displayId = ReadStr(root, "displayId") ?? (extId.Length > 4 ? extId[^4..] : extId);
            var orderType = (ReadStr(root, "orderType") ?? "DELIVERY").ToUpperInvariant();
            var deliveredBy = root.TryGetProperty("delivery", out var delEl) ? ReadStr(delEl, "deliveredBy") : null;

            var fulfillment = orderType is "TAKEOUT" or "PICKUP"
                ? MarketplaceFulfillmentKind.CounterPickup
                : string.Equals(deliveredBy, "MERCHANT", StringComparison.OrdinalIgnoreCase)
                    ? MarketplaceFulfillmentKind.StoreOwnDelivery
                    : MarketplaceFulfillmentKind.PartnerDelivery;

            var customerName = "Cliente iFood";
            string? customerPhone = null;
            if (root.TryGetProperty("customer", out var custEl) && custEl.ValueKind == JsonValueKind.Object)
            {
                customerName = ReadStr(custEl, "name") ?? customerName;
                if (custEl.TryGetProperty("phone", out var phEl) && phEl.ValueKind == JsonValueKind.Object)
                {
                    var phoneNum = ReadStr(phEl, "number");
                    var localizer = ReadStr(phEl, "localizer");
                    customerPhone = !string.IsNullOrWhiteSpace(localizer) && !string.IsNullOrWhiteSpace(phoneNum)
                        ? $"{phoneNum} (Localizador: {localizer})"
                        : phoneNum;
                }
            }

            string? addressSummary = null;
            if (root.TryGetProperty("delivery", out var deliveryEl) &&
                deliveryEl.ValueKind == JsonValueKind.Object &&
                deliveryEl.TryGetProperty("deliveryAddress", out var addrEl) &&
                addrEl.ValueKind == JsonValueKind.Object)
            {
                addressSummary = ReadStr(addrEl, "formattedAddress");
                if (string.IsNullOrWhiteSpace(addressSummary))
                {
                    var street = ReadStr(addrEl, "streetName");
                    var number = ReadStr(addrEl, "streetNumber");
                    var neighborhood = ReadStr(addrEl, "neighborhood");
                    var city = ReadStr(addrEl, "city");
                    var parts = new[] { street, number, neighborhood, city }.Where(s => !string.IsNullOrWhiteSpace(s));
                    addressSummary = string.Join(", ", parts);
                }

                var comp = ReadStr(addrEl, "complement");
                var refPt = ReadStr(addrEl, "reference");
                if (!string.IsNullOrWhiteSpace(comp))
                    addressSummary = $"{addressSummary} ({comp})";
                if (!string.IsNullOrWhiteSpace(refPt))
                    addressSummary = $"{addressSummary} · Ref: {refPt}";
            }

            decimal deliveryFee = 0m;
            decimal discount = 0m;
            decimal totalAmount = 0m;
            if (root.TryGetProperty("total", out var totalEl) && totalEl.ValueKind == JsonValueKind.Object)
            {
                deliveryFee = ReadDecimal(totalEl, "deliveryFee");
                discount = ReadDecimal(totalEl, "benefits");
                totalAmount = ReadDecimal(totalEl, "orderAmount");
            }

            string? paymentLabel = null;
            if (root.TryGetProperty("payments", out var payEl) &&
                payEl.ValueKind == JsonValueKind.Object &&
                payEl.TryGetProperty("methods", out var methodsEl) &&
                methodsEl.ValueKind == JsonValueKind.Array)
            {
                var methodLabels = new List<string>();
                foreach (var m in methodsEl.EnumerateArray())
                {
                    var methodName = ReadStr(m, "method") ?? "ONLINE";
                    var prepaid = m.TryGetProperty("prepaid", out var preEl) && preEl.ValueKind == JsonValueKind.True;
                    var changeFor = m.TryGetProperty("cash", out var cashEl) && cashEl.ValueKind == JsonValueKind.Object
                        ? ReadDecimal(cashEl, "changeFor")
                        : 0m;
                    var tag = methodName.ToUpperInvariant() switch
                    {
                        "CREDIT" => "Crédito",
                        "DEBIT" => "Débito",
                        "PIX" => "PIX",
                        "CASH" => changeFor > 0 ? $"Dinheiro (Troco p/ R$ {changeFor:0.00})" : "Dinheiro",
                        "MEAL_VOUCHER" or "FOOD_VOUCHER" => "Vale-Refeição",
                        _ => methodName
                    };
                    methodLabels.Add(prepaid ? $"{tag} (Pago Online iFood)" : $"{tag} (Cobrar na Entrega)");
                }
                if (methodLabels.Count > 0)
                    paymentLabel = $"iFood · {string.Join(" + ", methodLabels)}";
            }

            var items = new List<MarketplaceNormalizedOrderItem>();
            if (root.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var itemEl in itemsEl.EnumerateArray())
                {
                    var sku = ReadStr(itemEl, "externalCode") ?? ReadStr(itemEl, "id") ?? "IF-ITEM";
                    var name = ReadStr(itemEl, "name") ?? "Item iFood";
                    var qty = Math.Max(1, (int)ReadDecimal(itemEl, "quantity", 1m));
                    var unitPrice = ReadDecimal(itemEl, "unitPrice");
                    var totalPrice = ReadDecimal(itemEl, "totalPrice");
                    var effectiveUnit = totalPrice > 0 ? Math.Round(totalPrice / qty, 2) : unitPrice;
                    var obs = ReadStr(itemEl, "observations");

                    var optionsParts = new List<string>();
                    if (itemEl.TryGetProperty("options", out var optsEl) && optsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var opt in optsEl.EnumerateArray())
                        {
                            var optName = ReadStr(opt, "name");
                            var optQty = Math.Max(1, (int)ReadDecimal(opt, "quantity", 1m));
                            if (!string.IsNullOrWhiteSpace(optName))
                                optionsParts.Add(optQty > 1 ? $"+ {optQty}x {optName}" : $"+ {optName}");
                        }
                    }

                    var customSummary = optionsParts.Count > 0 ? string.Join(", ", optionsParts) : "Padrão iFood";
                    items.Add(new MarketplaceNormalizedOrderItem(sku, name, qty, Math.Max(0m, effectiveUnit), customSummary, obs));
                }
            }

            if (items.Count == 0)
            {
                var fallbackAmount = Math.Max(0m, totalAmount - deliveryFee);
                items.Add(new MarketplaceNormalizedOrderItem("IF-ORDER", $"Pedido iFood #{displayId}", 1, fallbackAmount, "Resumo iFood"));
            }

            return Result.Success(new IFoodOrderHydrationDto(
                extId,
                displayId,
                fulfillment,
                customerName,
                customerPhone,
                addressSummary,
                paymentLabel ?? "iFood Online",
                Math.Max(0m, deliveryFee),
                Math.Max(0m, discount),
                Math.Max(0m, totalAmount),
                items,
                body));
        }
        catch (JsonException ex)
        {
            return Result.Failure<IFoodOrderHydrationDto>(Error.Validation("IFood.InvalidOrderJson", ex.Message));
        }
    }

    public async Task<Result<string>> ExecuteOrderStatusTransitionAsync(
        string clientId,
        string clientSecret,
        string orderId,
        string actionName,
        string? cancellationReason = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(orderId))
            return Result.Failure<string>(Error.Validation("IFood.OrderIdRequired", "ExternalOrderId do iFood é obrigatório."));

        var tokenRes = await GetOrRefreshAccessTokenAsync(clientId, clientSecret, forceRefresh: false, cancellationToken);
        if (tokenRes.IsFailure)
            return Result.Failure<string>(tokenRes.Error);

        var escapedId = Uri.EscapeDataString(orderId.Trim());
        var normalizedAction = actionName.Trim().ToLowerInvariant();
        var path = normalizedAction switch
        {
            "confirm" => $"/order/v1.0/orders/{escapedId}/confirm",
            "startpreparation" => $"/order/v1.0/orders/{escapedId}/startPreparation",
            "readytopickup" => $"/order/v1.0/orders/{escapedId}/readyToPickup",
            "dispatch" => $"/order/v1.0/orders/{escapedId}/dispatch",
            "requestcancellation" => $"/order/v1.0/orders/{escapedId}/requestCancellation",
            _ => string.Empty
        };

        if (string.IsNullOrEmpty(path))
            return Result.Failure<string>(Error.Validation("IFood.UnsupportedOrderAction", $"Ação iFood desconhecida: {actionName}."));

        using var req = CreateAuthorizedRequest(HttpMethod.Post, path, tokenRes.Value);
        if (normalizedAction == "requestcancellation")
        {
            req.Content = JsonContent.Create(new
            {
                reason = string.IsNullOrWhiteSpace(cancellationReason) ? "Cancelado pelo estabelecimento via Pitako" : cancellationReason.Trim(),
                cancellationCode = "501"
            });
        }
        else
        {
            req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        using var client = _httpFactory();
        using var resp = await client.SendAsync(req, cancellationToken);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);

        if (resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.Accepted)
            return Result.Success(string.IsNullOrWhiteSpace(body) ? $"{{\"ifoodAction\":\"{normalizedAction}\",\"ok\":true}}" : body);

        return Result.Failure<string>(BuildHttpError($"IFood.{normalizedAction}Failed", resp.StatusCode, body));
    }

    public async Task<Result<string>> ToggleMerchantPauseAsync(
        string clientId,
        string clientSecret,
        string merchantId,
        bool pauseStore,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(merchantId))
            return Result.Failure<string>(Error.Validation("IFood.MerchantRequired", "MerchantId iFood é obrigatório."));

        var tokenRes = await GetOrRefreshAccessTokenAsync(clientId, clientSecret, forceRefresh: false, cancellationToken);
        if (tokenRes.IsFailure)
            return Result.Failure<string>(tokenRes.Error);

        var escapedMerchant = Uri.EscapeDataString(merchantId.Trim());
        using var client = _httpFactory();

        if (pauseStore)
        {
            var start = DateTimeOffset.UtcNow;
            var end = start.AddHours(2);
            using var req = CreateAuthorizedRequest(HttpMethod.Post, $"/merchant/v1.0/merchants/{escapedMerchant}/interruptions", tokenRes.Value);
            req.Content = JsonContent.Create(new
            {
                id = Guid.NewGuid().ToString(),
                start = start.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                end = end.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                description = string.IsNullOrWhiteSpace(reason) ? "Pausa operacional via Pitako" : reason.Trim()
            });
            using var resp = await client.SendAsync(req, cancellationToken);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            return resp.IsSuccessStatusCode
                ? Result.Success(string.IsNullOrWhiteSpace(body) ? "{\"paused\":true}" : body)
                : Result.Failure<string>(BuildHttpError("IFood.PauseMerchantFailed", resp.StatusCode, body));
        }

        // Reabrir loja: listar e remover interrupções ativas
        using var listReq = CreateAuthorizedRequest(HttpMethod.Get, $"/merchant/v1.0/merchants/{escapedMerchant}/interruptions", tokenRes.Value);
        using var listResp = await client.SendAsync(listReq, cancellationToken);
        var listBody = await listResp.Content.ReadAsStringAsync(cancellationToken);
        if (!listResp.IsSuccessStatusCode)
            return Result.Failure<string>(BuildHttpError("IFood.ListInterruptionsFailed", listResp.StatusCode, listBody));

        var removed = 0;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(listBody) ? "[]" : listBody);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var inter in doc.RootElement.EnumerateArray())
                {
                    var interId = ReadStr(inter, "id");
                    if (string.IsNullOrWhiteSpace(interId)) continue;
                    using var delReq = CreateAuthorizedRequest(
                        HttpMethod.Delete,
                        $"/merchant/v1.0/merchants/{escapedMerchant}/interruptions/{Uri.EscapeDataString(interId)}",
                        tokenRes.Value);
                    using var delResp = await client.SendAsync(delReq, cancellationToken);
                    if (delResp.IsSuccessStatusCode)
                        removed++;
                }
            }
        }
        catch { /* ignora erro de parse na limpeza */ }

        return Result.Success($"{{\"paused\":false,\"removedInterruptions\":{removed}}}");
    }

    public async Task<Result<string>> UpdateCatalogItemStatusOrPriceAsync(
        string clientId,
        string clientSecret,
        string merchantId,
        string externalCode,
        bool? available,
        decimal? price,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(merchantId) || string.IsNullOrWhiteSpace(externalCode))
            return Result.Failure<string>(Error.Validation("IFood.CatalogTargetRequired", "MerchantId e externalCode do item são obrigatórios."));

        var tokenRes = await GetOrRefreshAccessTokenAsync(clientId, clientSecret, forceRefresh: false, cancellationToken);
        if (tokenRes.IsFailure)
            return Result.Failure<string>(tokenRes.Error);

        var escapedMerchant = Uri.EscapeDataString(merchantId.Trim());
        using var client = _httpFactory();

        if (available.HasValue)
        {
            using var req = CreateAuthorizedRequest(HttpMethod.Patch, $"/catalog/v2.0/merchants/{escapedMerchant}/items/status", tokenRes.Value);
            req.Content = JsonContent.Create(new
            {
                itemId = externalCode.Trim(),
                status = available.Value ? "AVAILABLE" : "UNAVAILABLE"
            });
            using var resp = await client.SendAsync(req, cancellationToken);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            if (!resp.IsSuccessStatusCode)
                return Result.Failure<string>(BuildHttpError("IFood.CatalogStatusFailed", resp.StatusCode, body));
        }

        if (price.HasValue)
        {
            using var req = CreateAuthorizedRequest(HttpMethod.Patch, $"/catalog/v2.0/merchants/{escapedMerchant}/items/price", tokenRes.Value);
            req.Content = JsonContent.Create(new
            {
                itemId = externalCode.Trim(),
                price = new { value = Math.Max(0m, price.Value) }
            });
            using var resp = await client.SendAsync(req, cancellationToken);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            if (!resp.IsSuccessStatusCode)
                return Result.Failure<string>(BuildHttpError("IFood.CatalogPriceFailed", resp.StatusCode, body));
        }

        return Result.Success("{\"catalogSynced\":true}");
    }

    public static List<IFoodPolledEvent> ParseEventsFromJsonElement(JsonElement root)
    {
        var events = new List<IFoodPolledEvent>();
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var elem in root.EnumerateArray())
                if (TryParseSingleEvent(elem, out var ev))
                    events.Add(ev);
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("events", out var arrProp) && arrProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var elem in arrProp.EnumerateArray())
                    if (TryParseSingleEvent(elem, out var ev))
                        events.Add(ev);
            }
            else if (TryParseSingleEvent(root, out var singleEv))
            {
                events.Add(singleEv);
            }
        }
        return events;
    }

    private static bool TryParseSingleEvent(JsonElement elem, out IFoodPolledEvent ev)
    {
        ev = null!;
        if (elem.ValueKind != JsonValueKind.Object)
            return false;

        var id = ReadStr(elem, "id") ?? string.Empty;
        var code = ReadStr(elem, "code") ?? string.Empty;
        var fullCode = ReadStr(elem, "fullCode") ?? code;
        var orderId = ReadStr(elem, "orderId") ?? string.Empty;
        var merchantId = ReadStr(elem, "merchantId") ?? string.Empty;
        var createdAt = DateTimeOffset.UtcNow;
        var createdStr = ReadStr(elem, "createdAt");
        if (!string.IsNullOrWhiteSpace(createdStr) && DateTimeOffset.TryParse(createdStr, out var parsed))
            createdAt = parsed;

        if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(code) && string.IsNullOrWhiteSpace(fullCode) && string.IsNullOrWhiteSpace(orderId))
            return false;

        if (string.IsNullOrWhiteSpace(id))
            id = $"wh-{Guid.NewGuid():N}";

        ev = new IFoodPolledEvent(id, code, fullCode, orderId, merchantId, createdAt, elem.GetRawText());
        return true;
    }

    private async Task<Result<string>> GetOrRefreshAccessTokenAsync(
        string clientId,
        string clientSecret,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        var cid = clientId.Trim();
        var csec = clientSecret.Trim();
        if (string.IsNullOrWhiteSpace(cid) || string.IsNullOrWhiteSpace(csec))
            return Result.Failure<string>(Error.Validation("IFood.CredentialsMissing", "Client ID e Client Secret do iFood são obrigatórios."));

        var cacheKey = ComputeCacheKey(cid, csec);
        if (!forceRefresh && _tokenCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAtUtc > DateTimeOffset.UtcNow.AddSeconds(90))
            return Result.Success(cached.AccessToken);

        var tokenLock = _tokenLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && _tokenCache.TryGetValue(cacheKey, out cached) && cached.ExpiresAtUtc > DateTimeOffset.UtcNow.AddSeconds(90))
                return Result.Success(cached.AccessToken);

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/authentication/v1.0/oauth/token");
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grantType"] = "client_credentials",
                ["clientId"] = cid,
                ["clientSecret"] = csec
            });

            using var client = _httpFactory();
            using var resp = await client.SendAsync(req, cancellationToken);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);

            if (!resp.IsSuccessStatusCode)
            {
                return Result.Failure<string>(BuildHttpError("IFood.OAuthFailed", resp.StatusCode, body));
            }

            using var doc = JsonDocument.Parse(body);
            var accessToken = ReadStr(doc.RootElement, "accessToken") ?? ReadStr(doc.RootElement, "access_token");
            if (string.IsNullOrWhiteSpace(accessToken))
                return Result.Failure<string>(Error.Unauthorized("IFood.TokenEmpty", "Resposta OAuth do iFood não retornou accessToken."));

            var expiresIn = (int)ReadDecimal(doc.RootElement, "expiresIn", 3600m);
            _tokenCache[cacheKey] = new CachedToken(accessToken, DateTimeOffset.UtcNow.AddSeconds(Math.Max(120, expiresIn)));
            return Result.Success(accessToken);
        }
        catch (HttpRequestException ex)
        {
            return Result.Failure<string>(Error.Conflict("IFood.NetworkUnavailable", $"Falha de rede ao conectar no iFood: {ex.Message}"));
        }
        finally
        {
            tokenLock.Release();
        }
    }

    private HttpRequestMessage CreateAuthorizedRequest(HttpMethod method, string relativePath, string accessToken)
    {
        var req = new HttpRequestMessage(method, $"{_baseUrl}{relativePath}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return req;
    }

    private static Error BuildHttpError(string code, HttpStatusCode status, string body)
    {
        var preview = string.IsNullOrWhiteSpace(body) ? status.ToString() : (body.Length > 280 ? body[..280] : body);
        return status == HttpStatusCode.Unauthorized || status == HttpStatusCode.Forbidden
            ? Error.Unauthorized(code, $"iFood recusou autenticação ({(int)status}): {preview}")
            : Error.Conflict(code, $"Retorno iFood HTTP {(int)status}: {preview}");
    }

    private static string ComputeCacheKey(string cid, string csec) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{cid}|{csec}")));

    private static string? ReadStr(JsonElement elem, string key)
    {
        if (!elem.TryGetProperty(key, out var prop))
            return null;
        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString(),
            JsonValueKind.Number => prop.GetRawText(),
            _ => null
        };
    }

    private static decimal ReadDecimal(JsonElement elem, string key, decimal defaultValue = 0m)
    {
        if (!elem.TryGetProperty(key, out var prop))
            return defaultValue;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var dec))
            return dec;
        if (prop.ValueKind == JsonValueKind.String &&
            decimal.TryParse(prop.GetString(), CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return defaultValue;
    }
}
