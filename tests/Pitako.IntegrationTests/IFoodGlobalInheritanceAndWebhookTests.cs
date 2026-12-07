using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Pitako.Api;
using Pitako.Api.Bootstrap;
using Pitako.Api.Composition;
using Xunit;

namespace Pitako.IntegrationTests;

public sealed class IFoodGlobalInheritanceAndWebhookTests : IAsyncLifetime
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
    public async Task MasterGlobalIFood_ShouldInheritToExistingAndNewStores_AndHandleKeepAliveAndCentralizedOrders()
    {
        var client = _client!;
        const string clientId = "ifood-global-app-test-2026";
        const string clientSecret = "ifood-super-secret-hmac-key-2026";

        // 1. Login Master SaaS e cria uma loja PRÉ-EXISTENTE antes de configurar o App Global iFood
        var masterLogin = await client.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        Assert.Equal(HttpStatusCode.OK, masterLogin.StatusCode);
        var masterToken = (await masterLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        using var plansReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/plans");
        plansReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        var planId = (await (await client.SendAsync(plansReq)).Content.ReadFromJsonAsync<JsonElement>())[0].GetProperty("id").GetGuid();

        using var custReqPre = new HttpRequestMessage(HttpMethod.Post, "/api/v1/master/customers-subscriptions");
        custReqPre.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        custReqPre.Content = JsonContent.Create(new
        {
            customerName = "Loja Preexistente Holding",
            documentNumber = "33444555000181",
            billingEmail = "pre@pitako.com.br",
            phone = "16998001122",
            planId,
            startWithTrial = false
        });
        var custPreRes = await client.SendAsync(custReqPre);
        Assert.Equal(HttpStatusCode.Created, custPreRes.StatusCode);
        var custPreId = (await custPreRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customerId").GetGuid();

        using var storePreReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/store/establishments");
        storePreReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        storePreReq.Content = JsonContent.Create(new
        {
            customerAccountId = custPreId,
            legalName = "Loja Preexistente LTDA",
            tradeName = "Loja Preexistente",
            slug = "loja-preexistente",
            cnpj = "33.444.555/0001-81",
            segmentCode = "acaiteria"
        });
        var storePreRes = await client.SendAsync(storePreReq);
        Assert.Equal(HttpStatusCode.Created, storePreRes.StatusCode);
        var storePreId = (await storePreRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tenant").GetProperty("id").GetGuid();

        using var admPreReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/master/establishments/{storePreId}/admin-user");
        admPreReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        admPreReq.Content = JsonContent.Create(new
        {
            fullName = "Admin Preexistente",
            email = "admin@pre.com.br",
            password = "Pre@12345",
            role = 1
        });
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(admPreReq)).StatusCode);

        // Salva App Global iFood com aplicação imediata às lojas existentes (loja-preexistente)
        using var putMasterIfood = new HttpRequestMessage(HttpMethod.Put, "/api/v1/master/marketplaces/ifood");
        putMasterIfood.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        putMasterIfood.Content = JsonContent.Create(new
        {
            clientId,
            clientSecret,
            accountLabel = "App Centralizado iFood Pitako",
            mode = "TEST",
            applyToExistingStores = true
        });
        var putRes = await client.SendAsync(putMasterIfood);
        Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
        var putJson = await putRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(putJson.GetProperty("configured").GetBoolean());
        Assert.True(putJson.GetProperty("backfilledStoresCount").GetInt32() >= 1);

        // 2. Loja pré-existente já herdou a conta iFood e vê platformIFood configurado
        var store1Login = await client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "loja-preexistente",
            email = "admin@pre.com.br",
            password = "Pre@12345"
        });
        Assert.Equal(HttpStatusCode.OK, store1Login.StatusCode);
        var store1Token = (await store1Login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        using var ov1Req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/marketplaces/overview");
        ov1Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store1Token);
        var ov1Json = await (await client.SendAsync(ov1Req)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(ov1Json.GetProperty("platformIFood").GetProperty("configured").GetBoolean());
        Assert.Contains(ov1Json.GetProperty("accounts").EnumerateArray(), a =>
            a.GetProperty("providerName").GetString() == "IFood" &&
            a.GetProperty("clientOrMerchantIdentifier").GetString() == clientId);

        // 3. Criar uma NOVA loja depois (explosao-acai) -> nova loja já nasce herdando automaticamente o App iFood
        using var custReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/master/customers-subscriptions");
        custReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        custReq.Content = JsonContent.Create(new
        {
            customerName = "Explosão Holding",
            documentNumber = "44555666000181",
            billingEmail = "dono@explosao.com.br",
            phone = "16999001122",
            planId,
            startWithTrial = false
        });
        var custRes = await client.SendAsync(custReq);
        Assert.Equal(HttpStatusCode.Created, custRes.StatusCode);
        var custId = (await custRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customerId").GetGuid();

        using var store2Req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/store/establishments");
        store2Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        store2Req.Content = JsonContent.Create(new
        {
            customerAccountId = custId,
            legalName = "Explosão Açaí LTDA",
            tradeName = "Explosão Açaí",
            slug = "explosao-acai",
            cnpj = "44.555.666/0001-81",
            segmentCode = "acaiteria"
        });
        var store2Res = await client.SendAsync(store2Req);
        Assert.Equal(HttpStatusCode.Created, store2Res.StatusCode);
        var store2Id = (await store2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tenant").GetProperty("id").GetGuid();

        using var adm2Req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/master/establishments/{store2Id}/admin-user");
        adm2Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        adm2Req.Content = JsonContent.Create(new
        {
            fullName = "Admin Explosão",
            email = "admin@explosao.com.br",
            password = "Explosao@12345",
            role = 1
        });
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(adm2Req)).StatusCode);

        var store2Login = await client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "explosao-acai",
            email = "admin@explosao.com.br",
            password = "Explosao@12345"
        });
        Assert.Equal(HttpStatusCode.OK, store2Login.StatusCode);
        var store2Token = (await store2Login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        using var ov2Req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/marketplaces/overview");
        ov2Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store2Token);
        var ov2Json = await (await client.SendAsync(ov2Req)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(ov2Json.GetProperty("platformIFood").GetProperty("configured").GetBoolean());
        var inheritedAccId = ov2Json.GetProperty("accounts").EnumerateArray()
            .First(a => a.GetProperty("providerName").GetString() == "IFood")
            .GetProperty("id")
            .GetGuid();

        // Vincular merchant iFood à Explosão Açaí
        const string merchantUuid = "aaaa1111-bbbb-2222-cccc-333344445555";
        using var bindReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/marketplaces/bindings");
        bindReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store2Token);
        bindReq.Content = JsonContent.Create(new
        {
            partnerAccountId = inheritedAccId,
            externalMerchantId = merchantUuid,
            externalStoreName = "Explosão Açaí - iFood",
            autoAcceptOrders = true
        });
        var bindRes = await client.SendAsync(bindReq);
        Assert.Equal(HttpStatusCode.Created, bindRes.StatusCode);
        var bindingId = (await bindRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Tentativa de outra loja (loja-preexistente) vincular o MESMO Merchant ID deve falhar (409 Conflict)
        using var hijackReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/marketplaces/ifood/bind-by-merchant-id");
        hijackReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store1Token);
        hijackReq.Content = JsonContent.Create(new { merchantId = merchantUuid, externalStoreName = "Invasão", autoAcceptOrders = true });
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(hijackReq)).StatusCode);

        // 4. Testar Webhook Centralizado iFood: KEEPALIVE inválido (401) e válido (200 OK)
        const string keepAliveBody = """{"id":"evt-ka-1","code":"KEEPALIVE","fullCode":"KEEPALIVE","merchantIds":["aaaa1111-bbbb-2222-cccc-333344445555"]}""";
        using var kaBadReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/public/webhooks/marketplaces/ifood");
        kaBadReq.Headers.Add("X-IFood-Signature", "0000invalid0000");
        kaBadReq.Content = new StringContent(keepAliveBody, Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(kaBadReq)).StatusCode);

        var kaSig = SignHmac(clientSecret, keepAliveBody);
        using var kaOkReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/public/webhooks/marketplaces/ifood");
        kaOkReq.Headers.Add("X-IFood-Signature", kaSig);
        kaOkReq.Content = new StringContent(keepAliveBody, Encoding.UTF8, "application/json");
        var kaOkRes = await client.SendAsync(kaOkReq);
        Assert.Equal(HttpStatusCode.OK, kaOkRes.StatusCode);
        var kaOkJson = await kaOkRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, kaOkJson.GetProperty("keepAlive").GetInt32());

        // 5. Pedido iFood enviado para URL centralizada (sem slug) cai apenas na loja Explosão Açaí com idempotência
        var orderPayload = $$"""
        {
          "orderId": "IF-EXT-ORD-7788",
          "displayId": "7788",
          "merchantId": "{{merchantUuid}}",
          "customerName": "Lucas iFood",
          "deliveryFee": 6.00,
          "discounts": 0.00,
          "totalAmount": 35.90,
          "orderType": "DELIVERY",
          "items": [
            { "externalCode": "SKU-EXP-500", "name": "Explosão Copo 500ml", "quantity": 1, "unitPrice": 29.90 }
          ]
        }
        """;
        var ordSig = SignHmac(clientSecret, orderPayload);
        using var ordReq1 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/public/webhooks/marketplaces/ifood");
        ordReq1.Headers.Add("X-IFood-Signature", ordSig);
        ordReq1.Headers.Add("X-Event-Id", "evt-ord-7788");
        ordReq1.Content = new StringContent(orderPayload, Encoding.UTF8, "application/json");
        var ordRes1 = await client.SendAsync(ordReq1);
        Assert.Equal(HttpStatusCode.OK, ordRes1.StatusCode);
        var ordJson1 = await ordRes1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, ordJson1.GetProperty("processedOrders").GetInt32());
        var createdNumber = ordJson1.GetProperty("createdOrderNumbers")[0].GetString()!;

        // Reenvio duplicado não duplica pedido
        using var ordReq2 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/public/webhooks/marketplaces/ifood");
        ordReq2.Headers.Add("X-IFood-Signature", ordSig);
        ordReq2.Headers.Add("X-Event-Id", "evt-ord-7788-retry");
        ordReq2.Content = new StringContent(orderPayload, Encoding.UTF8, "application/json");
        var ordJson2 = await (await client.SendAsync(ordReq2)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, ordJson2.GetProperty("processedOrders").GetInt32());
        Assert.Equal(1, ordJson2.GetProperty("ignoredDuplicates").GetInt32());

        // Pedido aparece no Kanban da Explosão Açaí e NÃO vaza para acai-demo
        using var kanban2Req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders/kanban");
        kanban2Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store2Token);
        var kanban2Body = await (await client.SendAsync(kanban2Req)).Content.ReadAsStringAsync();
        Assert.Contains(createdNumber, kanban2Body);

        using var kanban1Req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders/kanban");
        kanban1Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store1Token);
        var kanban1Body = await (await client.SendAsync(kanban1Req)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Lucas iFood", kanban1Body);

        // 6. Pausa em lote e Remoção de vínculo na Explosão Açaí + re-vínculo liberado para outra loja
        using var bulkReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/marketplaces/bindings/bulk-toggle");
        bulkReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store2Token);
        bulkReq.Content = JsonContent.Create(new { bindingIds = (Guid[]?)null, pauseStore = true, reason = "Teste pausa lote" });
        var bulkRes = await client.SendAsync(bulkReq);
        Assert.Equal(HttpStatusCode.OK, bulkRes.StatusCode);
        Assert.Equal(1, (await bulkRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalTargets").GetInt32());

        using var delReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/marketplaces/bindings/{bindingId}");
        delReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store2Token);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(delReq)).StatusCode);

        // Agora liberado, loja-preexistente consegue vincular o Merchant ID via endpoint iFood direto
        using var rebindReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/marketplaces/ifood/bind-by-merchant-id");
        rebindReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store1Token);
        rebindReq.Content = JsonContent.Create(new { merchantId = merchantUuid, externalStoreName = "Loja Preexistente iFood", autoAcceptOrders = false });
        var rebindRes = await client.SendAsync(rebindReq);
        Assert.Equal(HttpStatusCode.Created, rebindRes.StatusCode);
        var reboundId = (await rebindRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // 7. Alternar Aceite Automático no vínculo (PATCH) e na chave geral do Kanban (/pedidos)
        using var patchAaReq = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/marketplaces/bindings/{reboundId}/auto-accept");
        patchAaReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store1Token);
        patchAaReq.Content = JsonContent.Create(new { autoAcceptOrders = true });
        var patchAaRes = await client.SendAsync(patchAaReq);
        Assert.Equal(HttpStatusCode.OK, patchAaRes.StatusCode);
        Assert.True((await patchAaRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoAcceptOrders").GetBoolean());

        // Chave Kanban da Explosão Açaí começa OFF (Received), vira ON -> InPreparation
        using var getAaReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders/auto-accept-setting");
        getAaReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store2Token);
        var getAaJson = await (await client.SendAsync(getAaReq)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(getAaJson.GetProperty("autoAcceptKanbanOrders").GetBoolean());

        var pubMenuJson = await (await client.GetAsync("/api/v1/public/store/explosao-acai/menu")).Content.ReadFromJsonAsync<JsonElement>();
        var prodList = pubMenuJson.GetProperty("products").EnumerateArray().ToList();
        var targetProd = prodList.FirstOrDefault(p => !p.TryGetProperty("modifierGroupIds", out var mg) || mg.GetArrayLength() == 0);
        if (targetProd.ValueKind != JsonValueKind.Object)
            targetProd = prodList[0];
        var prodId = targetProd.GetProperty("id").GetGuid();
        Guid? variationId = targetProd.TryGetProperty("variations", out var vars) && vars.ValueKind == JsonValueKind.Array && vars.GetArrayLength() > 0
            ? vars[0].GetProperty("id").GetGuid()
            : null;

        var addOffRes = await client.PostAsJsonAsync("/api/v1/public/store/explosao-acai/cart/aa-off/items", new
        {
            kind = "catalog",
            productId = prodId,
            variationId,
            quantity = 1
        });
        Assert.Equal(HttpStatusCode.OK, addOffRes.StatusCode);
        var ordManualRes = await client.PostAsJsonAsync("/api/v1/public/store/explosao-acai/checkout", new
        {
            customerName = "Cliente Manual",
            customerPhone = "16991112233",
            fulfillmentMode = 2,
            cartSessionKey = "aa-off",
            paymentMethod = "PIX",
            lgpdConsentAccepted = true
        });
        Assert.True(ordManualRes.StatusCode == HttpStatusCode.Created, $"Expected 201 Created, got {ordManualRes.StatusCode}: {await ordManualRes.Content.ReadAsStringAsync()}");
        var ordManualId = (await ordManualRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var putAaReq = new HttpRequestMessage(HttpMethod.Put, "/api/v1/orders/auto-accept-setting");
        putAaReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store2Token);
        putAaReq.Content = JsonContent.Create(new
        {
            autoAcceptKanbanOrders = true,
            autoAcceptIncludeMarketplaces = true,
            autoAcceptTargetStatus = "InPreparation"
        });
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(putAaReq)).StatusCode);

        var addOnRes = await client.PostAsJsonAsync("/api/v1/public/store/explosao-acai/cart/aa-on/items", new
        {
            kind = "catalog",
            productId = prodId,
            variationId,
            quantity = 1
        });
        Assert.Equal(HttpStatusCode.OK, addOnRes.StatusCode);
        var ordAutoRes = await client.PostAsJsonAsync("/api/v1/public/store/explosao-acai/checkout", new
        {
            customerName = "Cliente AutoAceite",
            customerPhone = "16994445566",
            fulfillmentMode = 2,
            cartSessionKey = "aa-on",
            paymentMethod = "PIX",
            lgpdConsentAccepted = true
        });
        Assert.True(ordAutoRes.StatusCode == HttpStatusCode.Created, $"Expected 201 Created, got {ordAutoRes.StatusCode}: {await ordAutoRes.Content.ReadAsStringAsync()}");
        var ordAutoId = (await ordAutoRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var kbVerifyReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders/kanban");
        kbVerifyReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", store2Token);
        var kbJson = await (await client.SendAsync(kbVerifyReq)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(kbJson.GetProperty("received").EnumerateArray(), o => o.GetProperty("id").GetGuid() == ordManualId);
        Assert.Contains(kbJson.GetProperty("inPreparation").EnumerateArray(), o => o.GetProperty("id").GetGuid() == ordAutoId);
    }

    private static string SignHmac(string secret, string rawBody) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(rawBody))).ToLowerInvariant();
}
