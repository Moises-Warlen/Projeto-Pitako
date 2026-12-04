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

public sealed class DeliveryRoutesAndCourierFleetE2ETests : IAsyncLifetime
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

    private static HttpRequestMessage AuthReq(HttpMethod method, string url, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            req.Content = JsonContent.Create(body);
        return req;
    }

    [Fact]
    public async Task FullFleetLifecycle_DuplicateOrderBlock_Transfer_Cancel_CourierPinLockout_Occurrence_AndSettlementCsv()
    {
        // 1. Login Master -> configurar Google Maps settings & validar RBAC SaaS
        var masterLogin = await _client!.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        Assert.Equal(HttpStatusCode.OK, masterLogin.StatusCode);
        var masterToken = (await masterLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var putMaps = await _client.SendAsync(AuthReq(HttpMethod.Put, "/api/v1/master/maps-settings", masterToken, new
        {
            googleMapsApiKey = "AIzaTestKeyForMasking123456",
            providerMode = "GoogleWithOsmFallback"
        }));
        Assert.Equal(HttpStatusCode.OK, putMaps.StatusCode);
        var mapsBody = await putMaps.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(mapsBody.GetProperty("isConfigured").GetBoolean());
        Assert.DoesNotContain("TestKeyForMasking", mapsBody.ToString());

        var getMaps = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/master/maps-settings", masterToken));
        Assert.Equal(HttpStatusCode.OK, getMaps.StatusCode);

        // 2. Login Loja Demo (admin@tropicalexpress.com.br) -> loja tenta acessar master/maps-settings => 403
        var storeLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        Assert.Equal(HttpStatusCode.OK, storeLogin.StatusCode);
        var storeToken = (await storeLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var forbiddenMaps = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/master/maps-settings", storeToken));
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenMaps.StatusCode);

        // 3. Criar usuário Courier para vincular ao motoboy e testar portal /courier/me/*
        var courierEmail = $"moto.{Guid.NewGuid():N}@acai-demo.local";
        var createUserRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/store/users", storeToken, new
        {
            fullName = "Carlos Entregador",
            email = courierEmail,
            password = "Moto!2026Strong",
            role = 7 // EstablishmentRole.Courier
        }));
        Assert.Equal(HttpStatusCode.Created, createUserRes.StatusCode);
        var courierUserId = (await createUserRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var courierLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = courierEmail,
            password = "Moto!2026Strong"
        });
        Assert.Equal(HttpStatusCode.OK, courierLogin.StatusCode);
        var courierToken = (await courierLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // Segurança: Courier NÃO pode criar outro motoboy nem acessar relatórios financeiros administrativos
        var courierCreateForbidden = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/couriers", courierToken, new
        {
            fullName = "Hacker Moto",
            phone = "16999998888"
        }));
        Assert.Equal(HttpStatusCode.Forbidden, courierCreateForbidden.StatusCode);

        var courierReportsForbidden = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/reports/executive", courierToken));
        Assert.Equal(HttpStatusCode.Forbidden, courierReportsForbidden.StatusCode);

        // 4. Cadastrar 2 Motoboys Próprios (c1 vinculado a courierUserId, c2 para transferência) + testar Update & Status
        var c1Res = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/couriers", storeToken, new
        {
            fullName = "Carlos Motoboy",
            phone = "16991112222",
            vehicleType = 1,
            commissionMode = 1,
            fixedCommissionAmount = 7.00m,
            licensePlate = "PIT-9A01",
            linkedUserId = courierUserId,
            dailyRateAmount = 60.00m
        }));
        Assert.Equal(HttpStatusCode.Created, c1Res.StatusCode);
        var c1Id = (await c1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var c2Res = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/couriers", storeToken, new
        {
            fullName = "Bruno Reserva",
            phone = "16993334444",
            vehicleType = 1,
            commissionMode = 1,
            fixedCommissionAmount = 8.00m,
            licensePlate = "PIT-9B02"
        }));
        Assert.Equal(HttpStatusCode.Created, c2Res.StatusCode);
        var c2Id = (await c2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // 5. Política de entrega: adicionar DistanceTier e validar GET
        var policyRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/delivery/policy", storeToken));
        Assert.Equal(HttpStatusCode.OK, policyRes.StatusCode);
        var policyJson = await policyRes.Content.ReadFromJsonAsync<JsonElement>();
        if (policyJson.ValueKind == JsonValueKind.Object && policyJson.TryGetProperty("id", out var pidProp))
        {
            var policyId = pidProp.GetGuid();
            var addTier = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/delivery/policy/{policyId}/tiers", storeToken, new
            {
                minKm = 0m,
                maxKm = 4m,
                feeAmount = 6.50m,
                estimatedMinutes = 25
            }));
            Assert.Equal(HttpStatusCode.OK, addTier.StatusCode);
        }

        // 6. Criar 2 pedidos Delivery via Checkout Público com coordenadas reais
        var menuRes = await _client.GetFromJsonAsync<JsonElement>("/api/v1/public/store/acai-demo/menu");
        var productsList = menuRes.GetProperty("products").EnumerateArray().ToList();
        var simpleProd = productsList.FirstOrDefault(p => !p.TryGetProperty("modifierGroupIds", out var mg) || mg.GetArrayLength() == 0);
        var firstProdId = (simpleProd.ValueKind == JsonValueKind.Object ? simpleProd : productsList[0]).GetProperty("id").GetGuid();

        async Task<(Guid Id, string OrderNumber, string PinCode)> PlaceDeliveryOrder(string customerName, double lat, double lng)
        {
            var sessionKey = $"sess-fleet-{Guid.NewGuid():N}";
            var addCart = await _client.PostAsJsonAsync($"/api/v1/public/store/acai-demo/cart/{sessionKey}/items", new
            {
                kind = "catalog",
                productId = firstProdId,
                quantity = 1
            });
            Assert.Equal(HttpStatusCode.OK, addCart.StatusCode);

            var checkout = await _client.PostAsJsonAsync("/api/v1/public/store/acai-demo/checkout", new
            {
                customerName,
                customerPhone = "16999887766",
                fulfillmentMode = 1,
                deliveryAddress = "Av. Alonso y Alonso, 1200 - Franca",
                destinationLatitude = lat,
                destinationLongitude = lng,
                cartSessionKey = sessionKey,
                idempotencyKey = $"idemp-{Guid.NewGuid():N}",
                paymentMethod = "Dinheiro (troco p/ R$ 50)",
                lgpdConsentAccepted = true
            });
            Assert.Equal(HttpStatusCode.Created, checkout.StatusCode);
            var ordJson = await checkout.Content.ReadFromJsonAsync<JsonElement>();
            var ordId = ordJson.GetProperty("id").GetGuid();
            var ordNum = ordJson.GetProperty("orderNumber").GetString()!;

            // Tracking verificado retorna PIN de entrega
            var track = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/public/store/acai-demo/orders/{Uri.EscapeDataString(ordNum)}?phone=7766");
            var pin = track.GetProperty("deliveryPinCode").GetString()!;
            Assert.Equal(4, pin.Length);
            return (ordId, ordNum, pin);
        }

        var ord1 = await PlaceDeliveryOrder("Cliente Rota Um", -20.5410, -47.4020);
        var ord2 = await PlaceDeliveryOrder("Cliente Rota Dois", -20.5480, -47.4100);

        // 7. Criar rota otimizada com 2 pedidos para c1
        var opt1 = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/dispatch-runs/optimize", storeToken, new
        {
            courierId = c1Id,
            originLatitude = -20.5386,
            originLongitude = -47.4008,
            stops = new[]
            {
                new { orderId = ord1.Id, orderNumber = ord1.OrderNumber, customerName = "Cliente Rota Um", destinationAddress = "Rua A", destinationLatitude = -20.5410, destinationLongitude = -47.4020, deliveryFee = 6.50m },
                new { orderId = ord2.Id, orderNumber = ord2.OrderNumber, customerName = "Cliente Rota Dois", destinationAddress = "Rua B", destinationLatitude = -20.5480, destinationLongitude = -47.4100, deliveryFee = 6.50m }
            },
            notes = "Rota inicial"
        }));
        Assert.Equal(HttpStatusCode.Created, opt1.StatusCode);
        var run1Json = await opt1.Content.ReadFromJsonAsync<JsonElement>();
        var run1Id = run1Json.GetProperty("id").GetGuid();
        var stop1Id = run1Json.GetProperty("stops")[0].GetProperty("id").GetGuid();
        var stop2Id = run1Json.GetProperty("stops")[1].GetProperty("id").GetGuid();

        // Bloqueio anti-duplicidade: tentar despachar ord1 novamente para c2 deve falhar (409 Conflict)
        var dupRun = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/dispatch-runs/optimize", storeToken, new
        {
            courierId = c2Id,
            originLatitude = -20.5386,
            originLongitude = -47.4008,
            stops = new[]
            {
                new { orderId = ord1.Id, orderNumber = ord1.OrderNumber, customerName = "Cliente Rota Um", destinationAddress = "Rua A", destinationLatitude = -20.5410, destinationLongitude = -47.4020, deliveryFee = 6.50m }
            }
        }));
        Assert.Equal(HttpStatusCode.Conflict, dupRun.StatusCode);

        // 8. Reordenar paradas e Transferir stop2 para Bruno Reserva (c2)
        var reorderRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/delivery/dispatch-runs/{run1Id}/reorder", storeToken, new
        {
            orderedStopIds = new[] { stop2Id, stop1Id },
            originLatitude = -20.5386,
            originLongitude = -47.4008
        }));
        Assert.Equal(HttpStatusCode.OK, reorderRes.StatusCode);

        var transferRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/delivery/dispatch-runs/{run1Id}/stops/{stop2Id}/transfer", storeToken, new
        {
            targetCourierId = c2Id,
            originLatitude = -20.5386,
            originLongitude = -47.4008,
            reason = "Motoboy sobrecarregado"
        }));
        Assert.Equal(HttpStatusCode.OK, transferRes.StatusCode);
        var transferJson = await transferRes.Content.ReadFromJsonAsync<JsonElement>();
        var targetRunId = transferJson.GetProperty("targetRunId").GetGuid();

        // Cancelar targetRunId (com ord2) e validar que ord2 volta para Ready e sai da lista de activeOrderIds
        var startTargetRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/delivery/dispatch-runs/{targetRunId}/start", storeToken));
        Assert.Equal(HttpStatusCode.OK, startTargetRes.StatusCode);

        var cancelTargetRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/delivery/dispatch-runs/{targetRunId}/cancel", storeToken, new
        {
            reason = "Pneu furou"
        }));
        Assert.Equal(HttpStatusCode.OK, cancelTargetRes.StatusCode);

        var allOrdersAfterCancel = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/orders/all", storeToken))).Content.ReadFromJsonAsync<JsonElement>();
        var ord2AfterCancel = allOrdersAfterCancel.EnumerateArray().First(o => o.GetProperty("id").GetGuid() == ord2.Id);
        Assert.Equal("Ready", ord2AfterCancel.GetProperty("status").GetString());

        // 9. Fluxo exclusivo do Motoboy (/api/v1/courier/me/*): iniciar saída, GPS ping, PIN errado (lockout 5x?) vs PIN certo
        var dashRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/courier/me/dashboard", courierToken));
        Assert.Equal(HttpStatusCode.OK, dashRes.StatusCode);
        var dashJson = await dashRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(run1Id, dashJson.GetProperty("activeRun").GetProperty("id").GetGuid());

        var startMeRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/courier/me/start-run", courierToken));
        Assert.Equal(HttpStatusCode.OK, startMeRes.StatusCode);

        var gpsPingRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/courier/me/gps-ping", courierToken, new
        {
            latitude = -20.5405,
            longitude = -47.4015,
            activeDispatchRunId = run1Id,
            speedKmh = 38.5m
        }));
        Assert.Equal(HttpStatusCode.OK, gpsPingRes.StatusCode);

        // Tracking público durante entrega deve exibir primeiro nome do motoboy + coordenadas ao vivo
        var liveTrack = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/public/store/acai-demo/orders/{Uri.EscapeDataString(ord1.OrderNumber)}?phone=7766");
        Assert.Equal("Carlos", liveTrack.GetProperty("courierFirstName").GetString());
        Assert.Equal(-20.5405, liveTrack.GetProperty("courierLatitude").GetDouble(), 4);

        // Testar bloqueio de PIN inválido antes de confirmar corretamente
        var wrongPinConfirm = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/courier/me/stops/{stop1Id}/confirm", courierToken, new
        {
            pinCode = "0000" == ord1.PinCode ? "9999" : "0000"
        }));
        Assert.Equal(HttpStatusCode.BadRequest, wrongPinConfirm.StatusCode);

        // Confirmar parada com PIN correto
        var confirmOk = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/courier/me/stops/{stop1Id}/confirm", courierToken, new
        {
            pinCode = ord1.PinCode,
            latitude = -20.5410,
            longitude = -47.4020,
            notes = "Entregue com PIN validado"
        }));
        Assert.Equal(HttpStatusCode.OK, confirmOk.StatusCode);

        // 9b. Testar ocorrência + lockout de PIN (5 tentativas inválidas bloqueiam até PIN válido)
        var opt2 = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/dispatch-runs/optimize", storeToken, new
        {
            courierId = c1Id,
            originLatitude = -20.5386,
            originLongitude = -47.4008,
            stops = new[]
            {
                new { orderId = ord2.Id, orderNumber = ord2.OrderNumber, customerName = "Cliente Rota Dois", destinationAddress = "Rua B", destinationLatitude = -20.5480, destinationLongitude = -47.4100, deliveryFee = 6.50m }
            },
            notes = "Teste lockout + ocorrência"
        }));
        Assert.Equal(HttpStatusCode.Created, opt2.StatusCode);
        var run2Json = await opt2.Content.ReadFromJsonAsync<JsonElement>();
        var run2StopId = run2Json.GetProperty("stops")[0].GetProperty("id").GetGuid();

        var wrongPinVal = ord2.PinCode == "1111" ? "2222" : "1111";
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var badAttempt = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/courier/me/stops/{run2StopId}/confirm", courierToken, new { pinCode = wrongPinVal }));
            Assert.Equal(HttpStatusCode.BadRequest, badAttempt.StatusCode);
        }
        // 6a tentativa mesmo com PIN correto deve permanecer bloqueada pelo lockout (403 Forbidden)
        var lockedEvenWithRightPin = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/courier/me/stops/{run2StopId}/confirm", courierToken, new { pinCode = ord2.PinCode }));
        Assert.Equal(HttpStatusCode.Forbidden, lockedEvenWithRightPin.StatusCode);

        // Registrar ocorrência de cliente sem PIN e resolver pela loja reenviando p/ fila
        var occRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/courier/me/stops/{run2StopId}/occurrence", courierToken, new
        {
            reasonCode = 3, // CustomerNoPin
            details = "Cliente não soube informar PIN"
        }));
        Assert.Equal(HttpStatusCode.OK, occRes.StatusCode);
        var occId = (await occRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("occurrenceId").GetGuid();

        var resolveOccRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/delivery/occurrences/{occId}/resolve", storeToken, new
        {
            resolutionStatus = 2, // RetryQueued
            notes = "Reenviado após contato com cliente"
        }));
        Assert.Equal(HttpStatusCode.OK, resolveOccRes.StatusCode);

        // 10. Lançar Bônus, Fechar Acerto, Marcar Pago, Exportar CSV e validar /reports/executive
        var adjRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/settlements/adjustments", storeToken, new
        {
            courierId = c1Id,
            kind = 1, // Bonus
            amount = 15.00m,
            description = "Bônus eficiência"
        }));
        Assert.Equal(HttpStatusCode.Created, adjRes.StatusCode);

        var closeRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/settlements/close", storeToken, new
        {
            courierId = c1Id,
            periodStartUtc = DateTimeOffset.UtcNow.AddDays(-1),
            periodEndUtc = DateTimeOffset.UtcNow.AddDays(1),
            notes = "Fechamento E2E"
        }));
        Assert.Equal(HttpStatusCode.Created, closeRes.StatusCode);
        var settJson = await closeRes.Content.ReadFromJsonAsync<JsonElement>();
        var settId = settJson.GetProperty("id").GetGuid();
        // Comissão 7.00 + Diária 60.00 + Bônus 15.00 = 82.00 (nota: targetRunId cancelada não soma comissão)
        Assert.Equal(82.00m, settJson.GetProperty("netPayable").GetDecimal());

        var paidRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/delivery/settlements/{settId}/mark-paid", storeToken, new { notes = "PIX enviado" }));
        Assert.Equal(HttpStatusCode.OK, paidRes.StatusCode);

        var csvRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/delivery/settlements/export", storeToken));
        Assert.Equal(HttpStatusCode.OK, csvRes.StatusCode);
        var csvText = await csvRes.Content.ReadAsStringAsync();
        Assert.Contains("Carlos Motoboy", csvText);
        Assert.Contains("82.00", csvText.Replace(",", "."));

        var execRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/reports/executive?days=7", storeToken));
        Assert.Equal(HttpStatusCode.OK, execRes.StatusCode);
        var execJson = await execRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(execJson.GetProperty("courierSettlement").GetProperty("totalBonuses").GetDecimal() >= 15.00m);
    }

    [Fact]
    public async Task NonDemoStore_ReturnsOwnStoreSlugAcrossMeCouriersAndHubOps_EvenWithoutTenantsPermission()
    {
        var masterLogin = await _client!.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        Assert.Equal(HttpStatusCode.OK, masterLogin.StatusCode);
        var masterToken = (await masterLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var plansRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/master/plans", masterToken));
        Assert.Equal(HttpStatusCode.OK, plansRes.StatusCode);
        var planId = (await plansRes.Content.ReadFromJsonAsync<JsonElement>())[0].GetProperty("id").GetGuid();

        var custRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/master/customers-subscriptions", masterToken, new
        {
            customerName = "Grupo Pizzaria Real",
            documentNumber = "11444777000161",
            billingEmail = "dono@pizzariareal.com.br",
            phone = "16997776655",
            planId,
            startWithTrial = false
        }));
        Assert.Equal(HttpStatusCode.Created, custRes.StatusCode);
        var custId = (await custRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customerId").GetGuid();

        var storeRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/store/establishments", masterToken, new
        {
            customerAccountId = custId,
            legalName = "Pizzaria Real Centro LTDA",
            tradeName = "Pizzaria Real Centro",
            slug = "pizzaria-real-slug",
            cnpj = "22.333.444/0001-81",
            segmentCode = "pizzaria"
        }));
        Assert.Equal(HttpStatusCode.Created, storeRes.StatusCode);
        var storeId = (await storeRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tenant").GetProperty("id").GetGuid();

        // Cria operador Dispatcher (role = 10) sem permissão de Tenants/Branding (caso típico em /pedidos)
        var dispUserRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/master/establishments/{storeId}/admin-user", masterToken, new
        {
            fullName = "Despachante Pizzaria Real",
            email = "despachante@pizzariareal.com.br",
            password = "Disp@12345",
            role = 10
        }));
        Assert.Equal(HttpStatusCode.Created, dispUserRes.StatusCode);

        var dispLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "pizzaria-real-slug",
            email = "despachante@pizzariareal.com.br",
            password = "Disp@12345"
        });
        Assert.Equal(HttpStatusCode.OK, dispLogin.StatusCode);
        var dispToken = (await dispLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // Mesmo quando /store/branding retorna 403 para o Dispatcher, /auth/me, /delivery/couriers e /delivery/hub-ops devolvem o slug real da loja
        var brandingRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/store/branding", dispToken));
        Assert.Equal(HttpStatusCode.Forbidden, brandingRes.StatusCode);

        var meRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/auth/me", dispToken));
        Assert.Equal(HttpStatusCode.OK, meRes.StatusCode);
        var meJson = await meRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pizzaria-real-slug", meJson.GetProperty("storeSlug").GetString());
        Assert.Equal("Pizzaria Real Centro", meJson.GetProperty("storeTradeName").GetString());

        var couriersRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/delivery/couriers", dispToken));
        Assert.Equal(HttpStatusCode.OK, couriersRes.StatusCode);
        var couriersJson = await couriersRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pizzaria-real-slug", couriersJson.GetProperty("storeSlug").GetString());
        Assert.Equal("Pizzaria Real Centro", couriersJson.GetProperty("storeName").GetString());

        var hubOpsRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/delivery/hub-ops", dispToken));
        Assert.Equal(HttpStatusCode.OK, hubOpsRes.StatusCode);
        var hubOpsJson = await hubOpsRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pizzaria-real-slug", hubOpsJson.GetProperty("storeSlug").GetString());
        Assert.Equal("Pizzaria Real Centro", hubOpsJson.GetProperty("storeName").GetString());
    }

    [Fact]
    public async Task CourierAutoLinkAndDirectProvisioning_AllowsImmediatePortalAccessWithoutManualLinking()
    {
        var storeLogin = await _client!.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        Assert.Equal(HttpStatusCode.OK, storeLogin.StatusCode);
        var adminToken = (await storeLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 1. Cadastrar motoboy já informando loginEmail + loginPassword no próprio POST /delivery/couriers
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var directEmail = $"moto.direto.{suffix}@tropicalexpress.com.br";
        var createCourierRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/couriers", adminToken, new
        {
            fullName = $"Motoboy Direto {suffix}",
            phone = "16991112233",
            vehicleType = 1,
            commissionMode = 1,
            fixedCommissionAmount = 7.00m,
            loginEmail = directEmail,
            loginPassword = "Moto@12345"
        }));
        Assert.Equal(HttpStatusCode.Created, createCourierRes.StatusCode);
        var createdCourierJson = await createCourierRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(JsonValueKind.Null, createdCourierJson.GetProperty("linkedUserId").ValueKind);

        var directLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = directEmail,
            password = "Moto@12345"
        });
        Assert.Equal(HttpStatusCode.OK, directLogin.StatusCode);
        var directToken = (await directLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var dash1 = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/courier/me/dashboard", directToken));
        Assert.Equal(HttpStatusCode.OK, dash1.StatusCode);

        // 2. Criar usuário Courier pela aba Equipe (/api/v1/store/users) -> autovincula/cria perfil na frota e libera /courier/me/dashboard
        var teamEmail = $"moto.equipe.{suffix}@tropicalexpress.com.br";
        var teamUserRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/store/users", adminToken, new
        {
            fullName = $"Motoboy Equipe {suffix}",
            email = teamEmail,
            password = "Moto@12345",
            role = 7 // EstablishmentRole.Courier
        }));
        Assert.Equal(HttpStatusCode.Created, teamUserRes.StatusCode);

        var teamLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = teamEmail,
            password = "Moto@12345"
        });
        Assert.Equal(HttpStatusCode.OK, teamLogin.StatusCode);
        var teamToken = (await teamLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var dash2 = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/courier/me/dashboard", teamToken));
        Assert.Equal(HttpStatusCode.OK, dash2.StatusCode);
        var dash2Json = await dash2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal($"Motoboy Equipe {suffix}", dash2Json.GetProperty("courier").GetProperty("fullName").GetString());
    }

    [Fact]
    public async Task CourierOffline_CutsLiveGpsExposureAcrossHubOpsAndCouriersList()
    {
        var storeLogin = await _client!.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        Assert.Equal(HttpStatusCode.OK, storeLogin.StatusCode);
        var adminToken = (await storeLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var suffix = Guid.NewGuid().ToString("N")[..6];
        var courierEmail = $"moto.lgpd.{suffix}@tropicalexpress.com.br";
        var createRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/couriers", adminToken, new
        {
            fullName = $"Motoboy LGPD {suffix}",
            phone = "16992223344",
            vehicleType = 1,
            commissionMode = 1,
            fixedCommissionAmount = 7.00m,
            loginEmail = courierEmail,
            loginPassword = "Moto@12345"
        }));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var courierId = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var courierLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = courierEmail,
            password = "Moto@12345"
        });
        Assert.Equal(HttpStatusCode.OK, courierLogin.StatusCode);
        var courierToken = (await courierLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var pingRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/courier/me/gps-ping", courierToken, new
        {
            latitude = -21.1704d,
            longitude = -47.8103d,
            speedKmh = 42.0d
        }));
        Assert.Equal(HttpStatusCode.OK, pingRes.StatusCode);

        // Enquanto Online (Available), GPS ao vivo aparece
        var hubOnlineRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/delivery/hub-ops", adminToken));
        Assert.Equal(HttpStatusCode.OK, hubOnlineRes.StatusCode);
        var hubOnlineJson = await hubOnlineRes.Content.ReadFromJsonAsync<JsonElement>();
        var gpsOnline = hubOnlineJson.GetProperty("gpsPositions").EnumerateArray()
            .First(x => x.GetProperty("courierId").GetGuid() == courierId);
        Assert.True(gpsOnline.GetProperty("hasLiveGps").GetBoolean());
        Assert.Equal(-21.1704d, gpsOnline.GetProperty("latitude").GetDouble(), 4);

        // Ao ficar Offline, LGPD corta exposição de GPS ao vivo nos painéis
        var offRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/courier/me/status", courierToken, new { action = "Offline" }));
        Assert.Equal(HttpStatusCode.OK, offRes.StatusCode);

        var hubOfflineRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/delivery/hub-ops", adminToken));
        Assert.Equal(HttpStatusCode.OK, hubOfflineRes.StatusCode);
        var hubOfflineJson = await hubOfflineRes.Content.ReadFromJsonAsync<JsonElement>();
        var gpsOffline = hubOfflineJson.GetProperty("gpsPositions").EnumerateArray()
            .First(x => x.GetProperty("courierId").GetGuid() == courierId);
        Assert.False(gpsOffline.GetProperty("hasLiveGps").GetBoolean());
        Assert.Equal(JsonValueKind.Null, gpsOffline.GetProperty("latitude").ValueKind);
        Assert.Equal(JsonValueKind.Null, gpsOffline.GetProperty("longitude").ValueKind);

        var couriersRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/delivery/couriers", adminToken));
        Assert.Equal(HttpStatusCode.OK, couriersRes.StatusCode);
        var couriersJson = await couriersRes.Content.ReadFromJsonAsync<JsonElement>();
        var courierRow = couriersJson.GetProperty("couriers").EnumerateArray().First(x => x.GetProperty("id").GetGuid() == courierId);
        Assert.False(courierRow.GetProperty("hasLiveGps").GetBoolean());
        Assert.Equal(JsonValueKind.Null, courierRow.GetProperty("lastKnownLatitude").ValueKind);
    }
}
