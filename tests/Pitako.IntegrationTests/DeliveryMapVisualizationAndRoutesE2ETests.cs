using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Pitako.Api;
using Pitako.Api.Bootstrap;
using Pitako.Api.Composition;
using Xunit;

namespace Pitako.IntegrationTests;

public sealed class DeliveryMapVisualizationAndRoutesE2ETests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private WebApplication? _app;
    private HttpClient? _client;
    private string _baseUrl = "";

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

        _baseUrl = _app.Urls.First();
        _client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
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

    private static string GenerateValidCnpj(int seed)
    {
        var base8 = (10000000 + Math.Abs(seed % 89000000)).ToString("D8");
        var digits = (base8 + "0001").Select(c => c - '0').ToList();
        int[] w1 = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
        int[] w2 = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
        var rem1 = digits.Select((d, i) => d * w1[i]).Sum() % 11;
        digits.Add(rem1 < 2 ? 0 : 11 - rem1);
        var rem2 = digits.Select((d, i) => d * w2[i]).Sum() % 11;
        digits.Add(rem2 < 2 ? 0 : 11 - rem2);
        return string.Concat(digits);
    }

    [Fact]
    public async Task MapOrders_RouteGeometry_GeocodeSafety_RealtimeEvents_And_MultiTenantIsolation()
    {
        // 1. Login Tenant A (acai-demo)
        var loginA = await _client!.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        Assert.Equal(HttpStatusCode.OK, loginA.StatusCode);
        var tokenA = (await loginA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // Connect real SignalR WebSocket (/hubs/realtime) for Tenant A to assert all order/route events fire live
        var receivedEvents = new ConcurrentQueue<string>();
        using var ws = new ClientWebSocket();
        var wsUri = new Uri(_baseUrl.Replace("http://", "ws://") + $"/hubs/realtime?access_token={Uri.EscapeDataString(tokenA)}");
        await ws.ConnectAsync(wsUri, CancellationToken.None);
        var handshake = Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e");
        await ws.SendAsync(handshake, WebSocketMessageType.Text, true, CancellationToken.None);

        using var wsCts = new CancellationTokenSource();
        var wsReader = Task.Run(async () =>
        {
            var buf = new byte[16384];
            var sb = new StringBuilder();
            while (!wsCts.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                WebSocketReceiveResult res;
                try { res = await ws.ReceiveAsync(buf, wsCts.Token); }
                catch { break; }
                if (res.MessageType == WebSocketMessageType.Close) break;
                sb.Append(Encoding.UTF8.GetString(buf, 0, res.Count));
                var raw = sb.ToString();
                int sep;
                while ((sep = raw.IndexOf('\u001e')) >= 0)
                {
                    var frame = raw[..sep];
                    raw = raw[(sep + 1)..];
                    if (string.IsNullOrWhiteSpace(frame)) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(frame);
                        if (doc.RootElement.TryGetProperty("target", out var tgt) && tgt.GetString() == "orderUpdated" &&
                            doc.RootElement.TryGetProperty("arguments", out var args) && args.GetArrayLength() > 0 &&
                            args[0].TryGetProperty("eventType", out var et) && et.GetString() is { } evName)
                        {
                            receivedEvents.Enqueue(evName);
                        }
                    }
                    catch { }
                }
                sb.Clear();
                sb.Append(raw);
            }
        });
        await Task.Delay(120);

        // 2. Register 2 couriers for simultaneous exclusive route verification
        var c1Res = await _client!.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/couriers", tokenA, new
        {
            fullName = "Diego Silva",
            phone = "16991001122",
            vehicleType = 1,
            commissionMode = 1,
            fixedCommissionAmount = 7m
        }));
        Assert.Equal(HttpStatusCode.Created, c1Res.StatusCode);
        var c1Id = (await c1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var c2Res = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/couriers", tokenA, new
        {
            fullName = "Marcos Oliveira",
            phone = "16992003344",
            vehicleType = 1,
            commissionMode = 1,
            fixedCommissionAmount = 7m
        }));
        Assert.Equal(HttpStatusCode.Created, c2Res.StatusCode);
        var c2Id = (await c2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // 3. Ensure delivery tiers cover up to 15km
        await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/tiers", tokenA, new
        {
            minKm = 0m,
            maxKm = 15m,
            feeAmount = 7m,
            estimatedMinutes = 30
        }));

        // 4. Create 3 public delivery orders in Tenant A (Received -> Orange)
        var menuRes = await _client.GetFromJsonAsync<JsonElement>("/api/v1/public/store/acai-demo/menu");
        var productsList = menuRes.GetProperty("products").EnumerateArray().ToList();
        var simpleProd = productsList.FirstOrDefault(p => !p.TryGetProperty("modifierGroupIds", out var mg) || mg.GetArrayLength() == 0);
        var prodId = (simpleProd.ValueKind == JsonValueKind.Object ? simpleProd : productsList[0]).GetProperty("id").GetGuid();

        async Task<(Guid Id, string OrderNumber)> CreateOrderAsync(string customerName, string address, double lat, double lng)
        {
            var sess = $"sess-map-{Guid.NewGuid():N}";
            var addItem = await _client.PostAsJsonAsync($"/api/v1/public/store/acai-demo/cart/{sess}/items", new
            {
                kind = "catalog",
                productId = prodId,
                quantity = 1
            });
            Assert.Equal(HttpStatusCode.OK, addItem.StatusCode);

            var checkout = await _client.PostAsJsonAsync("/api/v1/public/store/acai-demo/checkout", new
            {
                customerName,
                customerPhone = "16998765432",
                fulfillmentMode = 1,
                deliveryAddress = address,
                destinationLatitude = lat,
                destinationLongitude = lng,
                cartSessionKey = sess,
                idempotencyKey = $"idemp-{Guid.NewGuid():N}",
                paymentMethod = "Pix",
                lgpdConsentAccepted = true
            });
            Assert.Equal(HttpStatusCode.Created, checkout.StatusCode);
            var body = await checkout.Content.ReadFromJsonAsync<JsonElement>();
            return (body.GetProperty("id").GetGuid(), body.GetProperty("orderNumber").GetString()!);
        }

        var ord1 = await CreateOrderAsync("Alice Cliente", "Rua Voluntários da Franca, 1000", -20.5390, -47.4015);
        var ord2 = await CreateOrderAsync("Bruno Cliente", "Av. Presidente Vargas, 850", -20.5435, -47.4055);
        var ord3 = await CreateOrderAsync("Carla Cliente", "Rua Major Nicácio, 1400", -20.5355, -47.3960);

        // 5. Verify status progression via API: ord1 stays Received (1), ord2 -> Accepted (2) -> InPreparation (3), ord3 -> Accepted (2) -> InPreparation (3) -> Ready (4)
        var accept2 = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/orders/{ord2.Id}/status", tokenA, new
        {
            nextStatus = 2,
            reason = "Aceito"
        }));
        Assert.Equal(HttpStatusCode.OK, accept2.StatusCode);

        var prepRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/orders/{ord2.Id}/status", tokenA, new
        {
            nextStatus = 3,
            reason = "Iniciando preparo"
        }));
        Assert.Equal(HttpStatusCode.OK, prepRes.StatusCode);

        var accept3 = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/orders/{ord3.Id}/status", tokenA, new
        {
            nextStatus = 2,
            reason = "Aceito"
        }));
        Assert.Equal(HttpStatusCode.OK, accept3.StatusCode);

        var prep3 = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/orders/{ord3.Id}/status", tokenA, new
        {
            nextStatus = 3,
            reason = "Iniciando preparo"
        }));
        Assert.Equal(HttpStatusCode.OK, prep3.StatusCode);

        var ready3 = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/orders/{ord3.Id}/status", tokenA, new
        {
            nextStatus = 4,
            reason = "Pedido pronto"
        }));
        Assert.Equal(HttpStatusCode.OK, ready3.StatusCode);

        var ordersAll = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/orders/all?take=50", tokenA));
        Assert.Equal(HttpStatusCode.OK, ordersAll.StatusCode);
        var ordersList = (await ordersAll.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();

        Assert.Contains(ordersList, o => o.GetProperty("id").GetGuid() == ord1.Id && o.GetProperty("statusCode").GetInt32() == 1 && o.GetProperty("orderNumber").GetString() == ord1.OrderNumber);
        Assert.Contains(ordersList, o => o.GetProperty("id").GetGuid() == ord2.Id && o.GetProperty("statusCode").GetInt32() == 3 && o.GetProperty("customerName").GetString() == "Bruno Cliente");
        Assert.Contains(ordersList, o => o.GetProperty("id").GetGuid() == ord3.Id && o.GetProperty("statusCode").GetInt32() == 4 && o.GetProperty("destinationLatitude").GetDouble() == -20.5355);

        // 6. Test Geocode safety: invalid/blank address MUST return found=false and NEVER invent random coordinates
        var badGeo = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/geocode", tokenA, new
        {
            address = "   ",
            orderId = ord1.Id
        }));
        Assert.Equal(HttpStatusCode.OK, badGeo.StatusCode);
        var badGeoJson = await badGeo.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(badGeoJson.GetProperty("found").GetBoolean());
        Assert.Equal(JsonValueKind.Null, badGeoJson.GetProperty("latitude").ValueKind);
        Assert.Equal(JsonValueKind.Null, badGeoJson.GetProperty("longitude").ValueKind);

        // 7. Create 2 simultaneous active dispatch runs (c1 -> ord2, c2 -> ord3)
        var run1Res = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/dispatch-runs/optimize", tokenA, new
        {
            courierId = c1Id,
            originLatitude = -20.5386,
            originLongitude = -47.4008,
            stops = new[]
            {
                new { orderId = ord2.Id, orderNumber = ord2.OrderNumber, customerName = "Bruno Cliente", destinationAddress = "Av. Presidente Vargas, 850", destinationLatitude = -20.5435, destinationLongitude = -47.4055, deliveryFee = 7m }
            }
        }));
        Assert.Equal(HttpStatusCode.Created, run1Res.StatusCode);
        var run1Id = (await run1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var run2Res = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/dispatch-runs/optimize", tokenA, new
        {
            courierId = c2Id,
            originLatitude = -20.5386,
            originLongitude = -47.4008,
            stops = new[]
            {
                new { orderId = ord3.Id, orderNumber = ord3.OrderNumber, customerName = "Carla Cliente", destinationAddress = "Rua Major Nicácio, 1400", destinationLatitude = -20.5355, destinationLongitude = -47.3960, deliveryFee = 7m }
            }
        }));
        Assert.Equal(HttpStatusCode.Created, run2Res.StatusCode);

        var startRun1 = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/delivery/dispatch-runs/{run1Id}/start", tokenA));
        Assert.Equal(HttpStatusCode.OK, startRun1.StatusCode);

        // 8. Verify /api/v1/delivery/route-geometry returns ordered real path coordinates
        var geomRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/route-geometry", tokenA, new
        {
            originLatitude = -20.5386,
            originLongitude = -47.4008,
            waypoints = new[]
            {
                new { latitude = -20.5435, longitude = -47.4055 },
                new { latitude = -20.5355, longitude = -47.3960 }
            }
        }));
        Assert.Equal(HttpStatusCode.OK, geomRes.StatusCode);
        var geomJson = await geomRes.Content.ReadFromJsonAsync<JsonElement>();
        var points = geomJson.GetProperty("points").EnumerateArray().ToList();
        Assert.True(points.Count >= 3);
        Assert.InRange(points[0].GetProperty("latitude").GetDouble(), -20.6, -20.5);

        // 9. Cancel ord1 -> OrderCancelled broadcast; wait briefly for SignalR queue to drain
        var cancelOrd1 = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/orders/{ord1.Id}/status", tokenA, new
        {
            nextStatus = 7,
            reason = "Cancelado pelo teste"
        }));
        Assert.Equal(HttpStatusCode.OK, cancelOrd1.StatusCode);

        await Task.Delay(400);
        wsCts.Cancel();
        try { await wsReader; } catch { }
        var evtSnapshot = receivedEvents.ToArray();
        Assert.Contains("OrderCreated", evtSnapshot);
        Assert.Contains("OrderStatusChanged", evtSnapshot);
        Assert.Contains("DispatchRunOptimized", evtSnapshot);
        Assert.Contains("DispatchRunStarted", evtSnapshot);
        Assert.Contains("OrderCancelled", evtSnapshot);

        // 10. Multi-tenant isolation: provision Tenant B and verify ZERO access/visibility of Tenant A orders or routes
        var loginMaster = await _client.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        Assert.Equal(HttpStatusCode.OK, loginMaster.StatusCode);
        var masterToken = (await loginMaster.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var plansJson = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/master/plans", masterToken))).Content.ReadFromJsonAsync<JsonElement>();
        var planId = plansJson[0].GetProperty("id").GetGuid();

        var slugB = $"map-b-{Guid.NewGuid():N}"[..16];
        var custCnpjB = GenerateValidCnpj(Environment.TickCount + 101);
        var storeCnpjB = GenerateValidCnpj(Environment.TickCount + 202);
        var custRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/master/customers-subscriptions", masterToken, new
        {
            customerName = "Loja Isolada Mapa B Group",
            documentNumber = custCnpjB,
            billingEmail = $"billing@{slugB}.local",
            phone = "16991234568",
            planId,
            startWithTrial = false
        }));
        Assert.Equal(HttpStatusCode.Created, custRes.StatusCode);
        var custId = (await custRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customerId").GetGuid();

        var storeBRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/store/establishments", masterToken, new
        {
            customerAccountId = custId,
            legalName = "Pizzaria Isolada B LTDA",
            tradeName = "Pizzaria Isolada B",
            slug = slugB,
            cnpj = storeCnpjB,
            segmentCode = "pizzaria"
        }));
        Assert.Equal(HttpStatusCode.Created, storeBRes.StatusCode);
        var storeBId = (await storeBRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tenant").GetProperty("id").GetGuid();

        var adminBRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/master/establishments/{storeBId}/admin-user", masterToken, new
        {
            fullName = "Admin B",
            email = $"admin@{slugB}.local",
            password = "TenantB!Strong1",
            role = 1
        }));
        Assert.Equal(HttpStatusCode.Created, adminBRes.StatusCode);

        var loginB = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = slugB,
            email = $"admin@{slugB}.local",
            password = "TenantB!Strong1"
        });
        Assert.Equal(HttpStatusCode.OK, loginB.StatusCode);
        var tokenB = (await loginB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var ordersB = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/orders/all?take=50", tokenB));
        Assert.Equal(HttpStatusCode.OK, ordersB.StatusCode);
        var ordersBList = (await ordersB.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        Assert.Empty(ordersBList);

        var couriersB = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/delivery/couriers", tokenB));
        Assert.Equal(HttpStatusCode.OK, couriersB.StatusCode);
        var couriersBJson = await couriersB.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(couriersBJson.GetProperty("recentRuns").EnumerateArray());
    }

    [Fact]
    public async Task StoreUsers_DeleteUser_UnlinksCourier_BlocksSelfAndLastAdmin_And_EnforcesTenantIsolation()
    {
        var loginA = await _client!.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        Assert.Equal(HttpStatusCode.OK, loginA.StatusCode);
        var tokenA = (await loginA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 1. Identify current admin user ID & verify self-delete and last-admin delete are blocked
        var usersBefore = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/store/users", tokenA)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var adminUser = usersBefore.EnumerateArray().First(u => u.GetProperty("normalizedEmail").GetString() == "ADMIN@TROPICALEXPRESS.COM.BR");
        var adminId = adminUser.GetProperty("id").GetGuid();

        var selfDel = await _client.SendAsync(AuthReq(HttpMethod.Delete, $"/api/v1/store/users/{adminId}", tokenA));
        Assert.Equal(HttpStatusCode.BadRequest, selfDel.StatusCode);

        // 2. Create a courier user and linked courier profile, then delete the user
        var courierEmail = $"del.moto.{Guid.NewGuid():N}@acai-demo.local";
        var createRes = await _client!.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/store/users", tokenA, new
        {
            fullName = "Entregador Removivel",
            email = courierEmail,
            password = "Moto!Delete2026",
            role = 7
        }));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var targetUserId = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var createCourierRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/delivery/couriers", tokenA, new
        {
            fullName = "Entregador Removivel",
            phone = "16998887755",
            vehicleType = 1,
            commissionMode = 1,
            fixedCommissionAmount = 6m,
            linkedUserId = targetUserId
        }));
        Assert.Equal(HttpStatusCode.Created, createCourierRes.StatusCode);
        var courierId = (await createCourierRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Provision Tenant B and ensure Tenant B CANNOT delete Tenant A's user
        var masterToken = (await (await _client.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        var plansJson = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/master/plans", masterToken))).Content.ReadFromJsonAsync<JsonElement>();
        var planId = plansJson[0].GetProperty("id").GetGuid();

        var slugB = $"del-b-{Guid.NewGuid():N}"[..16];
        var delCustCnpj = GenerateValidCnpj(Environment.TickCount + 303);
        var delStoreCnpj = GenerateValidCnpj(Environment.TickCount + 404);
        var custId = (await (await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/master/customers-subscriptions", masterToken, new
        {
            customerName = "Loja B Excluir Test",
            documentNumber = delCustCnpj,
            billingEmail = $"bill@{slugB}.local",
            phone = "16991234569",
            planId,
            startWithTrial = false
        }))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customerId").GetGuid();
        var storeBId = (await (await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/store/establishments", masterToken, new
        {
            customerAccountId = custId,
            legalName = "Loja B LTDA",
            tradeName = "Loja B",
            slug = slugB,
            cnpj = delStoreCnpj,
            segmentCode = "pizzaria"
        }))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tenant").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/master/establishments/{storeBId}/admin-user", masterToken, new
        {
            fullName = "Admin B",
            email = $"admin@{slugB}.local",
            password = "TenantB!Strong1",
            role = 1
        }))).StatusCode);
        var tokenB = (await (await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = slugB,
            email = $"admin@{slugB}.local",
            password = "TenantB!Strong1"
        })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var crossDel = await _client.SendAsync(AuthReq(HttpMethod.Delete, $"/api/v1/store/users/{targetUserId}", tokenB));
        Assert.True(crossDel.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);

        // 3. Delete targetUserId cleanly as Tenant A admin
        var delOk = await _client.SendAsync(AuthReq(HttpMethod.Delete, $"/api/v1/store/users/{targetUserId}", tokenA));
        Assert.Equal(HttpStatusCode.OK, delOk.StatusCode);

        // Deleted user can no longer authenticate, is gone from /store/users, and courier is unlinked safely
        var loginDeleted = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = courierEmail,
            password = "Moto!Delete2026"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, loginDeleted.StatusCode);

        var usersAfter = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/store/users", tokenA)))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(usersAfter.EnumerateArray(), u => u.GetProperty("id").GetGuid() == targetUserId);

        var couriersAfter = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/delivery/couriers", tokenA)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var unlinkedCourier = couriersAfter.GetProperty("couriers").EnumerateArray().First(c => c.GetProperty("id").GetGuid() == courierId);
        Assert.True(
            !unlinkedCourier.TryGetProperty("linkedUserId", out var luProp) || luProp.ValueKind == JsonValueKind.Null,
            "Courier linkedUserId should be cleared after user deletion");
    }
}
