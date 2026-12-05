using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Pitako.Api;
using Pitako.Api.Bootstrap;
using Pitako.Api.Composition;
using Xunit;

namespace Pitako.IntegrationTests;

public sealed class OperationalModulesAndPixEndToEndIntegrationTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private WebApplication? _app;
    private HttpClient? _client;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _app = PitakoApiHostBuilder.BuildWebApplication(
            ["--environment", "Development"],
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
    public async Task Totem_DiningQr_FinancePci_Pdv_OrdersPix_AndDeliveryOptimize_ShouldWorkEndToEnd()
    {
        // Initialize client non-null shorthand
        var client = _client!;

        // Login store operator
        var loginRes = await client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        var storeToken = (await loginRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("accessToken")
            .GetString()!;

        // 1. Totem Self-Service Flow (PIX)
        var publicMenuRes = await client.GetAsync("/api/v1/public/store/acai-demo/menu");
        Assert.Equal(HttpStatusCode.OK, publicMenuRes.StatusCode);
        var publicMenuJson = await publicMenuRes.Content.ReadFromJsonAsync<JsonElement>();
        var firstProduct = publicMenuJson.GetProperty("products")[0];
        var firstProductId = firstProduct.GetProperty("id").GetGuid();
        Guid? firstVariationId = firstProduct.TryGetProperty("variations", out var varsProp) && varsProp.GetArrayLength() > 0
            ? varsProp[0].GetProperty("id").GetGuid()
            : null;

        var startTotem = await client.PostAsJsonAsync("/api/v1/public/totem/acai-demo/start", new
        {
            choice = 1,
            customerName = "Cliente Totem Teste"
        });
        Assert.Equal(HttpStatusCode.Created, startTotem.StatusCode);
        var totemSessionToken = (await startTotem.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("sessionToken")
            .GetString()!;

        var addTotemItem = await client.PostAsJsonAsync(
            $"/api/v1/public/totem/acai-demo/sessions/{totemSessionToken}/items",
            new
            {
                kind = "catalog",
                productId = firstProductId,
                variationId = firstVariationId,
                quantity = 2,
                notes = "Sem granola"
            });
        Assert.Equal(HttpStatusCode.OK, addTotemItem.StatusCode);

        var checkoutTotem = await client.PostAsJsonAsync(
            $"/api/v1/public/totem/acai-demo/sessions/{totemSessionToken}/checkout",
            new
            {
                paymentChoice = 2,
                idempotencyKey = $"totem-test-{Guid.NewGuid():N}"
            });
        var checkoutBody = await checkoutTotem.Content.ReadAsStringAsync();
        Assert.True(checkoutTotem.IsSuccessStatusCode, $"Checkout failed ({checkoutTotem.StatusCode}): {checkoutBody}");
        var totemCheckoutJson = JsonDocument.Parse(checkoutBody).RootElement;
        var totemOrderNumber = totemCheckoutJson.GetProperty("dispatchedOrderNumber").GetString()!;
        Assert.StartsWith("T-", totemCheckoutJson.GetProperty("pickupCallCode").GetString());
        Assert.Contains("BR.GOV.BCB.PIX", totemCheckoutJson.GetProperty("pixBrCode").GetString(), StringComparison.OrdinalIgnoreCase);

        // Anonymous public PIX check on real Totem order must NOT mark payment confirmed without store/gateway verification
        var verifyPixAnonRes = await client.PostAsJsonAsync(
            $"/api/v1/public/store/acai-demo/orders/{Uri.EscapeDataString(totemOrderNumber)}/verify-pix",
            new { });
        Assert.Equal(HttpStatusCode.OK, verifyPixAnonRes.StatusCode);
        var verifyPixAnonJson = await verifyPixAnonRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(verifyPixAnonJson.GetProperty("isPaymentConfirmed").GetBoolean());

        // Authenticated store operator confirming PIX succeeds
        using var verifyPixAuthReq = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/public/store/acai-demo/orders/{Uri.EscapeDataString(totemOrderNumber)}/verify-pix");
        verifyPixAuthReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var verifyPixRes = await client.SendAsync(verifyPixAuthReq);
        Assert.Equal(HttpStatusCode.OK, verifyPixRes.StatusCode);
        var verifyPixJson = await verifyPixRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(verifyPixJson.GetProperty("isPaymentConfirmed").GetBoolean());

        // 2. Dining Hall Overview + Tab Split + Pay
        using var overviewReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/dining/overview");
        overviewReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var overviewRes = await client.SendAsync(overviewReq);
        Assert.Equal(HttpStatusCode.OK, overviewRes.StatusCode);
        var overviewJson = await overviewRes.Content.ReadFromJsonAsync<JsonElement>();
        var firstTable = overviewJson.GetProperty("tables")[0];
        var tableId = firstTable.GetProperty("id").GetGuid();
        var qrToken = firstTable.GetProperty("qrCodeToken").GetString()!;

        using var openTabReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/dining/tabs");
        openTabReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        openTabReq.Content = JsonContent.Create(new
        {
            customerName = "Mesa Teste Split",
            guestCount = 3,
            diningTableId = tableId,
            serviceChargePercent = 10m
        });
        var openTabRes = await client.SendAsync(openTabReq);
        Assert.Equal(HttpStatusCode.Created, openTabRes.StatusCode);
        var tabId = (await openTabRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var qrAddRes = await client.PostAsJsonAsync($"/api/v1/public/qr/acai-demo/{qrToken}/items", new
        {
            kind = "catalog",
            productId = firstProductId,
            variationId = firstVariationId,
            quantity = 1,
            notes = "QR Test"
        });
        Assert.Equal(HttpStatusCode.OK, qrAddRes.StatusCode);
        var qrAddJson = await qrAddRes.Content.ReadFromJsonAsync<JsonElement>();
        var expectedTabTotal = qrAddJson.GetProperty("tab").GetProperty("totalAmount").GetDecimal();
        Assert.True(expectedTabTotal > 0m);

        using var splitReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/dining/tabs/{tabId}/split/3");
        splitReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var splitRes = await client.SendAsync(splitReq);
        Assert.Equal(HttpStatusCode.OK, splitRes.StatusCode);
        var splitArr = (await splitRes.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        Assert.Equal(3, splitArr.Count);
        Assert.Equal(expectedTabTotal, splitArr.Sum(s => s.GetProperty("amount").GetDecimal()));

        // 3. Finance Entries + PCI-Safe Guard
        using var createEntryReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/finance/entries");
        createEntryReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        createEntryReq.Content = JsonContent.Create(new
        {
            kind = 2,
            dreCategory = 3,
            counterpartyName = "Fornecedor Polpa",
            description = "Polpa 10kg",
            amount = 180.00m,
            dueDateUtc = DateTimeOffset.UtcNow.AddDays(3)
        });
        var entryRes = await client.SendAsync(createEntryReq);
        Assert.Equal(HttpStatusCode.Created, entryRes.StatusCode);

        using var listEntriesReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/finance/entries");
        listEntriesReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var entriesListRes = await client.SendAsync(listEntriesReq);
        Assert.Equal(HttpStatusCode.OK, entriesListRes.StatusCode);
        Assert.Contains((await entriesListRes.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray(),
            e => e.GetProperty("counterpartyName").GetString() == "Fornecedor Polpa");

        using var gwReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/finance/gateways");
        gwReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        gwReq.Content = JsonContent.Create(new
        {
            provider = 7,
            merchantAccountCode = "MERCH-ACAI-01",
            apiSecret = "super-secret-key",
            mdrPercent = 0.99m,
            settlementDays = 1
        });
        var gwRes = await client.SendAsync(gwReq);
        Assert.Equal(HttpStatusCode.Created, gwRes.StatusCode);
        var gwId = (await gwRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var badPciReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/finance/gateways/{gwId}/charges");
        badPciReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        badPciReq.Content = JsonContent.Create(new
        {
            orderOrSaleReference = "PED-PAN-TEST",
            grossAmount = 25.00m,
            cardBrandOrPix = "VISA",
            cardLast4Digits = "1111",
            gatewayTokenReference = "4111111111111111"
        });
        var badPciRes = await client.SendAsync(badPciReq);
        Assert.False(badPciRes.IsSuccessStatusCode);

        // 4. PDV Open + Sale
        using var openPdvReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/pdv/sessions/open");
        openPdvReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        openPdvReq.Content = JsonContent.Create(new { terminalCode = "PDV-E2E", openingBalance = 150.00m });
        var openPdvRes = await client.SendAsync(openPdvReq);
        Assert.Equal(HttpStatusCode.Created, openPdvRes.StatusCode);
        var pdvSessionId = (await openPdvRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var pdvSaleReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/pdv/sales");
        pdvSaleReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var offlineIdemKey = $"pdv-offline-{Guid.NewGuid():N}";
        pdvSaleReq.Content = JsonContent.Create(new
        {
            cashRegisterSessionId = pdvSessionId,
            grossAmount = 42.00m,
            discountAmount = 0m,
            idempotencyKey = offlineIdemKey,
            payments = new[] { new { method = 2, allocatedAmount = 42.00m, tenderedAmount = 42.00m } }
        });
        var pdvSaleRes = await client.SendAsync(pdvSaleReq);
        Assert.Equal(HttpStatusCode.Created, pdvSaleRes.StatusCode);
        var firstPdvJson = await pdvSaleRes.Content.ReadFromJsonAsync<JsonElement>();
        var firstReceiptNum = firstPdvJson.GetProperty("receipt").GetProperty("receiptNumber").GetString();
        Assert.False(firstPdvJson.GetProperty("isIdempotentReplay").GetBoolean());

        // Replay com mesma idempotencyKey (simula retry de fila offline do PDV sem duplicar venda)
        using var pdvReplayReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/pdv/sales");
        pdvReplayReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        pdvReplayReq.Content = JsonContent.Create(new
        {
            cashRegisterSessionId = pdvSessionId,
            grossAmount = 42.00m,
            discountAmount = 0m,
            idempotencyKey = offlineIdemKey,
            payments = new[] { new { method = 2, allocatedAmount = 42.00m, tenderedAmount = 42.00m } }
        });
        var pdvReplayRes = await client.SendAsync(pdvReplayReq);
        Assert.Equal(HttpStatusCode.Created, pdvReplayRes.StatusCode);
        var replayJson = await pdvReplayRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(replayJson.GetProperty("isIdempotentReplay").GetBoolean());
        Assert.Equal(firstReceiptNum, replayJson.GetProperty("receipt").GetProperty("receiptNumber").GetString());

        // 5. Orders All + Route Optimize
        using var allOrdersReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders/all");
        allOrdersReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var allOrdersRes = await client.SendAsync(allOrdersReq);
        Assert.Equal(HttpStatusCode.OK, allOrdersRes.StatusCode);
        var ordersArray = (await allOrdersRes.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        Assert.Contains(ordersArray, o => o.GetProperty("orderNumber").GetString() == totemOrderNumber && o.GetProperty("isPaymentConfirmed").GetBoolean());

        using var couriersReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/delivery/couriers");
        couriersReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var couriersRes = await client.SendAsync(couriersReq);
        Assert.Equal(HttpStatusCode.OK, couriersRes.StatusCode);
        var firstCourierId = (await couriersRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("couriers")[0]
            .GetProperty("id")
            .GetGuid();

        var totemOrderId = ordersArray.First(o => o.GetProperty("orderNumber").GetString() == totemOrderNumber).GetProperty("id").GetGuid();

        using var optimizeReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/delivery/dispatch-runs/optimize");
        optimizeReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        optimizeReq.Content = JsonContent.Create(new
        {
            courierId = firstCourierId,
            originLatitude = -20.5386,
            originLongitude = -47.4008,
            stops = new[]
            {
                new
                {
                    orderId = totemOrderId,
                    orderNumber = totemOrderNumber,
                    customerName = "Cliente Rota",
                    destinationAddress = "Rua Major Nicácio 100",
                    destinationLatitude = -20.5420,
                    destinationLongitude = -47.4050,
                    deliveryFee = 6.00m
                }
            },
            notes = "Rota E2E"
        });
        var optimizeRes = await client.SendAsync(optimizeReq);
        Assert.Equal(HttpStatusCode.Created, optimizeRes.StatusCode);
        var optJson = await optimizeRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, optJson.GetProperty("stops")[0].GetProperty("sequenceNumber").GetInt32());

        // 6. Per-Store Marketplaces (iFood / 99Food / Rappi) + Multi-Tenant Isolation
        using var mpOverviewReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/marketplaces/overview");
        mpOverviewReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var mpOverviewRes = await client.SendAsync(mpOverviewReq);
        Assert.Equal(HttpStatusCode.OK, mpOverviewRes.StatusCode);
        var mpJson = await mpOverviewRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(9, mpJson.GetProperty("capabilities").GetArrayLength());
        var food99Binding = mpJson.GetProperty("bindings").EnumerateArray().First(b => b.GetProperty("providerName").GetString() == "Food99");
        var food99BindingId = food99Binding.GetProperty("id").GetGuid();

        using var sim99Req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/marketplaces/bindings/{food99BindingId}/simulate-order");
        sim99Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        sim99Req.Content = JsonContent.Create(new { customerName = "Cliente 99Food E2E" });
        var sim99Res = await client.SendAsync(sim99Req);
        Assert.Equal(HttpStatusCode.Created, sim99Res.StatusCode);
        var sim99Json = await sim99Res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.StartsWith("99-", sim99Json.GetProperty("orderNumber").GetString());

        // 6b. Delivery Próprio (Webhook / API) & MenuDino — conexão por chave API e recepção no Kanban
        using var accOwnReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/marketplaces/accounts");
        accOwnReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        accOwnReq.Content = JsonContent.Create(new
        {
            provider = 9,
            accountLabel = "Site Próprio Express",
            clientOrMerchantIdentifier = "site-proprio-01",
            rawSecretPayload = "chave-site-proprio-secreta"
        });
        var accOwnRes = await client.SendAsync(accOwnReq);
        Assert.Equal(HttpStatusCode.Created, accOwnRes.StatusCode);
        var accOwnId = (await accOwnRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var bindOwnReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/marketplaces/bindings");
        bindOwnReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        bindOwnReq.Content = JsonContent.Create(new
        {
            partnerAccountId = accOwnId,
            externalMerchantId = "MERCH-SITE-PROPRIO-01",
            externalStoreName = "Site Próprio E2E",
            autoAcceptOrders = true
        });
        var bindOwnRes = await client.SendAsync(bindOwnReq);
        Assert.Equal(HttpStatusCode.Created, bindOwnRes.StatusCode);

        var sitePayload = """{"orderId":"SITE-901","shortCode":"0901","customerName":"Lucas Site","customerPhone":"16999001122","deliveryAddress":"Rua Teste, 123","deliveryFee":7.0,"totalAmount":42.0,"fulfillment":"STORE_DELIVERY","items":[{"sku":"SKU-01","name":"Açaí Completo 500ml","quantity":1,"unitPrice":35.0}]}""";
        var unauthWh = await client.PostAsync("/api/v1/public/webhooks/marketplaces/OwnDeliveryWebhook/acai-demo", new StringContent(sitePayload, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthWh.StatusCode);

        using var validWhReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/public/webhooks/marketplaces/OwnDeliveryWebhook/acai-demo");
        validWhReq.Headers.Add("X-Api-Key", "chave-site-proprio-secreta");
        validWhReq.Headers.Add("X-Merchant-Id", "MERCH-SITE-PROPRIO-01");
        validWhReq.Content = new StringContent(sitePayload, System.Text.Encoding.UTF8, "application/json");
        var validWhRes = await client.SendAsync(validWhReq);
        Assert.Equal(HttpStatusCode.OK, validWhRes.StatusCode);
        var validWhJson = await validWhRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.StartsWith("DP-", validWhJson.GetProperty("orderNumber").GetString());

        // Provision a 2nd independent store and confirm ZERO cross-tenant marketplace leakage
        var masterLogin = await client.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        Assert.Equal(HttpStatusCode.OK, masterLogin.StatusCode);
        var masterToken = (await masterLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        using var plansReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/plans");
        plansReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        var unlimitedPlanId = (await (await client.SendAsync(plansReq)).Content.ReadFromJsonAsync<JsonElement>())[0].GetProperty("id").GetGuid();

        using var custReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/master/customers-subscriptions");
        custReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        custReq.Content = JsonContent.Create(new
        {
            customerName = "Segunda Loja Holding",
            documentNumber = "11444777000161",
            billingEmail = "dono2@pitako.com.br",
            phone = "16998887766",
            planId = unlimitedPlanId,
            startWithTrial = false
        });
        var custRes = await client.SendAsync(custReq);
        Assert.Equal(HttpStatusCode.Created, custRes.StatusCode);
        var cust2Id = (await custRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customerId").GetGuid();

        using var store2Req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/store/establishments");
        store2Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        store2Req.Content = JsonContent.Create(new
        {
            customerAccountId = cust2Id,
            legalName = "Explosão Açaí Unidade 2 LTDA",
            tradeName = "Explosão Açaí Filial",
            slug = "explosao-filial",
            cnpj = "22.333.444/0001-81",
            segmentCode = "acaiteria"
        });
        var store2Res = await client.SendAsync(store2Req);
        Assert.Equal(HttpStatusCode.Created, store2Res.StatusCode);
        var store2Id = (await store2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tenant").GetProperty("id").GetGuid();

        using var admin2Req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/master/establishments/{store2Id}/admin-user");
        admin2Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        admin2Req.Content = JsonContent.Create(new
        {
            fullName = "Gerente Filial",
            email = "gerente@explosaofilial.com.br",
            password = "Loja2@12345",
            role = 1
        });
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(admin2Req)).StatusCode);

        var login2Res = await client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "explosao-filial",
            email = "gerente@explosaofilial.com.br",
            password = "Loja2@12345"
        });
        Assert.Equal(HttpStatusCode.OK, login2Res.StatusCode);
        var token2 = (await login2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        using var mp2Req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/marketplaces/overview");
        mp2Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        var mp2Res = await client.SendAsync(mp2Req);
        Assert.Equal(HttpStatusCode.OK, mp2Res.StatusCode);
        var mp2Json = await mp2Res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("explosao-filial", mp2Json.GetProperty("storeSlug").GetString());
        Assert.Equal(0, mp2Json.GetProperty("accounts").GetArrayLength());
        Assert.Equal(0, mp2Json.GetProperty("bindings").GetArrayLength());

        // 7. Auto-Provisionamento Completo na Loja 2 ("explosao-filial") + Novos Endpoints Operacionais
        var pubStore2 = await client.GetAsync("/api/v1/public/store/explosao-filial/");
        Assert.Equal(HttpStatusCode.OK, pubStore2.StatusCode);
        var pubStore2Json = await pubStore2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.StartsWith("data:image/svg+xml", pubStore2Json.GetProperty("branding").GetProperty("logoUrl").GetString());

        using var sheets2Req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/inventory/technical-sheets/summary");
        sheets2Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        var sheets2Res = await client.SendAsync(sheets2Req);
        Assert.Equal(HttpStatusCode.OK, sheets2Res.StatusCode);
        Assert.True((await sheets2Res.Content.ReadFromJsonAsync<JsonElement>()).GetArrayLength() >= 1);

        using var printers2Req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/printing/printers");
        printers2Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        var printers2Res = await client.SendAsync(printers2Req);
        Assert.Equal(HttpStatusCode.OK, printers2Res.StatusCode);
        var printersArr = (await printers2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("printers");
        Assert.True(printersArr.GetArrayLength() >= 2);
        var firstPrinterId = printersArr[0].GetProperty("id").GetGuid();

        using var printTestReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/printing/printers/{firstPrinterId}/test");
        printTestReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        var printTestRes = await client.SendAsync(printTestReq);
        Assert.Equal(HttpStatusCode.OK, printTestRes.StatusCode);
        var printPreview = (await printTestRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("previewTicketText").GetString()!;
        Assert.Contains("EXPLOS", printPreview.ToUpperInvariant());
        Assert.DoesNotContain("PITAKO", printPreview.ToUpperInvariant());

        using var coupons2Req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/coupons");
        coupons2Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        var coupons2Res = await client.SendAsync(coupons2Req);
        Assert.Equal(HttpStatusCode.OK, coupons2Res.StatusCode);
        Assert.Contains((await coupons2Res.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray(), c => c.GetProperty("code").GetString() == "PRIMEIRACOMPRA");

        var pubChatPost = await client.PostAsJsonAsync("/api/v1/public/store/explosao-filial/chat", new
        {
            customerName = "Maria Loja 2",
            customerPhone = "16991234567",
            message = "Boa noite, tem copo de 500ml?"
        });
        Assert.Equal(HttpStatusCode.OK, pubChatPost.StatusCode);
        var pubChatJson = await pubChatPost.Content.ReadFromJsonAsync<JsonElement>();
        var convId2 = pubChatJson.GetProperty("conversationId").GetGuid();
        var chatMessages2 = pubChatJson.GetProperty("messages").EnumerateArray().ToList();
        Assert.True(chatMessages2.Count >= 2, $"Expected automatic grounded reply in chat, got {chatMessages2.Count} messages");
        Assert.Contains(chatMessages2, m => m.GetProperty("direction").GetString()!.StartsWith("Outbound", StringComparison.OrdinalIgnoreCase));

        using var reply2Req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/whatsapp/conversations/{convId2}/reply");
        reply2Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        reply2Req.Content = JsonContent.Create(new { messageText = "Sim! Copo 500ml disponível no cardápio." });
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(reply2Req)).StatusCode);

        using var waDashReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/whatsapp/dashboard");
        waDashReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        var waDashRes = await client.SendAsync(waDashReq);
        Assert.Equal(HttpStatusCode.OK, waDashRes.StatusCode);
        Assert.True((await waDashRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("conversations").GetArrayLength() >= 1);

        using var execRepReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/reports/executive?days=7");
        execRepReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(execRepReq)).StatusCode);

        using var secLogsReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/security/audit-logs");
        secLogsReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(secLogsReq)).StatusCode);

        using var opsSetReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/store/operational-settings");
        opsSetReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        var opsSetRes = await client.SendAsync(opsSetReq);
        Assert.Equal(HttpStatusCode.OK, opsSetRes.StatusCode);
        var opsSetJson = await opsSetRes.Content.ReadFromJsonAsync<JsonElement>();
        var scheduleDays = opsSetJson.GetProperty("schedule").EnumerateArray().Select(s => s.GetProperty("dayOfWeek").GetInt32()).ToArray();
        Assert.Equal([0, 1, 2, 3, 4, 5, 6], scheduleDays);

        using var kitReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/catalog/import-spreadsheet-kit");
        kitReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        kitReq.Content = JsonContent.Create(new { segmentCode = "pizzaria" });
        var kitRes = await client.SendAsync(kitReq);
        Assert.Equal(HttpStatusCode.OK, kitRes.StatusCode);

        // 8. Media PC Upload, Segment Artwork, Full Product Config, Quick Tech Sheet & QR PIX Direct Settlement
        var segArtRes = await client.GetAsync("/api/v1/public/segment-art/pizzaria/mussarela");
        Assert.Equal(HttpStatusCode.OK, segArtRes.StatusCode);
        Assert.Equal("image/svg+xml", segArtRes.Content.Headers.ContentType?.MediaType);

        // 1x1 PNG pixel base64
        const string tinyPng = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";
        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/catalog/upload-image");
        uploadReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        uploadReq.Content = JsonContent.Create(new { base64DataUrl = tinyPng, fileName = "pizza.png" });
        var uploadRes = await client.SendAsync(uploadReq);
        Assert.Equal(HttpStatusCode.OK, uploadRes.StatusCode);
        var uploadedUrl = (await uploadRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!;
        Assert.StartsWith("/api/v1/public/media/", uploadedUrl);

        var mediaGetRes = await client.GetAsync(uploadedUrl);
        Assert.Equal(HttpStatusCode.OK, mediaGetRes.StatusCode);
        Assert.Equal("image/png", mediaGetRes.Content.Headers.ContentType?.MediaType);

        var menu2Res = await client.GetAsync("/api/v1/public/store/explosao-filial/menu");
        Assert.Equal(HttpStatusCode.OK, menu2Res.StatusCode);
        var prods2Arr = (await menu2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("products").EnumerateArray().ToList();
        Assert.NotEmpty(prods2Arr);
        var prod2 = prods2Arr[0];
        var prod2Id = prod2.GetProperty("id").GetGuid();
        var cat2Id = prod2.GetProperty("categoryId").GetGuid();

        using var fullCfgReq = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/catalog/products/{prod2Id}/full-config");
        fullCfgReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        fullCfgReq.Content = JsonContent.Create(new
        {
            categoryId = cat2Id,
            name = "Pizza Especial Configurada",
            description = "Teste completo",
            basePrice = 49.90m,
            isNew = true,
            isPromotion = true,
            isFeatured = true,
            displayOrder = 1,
            pricingStrategy = 1,
            imageUrl = uploadedUrl,
            attachedGroupIds = Array.Empty<Guid>(),
            sizes = new[]
            {
                new
                {
                    id = (Guid?)null,
                    variationName = "Grande 8 fatias",
                    price = 54.90m,
                    measureAmount = (decimal?)8m,
                    measureUnit = "fatias",
                    maxFlavors = 2,
                    freeAllowance = 3,
                    costAmount = (decimal?)19.50m,
                    allowPaidExtras = true,
                    description = "Custo R$ 19,50"
                }
            }
        });
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(fullCfgReq)).StatusCode);

        using var sheetsAgainReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/inventory/technical-sheets/summary");
        sheetsAgainReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        var sheet2Id = (await (await client.SendAsync(sheetsAgainReq)).Content.ReadFromJsonAsync<JsonElement>())[0].GetProperty("id").GetGuid();

        using var quickSheetReq = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/inventory/technical-sheets/{sheet2Id}/quick-ingredients");
        quickSheetReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        quickSheetReq.Content = JsonContent.Create(new
        {
            name = "Ficha Atualizada Teste",
            yieldQuantity = 1m,
            yieldUnitCode = "un",
            notes = "Editada no teste E2E",
            ingredients = new[]
            {
                new
                {
                    supplyItemId = (Guid?)null,
                    newSupplyName = "Catupiry Original Teste",
                    quantity = 80m,
                    unitCode = "g",
                    unitPriceAmount = (decimal?)0.06m,
                    lossPercent = 0m
                }
            },
            packagings = Array.Empty<object>()
        });
        var quickSheetRes = await client.SendAsync(quickSheetReq);
        Assert.Equal(HttpStatusCode.OK, quickSheetRes.StatusCode);

        var qrPixGen = await client.PostAsJsonAsync($"/api/v1/public/qr/acai-demo/{qrToken}/pay", new
        {
            paymentMethod = "PIX",
            splitCount = 1,
            confirmImmediatePayment = false
        });
        Assert.Equal(HttpStatusCode.OK, qrPixGen.StatusCode);
        var qrPixJson = await qrPixGen.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("BR.GOV.BCB.PIX", qrPixJson.GetProperty("pixBrCode").GetString(), StringComparison.OrdinalIgnoreCase);

        var qrPixPayAnon = await client.PostAsJsonAsync($"/api/v1/public/qr/acai-demo/{qrToken}/pay", new
        {
            paymentMethod = "PIX",
            splitCount = 1,
            confirmImmediatePayment = true
        });
        Assert.Equal(HttpStatusCode.Forbidden, qrPixPayAnon.StatusCode);

        using var qrPixPayReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/public/qr/acai-demo/{qrToken}/pay");
        qrPixPayReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        qrPixPayReq.Content = JsonContent.Create(new
        {
            paymentMethod = "PIX",
            splitCount = 1,
            confirmImmediatePayment = true
        });
        var qrPixPay = await client.SendAsync(qrPixPayReq);
        Assert.Equal(HttpStatusCode.OK, qrPixPay.StatusCode);
        Assert.True((await qrPixPay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("alreadyPaid").GetBoolean());

        // 9. Onboarding Welcome Email + Forgot Password Flow + Waiter Call / RequestBill + Live Alerts + Product Delete + FirstOrderOnly Coupon + CustomerOrderCount
        using var outboxReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/email-outbox");
        outboxReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        var outboxRes = await client.SendAsync(outboxReq);
        Assert.Equal(HttpStatusCode.OK, outboxRes.StatusCode);
        var outboxItems = (await outboxRes.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        Assert.Contains(outboxItems, e => e.GetProperty("toEmail").GetString() == "dono2@pitako.com.br");
        Assert.Contains(outboxItems, e =>
            e.GetProperty("toEmail").GetString() == "gerente@explosaofilial.com.br" &&
            e.GetProperty("bodyText").GetString()!.Contains("/login?loja=explosao-filial"));

        var forgotRes = await client.PostAsJsonAsync("/api/v1/auth/password-recovery", new
        {
            email = "gerente@explosaofilial.com.br"
        });
        Assert.Equal(HttpStatusCode.OK, forgotRes.StatusCode);
        var resetLinkOutbox = (await forgotRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("resetLinkOutbox").GetString()!;
        Assert.Contains("token=", resetLinkOutbox);
        var rawResetToken = Uri.UnescapeDataString(resetLinkOutbox.Split("token=", 2)[1]);

        var completeResetRes = await client.PostAsJsonAsync("/api/v1/auth/password-reset/complete", new
        {
            token = rawResetToken,
            newPassword = "NovaSenha@2026!"
        });
        Assert.Equal(HttpStatusCode.OK, completeResetRes.StatusCode);

        var reloginRes = await client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "explosao-filial",
            email = "gerente@explosaofilial.com.br",
            password = "NovaSenha@2026!"
        });
        Assert.Equal(HttpStatusCode.OK, reloginRes.StatusCode);
        token2 = (await reloginRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // Chamar Garçom (1) e Pedir Conta (2) na mesa mesmo após quitação anterior -> deve reativar e notificar o painel!
        var waiterCall1 = await client.PostAsJsonAsync($"/api/v1/public/qr/acai-demo/{qrToken}/waiter-call", new { callType = 1, notes = "Chamar Garçom E2E" });
        Assert.Equal(HttpStatusCode.Created, waiterCall1.StatusCode);
        var waiterCall2 = await client.PostAsJsonAsync($"/api/v1/public/qr/acai-demo/{qrToken}/waiter-call", new { callType = 2, notes = "Pedir Conta E2E" });
        Assert.Equal(HttpStatusCode.Created, waiterCall2.StatusCode);

        using var liveAlertsReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/store/live-alerts");
        liveAlertsReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var liveAlertsRes = await client.SendAsync(liveAlertsReq);
        Assert.Equal(HttpStatusCode.OK, liveAlertsRes.StatusCode);
        var liveAlertsJson = await liveAlertsRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(liveAlertsJson.GetProperty("pendingWaiterCalls").GetArrayLength() >= 2);

        // Delete Product -> deve sumir da listagem /api/v1/catalog/products
        using var delProdReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/catalog/products/{prod2Id}");
        delProdReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(delProdReq)).StatusCode);

        using var listAfterDelReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog/products");
        listAfterDelReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        var remainingProds = (await (await client.SendAsync(listAfterDelReq)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("products").EnumerateArray().ToList();
        Assert.DoesNotContain(remainingProds, p => p.GetProperty("id").GetGuid() == prod2Id);

        // FirstOrderOnly Coupon + customerOrderCount em /orders/all
        using var firstCouponReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/coupons");
        firstCouponReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        firstCouponReq.Content = JsonContent.Create(new
        {
            code = "BEMVINDO1",
            discountType = 2,
            discountValue = 5.00m,
            validFromUtc = DateTimeOffset.UtcNow.AddMinutes(-5),
            validUntilUtc = DateTimeOffset.UtcNow.AddDays(3),
            minimumOrderAmount = 10.00m,
            maxTotalUses = 100,
            maxUsesPerCustomer = 1,
            firstOrderOnly = true
        });
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(firstCouponReq)).StatusCode);

        var cartOkFirst = await client.PostAsJsonAsync("/api/v1/public/store/acai-demo/cart/sess-new-first/items", new
        {
            kind = "catalog",
            productId = firstProductId,
            variationId = firstVariationId,
            quantity = 1
        });
        Assert.Equal(HttpStatusCode.OK, cartOkFirst.StatusCode);

        var applyFirstOk = await client.PostAsJsonAsync("/api/v1/public/store/acai-demo/cart/sess-new-first/coupon", new
        {
            couponCode = "BEMVINDO1",
            customerPhone = "16988887777",
            customerName = "Cliente Realmente Novo"
        });
        Assert.Equal(HttpStatusCode.OK, applyFirstOk.StatusCode);

        var placeFirstOrder = await client.PostAsJsonAsync("/api/v1/public/store/acai-demo/checkout", new
        {
            customerName = "Cliente Realmente Novo",
            customerPhone = "16988887777",
            fulfillmentMode = 2,
            cartSessionKey = "sess-new-first",
            paymentMethod = "PIX"
        });
        Assert.Equal(HttpStatusCode.Created, placeFirstOrder.StatusCode);

        // 2ª tentativa com mesmo cliente para cupom 1º Pedido deve falhar!
        var cart2 = await client.PostAsJsonAsync("/api/v1/public/store/acai-demo/cart/sess-repeat/items", new
        {
            kind = "catalog",
            productId = firstProductId,
            variationId = firstVariationId,
            quantity = 1
        });
        Assert.Equal(HttpStatusCode.OK, cart2.StatusCode);
        var applyRepeatBlocked = await client.PostAsJsonAsync("/api/v1/public/store/acai-demo/cart/sess-repeat/coupon", new
        {
            couponCode = "BEMVINDO1",
            customerPhone = "16988887777",
            customerName = "Cliente Realmente Novo"
        });
        Assert.Equal(HttpStatusCode.Conflict, applyRepeatBlocked.StatusCode);

        using var ordersCountReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders/all");
        ordersCountReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var ordersCountRes = await client.SendAsync(ordersCountReq);
        Assert.Equal(HttpStatusCode.OK, ordersCountRes.StatusCode);
        var allOrd = (await ordersCountRes.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        Assert.Contains(allOrd, o =>
            o.GetProperty("customerName").GetString() == "Cliente Realmente Novo" &&
            o.GetProperty("customerOrderCount").GetInt32() >= 1);
    }

    [Fact]
    public async Task LocalAgent_Pairing_PrintQueue_Poll_Ack_And_Revoke_ShouldWorkEndToEnd()
    {
        var client = _client!;
        var loginRes = await client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        var storeToken = (await loginRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("accessToken")
            .GetString()!;

        // 1. Gerar token do Agente Local para a loja
        using var tokenReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/printing/agent/token");
        tokenReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var tokenRes = await client.SendAsync(tokenReq);
        Assert.Equal(HttpStatusCode.OK, tokenRes.StatusCode);
        var tokenJson = await tokenRes.Content.ReadFromJsonAsync<JsonElement>();
        var agentToken = tokenJson.GetProperty("agentToken").GetString()!;
        Assert.StartsWith("pitako_ag_", agentToken, StringComparison.Ordinal);

        // 2. Listar impressoras e disparar impressão teste -> deve enfileirar para o Agente Local
        using var printersReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/printing/printers");
        printersReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var printersRes = await client.SendAsync(printersReq);
        Assert.Equal(HttpStatusCode.OK, printersRes.StatusCode);
        var firstPrinterId = (await printersRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("printers")[0]
            .GetProperty("id")
            .GetGuid();

        using var testPrintReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/printing/printers/{firstPrinterId}/test");
        testPrintReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var testPrintRes = await client.SendAsync(testPrintReq);
        Assert.Equal(HttpStatusCode.OK, testPrintRes.StatusCode);
        var testPrintJson = await testPrintRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(testPrintJson.GetProperty("queuedForLocalAgent").GetBoolean());

        // 3. Agente consulta fila (/agent/poll) e confirma impressão (/agent/jobs/{id}/ack)
        using var pollReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/printing/agent/poll");
        pollReq.Headers.Add("X-Pitako-Agent-Token", agentToken);
        pollReq.Content = JsonContent.Create(new
        {
            agentVersion = "1.0.0",
            machineName = "CAIXA-WIN-01",
            localBridgePort = 18450,
            installedPrinters = new[] { "EPSON TM-T20X" },
            serialPorts = new[] { "COM3" }
        });
        var pollRes = await client.SendAsync(pollReq);
        Assert.Equal(HttpStatusCode.OK, pollRes.StatusCode);
        var pollJson = await pollRes.Content.ReadFromJsonAsync<JsonElement>();
        var pendingJobs = pollJson.GetProperty("pendingJobs").EnumerateArray().ToList();
        Assert.Single(pendingJobs);
        var jobId = pendingJobs[0].GetProperty("jobId").GetGuid();

        using var ackReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/printing/agent/jobs/{jobId}/ack");
        ackReq.Headers.Add("X-Pitako-Agent-Token", agentToken);
        ackReq.Content = JsonContent.Create(new { printed = true });
        var ackRes = await client.SendAsync(ackReq);
        Assert.Equal(HttpStatusCode.OK, ackRes.StatusCode);
        var ackJson = await ackRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Printed", ackJson.GetProperty("status").GetString());

        // 4. Status do painel deve mostrar Online com máquina e impressoras detectadas
        using var stReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/printing/agent/status");
        stReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        var stRes = await client.SendAsync(stReq);
        Assert.Equal(HttpStatusCode.OK, stRes.StatusCode);
        var stJson = await stRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(stJson.GetProperty("isOnline").GetBoolean());
        Assert.Equal("CAIXA-WIN-01", stJson.GetProperty("machineName").GetString());

        // 5. Revogação do token bloqueia novo poll (401)
        using var delReq = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/printing/agent/token");
        delReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(delReq)).StatusCode);

        using var pollRevokedReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/printing/agent/poll");
        pollRevokedReq.Headers.Add("X-Pitako-Agent-Token", agentToken);
        pollRevokedReq.Content = JsonContent.Create(new { machineName = "CAIXA-WIN-01" });
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(pollRevokedReq)).StatusCode);
    }
}
