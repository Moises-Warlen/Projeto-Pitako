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

    [Fact]
    public async Task Etapa1_RefreshRotation_Logout_Rbac_OrphanUsers_And_LegacyNotifications_ShouldEnforceStrictly()
    {
        // 1. Login SaaS Master -> Refresh Rotation -> Reuse Detection -> Server Logout
        var masterLoginRes = await _client!.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        Assert.Equal(HttpStatusCode.OK, masterLoginRes.StatusCode);
        var masterLoginJson = await masterLoginRes.Content.ReadFromJsonAsync<JsonElement>();
        var initialRefresh = masterLoginJson.GetProperty("refreshToken").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(initialRefresh));

        var refreshRes = await _client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = initialRefresh });
        Assert.Equal(HttpStatusCode.OK, refreshRes.StatusCode);
        var refreshJson = await refreshRes.Content.ReadFromJsonAsync<JsonElement>();
        var rotatedAccess = refreshJson.GetProperty("accessToken").GetString()!;
        var rotatedRefresh = refreshJson.GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(initialRefresh, rotatedRefresh);

        // Reuso do refresh antigo -> 401 e invalida sessão atual (/auth/me -> 401)
        var reuseRes = await _client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = initialRefresh });
        Assert.Equal(HttpStatusCode.Unauthorized, reuseRes.StatusCode);

        using (var meAfterReuseReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me"))
        {
            meAfterReuseReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", rotatedAccess);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(meAfterReuseReq)).StatusCode);
        }

        // Novo login Master + Logoff efetivo no servidor
        var masterLogin2 = await _client.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        Assert.Equal(HttpStatusCode.OK, masterLogin2.StatusCode);
        var masterJson2 = await masterLogin2.Content.ReadFromJsonAsync<JsonElement>();
        var masterAccess2 = masterJson2.GetProperty("accessToken").GetString()!;
        var masterRefresh2 = masterJson2.GetProperty("refreshToken").GetString()!;

        using (var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout"))
        {
            logoutReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterAccess2);
            logoutReq.Content = JsonContent.Create(new { refreshToken = masterRefresh2 });
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(logoutReq)).StatusCode);
        }

        using (var meAfterLogout = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me"))
        {
            meAfterLogout.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterAccess2);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(meAfterLogout)).StatusCode);
        }

        // Login fresco de MasterAdministrator para as etapas seguintes
        var freshMasterRes = await _client.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        var masterToken = (await freshMasterRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 2. RBAC granular no Painel Master: SaasRole.Support não pode alterar email/AI settings, sweep nem ver logs de auditoria
        using (var scope = _app!.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<ITenantContextSetter>().SetMasterScope();
            var userRepo = sp.GetRequiredService<IUserRepository>();
            var userAuth = sp.GetRequiredService<UserAuthorizationService>();
            var masterUser = (await userRepo.FindByEmailAsync(UserScope.Saas, null, "MASTER@PITAKO.COM.BR"))!;
            var sup = await userAuth.CreateSaasUserAsync(masterUser, "Suporte SaaS", "suporte.saas@pitako.com.br", "Support@12345", SaasRole.Support);
            Assert.True(sup.IsSuccess);
        }

        var supLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "suporte.saas@pitako.com.br",
            password = "Support@12345"
        });
        Assert.Equal(HttpStatusCode.OK, supLogin.StatusCode);
        var supToken = (await supLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        using (var auditDeny = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/security-audit-logs"))
        {
            auditDeny.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(auditDeny)).StatusCode);
        }

        using (var sweepDeny = new HttpRequestMessage(HttpMethod.Post, "/api/v1/master/billing/sweep-delinquency"))
        {
            sweepDeny.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(sweepDeny)).StatusCode);
        }

        using (var auditAllow = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/security-audit-logs"))
        {
            auditAllow.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(auditAllow)).StatusCode);
        }

        // 3. Exclusão de loja desativa usuários órfãos + revoga sessões mantendo histórico & auditoria
        var loginB = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "loja-b",
            email = "admin@lojab.com",
            password = "StoreB@123"
        });
        Assert.Equal(HttpStatusCode.OK, loginB.StatusCode);
        var tokenB = (await loginB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        using (var delResReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/master/establishments/{_tenantBId}"))
        {
            delResReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var delRes = await _client.SendAsync(delResReq);
            Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);
        }

        using (var afterDeleteB = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me"))
        {
            afterDeleteB.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(afterDeleteB)).StatusCode);
        }

        using (var scope = _app.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<ITenantContextSetter>().SetTenant(_tenantBId, TenantResolutionSource.BackgroundJob);
            var userRepo = sp.GetRequiredService<IUserRepository>();
            var users = await userRepo.ListByTenantAsync(_tenantBId);
            Assert.Single(users);
            Assert.False(users[0].IsActive);
            Assert.All(users[0].Sessions, s => Assert.NotNull(s.RevokedAtUtc));
        }

        // 4. Migração idempotente de notificações legadas (global_settings -> billing_notifications) preserva e-mails e marcadores antigos
        var legacyOutboxId = Guid.NewGuid();
        var longSegmentJson = new string('A', 2500);
        using (var scope = _app.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var settingRepo = sp.GetRequiredService<Pitako.Modules.MasterPanel.Application.Abstractions.IGlobalSettingRepository>();
            var outboxPayload = JsonSerializer.Serialize(new[]
            {
                new Pitako.Api.Services.EmailOutboxEntry(
                    legacyOutboxId,
                    DateTimeOffset.UtcNow.AddDays(-2),
                    "legado@loja.com.br",
                    "Aviso antigo preservado",
                    "Corpo legado completo",
                    "BillingNotice",
                    "Sent:SMTP")
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

            var outboxSetting = new GlobalPlatformSetting(Guid.NewGuid(), "email:outbox", outboxPayload, "Legado Outbox", false);
            outboxSetting.SetCreatedAudit(DateTimeOffset.UtcNow);
            await settingRepo.AddAsync(outboxSetting);

            var dailyKey = $"billing_daily_warn_{Guid.NewGuid():N}_2026-12-01";
            var dailySetting = new GlobalPlatformSetting(Guid.NewGuid(), dailyKey, "Aviso enviado", "Marcador legado", false);
            dailySetting.SetCreatedAudit(DateTimeOffset.UtcNow);
            await settingRepo.AddAsync(dailySetting);

            var customSeg = new GlobalPlatformSetting(Guid.NewGuid(), "master.custom_segments", longSegmentJson, "Segmentos customizados", false);
            customSeg.SetCreatedAudit(DateTimeOffset.UtcNow);
            await settingRepo.AddAsync(customSeg);
            await settingRepo.SaveChangesAsync();

            var emailSvc = sp.GetRequiredService<Pitako.Api.Services.PitakoEmailService>();
            var migrated = await emailSvc.MigrateLegacyNotificationsAsync();
            Assert.True(migrated >= 2);
            // Idempotente na segunda execução
            Assert.Equal(0, await emailSvc.MigrateLegacyNotificationsAsync());

            var outboxItems = await emailSvc.ListOutboxAsync();
            Assert.Contains(outboxItems, x => x.Id == legacyOutboxId && x.Subject == "Aviso antigo preservado");

            var preservedSegments = await settingRepo.FindByKeyAsync("master.custom_segments");
            Assert.NotNull(preservedSegments);
            Assert.Equal(2500, preservedSegments!.Value.Length);
        }
    }

    [Fact]
    public async Task Etapa2_PaginatedEstablishmentsAndCustomers_BatchLogos_And_Filters_ShouldWorkEndToEnd()
    {
        var masterLogin = await _client!.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        Assert.Equal(HttpStatusCode.OK, masterLogin.StatusCode);
        var masterToken = (await masterLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 1. Store admin não pode acessar endpoint paginado Master -> 403
        var storeLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        var storeToken = (await storeLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        using (var denyReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/establishments?page=1&pageSize=10"))
        {
            denyReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(denyReq)).StatusCode);
        }

        // 2. Define chave IA própria na Loja B e logo visual via repositório/endpoint
        using (var aiReq = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/master/establishments/{_tenantBId}/ai-settings"))
        {
            aiReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            aiReq.Content = JsonContent.Create(new { apiKey = "AIzaSyEtapa2TestCustomKey123456789" });
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(aiReq)).StatusCode);
        }

        using (var scope = _app!.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<ITenantContextSetter>().SetTenant(_tenantBId, TenantResolutionSource.BackgroundJob);
            var visualRepo = sp.GetRequiredService<IStoreVisualIdentityRepository>();
            var vis = await visualRepo.FindCurrentTenantIdentityAsync();
            var isNew = vis is null;
            vis ??= StoreVisualIdentity.CreateDefault(_tenantBId);
            var updateRes = vis.UpdateDraftBranding(
                logoUrl: "/api/v1/public/store-media/demo-logo",
                coverImageUrl: null,
                slogan: "Sorvete Artesanal",
                primaryColorHex: "#10B981",
                secondaryColorHex: "#064E3B",
                accentColorHex: "#F59E0B",
                menuLayoutMode: "grid");
            Assert.True(updateRes.IsSuccess);
            vis.Publish(DateTimeOffset.UtcNow);
            if (isNew)
                await visualRepo.AddAsync(vis);
            await visualRepo.SaveChangesAsync();
        }

        // 3. Paginação real de Lojas (pageSize = 1) e filtro combinado search / segmentCode / aiMode
        using (var p1Req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/establishments?page=1&pageSize=1"))
        {
            p1Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var p1Res = await _client.SendAsync(p1Req);
            Assert.Equal(HttpStatusCode.OK, p1Res.StatusCode);
            var p1Json = await p1Res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(2, p1Json.GetProperty("totalCount").GetInt32());
            Assert.Equal(2, p1Json.GetProperty("totalPages").GetInt32());
            Assert.Single(p1Json.GetProperty("items").EnumerateArray());
        }

        using (var filterCustomReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/establishments?page=1&pageSize=10&aiMode=custom&search=Sorveteria"))
        {
            filterCustomReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var filterRes = await _client.SendAsync(filterCustomReq);
            Assert.Equal(HttpStatusCode.OK, filterRes.StatusCode);
            var filterJson = await filterRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, filterJson.GetProperty("totalCount").GetInt32());
            var item = filterJson.GetProperty("items")[0];
            Assert.Equal("loja-b", item.GetProperty("slug").GetString());
            Assert.True(item.GetProperty("hasCustomAiKey").GetBoolean());
            Assert.Equal("/api/v1/public/store-media/demo-logo", item.GetProperty("logoUrl").GetString());
        }

        // Busca parcial por dígitos do CNPJ (Loja B = 98765432000198)
        using (var cnpjReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/establishments?page=1&pageSize=10&search=98765"))
        {
            cnpjReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var cnpjJson = await (await _client.SendAsync(cnpjReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, cnpjJson.GetProperty("totalCount").GetInt32());
            Assert.Equal("loja-b", cnpjJson.GetProperty("items")[0].GetProperty("slug").GetString());
        }

        // 4. Paginação + filtro de Clientes e retrocompatibilidade do modo sem page
        using (var custPagedReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/customers?page=1&pageSize=1&search=Loja%20B"))
        {
            custPagedReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var custPagedJson = await (await _client.SendAsync(custPagedReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, custPagedJson.GetProperty("totalCount").GetInt32());
            Assert.Single(custPagedJson.GetProperty("items").EnumerateArray());
            Assert.Contains("Loja B", custPagedJson.GetProperty("items")[0].GetProperty("customerName").GetString());
        }

        using (var custLegacyReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/customers"))
        {
            custLegacyReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var legacyJson = await (await _client.SendAsync(custLegacyReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(legacyJson.TryGetProperty("customers", out _));
            Assert.True(legacyJson.TryGetProperty("establishments", out var ests));
            Assert.True(legacyJson.TryGetProperty("segments", out _));
            var lojaB = ests.EnumerateArray().First(x => x.GetProperty("slug").GetString() == "loja-b");
            Assert.Equal("/api/v1/public/store-media/demo-logo", lojaB.GetProperty("logoUrl").GetString());
        }
    }

    [Fact]
    public async Task Etapas3a6_BillingSweep_HmacWebhook_SaasFinance_BiAnalytics_Export_And_Lgpd_ShouldEnforceStrictly()
    {
        var masterLogin = await _client!.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        var masterToken = (await masterLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var storeLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "loja-b",
            email = "admin@lojab.com",
            password = "StoreB@123"
        });
        var storeBToken = (await storeLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 0. Usuário de loja NÃO acessa Financeiro SaaS nem BI nem Export/LGPD Master -> 403
        using (var denyFin = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/finance/overview"))
        {
            denyFin.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeBToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(denyFin)).StatusCode);
        }

        // Busca customerId da Loja B
        Guid lojaBCustomerId;
        Guid lojaBSubId;
        using (var custReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/customers?page=1&pageSize=10&search=Loja%20B"))
        {
            custReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var custJson = await (await _client.SendAsync(custReq)).Content.ReadFromJsonAsync<JsonElement>();
            var item = custJson.GetProperty("items")[0];
            lojaBCustomerId = item.GetProperty("id").GetGuid();
            lojaBSubId = item.GetProperty("subscriptionId").GetGuid();
        }

        // 1. Etapa 3: Emissão de fatura + abertura e resolução de chamado + régua BRT
        Guid invoiceId;
        using (var issueReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/master/subscriptions/{lojaBSubId}/issue-invoice"))
        {
            issueReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            issueReq.Content = JsonContent.Create(new { referencePeriod = "2026-12", dueDateUtc = DateTimeOffset.UtcNow.AddDays(3) });
            var issueRes = await _client.SendAsync(issueReq);
            Assert.Equal(HttpStatusCode.OK, issueRes.StatusCode);
            invoiceId = (await issueRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        using (var sweepReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/master/billing/sweep-delinquency"))
        {
            sweepReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(sweepReq)).StatusCode);
        }

        using (var notifReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/notifications?channel=InApp&page=1&pageSize=10"))
        {
            notifReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var notifJson = await (await _client.SendAsync(notifReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(notifJson.GetProperty("totalCount").GetInt32() >= 1);
        }

        Guid ticketId;
        using (var tOpenReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/master/tickets"))
        {
            tOpenReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            tOpenReq.Content = JsonContent.Create(new
            {
                customerAccountId = lojaBCustomerId,
                tenantId = _tenantBId,
                subject = "Dúvida Webhook Etapa 3",
                description = "Configurar cobrança automática",
                priority = 3
            });
            var tOpenRes = await _client.SendAsync(tOpenReq);
            Assert.Equal(HttpStatusCode.OK, tOpenRes.StatusCode);
            ticketId = (await tOpenRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        using (var tResReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/master/tickets/{ticketId}/resolve"))
        {
            tResReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            tResReq.Content = JsonContent.Create(new { resolutionNotes = "Resolvido na auditoria E2E." });
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(tResReq)).StatusCode);
        }

        // 2. Etapa 4: Gateway Config + Checkout PIX + Webhook HMAC válido + rejeição 401 inválido + replay idempotente
        const string webhookSecret = "pitako_webhook_hmac_secret_2026_test";
        using (var gwReq = new HttpRequestMessage(HttpMethod.Put, "/api/v1/master/billing-gateway-settings"))
        {
            gwReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            gwReq.Content = JsonContent.Create(new
            {
                provider = "ManualPix",
                enabled = true,
                apiKey = "",
                webhookSecret,
                sandboxMode = true,
                pixKeyFallback = "pix@pitako.com.br"
            });
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(gwReq)).StatusCode);
        }

        using (var chkReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/master/invoices/{invoiceId}/checkout"))
        {
            chkReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var chkRes = await _client.SendAsync(chkReq);
            Assert.Equal(HttpStatusCode.OK, chkRes.StatusCode);
            var chkJson = await chkRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains("pix@pitako.com.br", chkJson.GetProperty("pixCopyPaste").GetString());
        }

        var webhookPayload = JsonSerializer.Serialize(new
        {
            id = "evt-etapa4-001",
            type = "payment.updated",
            data = new
            {
                id = "chg-001",
                status = "approved",
                external_reference = invoiceId.ToString("D"),
                payment_method_id = "pix"
            }
        });

        // Assinatura errada -> 401 Unauthorized
        using (var badWh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/saas-billing/mercadopago"))
        {
            badWh.Headers.TryAddWithoutValidation("x-signature", "assinatura_falsa");
            badWh.Content = new StringContent(webhookPayload, System.Text.Encoding.UTF8, "application/json");
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(badWh)).StatusCode);
        }

        // Assinatura HMAC-SHA256 válida -> 200 OK e baixa + conciliação automática no Financeiro SaaS
        var validHmac = Pitako.Api.Services.SaasBillingGatewayService.ComputeHmacHex(webhookPayload, webhookSecret);
        using (var goodWh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/saas-billing/mercadopago"))
        {
            goodWh.Headers.TryAddWithoutValidation("x-signature", validHmac);
            goodWh.Content = new StringContent(webhookPayload, System.Text.Encoding.UTF8, "application/json");
            var whRes = await _client.SendAsync(goodWh);
            Assert.Equal(HttpStatusCode.OK, whRes.StatusCode);
            var whJson = await whRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(whJson.GetProperty("duplicateIgnored").GetBoolean());
        }

        // Replay do mesmo evento -> 200 OK com duplicateIgnored = true (sem duplicar receita!)
        using (var replayWh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/saas-billing/mercadopago"))
        {
            replayWh.Headers.TryAddWithoutValidation("x-signature", validHmac);
            replayWh.Content = new StringContent(webhookPayload, System.Text.Encoding.UTF8, "application/json");
            var repRes = await _client.SendAsync(replayWh);
            Assert.Equal(HttpStatusCode.OK, repRes.StatusCode);
            var repJson = await repRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(repJson.GetProperty("duplicateIgnored").GetBoolean());
        }

        // 3. Etapa 5: Financeiro SaaS isolado (conciliou exatamente R$ 99,00 da fatura + nova despesa Cloud R$ 40,00 -> Lucro R$ 59,00)
        using (var expReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/master/finance/entries"))
        {
            expReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            expReq.Content = JsonContent.Create(new
            {
                kind = 2, // Payable
                category = 4, // CloudInfra
                description = "Servidor PostgreSQL Produção",
                counterpartyName = "Cloud Provider",
                amount = 40.00m,
                currency = "BRL",
                dueDateUtc = DateTimeOffset.UtcNow,
                settleImmediately = true,
                paymentMethod = "Cartão Corporativo"
            });
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(expReq)).StatusCode);
        }

        using (var finOvReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/finance/overview?months=6"))
        {
            finOvReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var finJson = await (await _client.SendAsync(finOvReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(99.00m, finJson.GetProperty("realizedInflow").GetDecimal());
            Assert.Equal(40.00m, finJson.GetProperty("realizedOutflow").GetDecimal());
            Assert.Equal(59.00m, finJson.GetProperty("dre").GetProperty("netProfit").GetDecimal());
        }

        // 4. Etapa 6: BI Executivo + Exportação real PDF / XLSX + Portabilidade e Anonimização LGPD
        using (var biReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/analytics?months=6"))
        {
            biReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var biRes = await _client.SendAsync(biReq);
            Assert.Equal(HttpStatusCode.OK, biRes.StatusCode);
            var biJson = await biRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(biJson.GetProperty("summary").GetProperty("mrr").GetDecimal() > 0m);
            Assert.True(biJson.GetProperty("segmentDistribution").GetArrayLength() >= 1);
        }

        using (var pdfReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/master/reports/export"))
        {
            pdfReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            pdfReq.Content = JsonContent.Create(new { datasetType = "finance_dre", format = 3 });
            var pdfRes = await _client.SendAsync(pdfReq);
            Assert.Equal(HttpStatusCode.OK, pdfRes.StatusCode);
            Assert.True(pdfRes.Headers.Contains("X-Report-Sha256"));
            var bytes = await pdfRes.Content.ReadAsByteArrayAsync();
            Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(bytes, 0, Math.Min(10, bytes.Length)));
        }

        using (var xlsxReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/master/reports/export"))
        {
            xlsxReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            xlsxReq.Content = JsonContent.Create(new { datasetType = "invoices", format = 2 });
            var xlsxRes = await _client.SendAsync(xlsxReq);
            Assert.Equal(HttpStatusCode.OK, xlsxRes.StatusCode);
            var xBytes = await xlsxRes.Content.ReadAsByteArrayAsync();
            Assert.True(xBytes.Length > 20 && xBytes[0] == (byte)'P' && xBytes[1] == (byte)'K');
        }

        // LGPD Export -> Anonymize -> Sessão do Admin da Loja B imediatamente revogada (401)
        using (var lgpdExpReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/master/lgpd/customers/{lojaBCustomerId}/export"))
        {
            lgpdExpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var lgpdRes = await _client.SendAsync(lgpdExpReq);
            Assert.Equal(HttpStatusCode.OK, lgpdRes.StatusCode);
        }

        using (var anonReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/master/lgpd/customers/{lojaBCustomerId}/anonymize"))
        {
            anonReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var anonRes = await _client.SendAsync(anonReq);
            Assert.Equal(HttpStatusCode.OK, anonRes.StatusCode);
            var anonJson = await anonRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains("@lgpd.local", anonJson.GetProperty("anonymizedEmail").GetString());
        }

        using (var meAfterAnon = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me"))
        {
            meAfterAnon.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeBToken);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(meAfterAnon)).StatusCode);
        }
    }

    [Fact]
    public async Task MasterPanel_PeriodIndicators_SegmentsPagination_SelectiveSweep_NotificationCenter_And_BiPeriods_WorkCorrectly()
    {
        var masterLogin = await _client!.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        Assert.Equal(HttpStatusCode.OK, masterLogin.StatusCode);
        var masterToken = (await masterLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 1. Indicadores por período (Este mês vs Ano anterior)
        using (var thisMonthReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/overview-indicators?periodPreset=this_month"))
        {
            thisMonthReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var res = await _client.SendAsync(thisMonthReq);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("this_month", json.GetProperty("periodPreset").GetString());
            Assert.True(json.GetProperty("totalEstablishments").GetInt32() >= 2);
        }

        using (var lastYearReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/overview-indicators?periodPreset=last_year"))
        {
            lastYearReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var res = await _client.SendAsync(lastYearReq);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("last_year", json.GetProperty("periodPreset").GetString());
            Assert.Equal(0, json.GetProperty("totalCustomers").GetInt32());
            Assert.Equal(0, json.GetProperty("totalEstablishments").GetInt32());
        }

        // 2. Paginação de Modalidades (/segments?page=1&pageSize=5) preservando array legado quando page é omitido
        using (var segPagedReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/segments?page=1&pageSize=5"))
        {
            segPagedReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var res = await _client.SendAsync(segPagedReq);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, json.GetProperty("page").GetInt32());
            Assert.True(json.GetProperty("totalCount").GetInt32() >= 1);
            Assert.True(json.GetProperty("items").GetArrayLength() <= 5);
        }

        // 3. Varredura seletiva onlyDelinquent=true (bloqueia apenas inadimplentes vencidos, não Free Teste)
        using (var sweepReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/master/billing/sweep-delinquency?gracePeriodDays=2&onlyDelinquent=true"))
        {
            sweepReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var res = await _client.SendAsync(sweepReq);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(0, json.GetProperty("suspendedSubscriptions").GetInt32());
        }

        // 4. Central de Notificações do Sino + Marcar todas como lidas
        using (var bellReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/notification-center"))
        {
            bellReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var res = await _client.SendAsync(bellReq);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(json.TryGetProperty("unreadCount", out _));
            Assert.True(json.GetProperty("items").ValueKind == JsonValueKind.Array);
        }

        // 5. BI com filtro inteligente (Últimos 7 dias -> granularidade diária) + paginação de lojas
        using (var biDailyReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/analytics?periodPreset=last_7_days&storePage=1&storePageSize=5"))
        {
            biDailyReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var res = await _client.SendAsync(biDailyReq);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            var summary = json.GetProperty("summary");
            Assert.Equal("last_7_days", summary.GetProperty("periodPreset").GetString());
            Assert.Equal("daily", summary.GetProperty("granularity").GetString());
            Assert.True(summary.GetProperty("statusBreakdown").GetArrayLength() >= 4);
            Assert.Equal(1, json.GetProperty("storeUsageMetricsPaged").GetProperty("page").GetInt32());
        }
    }

    [Fact]
    public async Task PdvAutoStockDeduction_PlanModuleMeIntersection_And_D10AutoCheckoutWithRecurringCard_WorkEndToEnd()
    {
        var masterLogin = await _client!.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        Assert.Equal(HttpStatusCode.OK, masterLogin.StatusCode);
        var masterToken = (await masterLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 1. Admin Loja B (plano restrito sem módulo finance) -> /auth/me reflete interseção plano x usuário
        var loginB = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "loja-b",
            email = "admin@lojab.com",
            password = "StoreB@123"
        });
        var tokenB = (await loginB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        using (var meBReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me"))
        {
            meBReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
            var meBRes = await _client.SendAsync(meBReq);
            Assert.Equal(HttpStatusCode.OK, meBRes.StatusCode);
            var meBJson = await meBRes.Content.ReadFromJsonAsync<JsonElement>();
            var effMods = meBJson.GetProperty("effectiveModules").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.DoesNotContain("finance", effMods);
        }

        // 2. Baixa automática de estoque no PDV (/api/v1/pdv/sales)
        var loginA = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        var tokenA = (await loginA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        Guid catId;
        using (var catReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/catalog/categories"))
        {
            catReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            catReq.Content = JsonContent.Create(new { name = "Bebidas PDV Estoque", displayOrder = 9 });
            var catRes = await _client.SendAsync(catReq);
            Assert.Equal(HttpStatusCode.Created, catRes.StatusCode);
            catId = (await catRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        Guid trackedProductId;
        using (var prodReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/catalog/products"))
        {
            prodReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            prodReq.Content = JsonContent.Create(new
            {
                categoryId = catId,
                name = "Refrigerante Lata PDV",
                basePrice = 7.50m,
                trackInventory = true,
                stockQuantity = 5,
                autoPauseOnZeroStock = false
            });
            var prodRes = await _client.SendAsync(prodReq);
            Assert.Equal(HttpStatusCode.Created, prodRes.StatusCode);
            trackedProductId = (await prodRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        Guid pdvSessionId;
        using (var openPdvReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/pdv/sessions/open"))
        {
            openPdvReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            openPdvReq.Content = JsonContent.Create(new { terminalCode = "PDV-EST-01", openingBalance = 100.00m });
            var openPdvRes = await _client.SendAsync(openPdvReq);
            Assert.Equal(HttpStatusCode.Created, openPdvRes.StatusCode);
            pdvSessionId = (await openPdvRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        // Venda acima do estoque (6 > 5) -> 409 Conflict antes de gravar pagamento
        using (var overSaleReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/pdv/sales"))
        {
            overSaleReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            overSaleReq.Content = JsonContent.Create(new
            {
                cashRegisterSessionId = pdvSessionId,
                grossAmount = 45.00m,
                payments = new[] { new { method = 2, allocatedAmount = 45.00m, tenderedAmount = 45.00m } },
                soldProductCounts = new[] { new { productId = trackedProductId, quantity = 6 } }
            });
            var overRes = await _client.SendAsync(overSaleReq);
            Assert.Equal(HttpStatusCode.Conflict, overRes.StatusCode);
        }

        // Venda válida de 2 unidades -> 201 Created e estoque reduz para 3
        using (var okSaleReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/pdv/sales"))
        {
            okSaleReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            okSaleReq.Content = JsonContent.Create(new
            {
                cashRegisterSessionId = pdvSessionId,
                grossAmount = 15.00m,
                payments = new[] { new { method = 2, allocatedAmount = 15.00m, tenderedAmount = 15.00m } },
                soldProductCounts = new[] { new { productId = trackedProductId, quantity = 2 } }
            });
            var okRes = await _client.SendAsync(okSaleReq);
            Assert.Equal(HttpStatusCode.Created, okRes.StatusCode);
        }

        using (var pdvCatReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/pdv/catalog"))
        {
            pdvCatReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var pdvCatJson = await (await _client.SendAsync(pdvCatReq)).Content.ReadFromJsonAsync<JsonElement>();
            var prodEntry = pdvCatJson.GetProperty("products").EnumerateArray().First(p => p.GetProperty("id").GetGuid() == trackedProductId);
            Assert.Equal(3, prodEntry.GetProperty("stockQuantity").GetInt32());
        }

        // 3. Emissão D-10 gerando PIX/Link no gateway + envio no e-mail + configuração Cartão Tokenizado
        Guid lojaBCustomerId;
        using (var custReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/customers?page=1&pageSize=10&search=Loja%20B"))
        {
            custReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var custJson = await (await _client.SendAsync(custReq)).Content.ReadFromJsonAsync<JsonElement>();
            lojaBCustomerId = custJson.GetProperty("items")[0].GetProperty("id").GetGuid();
        }

        using (var dueReq = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/master/customers/{lojaBCustomerId}/due-date"))
        {
            dueReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            dueReq.Content = JsonContent.Create(new { dueDateUtc = DateTimeOffset.UtcNow.AddDays(5) });
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(dueReq)).StatusCode);
        }

        using (var sweepReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/master/billing/sweep-delinquency?gracePeriodDays=2&onlyDelinquent=true"))
        {
            sweepReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var sweepRes = await _client.SendAsync(sweepReq);
            Assert.Equal(HttpStatusCode.OK, sweepRes.StatusCode);
            var sweepJson = await sweepRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(sweepJson.GetProperty("issuedRecurringInvoices").GetInt32() >= 1);
            Assert.True(sweepJson.GetProperty("autoChargesGenerated").GetInt32() >= 1);
        }

        using (var invListReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/master/invoices?customerId={lojaBCustomerId}&page=1&pageSize=10"))
        {
            invListReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var invJson = await (await _client.SendAsync(invListReq)).Content.ReadFromJsonAsync<JsonElement>();
            var firstInv = invJson.GetProperty("items")[0];
            Assert.False(string.IsNullOrWhiteSpace(firstInv.GetProperty("pixCopyPaste").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(firstInv.GetProperty("paymentGatewayReference").GetString()));
        }

        using (var outboxReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/email-outbox"))
        {
            outboxReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            var outboxJson = await (await _client.SendAsync(outboxReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains(outboxJson.EnumerateArray(), e =>
                e.GetProperty("kind").GetString() == "BillingInvoiceIssued" &&
                (e.GetProperty("bodyText").GetString() ?? "").Contains("PIX Copia-e-Cola:"));
        }

        using (var recReq = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/master/customers/{lojaBCustomerId}/recurring-payment"))
        {
            recReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            recReq.Content = JsonContent.Create(new
            {
                paymentMode = "RecurringCreditCard",
                gatewayCustomerId = "cus_asaas_999",
                cardTokenId = "tok_visa_secure_001",
                cardLast4 = "4242",
                cardBrand = "Visa"
            });
            var recRes = await _client.SendAsync(recReq);
            Assert.Equal(HttpStatusCode.OK, recRes.StatusCode);
            var recJson = await recRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("RecurringCreditCard", recJson.GetProperty("billingPaymentMode").GetString());
            Assert.Equal("4242", recJson.GetProperty("recurringCardLast4").GetString());
        }
    }

    [Fact]
    public async Task PdvSalesHistory_ScaleConfigAndTcpRead_ShouldIsolateTenantsAndTrackStatusAndReversals()
    {
        // Login Loja A (acai-demo) e Loja B (loja-b)
        var loginA = await _client!.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        Assert.Equal(HttpStatusCode.OK, loginA.StatusCode);
        var tokenA = (await loginA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var loginB = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "loja-b",
            email = "admin@lojab.com",
            password = "StoreB@123"
        });
        Assert.Equal(HttpStatusCode.OK, loginB.StatusCode);
        var tokenB = (await loginB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 1. Subir listener TCP simulando balança Toledo na rede local da Loja A
        using var scaleListener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        scaleListener.Start();
        var scalePort = ((IPEndPoint)scaleListener.LocalEndpoint).Port;
        var listenerTask = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                using var tcpClient = await scaleListener.AcceptTcpClientAsync();
                var stream = tcpClient.GetStream();
                var buf = new byte[16];
                _ = await stream.ReadAsync(buf);
                var payload = System.Text.Encoding.ASCII.GetBytes("\u000201.450\u0003");
                await stream.WriteAsync(payload);
                await stream.FlushAsync();
            }
        });

        Guid scaleAId;
        using (var createScaleReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/weighing/devices"))
        {
            createScaleReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            createScaleReq.Content = JsonContent.Create(new
            {
                name = "Balança Caixa 01",
                manufacturer = 1,
                connectionType = 3,
                endpointOrPort = $"127.0.0.1:{scalePort}",
                allowManualFallback = true
            });
            var createScaleRes = await _client.SendAsync(createScaleReq);
            Assert.Equal(HttpStatusCode.Created, createScaleRes.StatusCode);
            var json = await createScaleRes.Content.ReadFromJsonAsync<JsonElement>();
            scaleAId = json.GetProperty("id").GetGuid();
            Assert.False(json.GetProperty("isConnected").GetBoolean());
        }

        // Testar conexão real -> Connected com 1450g + auto-read
        using (var testReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/weighing/devices/{scaleAId}/test"))
        {
            testReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var testRes = await _client.SendAsync(testReq);
            Assert.Equal(HttpStatusCode.OK, testRes.StatusCode);
            var json = await testRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(json.GetProperty("connected").GetBoolean());
            Assert.Equal(1450m, json.GetProperty("weightGrams").GetDecimal());
        }

        using (var autoReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/weighing/auto-read"))
        {
            autoReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var autoRes = await _client.SendAsync(autoReq);
            Assert.Equal(HttpStatusCode.OK, autoRes.StatusCode);
            var json = await autoRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(json.GetProperty("hasScale").GetBoolean());
            Assert.True(json.GetProperty("connected").GetBoolean());
            Assert.Equal(1450m, json.GetProperty("weightGrams").GetDecimal());
        }

        await listenerTask;

        // Plan entitlement + Cross-tenant isolation: Loja B (sem módulo Weighing) recebe 403 em /weighing/devices
        using (var listBReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/weighing/devices"))
        {
            listBReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
            var listBRes = await _client.SendAsync(listBReq);
            Assert.Equal(HttpStatusCode.Forbidden, listBRes.StatusCode);
        }

        // Cross-tenant isolation via forged X-Tenant-Id
        using (var crossTestReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/weighing/devices/{scaleAId}/test"))
        {
            crossTestReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            crossTestReq.Headers.Add("X-Tenant-Id", _tenantBId.ToString());
            var crossRes = await _client.SendAsync(crossTestReq);
            Assert.Equal(HttpStatusCode.Forbidden, crossRes.StatusCode);
        }

        // 2. Fluxo PDV: Abrir sessão -> Vender com CPF e Snapshot -> Consultar Histórico -> Cancelar
        Guid sessionId;
        using (var openReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/pdv/sessions/open"))
        {
            openReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            openReq.Content = JsonContent.Create(new { terminalCode = "PDV-SEC-01", openingBalance = 150.00m });
            var openRes = await _client.SendAsync(openReq);
            Assert.Equal(HttpStatusCode.Created, openRes.StatusCode);
            sessionId = (await openRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        Guid saleId;
        Guid pdvOrderId;
        using (var saleReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/pdv/sales"))
        {
            saleReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            saleReq.Content = JsonContent.Create(new
            {
                cashRegisterSessionId = sessionId,
                grossAmount = 39.80m,
                discountAmount = 0m,
                fulfillmentMode = 2, // Para Viagem (CounterPickup)
                payments = new[] { new { method = 2, allocatedAmount = 39.80m, tenderedAmount = 39.80m } },
                customerName = "João da Silva",
                customerCpf = "12345678900",
                itemsSnapshotJson = "[{\"title\":\"Monte do Seu Jeito (300 ml)\",\"quantity\":2,\"unitPrice\":19.90,\"total\":39.80}]"
            });
            var saleRes = await _client.SendAsync(saleReq);
            Assert.Equal(HttpStatusCode.Created, saleRes.StatusCode);
            var saleJson = await saleRes.Content.ReadFromJsonAsync<JsonElement>();
            saleId = saleJson.GetProperty("sale").GetProperty("id").GetGuid();
            pdvOrderId = saleJson.GetProperty("sale").GetProperty("orderId").GetGuid();
            Assert.NotEqual(Guid.Empty, pdvOrderId);
            Assert.Equal("123.456.789-00", saleJson.GetProperty("receipt").GetProperty("customerCpf").GetString());
        }

        // Pedido do PDV entra no Kanban Em Preparo (3) e imprime aviso PREPARAR PARA VIAGEM na nota da cozinha
        using (var ordersReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders/all"))
        {
            ordersReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var ordersRes = await _client.SendAsync(ordersReq);
            Assert.Equal(HttpStatusCode.OK, ordersRes.StatusCode);
            var ordersJson = await ordersRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains(ordersJson.EnumerateArray(), o =>
                o.GetProperty("id").GetGuid() == pdvOrderId &&
                o.GetProperty("channel").GetString() == "PdvCounter" &&
                o.GetProperty("fulfillmentModeCode").GetInt32() == 2 &&
                o.GetProperty("statusCode").GetInt32() == 3);
        }

        using (var printReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/orders/{pdvOrderId}/print-ticket?paperWidthMm=80&sector=Kitchen"))
        {
            printReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var printRes = await _client.SendAsync(printReq);
            Assert.Equal(HttpStatusCode.OK, printRes.StatusCode);
            var printJson = await printRes.Content.ReadFromJsonAsync<JsonElement>();
            var ticketText = printJson.GetProperty("previewTicketText").GetString() ?? string.Empty;
            Assert.Contains("PREPARAR PARA VIAGEM", ticketText, StringComparison.OrdinalIgnoreCase);
        }

        using (var histReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/pdv/sales/history?periodPreset=today&customerCpf=12345678900"))
        {
            histReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var histRes = await _client.SendAsync(histReq);
            Assert.Equal(HttpStatusCode.OK, histRes.StatusCode);
            var histJson = await histRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, histJson.GetProperty("summary").GetProperty("totalSales").GetInt32());
            Assert.Contains(histJson.GetProperty("items").EnumerateArray(), x =>
                x.GetProperty("id").GetGuid() == saleId &&
                x.GetProperty("customerName").GetString() == "João da Silva");
        }

        using (var cancelReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/pdv/sales/{saleId}/cancel"))
        {
            cancelReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            cancelReq.Content = JsonContent.Create(new { reason = "Teste E2E estorno PDV" });
            var cancelRes = await _client.SendAsync(cancelReq);
            Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);
            var cancelJson = await cancelRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Cancelled", cancelJson.GetProperty("status").GetString());
        }

        // Cancelar a venda no PDV também cancela o pedido vinculado no Kanban
        using (var ordersAfterCancelReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders/all"))
        {
            ordersAfterCancelReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var resAfter = await _client.SendAsync(ordersAfterCancelReq);
            Assert.Equal(HttpStatusCode.OK, resAfter.StatusCode);
            var jsonAfter = await resAfter.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains(jsonAfter.EnumerateArray(), o =>
                o.GetProperty("id").GetGuid() == pdvOrderId &&
                o.GetProperty("statusCode").GetInt32() == 7);
        }
    }

    [Fact]
    public async Task StorePublicSegmentAndWaiterCallConfig_ShouldToggleEnablementAndCustomStaffLabel()
    {
        var pubStoreRes = await _client!.GetAsync("/api/v1/public/store/acai-demo");
        Assert.Equal(HttpStatusCode.OK, pubStoreRes.StatusCode);
        var pubStoreJson = await pubStoreRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("acaiteria", pubStoreJson.GetProperty("segmentCode").GetString());

        var loginA = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        Assert.Equal(HttpStatusCode.OK, loginA.StatusCode);
        var tokenA = (await loginA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        using (var cfgReq = new HttpRequestMessage(HttpMethod.Put, "/api/v1/dining/waiter-call-config"))
        {
            cfgReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            cfgReq.Content = JsonContent.Create(new { enabled = true, staffLabel = "Atendente" });
            var cfgRes = await _client.SendAsync(cfgReq);
            Assert.Equal(HttpStatusCode.OK, cfgRes.StatusCode);
            var cfgJson = await cfgRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(cfgJson.GetProperty("enabled").GetBoolean());
            Assert.Equal("Atendente", cfgJson.GetProperty("staffLabel").GetString());
        }

        string? tableQrToken = null;
        using (var ovReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/dining/overview"))
        {
            ovReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var ovRes = await _client.SendAsync(ovReq);
            Assert.Equal(HttpStatusCode.OK, ovRes.StatusCode);
            var ovJson = await ovRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Atendente", ovJson.GetProperty("waiterCallConfig").GetProperty("staffLabel").GetString());
            foreach (var t in ovJson.GetProperty("tables").EnumerateArray())
            {
                tableQrToken = t.GetProperty("qrCodeToken").GetString();
                break;
            }
        }
        Assert.False(string.IsNullOrWhiteSpace(tableQrToken));

        var sumRes1 = await _client.GetAsync($"/api/v1/public/qr/acai-demo/{tableQrToken}/summary");
        Assert.Equal(HttpStatusCode.OK, sumRes1.StatusCode);
        var sumJson1 = await sumRes1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(sumJson1.GetProperty("waiterCallConfig").GetProperty("enabled").GetBoolean());
        Assert.Equal("Atendente", sumJson1.GetProperty("waiterCallConfig").GetProperty("staffLabel").GetString());

        using (var disableReq = new HttpRequestMessage(HttpMethod.Put, "/api/v1/dining/waiter-call-config"))
        {
            disableReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            disableReq.Content = JsonContent.Create(new { enabled = false, staffLabel = "Atendente" });
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(disableReq)).StatusCode);
        }

        var blockedCallRes = await _client.PostAsJsonAsync($"/api/v1/public/qr/acai-demo/{tableQrToken}/waiter-call", new
        {
            callType = 1,
            notes = "Tentativa bloqueada"
        });
        Assert.Equal(HttpStatusCode.Conflict, blockedCallRes.StatusCode);
    }

    [Fact]
    public async Task StoreStatusMode_And_PdvSessionMovements_ShouldPersistAndReturnRealMovements()
    {
        var loginA = await _client!.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        Assert.Equal(HttpStatusCode.OK, loginA.StatusCode);
        var tokenA = (await loginA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 1. Paused -> storeStatusMode = "paused" & persisted on /store/branding
        using (var pauseReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/store/pause"))
        {
            pauseReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            pauseReq.Content = JsonContent.Create(new { isPaused = true, statusMode = "paused", reason = "Pausa cozinha" });
            var pauseRes = await _client.SendAsync(pauseReq);
            Assert.Equal(HttpStatusCode.OK, pauseRes.StatusCode);
            var pauseJson = await pauseRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("paused", pauseJson.GetProperty("storeStatusMode").GetString());
            Assert.True(pauseJson.GetProperty("isTemporarilyPaused").GetBoolean());
        }

        using (var brandReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/store/branding"))
        {
            brandReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var brandRes = await _client.SendAsync(brandReq);
            Assert.Equal(HttpStatusCode.OK, brandRes.StatusCode);
            var brandJson = await brandRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("paused", brandJson.GetProperty("storeStatusMode").GetString());
        }

        // 2. Closed -> storeStatusMode = "closed", then Open -> "open"
        using (var closeStoreReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/store/pause"))
        {
            closeStoreReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            closeStoreReq.Content = JsonContent.Create(new { isPaused = true, statusMode = "closed" });
            var closeStoreRes = await _client.SendAsync(closeStoreReq);
            Assert.Equal(HttpStatusCode.OK, closeStoreRes.StatusCode);
            var closeJson = await closeStoreRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("closed", closeJson.GetProperty("storeStatusMode").GetString());
        }

        using (var openStoreReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/store/pause"))
        {
            openStoreReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            openStoreReq.Content = JsonContent.Create(new { isPaused = false, statusMode = "open" });
            var openStoreRes = await _client.SendAsync(openStoreReq);
            Assert.Equal(HttpStatusCode.OK, openStoreRes.StatusCode);
            var openJson = await openStoreRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("open", openJson.GetProperty("storeStatusMode").GetString());
            Assert.False(openJson.GetProperty("isTemporarilyPaused").GetBoolean());
        }

        // 3. PDV open session -> Fundo de Troco + Sangria -> GET /pdv/sessions/open returns real movements & totals
        Guid sessionId;
        using (var openReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/pdv/sessions/open"))
        {
            openReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            openReq.Content = JsonContent.Create(new { terminalCode = "PDV-MOV-01", openingBalance = 150.00m });
            var openRes = await _client.SendAsync(openReq);
            if (openRes.StatusCode == HttpStatusCode.Conflict)
            {
                using var existingReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/pdv/sessions/open");
                existingReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
                var existingJson = await (await _client.SendAsync(existingReq)).Content.ReadFromJsonAsync<JsonElement>();
                sessionId = existingJson.GetProperty("activeSession").GetProperty("id").GetGuid();
            }
            else
            {
                Assert.Equal(HttpStatusCode.Created, openRes.StatusCode);
                var createdJson = await openRes.Content.ReadFromJsonAsync<JsonElement>();
                sessionId = createdJson.GetProperty("id").GetGuid();
            }
        }

        using (var trocoReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/pdv/sessions/{sessionId}/supply"))
        {
            trocoReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            trocoReq.Content = JsonContent.Create(new { amount = 50.00m, reason = "Fundo de Troco - Turno Noite" });
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(trocoReq)).StatusCode);
        }

        using (var sangriaReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/pdv/sessions/{sessionId}/withdrawal"))
        {
            sangriaReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            sangriaReq.Content = JsonContent.Create(new { amount = 25.00m, reason = "Sangria Gelo" });
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(sangriaReq)).StatusCode);
        }

        using (var sessReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/pdv/sessions/open"))
        {
            sessReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var sessRes = await _client.SendAsync(sessReq);
            Assert.Equal(HttpStatusCode.OK, sessRes.StatusCode);
            var sessJson = await sessRes.Content.ReadFromJsonAsync<JsonElement>();
            var active = sessJson.GetProperty("activeSession");
            Assert.True(active.GetProperty("totalSupply").GetDecimal() >= 50.00m);
            Assert.True(active.GetProperty("totalWithdrawals").GetDecimal() >= 25.00m);
            var movements = active.GetProperty("movements").EnumerateArray().ToList();
            Assert.Contains(movements, m => m.GetProperty("typeLabel").GetString() == "Fundo de Troco");
            Assert.Contains(movements, m => m.GetProperty("typeLabel").GetString() == "Sangria" && !string.IsNullOrWhiteSpace(m.GetProperty("actorName").GetString()));
        }
    }

    [Fact]
    public async Task DiningHall_EditDeleteTable_OptionalTip_CheckoutStockPdvAndKanbanPaid_ShouldWorkEndToEnd()
    {
        var loginA = await _client!.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        Assert.Equal(HttpStatusCode.OK, loginA.StatusCode);
        var tokenA = (await loginA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 1. Overview & create temp table -> edit -> delete
        Guid sectorId;
        Guid firstCatId;
        using (var ovReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/dining/overview"))
        {
            ovReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var ovJson = await (await _client.SendAsync(ovReq)).Content.ReadFromJsonAsync<JsonElement>();
            sectorId = ovJson.GetProperty("sectors")[0].GetProperty("id").GetGuid();
            Assert.False(ovJson.GetProperty("serviceChargeConfig").GetProperty("enabled").GetBoolean());
        }

        Guid tempTableId;
        using (var createTblReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/dining/tables"))
        {
            createTblReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            createTblReq.Content = JsonContent.Create(new { sectorId, tableCode = "T-TMP-99", capacity = 4 });
            var res = await _client.SendAsync(createTblReq);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            tempTableId = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        using (var editTblReq = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/dining/tables/{tempTableId}"))
        {
            editTblReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            editTblReq.Content = JsonContent.Create(new { sectorId, tableCode = "T-VIP-88", capacity = 8, isActive = true });
            var editRes = await _client.SendAsync(editTblReq);
            Assert.Equal(HttpStatusCode.OK, editRes.StatusCode);
            var editJson = await editRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("T-VIP-88", editJson.GetProperty("tableCode").GetString());
            Assert.Equal(8, editJson.GetProperty("capacity").GetInt32());
        }

        using (var delTblReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/dining/tables/{tempTableId}"))
        {
            delTblReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(delTblReq)).StatusCode);
        }

        // 2. Create permanent table M-E2E + enable optional tip 12%
        Guid tableId;
        string tableQrToken;
        using (var createPermReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/dining/tables"))
        {
            createPermReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            createPermReq.Content = JsonContent.Create(new { sectorId, tableCode = "M-E2E", capacity = 4 });
            var res = await _client.SendAsync(createPermReq);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            var j = await res.Content.ReadFromJsonAsync<JsonElement>();
            tableId = j.GetProperty("id").GetGuid();
            tableQrToken = j.GetProperty("qrCodeToken").GetString()!;
        }

        using (var tipReq = new HttpRequestMessage(HttpMethod.Put, "/api/v1/dining/service-charge-config"))
        {
            tipReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            tipReq.Content = JsonContent.Create(new { enabled = true, percent = 12m });
            var tipRes = await _client.SendAsync(tipReq);
            Assert.Equal(HttpStatusCode.OK, tipRes.StatusCode);
            var tipJson = await tipRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(tipJson.GetProperty("enabled").GetBoolean());
            Assert.Equal(12m, tipJson.GetProperty("percent").GetDecimal());
        }

        // 3. Create tracked stock product -> add 2x via public QR -> verifies 12% tip applied -> RequestBill with Cash change note
        using (var catListReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog/products"))
        {
            catListReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var catJson = await (await _client.SendAsync(catListReq)).Content.ReadFromJsonAsync<JsonElement>();
            firstCatId = catJson.GetProperty("categories")[0].GetProperty("id").GetGuid();
        }

        Guid trackedProdId;
        using (var createProdReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/catalog/products"))
        {
            createProdReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            createProdReq.Content = JsonContent.Create(new
            {
                categoryId = firstCatId,
                name = "Copo Mesa Stock E2E",
                basePrice = 25.00m,
                description = "Teste Salão Estoque",
                trackInventory = true,
                stockQuantity = 10
            });
            var prodRes = await _client.SendAsync(createProdReq);
            Assert.Equal(HttpStatusCode.Created, prodRes.StatusCode);
            trackedProdId = (await prodRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        var qrAddRes = await _client.PostAsJsonAsync($"/api/v1/public/qr/acai-demo/{tableQrToken}/items", new
        {
            kind = "catalog",
            productId = trackedProdId,
            quantity = 2,
            notes = "Mesa E2E"
        });
        Assert.Equal(HttpStatusCode.OK, qrAddRes.StatusCode);
        var qrAddJson = await qrAddRes.Content.ReadFromJsonAsync<JsonElement>();
        var tabObj = qrAddJson.GetProperty("tab");
        var tabId = tabObj.GetProperty("id").GetGuid();
        var tabCode = tabObj.GetProperty("tabCode").GetString()!;
        Assert.Equal(50.00m, tabObj.GetProperty("itemsSubtotal").GetDecimal());
        Assert.Equal(6.00m, tabObj.GetProperty("serviceChargeAmount").GetDecimal());
        Assert.Equal(56.00m, tabObj.GetProperty("totalAmount").GetDecimal());

        var billCallRes = await _client.PostAsJsonAsync($"/api/v1/public/qr/acai-demo/{tableQrToken}/waiter-call", new
        {
            callType = 2,
            notes = "Pedir a Conta · Pagamento: Dinheiro · Troco para R$ 100.00"
        });
        Assert.Equal(HttpStatusCode.Created, billCallRes.StatusCode);

        // 4. Deleting occupied table must fail cleanly with 409 Conflict
        using (var delOccReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/dining/tables/{tableId}"))
        {
            delOccReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            Assert.Equal(HttpStatusCode.Conflict, (await _client.SendAsync(delOccReq)).StatusCode);
        }

        // 5. Pay full tab in Dinheiro (R$ 100,00 delivered) -> stock drops 10 -> 8, appears in PDV History, Kanban order is Paid!
        using (var payTabReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/dining/tabs/{tabId}/pay"))
        {
            payTabReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            payTabReq.Content = JsonContent.Create(new
            {
                amount = 56.00m,
                paymentMethod = 1,
                tenderedAmount = 100.00m
            });
            var payTabRes = await _client.SendAsync(payTabReq);
            Assert.Equal(HttpStatusCode.OK, payTabRes.StatusCode);
            var paidTabJson = await payTabRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Closed", paidTabJson.GetProperty("status").GetString());
        }

        using (var checkStockReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog/products"))
        {
            checkStockReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var listJson = await (await _client.SendAsync(checkStockReq)).Content.ReadFromJsonAsync<JsonElement>();
            var prod = listJson.GetProperty("products").EnumerateArray().First(p => p.GetProperty("id").GetGuid() == trackedProdId);
            Assert.Equal(8, prod.GetProperty("stockQuantity").GetInt32());
        }

        using (var histReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/pdv/sales/history?periodPreset=today&page=1&pageSize=20"))
        {
            histReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var histJson = await (await _client.SendAsync(histReq)).Content.ReadFromJsonAsync<JsonElement>();
            var items = histJson.GetProperty("items").EnumerateArray().ToList();
            Assert.Contains(items, s =>
                s.GetProperty("customerName").GetString()!.Contains("M-E2E") &&
                s.GetProperty("netAmount").GetDecimal() == 56.00m);
        }

        using (var kanbanReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders/all"))
        {
            kanbanReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var kanbanArr = (await (await _client.SendAsync(kanbanReq)).Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
            Assert.Contains(kanbanArr, o =>
                o.GetProperty("deliveryAddressSummary").GetString() == "Mesa M-E2E" &&
                o.GetProperty("isPaymentConfirmed").GetBoolean() &&
                o.GetProperty("paymentMethod").GetString() == "Dinheiro");
        }

        // Disable tip back to false so default clean state holds
        using (var resetTipReq = new HttpRequestMessage(HttpMethod.Put, "/api/v1/dining/service-charge-config"))
        {
            resetTipReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            resetTipReq.Content = JsonContent.Create(new { enabled = false, percent = 10m });
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(resetTipReq)).StatusCode);
        }

        _ = tabCode;
    }

    [Fact]
    public async Task DeepSecurityAuditHardening_ShouldBlockCrossTenantIFoodWebhook_RbacEscalation_PublicChatSpy_AndHttpSsrf()
    {
        // 1. SSRF: HTTP (sem TLS) bloqueado em modo produção
        Assert.False(Pitako.Api.Security.PitakoUriSafetyValidator.TryValidateExternalHttpUri("http://webhook.example.com/hook", false, out _, out _));
        Assert.True(Pitako.Api.Security.PitakoUriSafetyValidator.TryValidateExternalHttpUri("https://8.8.8.8/hook", false, out _, out _));

        // 2. Hardening MercadoPago manifest timestamp replay window (>5 min rejeitado)
        using (var scope = _app!.Services.CreateScope())
        {
            var gw = scope.ServiceProvider.GetRequiredService<Pitako.Api.Services.SaasBillingGatewayService>();
            var snap = new Pitako.Modules.MasterPanel.Application.Abstractions.SaasGatewaySettingsSnapshot("MercadoPago", true, "mp-key", "mp-secret", false, null);
            var oldTs = DateTimeOffset.UtcNow.AddMinutes(-15).ToUnixTimeSeconds().ToString();
            var body = """{"id":"evt-old","data":{"id":"pay-123","status":"approved"}}""";
            var sig = Pitako.Api.Services.SaasBillingGatewayService.ComputeHmacHex($"id:pay-123;request-id:req-1;ts:{oldTs};", "mp-secret");
            var resOld = await gw.VerifyAndParseWebhookAsync("mercadopago", body, new Dictionary<string, string>
            {
                ["x-signature"] = $"ts={oldTs},v1={sig}",
                ["x-request-id"] = "req-1"
            }, snap);
            Assert.False(resOld.SignatureValid);
        }

        // 3. Login Admin loja A e Manager na mesma loja -> Manager NÃO pode criar Administrator nem alterar próprias permissões
        var loginAdminRes = await _client!.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        var adminToken = (await loginAdminRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var mgrEmail = $"gerente.sec.{Guid.NewGuid():N}@tropicalexpress.com.br";
        using (var mkMgr = new HttpRequestMessage(HttpMethod.Post, "/api/v1/store/users"))
        {
            mkMgr.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            mkMgr.Content = JsonContent.Create(new
            {
                fullName = "Gerente Limite",
                email = mgrEmail,
                password = "Manager@12345",
                role = 2 // Manager
            });
            Assert.Equal(HttpStatusCode.Created, (await _client.SendAsync(mkMgr)).StatusCode);
        }

        var mgrLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = mgrEmail,
            password = "Manager@12345"
        });
        var mgrJson = await mgrLogin.Content.ReadFromJsonAsync<JsonElement>();
        var mgrToken = mgrJson.GetProperty("accessToken").GetString()!;

        // Escalação 3a: Manager tentando criar usuário Administrator -> 403 Forbidden
        using (var escAdmin = new HttpRequestMessage(HttpMethod.Post, "/api/v1/store/users"))
        {
            escAdmin.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mgrToken);
            escAdmin.Content = JsonContent.Create(new
            {
                fullName = "Invasor Admin",
                email = $"inv.{Guid.NewGuid():N}@tropicalexpress.com.br",
                password = "Invasor@12345",
                role = 1 // Administrator
            });
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(escAdmin)).StatusCode);
        }

        // Escalação 3b: usuário com Security apenas View NÃO pode limpar logs nem criar perfil especial
        var viewerEmail = $"viewer.sec.{Guid.NewGuid():N}@tropicalexpress.com.br";
        Guid acaiIdForViewer;
        using (var lookupScope = _app.Services.CreateScope())
        {
            lookupScope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetMasterScope();
            var acai = (await lookupScope.ServiceProvider.GetRequiredService<ITenantRepository>().FindBySlugAsync("acai-demo"))!;
            acaiIdForViewer = acai.Id;
        }
        using (var scope = _app.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<ITenantContextSetter>().SetTenant(acaiIdForViewer, Pitako.MultiTenancy.TenantResolutionSource.AuthenticatedSession);
            var adminUser = (await sp.GetRequiredService<IUserRepository>().FindByEmailAsync(UserScope.Establishment, acaiIdForViewer, "ADMIN@TROPICALEXPRESS.COM.BR"))!;
            var userAuth = sp.GetRequiredService<UserAuthorizationService>();
            var createdViewer = await userAuth.CreateEstablishmentUserAsync(
                adminUser,
                acaiIdForViewer,
                "Auditor Somente Leitura",
                viewerEmail,
                "Viewer@12345",
                EstablishmentRole.Financial,
                customGrants: [new ModulePermissionGrant(SystemModules.Security, PermissionAction.View)]);
            Assert.True(createdViewer.IsSuccess);
        }

        var viewerLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = viewerEmail,
            password = "Viewer@12345"
        });
        var viewerToken = (await viewerLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        using (var clearLogsReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/security/audit-logs/clear"))
        {
            clearLogsReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(clearLogsReq)).StatusCode);
        }

        // 4. Privacidade Chat Público: GET /chat?phone=... sem sessionToken NÃO vaza histórico!
        const string victimPhone = "16998887755";
        var postChat = await _client.PostAsJsonAsync("/api/v1/public/store/acai-demo/chat", new
        {
            customerName = "Cliente Privado",
            customerPhone = victimPhone,
            message = "Meu endereço secreto é Rua X 999"
        });
        Assert.Equal(HttpStatusCode.OK, postChat.StatusCode);
        var postChatJson = await postChat.Content.ReadFromJsonAsync<JsonElement>();
        var validChatToken = postChatJson.GetProperty("sessionToken").GetString()!;

        var spyGet = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/public/store/acai-demo/chat?phone={victimPhone}");
        Assert.Equal(0, spyGet.GetProperty("messages").GetArrayLength());

        var legitimateGet = await _client.GetFromJsonAsync<JsonElement>($"/api/v1/public/store/acai-demo/chat?sessionToken={Uri.EscapeDataString(validChatToken)}");
        Assert.True(legitimateGet.GetProperty("messages").GetArrayLength() >= 1);

        // 5. Bypass cross-tenant webhook iFood bloqueado (conta de uma loja NÃO assina merchant de outra loja)
        var masterLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-saas", new { email = "master@pitako.com.br", password = "Master@12345" });
        var masterToken = (await masterLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        using var plansReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/plans");
        plansReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        var unlimPlanId = (await (await _client.SendAsync(plansReq)).Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray().First(p => p.GetProperty("unlimitedEstablishments").GetBoolean()).GetProperty("id").GetGuid();

        using var mkCust = new HttpRequestMessage(HttpMethod.Post, "/api/v1/master/customers-subscriptions");
        mkCust.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        mkCust.Content = JsonContent.Create(new
        {
            customerName = "Loja Atacante Holding",
            documentNumber = "77888999000181",
            billingEmail = $"att.hold.{Guid.NewGuid():N}@b.local",
            phone = "16991110000",
            planId = unlimPlanId,
            startWithTrial = false
        });
        var custBId = (await (await _client.SendAsync(mkCust)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customerId").GetGuid();

        var slugB = $"atacante-sec-{Guid.NewGuid().ToString("N")[..6]}";
        using var mkStoreB = new HttpRequestMessage(HttpMethod.Post, "/api/v1/store/establishments");
        mkStoreB.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        mkStoreB.Content = JsonContent.Create(new
        {
            customerAccountId = custBId,
            legalName = "Atacante Sec LTDA",
            tradeName = "Atacante Sec",
            slug = slugB,
            cnpj = "77.888.999/0001-81",
            segmentCode = "acaiteria"
        });
        var storeBRes = await _client.SendAsync(mkStoreB);
        Assert.Equal(HttpStatusCode.Created, storeBRes.StatusCode);
        var storeBId = (await storeBRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tenant").GetProperty("id").GetGuid();

        var attackerEmail = $"attacker.{Guid.NewGuid():N}@b.local";
        using var mkAdmB = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/master/establishments/{storeBId}/admin-user");
        mkAdmB.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
        mkAdmB.Content = JsonContent.Create(new
        {
            fullName = "Attacker B",
            email = attackerEmail,
            password = "Attacker@12345",
            role = 1
        });
        Assert.Equal(HttpStatusCode.Created, (await _client.SendAsync(mkAdmB)).StatusCode);

        const string merchantA = "99991111-2222-3333-4444-555566667777";
        const string secretA = "segredo-privado-loja-a-2026";
        const string secretAttacker = "segredo-atacante-loja-b-2026";

        using var connectA = new HttpRequestMessage(HttpMethod.Post, "/api/v1/marketplaces/accounts");
        connectA.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        connectA.Content = JsonContent.Create(new
        {
            provider = 1,
            accountLabel = "iFood Sec A",
            clientOrMerchantIdentifier = Guid.NewGuid().ToString("D"),
            rawSecretPayload = secretA
        });
        var accARes = await _client.SendAsync(connectA);
        Assert.Equal(HttpStatusCode.Created, accARes.StatusCode);
        var accAId = (await accARes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var bindA = new HttpRequestMessage(HttpMethod.Post, "/api/v1/marketplaces/bindings");
        bindA.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        bindA.Content = JsonContent.Create(new
        {
            partnerAccountId = accAId,
            externalMerchantId = merchantA,
            externalStoreName = "Acai Demo Sec",
            autoAcceptOrders = false
        });
        Assert.Equal(HttpStatusCode.Created, (await _client.SendAsync(bindA)).StatusCode);

        var attLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new { storeSlug = slugB, email = attackerEmail, password = "Attacker@12345" });
        var attToken = (await attLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        using var connectB = new HttpRequestMessage(HttpMethod.Post, "/api/v1/marketplaces/accounts");
        connectB.Headers.Authorization = new AuthenticationHeaderValue("Bearer", attToken);
        connectB.Content = JsonContent.Create(new
        {
            provider = 1,
            accountLabel = "iFood Sec Attacker",
            clientOrMerchantIdentifier = Guid.NewGuid().ToString("D"),
            rawSecretPayload = secretAttacker
        });
        Assert.Equal(HttpStatusCode.Created, (await _client.SendAsync(connectB)).StatusCode);

        var forgedBody = $$"""{"orderId":"IF-FORGED-99","displayId":"99","merchantId":"{{merchantA}}","customerName":"Forjado","totalAmount":99,"orderType":"DELIVERY","items":[{"externalCode":"SKU","name":"Item","quantity":1,"unitPrice":99}]}""";
        var forgedSig = Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(secretAttacker),
            System.Text.Encoding.UTF8.GetBytes(forgedBody))).ToLowerInvariant();
        using var forgedWh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/public/webhooks/marketplaces/ifood");
        forgedWh.Headers.Add("X-IFood-Signature", forgedSig);
        forgedWh.Content = new StringContent(forgedBody, System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(forgedWh)).StatusCode);
    }

    [Fact]
    public async Task SecurityAlertRules_AdminAuditLogs_And_ProductBarcodeFlow_ShouldWorkAndEnforceBoundaries()
    {
        var masterLogin = await _client!.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        masterLogin.EnsureSuccessStatusCode();
        var masterToken = (await masterLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var storeLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        storeLogin.EnsureSuccessStatusCode();
        var storeToken = (await storeLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 1. Store Admin NÃO acessa alertas globais do Master (403)
        using (var forbiddenMaster = new HttpRequestMessage(HttpMethod.Get, "/api/v1/master/security/alert-rules"))
        {
            forbiddenMaster.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(forbiddenMaster)).StatusCode);
        }

        // 2. Store Admin salva regras de alerta (E-mail + Telegram) e token nunca volta em texto puro
        const string fakeTgToken = "123456789:AAH_SecretTelegramBotTokenForTest123456";
        using (var putStore = new HttpRequestMessage(HttpMethod.Put, "/api/v1/security/alert-rules"))
        {
            putStore.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            putStore.Content = JsonContent.Create(new
            {
                enabled = true,
                emailEnabled = true,
                alertEmailsCsv = "dono@loja.com.br",
                telegramEnabled = true,
                telegramBotToken = fakeTgToken,
                telegramChatId = "987654321",
                notifyFirewallEvents = true,
                notifyAdminChanges = true,
                notifyLogins = false,
                cooldownMinutes = 5
            });
            var putRes = await _client.SendAsync(putStore);
            Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
            var json = await putRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(json.GetProperty("enabled").GetBoolean());
            Assert.True(json.GetProperty("hasTelegramBotToken").GetBoolean());
            var masked = json.GetProperty("telegramBotTokenMasked").GetString()!;
            Assert.DoesNotContain("SecretTelegramBotTokenForTest", masked);
        }

        // 3. Disparo de teste da loja funciona em Testing sem vazar erros
        using (var testStore = new HttpRequestMessage(HttpMethod.Post, "/api/v1/security/alert-rules/test"))
        {
            testStore.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            var testRes = await _client.SendAsync(testStore);
            Assert.Equal(HttpStatusCode.OK, testRes.StatusCode);
            var tJson = await testRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(tJson.GetProperty("emailAttempted").GetBoolean());
            Assert.True(tJson.GetProperty("emailSent").GetBoolean());
            Assert.True(tJson.GetProperty("telegramAttempted").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(tJson.GetProperty("telegramDetail").GetString()));
        }

        // 4. Master salva e testa regras globais
        using (var putMaster = new HttpRequestMessage(HttpMethod.Put, "/api/v1/master/security/alert-rules"))
        {
            putMaster.Headers.Authorization = new AuthenticationHeaderValue("Bearer", masterToken);
            putMaster.Content = JsonContent.Create(new
            {
                enabled = true,
                emailEnabled = true,
                alertEmailsCsv = "master@pitako.com.br",
                telegramEnabled = false,
                telegramChatId = "",
                notifyFirewallEvents = true,
                notifyAdminChanges = true,
                includeTenantFirewallInMaster = true,
                includeTenantAdminInMaster = true,
                cooldownMinutes = 3
            });
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(putMaster)).StatusCode);
        }

        // 5. Alteração operacional da loja (habilitando leitor de código de barras) grava auditoria AdminConfigurationChanged
        using (var opsPut = new HttpRequestMessage(HttpMethod.Put, "/api/v1/store/operational-settings"))
        {
            opsPut.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            opsPut.Content = JsonContent.Create(new
            {
                feePerKm = 1.50m,
                minFreightFee = 5.00m,
                freeFreightUpToKm = 2.0m,
                storeWhatsAppPhone = "16991098863",
                chatAgentName = "Gustavo",
                storeAddress = "Rua Teste, 100",
                topBannerText = "Bem-vindo",
                autoOpenCloseBySchedule = true,
                autoReplyWhenClosedEnabled = true,
                autoReplyWhenClosedMessage = "Fechado",
                pixKey = "12345678000199",
                enableBarcodeScanner = true
            });
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(opsPut)).StatusCode);
        }

        using (var auditGet = new HttpRequestMessage(HttpMethod.Get, "/api/v1/security/audit-logs?severity=Todos"))
        {
            auditGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            var auditRes = await _client.SendAsync(auditGet);
            Assert.Equal(HttpStatusCode.OK, auditRes.StatusCode);
            var rawAudit = await auditRes.Content.ReadAsStringAsync();
            Assert.Contains("Store.OperationalSettingsUpdated", rawAudit);
            Assert.Contains("Leitor Código de Barras PDV=ON", rawAudit);
        }

        // 6. Cadastro de produto com barcode explícito aparece em /api/v1/pdv/catalog
        Guid catId;
        using (var manageGet = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog/products"))
        {
            manageGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            var manageRes = await _client.SendAsync(manageGet);
            Assert.Equal(HttpStatusCode.OK, manageRes.StatusCode);
            var manageJson = await manageRes.Content.ReadFromJsonAsync<JsonElement>();
            catId = manageJson.GetProperty("categories")[0].GetProperty("id").GetGuid();
        }

        using (var prodCreate = new HttpRequestMessage(HttpMethod.Post, "/api/v1/catalog/products"))
        {
            prodCreate.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            prodCreate.Content = JsonContent.Create(new
            {
                categoryId = catId,
                name = "Refrigerante Lata Barcode",
                basePrice = 6.50m,
                sku = "REFRI-350",
                barcode = "7894900011517"
            });
            Assert.Equal(HttpStatusCode.Created, (await _client.SendAsync(prodCreate)).StatusCode);
        }

        using (var pdvCatGet = new HttpRequestMessage(HttpMethod.Get, "/api/v1/pdv/catalog"))
        {
            pdvCatGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", storeToken);
            var pdvCatJson = await (await _client.SendAsync(pdvCatGet)).Content.ReadFromJsonAsync<JsonElement>();
            var matched = pdvCatJson.GetProperty("products").EnumerateArray()
                .FirstOrDefault(p => p.GetProperty("name").GetString() == "Refrigerante Lata Barcode");
            Assert.Equal(JsonValueKind.Object, matched.ValueKind);
            Assert.Equal("7894900011517", matched.GetProperty("barcode").GetString());
        }
    }

    [Fact]
    public async Task PrivilegeEscalation_ChatShortPhone_And_PdvApproverId_ShouldBeEnforced()
    {
        var storeLogin = await _client!.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = "admin@tropicalexpress.com.br",
            password = "Store@12345"
        });
        storeLogin.EnsureSuccessStatusCode();
        var adminToken = (await storeLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // 1. Descobre Id do Administrator e cria um usuário Manager
        Guid adminUserId;
        using (var usersGet = new HttpRequestMessage(HttpMethod.Get, "/api/v1/store/users"))
        {
            usersGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            var usersArr = await (await _client.SendAsync(usersGet)).Content.ReadFromJsonAsync<JsonElement>();
            adminUserId = usersArr.EnumerateArray()
                .First(u => string.Equals(u.GetProperty("email").GetString(), "admin@tropicalexpress.com.br", StringComparison.OrdinalIgnoreCase))
                .GetProperty("id").GetGuid();
        }

        const string managerEmail = "gerente.esc@tropicalexpress.com.br";
        using (var createMgr = new HttpRequestMessage(HttpMethod.Post, "/api/v1/store/users"))
        {
            createMgr.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            createMgr.Content = JsonContent.Create(new
            {
                fullName = "Gerente Segurança",
                email = managerEmail,
                password = "Manager@12345",
                role = (int)EstablishmentRole.Manager,
                allowedModules = new[] { "security", "pdv", "orders" }
            });
            var mgrRes = await _client.SendAsync(createMgr);
            Assert.True(mgrRes.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK or HttpStatusCode.Conflict);
        }

        var mgrLogin = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = "acai-demo",
            email = managerEmail,
            password = "Manager@12345"
        });
        mgrLogin.EnsureSuccessStatusCode();
        var mgrToken = (await mgrLogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // Manager NÃO pode resetar senha ou desativar Administrator (403)
        using (var resetReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/store/users/{adminUserId}/reset-password"))
        {
            resetReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mgrToken);
            resetReq.Content = JsonContent.Create(new { newPassword = "Hacked@12345" });
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(resetReq)).StatusCode);
        }

        using (var activeReq = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/store/users/{adminUserId}/status"))
        {
            activeReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mgrToken);
            activeReq.Content = JsonContent.Create(new { isActive = false });
            var activeRes = await _client.SendAsync(activeReq);
            Assert.True(activeRes.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
        }

        // 2. Chat da vitrine com telefone vazio ou curto não gera HTTP 500
        foreach (var phone in new[] { "", "12" })
        {
            var chatRes = await _client.PostAsJsonAsync("/api/v1/public/store/acai-demo/chat", new
            {
                customerName = "Cliente Chat",
                customerPhone = phone,
                message = "oi, cardápio"
            });
            Assert.Equal(HttpStatusCode.OK, chatRes.StatusCode);
        }

        // 3. PDV rejeita DiscountApproverUserId forjado/inexistente com 403
        using (var pdvReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/pdv/sales"))
        {
            pdvReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            pdvReq.Content = JsonContent.Create(new
            {
                cashRegisterSessionId = Guid.NewGuid(),
                grossAmount = 50m,
                payments = new[] { new { method = 1, amount = 50m } },
                discountAmount = 0m,
                discountApproverUserId = Guid.NewGuid()
            });
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(pdvReq)).StatusCode);
        }
    }
}
