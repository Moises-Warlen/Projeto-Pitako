using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pitako.Api;
using Pitako.Api.Bootstrap;
using Pitako.Api.Composition;
using Pitako.Modules.MasterPanel.Application.Services;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Application.Services;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Application.Services;
using Pitako.Modules.Tenants.Domain;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.ValueObjects;
using Xunit;

namespace Pitako.SecurityTests;

public sealed class PitakoApiSecurityHardeningTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private WebApplication? _app;
    private HttpClient? _client;
    private Guid _tenantBId;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _app = PitakoApiHostBuilder.BuildWebApplication(
            ["--environment", "Development"],
            sharedSqliteConnection: _connection,
            listenUrl: "http://127.0.0.1:0");

        await _app.Services.EnsureDatabaseInitializedAsync(useSqlite: true);
        await PitakoDevDemoSeeder.SeedIfNeededAsync(_app.Services);

        // Cria Tenant B com plano restrito (SEM módulo Finance) para testar entitlement e cross-tenant HTTP.
        using (var scope = _app.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<ITenantContextSetter>().SetMasterScope();
            var userRepo = sp.GetRequiredService<IUserRepository>();
            var master = (await userRepo.FindByEmailAsync(UserScope.Saas, null, "MASTER@PITAKO.COM.BR"))!;
            var planSvc = sp.GetRequiredService<MasterPlanAndSubscriptionService>();
            var prov = sp.GetRequiredService<TenantProvisioningService>();
            var userAuth = sp.GetRequiredService<UserAuthorizationService>();

            var basicQuotas = new PlanQuotaConfiguration(
                QuotaLimit.Limited(1).Value, QuotaLimit.Limited(1).Value, QuotaLimit.Limited(1).Value,
                QuotaLimit.Limited(5).Value, QuotaLimit.Limited(2).Value, QuotaLimit.Limited(2).Value, QuotaLimit.Limited(200).Value);
            var basicPlan = (await planSvc.CreatePlanAsync(master, new CreatePlanCommand(
                "basico-sem-finance", "Básico", "Sem módulo financeiro", 99m, "BRL", BillingCycle.Monthly, 7, basicQuotas,
                [SystemModules.Tenants, SystemModules.Catalog, SystemModules.Security]))).Value;

            var subB = (await planSvc.CreateCustomerSubscriptionAsync(
                master, "Loja B Ltda", "98765432000198", "lojab@example.com", "11988887777", basicPlan.Id, false)).Value;

            var tenantB = (await prov.CreateEstablishmentAsync(master, new CreateEstablishmentCommand(
                subB.Customer.Id, "Loja B Ltda", "Sorveteria B", "loja-b", "98765432000198", BusinessSegmentCatalog.Sorveteria))).Value.Tenant;
            _tenantBId = tenantB.Id;

            await userAuth.CreateEstablishmentUserAsync(master, _tenantBId, "Admin B", "admin@lojab.com", "StoreB@123", EstablishmentRole.Administrator);
        }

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
    public async Task HttpSecurityHeaders_Unauth_ForgedTenantHeader_Rbac_Entitlement_AndPciReject_ShouldEnforceStrictly()
    {
        // 1. Sem token -> 401 + Security Headers presentes
        var unauthRes = await _client!.GetAsync("/api/v1/finance/dre");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthRes.StatusCode);
        Assert.Equal("nosniff", unauthRes.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", unauthRes.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", unauthRes.Headers.GetValues("Referrer-Policy").Single());
        Assert.True(unauthRes.Headers.Contains("X-Correlation-ID"));

        // 2. Login Admin da Loja A (acai-demo)
        var loginA = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        var tokenA = (await loginA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 3. Usuário de estabelecimento tentando Painel Master -> 403
        using var masterProbe = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/plans");
        masterProbe.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        var masterProbeRes = await _client.SendAsync(masterProbe);
        Assert.Equal(HttpStatusCode.Forbidden, masterProbeRes.StatusCode);

        // 4. Cabeçalho X-Tenant-Id forjado apontando para Loja B -> 403 bloqueado
        using var forgedReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog/products");
        forgedReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        forgedReq.Headers.Add("X-Tenant-Id", _tenantBId.ToString());
        var forgedRes = await _client.SendAsync(forgedReq);
        Assert.Equal(HttpStatusCode.Forbidden, forgedRes.StatusCode);

        // 5. Caixa (menor privilégio) tentando consultar DRE ou configurar gateway -> 403
        var loginCashier = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "caixa@tropicalexpress.com.br",
            password = "Caixa@12345"
        });
        var cashierToken = (await loginCashier.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        using var cashierDreReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/finance/dre");
        cashierDreReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cashierToken);
        var cashierDreRes = await _client.SendAsync(cashierDreReq);
        Assert.Equal(HttpStatusCode.Forbidden, cashierDreRes.StatusCode);

        // 6. Admin Loja B (plano básico sem módulo Finance) acessando /api/v1/finance/dre -> 403 Plan.ModuleNotIncluded
        var loginB = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "loja-b",
            email = "admin@lojab.com",
            password = "StoreB@123"
        });
        var tokenB = (await loginB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        using var moduleBlockedReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/finance/dre");
        moduleBlockedReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
        var moduleBlockedRes = await _client.SendAsync(moduleBlockedReq);
        Assert.Equal(HttpStatusCode.Forbidden, moduleBlockedRes.StatusCode);
        var blockedJson = await moduleBlockedRes.Content.ReadAsStringAsync();
        Assert.Contains("Plan.ModuleNotIncluded", blockedJson);

        // 7. Tentativa PCI inválida enviando número completo de cartão (PAN) -> 400 ProblemDetails
        using var gwReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/finance/gateways");
        gwReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        gwReq.Content = JsonContent.Create(new { provider = 1, merchantAccountCode = "ST-01", apiSecret = "sk-test-123", mdrPercent = 2.4m });
        var gwRes = await _client.SendAsync(gwReq);
        Assert.Equal(HttpStatusCode.Created, gwRes.StatusCode);
        var gwId = (await gwRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var panReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/finance/gateways/{gwId}/charges");
        panReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        panReq.Content = JsonContent.Create(new
        {
            orderOrSaleReference = "ORD-99",
            grossAmount = 55.00m,
            cardBrandOrPix = "VISA",
            cardLast4Digits = "8901",
            gatewayTokenReference = "4532 0123 4567 8901"
        });
        var panRes = await _client.SendAsync(panReq);
        Assert.Equal(HttpStatusCode.BadRequest, panRes.StatusCode);
        var panBody = await panRes.Content.ReadAsStringAsync();
        Assert.Contains("Finance.RawCardDataForbidden", panBody);
    }

    [Fact]
    public async Task Phase1_PublicTrackingLgpd_PublicPixProtection_DeliveryHubRbac_AndRealGpsOnly_ShouldEnforceStrictly()
    {
        // 1. Cria um pedido real via storefront acai-demo
        var menuRes = await _client!.GetAsync("/api/v1/public/store/acai-demo/menu");
        Assert.Equal(HttpStatusCode.OK, menuRes.StatusCode);
        var menuJson = await menuRes.Content.ReadFromJsonAsync<JsonElement>();
        var firstProd = menuJson.GetProperty("products")[0];
        var prodId = firstProd.GetProperty("id").GetGuid();
        Guid? varId = firstProd.TryGetProperty("variations", out var vars) && vars.GetArrayLength() > 0
            ? vars[0].GetProperty("id").GetGuid()
            : null;

        var sk = $"sec-{Guid.NewGuid():N}"[..16];
        var checkoutRes = await _client.PostAsJsonAsync("/api/v1/public/store/acai-demo/checkout", new
        {
            cartSessionKey = sk,
            idempotencyKey = sk,
            customerName = "Cliente Sigilo Teste",
            customerPhone = "16998887766",
            fulfillmentMode = 1,
            deliveryAddress = "Rua Sigilosa, 999 - Centro",
            neighborhood = "Centro",
            paymentMethod = "Pix",
            lgpdConsentAccepted = true,
            items = new[] { new { productId = prodId, variationId = varId, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.Created, checkoutRes.StatusCode);
        var orderNumber = (await checkoutRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("orderNumber").GetString()!;

        // 2. Rastreamento público com 1 dígito (?phone=6) NÃO vaza endereço, nome, itens ou PIX
        var trackOneDigit = await (await _client.GetAsync($"/api/v1/public/store/acai-demo/orders/{Uri.EscapeDataString(orderNumber)}?phone=6")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(trackOneDigit.GetProperty("phoneVerificationRequired").GetBoolean());
        Assert.Equal(JsonValueKind.Null, trackOneDigit.GetProperty("deliveryAddressSummary").ValueKind);
        Assert.Equal(JsonValueKind.Null, trackOneDigit.GetProperty("customerName").ValueKind);
        Assert.Equal(JsonValueKind.Null, trackOneDigit.GetProperty("pixBrCode").ValueKind);
        Assert.Equal(0, trackOneDigit.GetProperty("items").GetArrayLength());

        // 3. Rastreamento com os 4 últimos dígitos (?phone=7766) libera dados completos
        var track4Digits = await (await _client.GetAsync($"/api/v1/public/store/acai-demo/orders/{Uri.EscapeDataString(orderNumber)}?phone=7766")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(track4Digits.GetProperty("phoneVerificationRequired").GetBoolean());
        Assert.Contains("Rua Sigilosa", track4Digits.GetProperty("deliveryAddressSummary").GetString()!);
        Assert.Equal("Cliente Sigilo Teste", track4Digits.GetProperty("customerName").GetString());

        // 4. Endpoint público verify-pix e pay-online-card sem autenticação não confirmam pedido real
        var verifyPixAnon = await _client.PostAsJsonAsync($"/api/v1/public/store/acai-demo/orders/{Uri.EscapeDataString(orderNumber)}/verify-pix", new { });
        Assert.Equal(HttpStatusCode.OK, verifyPixAnon.StatusCode);
        Assert.False((await verifyPixAnon.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isPaymentConfirmed").GetBoolean());

        var payCardAnon = await _client.PostAsJsonAsync($"/api/v1/public/store/acai-demo/orders/{Uri.EscapeDataString(orderNumber)}/pay-online-card", new
        {
            paymentType = "Crédito",
            cardBrand = "VISA",
            cardLast4 = "1234",
            installments = 1
        });
        Assert.Equal(HttpStatusCode.Forbidden, payCardAnon.StatusCode);

        // 5. Cria usuários Courier e Dispatcher em acai-demo
        using (var scope = _app!.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<ITenantContextSetter>().SetMasterScope();
            var userRepo = sp.GetRequiredService<IUserRepository>();
            var tenantRepo = sp.GetRequiredService<ITenantRepository>();
            var userAuth = sp.GetRequiredService<UserAuthorizationService>();

            var acaiTenant = (await tenantRepo.FindBySlugAsync("acai-demo"))!;
            var master = (await userRepo.FindByEmailAsync(UserScope.Saas, null, "MASTER@PITAKO.COM.BR"))!;

            await userAuth.CreateEstablishmentUserAsync(master, acaiTenant.Id, "Motoboy RBAC", "motoboy.rbac@tropicalexpress.com.br", "Moto@12345", EstablishmentRole.Courier);
            await userAuth.CreateEstablishmentUserAsync(master, acaiTenant.Id, "Despachante RBAC", "desp.rbac@tropicalexpress.com.br", "Desp@12345", EstablishmentRole.Dispatcher);
        }

        var loginMoto = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "motoboy.rbac@tropicalexpress.com.br",
            password = "Moto@12345"
        });
        var motoToken = (await loginMoto.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var loginDisp = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "desp.rbac@tropicalexpress.com.br",
            password = "Desp@12345"
        });
        var dispToken = (await loginDisp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var loginAdmin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        var adminToken = (await loginAdmin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 6. Courier é bloqueado (403) de alterar configurações, escalas, cadastrar motoboy ou acionar auto-despacho
        using (var r1 = new HttpRequestMessage(HttpMethod.Put, "/api/v1/delivery/hub-ops/settings") { Content = JsonContent.Create(new { autoDispatchEnabled = true, slaTargetMinutes = 20 }) })
        {
            r1.Headers.Authorization = new AuthenticationHeaderValue("Bearer", motoToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(r1)).StatusCode);
        }
        using (var r2 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/delivery/hub-ops/shifts") { Content = JsonContent.Create(new { courierName = "Invasor", dailyRate = 500 }) })
        {
            r2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", motoToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(r2)).StatusCode);
        }
        using (var r3 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/delivery/couriers") { Content = JsonContent.Create(new { fullName = "Fake", phone = "119", vehicleType = 1, commissionMode = 1, fixedCommissionAmount = 10 }) })
        {
            r3.Headers.Authorization = new AuthenticationHeaderValue("Bearer", motoToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(r3)).StatusCode);
        }

        // 7. Dispatcher consegue cadastrar motoboy e escala, mas NÃO altera configurações administrativas (Administer -> 403)
        using (var d1 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/delivery/couriers") { Content = JsonContent.Create(new { fullName = "Moto Despachante", phone = "16991112222", vehicleType = 1, commissionMode = 1, fixedCommissionAmount = 7 }) })
        {
            d1.Headers.Authorization = new AuthenticationHeaderValue("Bearer", dispToken);
            Assert.Equal(HttpStatusCode.Created, (await _client.SendAsync(d1)).StatusCode);
        }
        using (var d2 = new HttpRequestMessage(HttpMethod.Put, "/api/v1/delivery/hub-ops/settings") { Content = JsonContent.Create(new { autoDispatchEnabled = true, slaTargetMinutes = 25 }) })
        {
            d2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", dispToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(d2)).StatusCode);
        }

        // 8. Admin lê /hub-ops das novas tabelas RLS e confirma que GPS sem ping real NÃO inventa coordenadas fictícias
        using var hubReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/delivery/hub-ops");
        hubReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var hubRes = await _client.SendAsync(hubReq);
        Assert.Equal(HttpStatusCode.OK, hubRes.StatusCode);
        var hubJson = await hubRes.Content.ReadFromJsonAsync<JsonElement>();
        var firstGps = hubJson.GetProperty("gpsPositions")[0];
        Assert.False(firstGps.GetProperty("hasLiveGps").GetBoolean());
        Assert.Equal(JsonValueKind.Null, firstGps.GetProperty("latitude").ValueKind);
        Assert.Equal(JsonValueKind.Null, firstGps.GetProperty("longitude").ValueKind);
    }

    [Fact]
    public async Task Phase2_AuditHardening_ShouldBlockSsrf_SvgUploads_FakeOnlinePayment_AndUnsignedMarketplaceWebhooks()
    {
        // 1. SSRF validator bloqueia IPs privados/loopback/metadata em produção
        Assert.False(Pitako.Api.Security.PitakoUriSafetyValidator.TryValidateExternalHttpUri("http://169.254.169.254/latest/meta-data", false, out _, out _));
        Assert.False(Pitako.Api.Security.PitakoUriSafetyValidator.TryValidateExternalHttpUri("http://127.0.0.1:8080/hook", false, out _, out _));
        Assert.False(Pitako.Api.Security.PitakoUriSafetyValidator.TryValidateExternalHttpUri("http://10.0.0.5/internal", false, out _, out _));

        // 2. Passphrase vazia em config NÃO deve curto-circuitar variável DATA_ENCRYPTION_PASSPHRASE
        var cfgWithEmpty = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Security:DataEncryptionPassphrase"] = "",
                ["DATA_ENCRYPTION_PASSPHRASE"] = "super-strong-env-passphrase-2026"
            })
            .Build();
        var secWithEnv = Pitako.Api.Services.PitakoWhatsAppMediaAndSecurityHelper.ComputeEvolutionWebhookSecret(cfgWithEmpty, Guid.Empty, "acai-demo");
        var cfgEmptyAll = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Security:DataEncryptionPassphrase"] = "" })
            .Build();
        var secFallback = Pitako.Api.Services.PitakoWhatsAppMediaAndSecurityHelper.ComputeEvolutionWebhookSecret(cfgEmptyAll, Guid.Empty, "acai-demo");
        Assert.NotEqual(secFallback, secWithEnv);

        // 3. Login Admin Açaí Demo
        var loginAdmin = await _client!.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        var adminToken = (await loginAdmin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 4. Upload de SVG XSS e PNG com magic bytes falsos são rejeitados (400 BadRequest)
        using var svgReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/catalog/upload-image");
        svgReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var svgB64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>"));
        svgReq.Content = JsonContent.Create(new { base64DataUrl = $"data:image/svg+xml;base64,{svgB64}" });
        Assert.Equal(HttpStatusCode.BadRequest, (await _client!.SendAsync(svgReq)).StatusCode);

        using var fakePngReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/catalog/upload-image");
        fakePngReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var fakeB64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>"));
        fakePngReq.Content = JsonContent.Create(new { base64DataUrl = $"data:image/png;base64,{fakeB64}" });
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.SendAsync(fakePngReq)).StatusCode);

        // 5. Webhook de marketplace sem assinatura (mesmo Aiqfome/DeliveryMuch) é bloqueado (401 Unauthorized)
        var whRes = await _client!.PostAsync(
            "/api/v1/public/webhooks/marketplaces/Aiqfome/acai-demo",
            new StringContent("""{"pedido_id":"AQ-FAKE","codigo":"9999","cliente_nome":"Invasor","valor_total":50,"itens":[{"codigo_pdv":"SKU","nome":"Teste","quantidade":1,"valor_unitario":50}]}""", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, whRes.StatusCode);

        // 6. Checkout público com CardLast4 preenchido anônimo NÃO marca pedido como pago automaticamente
        var menuJson = await (await _client.GetAsync("/api/v1/public/store/acai-demo/menu")).Content.ReadFromJsonAsync<JsonElement>();
        var firstProd = menuJson.GetProperty("products")[0];
        var prodId = firstProd.GetProperty("id").GetGuid();
        Guid? varId = firstProd.TryGetProperty("variations", out var vars) && vars.GetArrayLength() > 0 ? vars[0].GetProperty("id").GetGuid() : null;
        var sk = $"spoof-{Guid.NewGuid():N}"[..16];
        var ckRes = await _client.PostAsJsonAsync("/api/v1/public/store/acai-demo/checkout", new
        {
            cartSessionKey = sk,
            idempotencyKey = sk,
            customerName = "Cliente Teste CardSpoof",
            customerPhone = "16997776655",
            fulfillmentMode = 2,
            paymentMethod = "Crédito Online",
            cardLast4 = "4242",
            cardBrand = "VISA",
            installments = 1,
            lgpdConsentAccepted = true,
            items = new[] { new { productId = prodId, variationId = varId, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.Created, ckRes.StatusCode);
        var ckJson = await ckRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(ckJson.GetProperty("isPaymentConfirmed").GetBoolean());
    }
}
