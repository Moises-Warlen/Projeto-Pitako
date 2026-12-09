using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pitako.Api;
using Pitako.Api.Bootstrap;
using Pitako.Api.Composition;
using Pitako.Api.Services;
using Xunit;

namespace Pitako.IntegrationTests;

public sealed class MercadoPagoAndPaymentGateIntegrationTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly FakeMercadoPagoTransport _mpTransport = new();
    private WebApplication? _app;
    private HttpClient? _client;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _app = PitakoApiHostBuilder.BuildWebApplication(
            ["--environment", "Development"],
            overrideServices: services =>
            {
                services.RemoveAll<IMercadoPagoTransport>();
                services.AddSingleton<IMercadoPagoTransport>(_mpTransport);
            },
            sharedSqliteConnection: _connection,
            listenUrl: "http://127.0.0.1:0");

        await _app.Services.EnsureDatabaseInitializedAsync(useSqlite: true);
        await PitakoDevDemoSeeder.SeedIfNeededAsync(_app.Services);
        await _app.StartAsync();

        _client = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task EndToEnd_MercadoPagoPixWebhook_TokenizedCard_PaymentFirstGate_AndPointTerminal_ShouldWork()
    {
        var client = _client!;
        const string webhookSecret = "mp-wh-secret-pitako-2026";
        const string accessToken = "APP_USR-998877665544-secret-token";
        const string publicKey = "APP_USR-pub-key-12345";

        // 1. Login Admin da loja acai-demo
        var loginRes = await client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        var loginJson = await loginRes.Content.ReadFromJsonAsync<JsonElement>();
        var storeToken = loginJson.GetProperty("accessToken").GetString()!;

        // 2. Configura Mercado Pago + Trava de Pagamento + Gaveta automática
        using (var getOps = new HttpRequestMessage(HttpMethod.Get, "/api/v1/store/operational-settings"))
        {
            getOps.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            var existingOps = await (await client.SendAsync(getOps)).Content.ReadFromJsonAsync<JsonElement>();
            var schedule = existingOps.GetProperty("schedule");

            using var putOps = new HttpRequestMessage(HttpMethod.Put, "/api/v1/store/operational-settings");
            putOps.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            putOps.Content = JsonContent.Create(new
            {
                feePerKm = 1.50m,
                minFreightFee = 5.00m,
                freeFreightUpToKm = 1m,
                storeWhatsAppPhone = "16991098863",
                chatAgentName = "Atendente",
                storeAddress = "Rua Teste, 100",
                topBannerText = "Banner Teste",
                autoOpenCloseBySchedule = true,
                schedule,
                autoReplyWhenClosedEnabled = true,
                autoReplyWhenClosedMessage = "Fechada",
                pixKey = "11222333000181",
                mercadoPagoAccessToken = accessToken,
                mercadoPagoPublicKey = publicKey,
                mercadoPagoWebhookSecret = webhookSecret,
                mercadoPagoPointDeviceId = "PAX_A910__SMART01",
                requirePaymentBeforeKitchenForOnlineOrders = true,
                autoOpenCashDrawerOnCashPayment = true,
                whatsappGatewayUrl = "",
                whatsappGatewayToken = "",
                autoAcceptKanbanOrders = true,
                autoAcceptTargetStatus = "Accepted"
            });
            var putRes = await client.SendAsync(putOps);
            Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
        }

        // Verifica mascaramento: GET nunca retorna accessToken ou webhookSecret em texto claro
        using (var getOpsAfter = new HttpRequestMessage(HttpMethod.Get, "/api/v1/store/operational-settings"))
        {
            getOpsAfter.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            var opsAfterText = await (await client.SendAsync(getOpsAfter)).Content.ReadAsStringAsync();
            Assert.DoesNotContain(accessToken, opsAfterText, StringComparison.Ordinal);
            Assert.DoesNotContain(webhookSecret, opsAfterText, StringComparison.Ordinal);
            var opsJson = JsonDocument.Parse(opsAfterText).RootElement;
            Assert.True(opsJson.GetProperty("hasMercadoPagoToken").GetBoolean());
            Assert.True(opsJson.GetProperty("hasMercadoPagoWebhookSecret").GetBoolean());
            Assert.Equal(publicKey, opsJson.GetProperty("mercadoPagoPublicKey").GetString());
            Assert.Equal("PAX_A910__SMART01", opsJson.GetProperty("mercadoPagoPointDeviceId").GetString());
        }

        // Verifica /payment-config público (sem segredos!)
        var pubCfgRes = await client.GetAsync("/api/v1/public/store/acai-demo/payment-config");
        Assert.Equal(HttpStatusCode.OK, pubCfgRes.StatusCode);
        var pubCfgJson = await pubCfgRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(publicKey, pubCfgJson.GetProperty("mercadoPagoPublicKey").GetString());
        Assert.True(pubCfgJson.GetProperty("hasMercadoPagoOnline").GetBoolean());
        Assert.True(pubCfgJson.GetProperty("hasMercadoPagoPoint").GetBoolean());

        // Obtém primeiro produto e variação de acai-demo
        var menuJson = await (await client.GetAsync("/api/v1/public/store/acai-demo/menu")).Content.ReadFromJsonAsync<JsonElement>();
        var prod = menuJson.GetProperty("products")[0];
        var prodId = prod.GetProperty("id").GetGuid();
        var varId = prod.GetProperty("variations")[0].GetProperty("id").GetGuid();

        // 3. Checkout Online PIX -> pedido nasce TRAVADO aguardando pagamento antes de ir para a cozinha
        var pixKey = $"mp-pix-{Guid.NewGuid():N}"[..16];
        var pixCheckoutRes = await client.PostAsJsonAsync("/api/v1/public/store/acai-demo/checkout", new
        {
            cartSessionKey = pixKey,
            idempotencyKey = pixKey,
            customerName = "Cliente PIX Gate",
            customerPhone = "16997776655",
            fulfillmentMode = 2,
            paymentMethod = "PIX",
            lgpdConsentAccepted = true,
            items = new[] { new { productId = prodId, variationId = varId, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.Created, pixCheckoutRes.StatusCode);
        var pixCheckoutJson = await pixCheckoutRes.Content.ReadFromJsonAsync<JsonElement>();
        var pixOrderId = pixCheckoutJson.GetProperty("id").GetGuid();
        var pixOrderNumber = pixCheckoutJson.GetProperty("orderNumber").GetString()!;
        Assert.True(pixCheckoutJson.GetProperty("awaitingPayment").GetBoolean());
        Assert.False(pixCheckoutJson.GetProperty("isPaymentConfirmed").GetBoolean());
        Assert.Equal("Status.Received", $"Status.{pixCheckoutJson.GetProperty("status").GetString()}");
        var mpPixPaymentId = pixCheckoutJson.GetProperty("mpPaymentId").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(mpPixPaymentId));
        Assert.Contains("PIX_MP_DINAMICO", pixCheckoutJson.GetProperty("pixBrCode").GetString()!, StringComparison.Ordinal);

        // Em /orders/all, pedido aparece como awaitingOnlinePayment = true e Status ainda Received (não auto-aceitou!)
        using (var ordersReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders/all"))
        {
            ordersReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            var ordersArr = await (await client.SendAsync(ordersReq)).Content.ReadFromJsonAsync<JsonElement>();
            var match = ordersArr.EnumerateArray().First(o => o.GetProperty("orderNumber").GetString() == pixOrderNumber);
            Assert.True(match.GetProperty("awaitingOnlinePayment").GetBoolean());
            Assert.False(match.GetProperty("isPaymentConfirmed").GetBoolean());
            Assert.Equal("Received", match.GetProperty("status").GetString());
        }

        // 4. Webhook Mercado Pago com assinatura inválida -> 401 Unauthorized
        var whPayload = JsonSerializer.Serialize(new { type = "payment", action = "payment.updated", data = new { id = mpPixPaymentId } });
        using (var badWh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/public/webhooks/mercadopago/acai-demo"))
        {
            badWh.Headers.TryAddWithoutValidation("x-signature", $"ts={DateTimeOffset.UtcNow.ToUnixTimeSeconds()},v1=deadbeef");
            badWh.Headers.TryAddWithoutValidation("x-request-id", "req-bad-1");
            badWh.Content = new StringContent(whPayload, Encoding.UTF8, "application/json");
            var badRes = await client.SendAsync(badWh);
            Assert.Equal(HttpStatusCode.Unauthorized, badRes.StatusCode);
        }

        // 5. Webhook Mercado Pago assinado válido + FakeMP retorna approved -> libera trava e aplica Auto-Accept!
        _mpTransport.ApprovePayment(mpPixPaymentId);
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        const string reqId = "req-valid-001";
        var manifest = $"id:{mpPixPaymentId};request-id:{reqId};ts:{ts};";
        var v1 = ComputeHmacHex(manifest, webhookSecret);
        using (var okWh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/public/webhooks/mercadopago/acai-demo"))
        {
            okWh.Headers.TryAddWithoutValidation("x-signature", $"ts={ts},v1={v1}");
            okWh.Headers.TryAddWithoutValidation("x-request-id", reqId);
            okWh.Content = new StringContent(whPayload, Encoding.UTF8, "application/json");
            var okRes = await client.SendAsync(okWh);
            Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
            var okJson = await okRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(okJson.GetProperty("approved").GetBoolean());
        }

        using (var ordersAfterWhReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders/all"))
        {
            ordersAfterWhReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            var ordersArr = await (await client.SendAsync(ordersAfterWhReq)).Content.ReadFromJsonAsync<JsonElement>();
            var match = ordersArr.EnumerateArray().First(o => o.GetProperty("orderNumber").GetString() == pixOrderNumber);
            Assert.False(match.GetProperty("awaitingOnlinePayment").GetBoolean());
            Assert.True(match.GetProperty("isPaymentConfirmed").GetBoolean());
            Assert.Equal("Accepted", match.GetProperty("status").GetString());
        }

        // 6. Cartão Tokenizado Mercado Pago no Checkout Online (sem enviar número/CVV ao backend!)
        var cardKey = $"mp-card-{Guid.NewGuid():N}"[..16];
        var cardCheckoutRes = await client.PostAsJsonAsync("/api/v1/public/store/acai-demo/checkout", new
        {
            cartSessionKey = cardKey,
            idempotencyKey = cardKey,
            customerName = "Cliente Cartão Token",
            customerPhone = "16996665544",
            fulfillmentMode = 2,
            paymentMethod = "Cartão de Crédito Online",
            installments = 3,
            cardBrand = "Visa",
            cardLast4 = "4242",
            mercadoPagoCardToken = "tok_mp_visa_99887766",
            paymentMethodId = "visa",
            payerEmail = "cliente@teste.com",
            lgpdConsentAccepted = true,
            items = new[] { new { productId = prodId, variationId = varId, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.Created, cardCheckoutRes.StatusCode);
        var cardJson = await cardCheckoutRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(cardJson.GetProperty("isPaymentConfirmed").GetBoolean());
        Assert.False(cardJson.GetProperty("awaitingPayment").GetBoolean());
        Assert.Equal("Accepted", cardJson.GetProperty("status").GetString());

        // 7. Mercado Pago Point: Listar dispositivos e enviar cobrança direto para maquininha sem digitar manual
        using (var devReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/payments/point/devices"))
        {
            devReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            var devRes = await client.SendAsync(devReq);
            Assert.Equal(HttpStatusCode.OK, devRes.StatusCode);
            var devJson = await devRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("PAX_A910__SMART01", devJson.GetProperty("devices")[0].GetProperty("id").GetString());
        }

        // Totem Point flow: Totem cria pedido no cartão Point -> nasce travado -> dispara Point intent -> aprova -> destrava!
        var totemStart = await client.PostAsJsonAsync("/api/v1/public/totem/acai-demo/start", new { choice = 2, customerName = "Cliente Totem Point" });
        Assert.Equal(HttpStatusCode.Created, totemStart.StatusCode);
        var totemToken = (await totemStart.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionToken").GetString()!;

        var addTotem = await client.PostAsJsonAsync($"/api/v1/public/totem/acai-demo/sessions/{totemToken}/items", new
        {
            productId = prodId,
            variationId = varId,
            quantity = 1
        });
        Assert.Equal(HttpStatusCode.OK, addTotem.StatusCode);

        var totemCheckout = await client.PostAsJsonAsync($"/api/v1/public/totem/acai-demo/sessions/{totemToken}/checkout", new
        {
            paymentChoice = 1, // CardTapOnTotem
            installments = 1,
            idempotencyKey = $"totem-point-{Guid.NewGuid():N}"
        });
        Assert.Equal(HttpStatusCode.OK, totemCheckout.StatusCode);
        var totemCheckoutJson = await totemCheckout.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(totemCheckoutJson.GetProperty("isPaymentConfirmed").GetBoolean());
        Assert.True(totemCheckoutJson.GetProperty("awaitingPayment").GetBoolean());
        Assert.True(totemCheckoutJson.GetProperty("hasMercadoPagoPoint").GetBoolean());
        var totemOrderNumber = totemCheckoutJson.GetProperty("dispatchedOrderNumber").GetString()!;

        var pointCreate = await client.PostAsJsonAsync($"/api/v1/public/totem/acai-demo/sessions/{totemToken}/point/intent", new
        {
            paymentType = "credit_card"
        });
        Assert.Equal(HttpStatusCode.OK, pointCreate.StatusCode);
        var pointCreateJson = await pointCreate.Content.ReadFromJsonAsync<JsonElement>();
        var intentId = pointCreateJson.GetProperty("intentId").GetString()!;
        Assert.Equal("PAX_A910__SMART01", pointCreateJson.GetProperty("deviceId").GetString());

        _mpTransport.FinishPointIntent(intentId);
        var pointPoll = await client.GetAsync($"/api/v1/public/totem/acai-demo/point/intent/{Uri.EscapeDataString(intentId)}");
        Assert.Equal(HttpStatusCode.OK, pointPoll.StatusCode);
        var pointPollJson = await pointPoll.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(pointPollJson.GetProperty("isApproved").GetBoolean());

        using (var finalOrdersReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders/all"))
        {
            finalOrdersReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            var ordersArr = await (await client.SendAsync(finalOrdersReq)).Content.ReadFromJsonAsync<JsonElement>();
            var totemOrd = ordersArr.EnumerateArray().First(o => o.GetProperty("orderNumber").GetString() == totemOrderNumber);
            Assert.True(totemOrd.GetProperty("isPaymentConfirmed").GetBoolean());
            Assert.False(totemOrd.GetProperty("awaitingOnlinePayment").GetBoolean());
        }

        _ = pixOrderId;
    }

    private static string ComputeHmacHex(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    private sealed class FakeMercadoPagoTransport : IMercadoPagoTransport
    {
        private readonly Dictionary<string, (string Status, string ExtRef, string Method)> _payments = new();
        private readonly Dictionary<string, (string State, string PaymentId)> _pointIntents = new();
        private long _nextId = 99887700;

        public void ApprovePayment(string paymentId)
        {
            if (_payments.TryGetValue(paymentId, out var p))
                _payments[paymentId] = ("approved", p.ExtRef, p.Method);
        }

        public void FinishPointIntent(string intentId)
        {
            var pid = Interlocked.Increment(ref _nextId).ToString();
            _payments[pid] = ("approved", string.Empty, "credit_card");
            _pointIntents[intentId] = ("FINISHED", pid);
        }

        public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct = default)
        {
            var uri = request.RequestUri?.AbsoluteUri ?? string.Empty;

            if (request.Method == HttpMethod.Post && uri.Contains("/v1/payments", StringComparison.Ordinal))
            {
                var bodyText = request.Content is not null ? await request.Content.ReadAsStringAsync(ct) : "{}";
                using var doc = JsonDocument.Parse(bodyText);
                var root = doc.RootElement;
                var extRef = root.TryGetProperty("external_reference", out var er) ? er.GetString() ?? "" : "";
                var isCard = root.TryGetProperty("token", out _);
                var methodId = root.TryGetProperty("payment_method_id", out var pm) ? pm.GetString() ?? "pix" : "visa";
                var pid = Interlocked.Increment(ref _nextId).ToString();
                var status = isCard ? "approved" : "pending";
                _payments[pid] = (status, extRef, methodId);

                var respObj = isCard
                    ? (object)new { id = pid, status, status_detail = "accredited", payment_method_id = methodId }
                    : new
                    {
                        id = pid,
                        status,
                        payment_method_id = "pix",
                        point_of_interaction = new
                        {
                            transaction_data = new
                            {
                                qr_code = $"000201PIX_MP_DINAMICO_{pid}",
                                qr_code_base64 = "iVBORw0KGgo=",
                                ticket_url = $"https://www.mercadopago.com.br/payments/{pid}/ticket"
                            }
                        }
                    };
                return JsonResponse(HttpStatusCode.Created, respObj);
            }

            if (request.Method == HttpMethod.Get && uri.Contains("/v1/payments/", StringComparison.Ordinal))
            {
                var pid = uri.Split('/').Last().Split('?')[0];
                if (!_payments.TryGetValue(pid, out var p))
                    return JsonResponse(HttpStatusCode.NotFound, new { message = "not found" });
                return JsonResponse(HttpStatusCode.OK, new
                {
                    id = pid,
                    status = p.Status,
                    external_reference = p.ExtRef,
                    payment_method_id = p.Method
                });
            }

            if (request.Method == HttpMethod.Get && uri.Contains("/point/integration-api/devices", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, new
                {
                    devices = new[]
                    {
                        new { id = "PAX_A910__SMART01", pos_id = "PDV01", store_id = "STORE01", operating_mode = "PDV" }
                    }
                });
            }

            if (request.Method == HttpMethod.Post && uri.Contains("/payment-intents", StringComparison.Ordinal))
            {
                var intentId = $"intent-{Guid.NewGuid():N}"[..18];
                _pointIntents[intentId] = ("OPEN", string.Empty);
                return JsonResponse(HttpStatusCode.Created, new { id = intentId, state = "OPEN" });
            }

            if (request.Method == HttpMethod.Get && uri.Contains("/point/integration-api/payment-intents/", StringComparison.Ordinal))
            {
                var intentId = uri.Split('/').Last().Split('?')[0];
                if (!_pointIntents.TryGetValue(intentId, out var st))
                    return JsonResponse(HttpStatusCode.NotFound, new { message = "intent not found" });
                return JsonResponse(HttpStatusCode.OK, new
                {
                    id = intentId,
                    state = st.State,
                    payment = string.IsNullOrWhiteSpace(st.PaymentId) ? null : new { id = st.PaymentId }
                });
            }

            return JsonResponse(HttpStatusCode.BadRequest, new { message = "Unhandled MP route: " + uri });
        }

        private static HttpResponseMessage JsonResponse(HttpStatusCode code, object payload) =>
            new(code)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
    }
}
