using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pitako.Api;
using Pitako.Api.Bootstrap;
using Pitako.Api.Composition;
using Pitako.Api.Endpoints;
using Pitako.Api.Services;
using Pitako.Modules.Catalog.Application.Abstractions;
using Pitako.Modules.DeliveryLogistics.Domain;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.Orders.Application.Abstractions;
using Pitako.Modules.Orders.Domain;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Domain;
using Pitako.MultiTenancy;
using Xunit;

namespace Pitako.IntegrationTests;

public sealed class WhatsAppSalesAgentIntegrationTests : IAsyncLifetime
{
    private readonly string _tempDbPath = Path.Combine(Path.GetTempPath(), $"pitako-wa-agent-test-{Guid.NewGuid():N}.db");
    private WebApplication? _app;
    private HttpClient? _client;
    private RecordingHttpMessageHandler _externalMockHandler = new();

    public async Task InitializeAsync()
    {
        _app = PitakoApiHostBuilder.BuildWebApplication(
            [
                "--environment", "Development",
                "--Inventory:EnableOrderStockDeduction=true",
                $"--ConnectionStrings:PitakoSqlite=Data Source={_tempDbPath};Pooling=False"
            ],
            sharedSqliteConnection: null,
            listenUrl: "http://127.0.0.1:0");

        await _app.Services.EnsureDatabaseInitializedAsync(useSqlite: true);
        await PitakoDevDemoSeeder.SeedIfNeededAsync(_app.Services);
        await _app.StartAsync();

        _client = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
        var mockClient = new HttpClient(_externalMockHandler);
        PitakoWhatsAppMediaAndSecurityHelper.SetHttpClientsForTesting(mockClient, mockClient);
    }

    public async Task DisposeAsync()
    {
        PitakoWhatsAppMediaAndSecurityHelper.SetHttpClientsForTesting(null, null);
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
        try { if (File.Exists(_tempDbPath)) File.Delete(_tempDbPath); } catch { }
        try { if (File.Exists(_tempDbPath + "-wal")) File.Delete(_tempDbPath + "-wal"); } catch { }
        try { if (File.Exists(_tempDbPath + "-shm")) File.Delete(_tempDbPath + "-shm"); } catch { }
    }

    private static HttpRequestMessage AuthReq(HttpMethod method, string url, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            req.Content = JsonContent.Create(body);
        return req;
    }

    private async Task<string> LoginMasterAsync()
    {
        var resp = await _client!.PostAsJsonAsync("/api/v1/auth/login-saas", new
        {
            email = "master@pitako.com.br",
            password = "Master@12345"
        });
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
    }

    private async Task<(Guid TenantId, string AdminToken, string WebhookSecret)> ProvisionIsolatedStoreAsync(
        string masterToken,
        Guid customerId,
        string legalName,
        string tradeName,
        string slug,
        string cnpj,
        string segmentCode,
        string adminEmail,
        string pixKey,
        string bridgeInstance)
    {
        var estRes = await _client!.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/store/establishments", masterToken, new
        {
            customerAccountId = customerId,
            legalName,
            tradeName,
            slug,
            cnpj,
            segmentCode
        }));
        Assert.Equal(HttpStatusCode.Created, estRes.StatusCode);
        var estJson = await estRes.Content.ReadFromJsonAsync<JsonElement>();
        var tenantId = estJson.GetProperty("tenant").GetProperty("id").GetGuid();

        var admRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/master/establishments/{tenantId}/admin-user", masterToken, new
        {
            fullName = $"Admin {tradeName}",
            email = adminEmail,
            password = "Store@123456",
            role = 1
        }));
        Assert.Equal(HttpStatusCode.Created, admRes.StatusCode);

        var loginRes = await _client.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = slug,
            email = adminEmail,
            password = "Store@123456"
        });
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        var token = (await loginRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        // Configurar Bridge WhatsApp da loja
        var bridgeRes = await _client.SendAsync(AuthReq(HttpMethod.Put, "/api/v1/whatsapp/bridge-settings", token, new
        {
            bridgeUrl = "https://mock-evolution.local",
            instanceName = bridgeInstance,
            apiKey = $"bridge-key-{slug}"
        }));
        Assert.Equal(HttpStatusCode.OK, bridgeRes.StatusCode);

        // Configurar chave PIX própria + status aberto via operational-settings
        var opsRes = await _client.SendAsync(AuthReq(HttpMethod.Put, "/api/v1/store/operational-settings", token, new
        {
            feePerKm = 1.50m,
            minFreightFee = 6.50m,
            freeFreightUpToKm = 0m,
            storeWhatsAppPhone = "16991098863",
            chatAgentName = $"Vendedor {tradeName}",
            storeAddress = "Rua Teste, 100 - Franca/SP",
            topBannerText = $"Bem-vindo à {tradeName}",
            autoOpenCloseBySchedule = false,
            schedule = (object?)null,
            autoReplyWhenClosedEnabled = false,
            autoReplyWhenClosedMessage = (string?)null,
            pixKey,
            mercadoPagoAccessToken = (string?)null,
            whatsappGatewayUrl = (string?)null,
            whatsappGatewayToken = (string?)null
        }));
        Assert.Equal(HttpStatusCode.OK, opsRes.StatusCode);

        // Criar ou atualizar DeliveryPolicy por bairro via serviço (reutilizando módulo existente sem duplicar)
        using (var scope = _app!.Services.CreateScope())
        {
            var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
            setter.SetTenant(tenantId, TenantResolutionSource.PublicStoreSlug);
            var delSvc = scope.ServiceProvider.GetRequiredService<Modules.DeliveryLogistics.Application.Services.DeliveryPolicyAndFreightService>();
            var polRepo = scope.ServiceProvider.GetRequiredService<Modules.DeliveryLogistics.Application.Abstractions.IDeliveryPolicyRepository>();
            var actor = User.CreateEstablishmentUser(tenantId, "Admin", adminEmail, "Store@123456", EstablishmentRole.Manager).Value;

            var existingPol = await polRepo.FindEffectivePolicyAsync(null);
            Guid policyId;
            if (existingPol is null)
            {
                var polRes = await delSvc.CreatePolicyAsync(
                    actor, -20.5386, -47.4008, 12m, FreightCalculationMode.ByNeighborhoodOrZone, 7.00m, 0m, 0m, 35, 0m, 100m, null, true, true);
                Assert.True(polRes.IsSuccess);
                policyId = polRes.Value.Id;
            }
            else
            {
                var updRes = await delSvc.UpdatePolicyAsync(
                    actor, existingPol.Id, -20.5386, -47.4008, 12m, FreightCalculationMode.ByNeighborhoodOrZone, 7.00m, 0m, 0m, 35, 0m, 100m, true, true);
                Assert.True(updRes.IsSuccess);
                policyId = existingPol.Id;
            }
            Assert.True((await delSvc.AddZoneRuleAsync(actor, policyId, "Centro", null, 6.50m, 25, false)).IsSuccess);
            Assert.True((await delSvc.AddZoneRuleAsync(actor, policyId, "Vila Nova", null, 9.00m, 40, false)).IsSuccess);
        }

        var cfg = _app.Services.GetRequiredService<IConfiguration>();
        var secret = PitakoWhatsAppMediaAndSecurityHelper.ComputeEvolutionWebhookSecret(cfg, tenantId, slug);
        return (tenantId, token, secret);
    }

    private async Task<HttpResponseMessage> PostSignedWebhookAsync(
        string slug,
        string secret,
        string phone,
        string msgId,
        string? text = null,
        string? audioBase64 = null,
        string pushName = "Cliente Teste")
    {
        object messagePayload = audioBase64 is not null
            ? new { audioMessage = new { mimetype = "audio/ogg; codecs=opus", seconds = 4 } }
            : new { conversation = text ?? string.Empty };

        var body = new
        {
            @event = "messages.upsert",
            data = new
            {
                key = new
                {
                    id = msgId,
                    fromMe = false,
                    remoteJid = $"{phone}@s.whatsapp.net"
                },
                pushName,
                message = messagePayload
            }
        };

        using var whReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/public/whatsapp/evolution-webhook/{slug}");
        whReq.Headers.TryAddWithoutValidation("X-Webhook-Secret", secret);
        whReq.Content = JsonContent.Create(body);
        return await _client!.SendAsync(whReq);
    }

    [Fact]
    public async Task Etapa15_All22Scenarios_AndMultiTenantIsolation_ShouldWorkEndToEnd()
    {
        var masterToken = await LoginMasterAsync();
        var plansRes = await _client!.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/master/plans", masterToken));
        var planId = (await plansRes.Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray().First(p => p.GetProperty("unlimitedEstablishments").GetBoolean()).GetProperty("id").GetGuid();

        var custRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/master/customers-subscriptions", masterToken, new
        {
            customerName = "Grupo Vendas WA",
            documentNumber = "44555666000181",
            billingEmail = "grupo@vendaswa.com.br",
            phone = "16991001122",
            planId,
            startWithTrial = false
        }));
        Assert.Equal(HttpStatusCode.Created, custRes.StatusCode);
        var customerId = (await custRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customerId").GetGuid();

        // Provisionar LOJA A (Açaiteria) e LOJA B (Adega) com catálogos, imagens e chaves PIX distintos
        var (storeAId, tokenA, secretA) = await ProvisionIsolatedStoreAsync(
            masterToken, customerId, "Açaí Tropical WA LTDA", "Açaí Tropical WA", "acai-wa-iso", "55.666.777/0001-81",
            "acaiteria", "admin@acaiwa.local", "pix-acai@tropical.com.br", "inst-acai");

        var (storeBId, tokenB, secretB) = await ProvisionIsolatedStoreAsync(
            masterToken, customerId, "Adega Elite WA LTDA", "Adega Elite WA", "adega-wa-iso", "66.777.888/0001-81",
            "adega", "admin@adegawa.local", "pix-adega@elite.com.br", "inst-adega");

        // Cadastrar categorias, produtos e foto real PNG em base64 (Store A) + produtos exclusivos (Store B)
        var tinyPngDataUrl = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=";
        var upRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/catalog/upload-image", tokenA, new
        {
            base64DataUrl = tinyPngDataUrl,
            fileName = "copo-supremo.png"
        }));
        Assert.Equal(HttpStatusCode.OK, upRes.StatusCode);
        var uploadedImgUrl = (await upRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!;

        // Catálogo Loja A
        var catA1Res = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/catalog/categories", tokenA, new { name = "Açaís Especiais", description = "Copos montados" }));
        Assert.Equal(HttpStatusCode.Created, catA1Res.StatusCode);
        var catA1Id = (await catA1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var catA2Res = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/catalog/categories", tokenA, new { name = "Bebidas Geladas", description = "Água e sucos" }));
        Assert.Equal(HttpStatusCode.Created, catA2Res.StatusCode);
        var catA2Id = (await catA2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var prodSupremoRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/catalog/products", tokenA, new
        {
            categoryId = catA1Id,
            name = "Açaí Supremo Morango",
            description = "Açaí cremoso com morango fresco e leite ninho",
            basePrice = 24.00m,
            trackInventory = true,
            stockQuantity = 15
        }));
        Assert.Equal(HttpStatusCode.Created, prodSupremoRes.StatusCode);
        var prodSupremoId = (await prodSupremoRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using (var scope = _app!.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(storeAId, TenantResolutionSource.PublicStoreSlug);
            var catSvc = scope.ServiceProvider.GetRequiredService<Modules.Catalog.Application.Services.CatalogManagementService>();
            var actor = User.CreateEstablishmentUser(storeAId, "Admin", "admin@acaiwa.local", "Store@123456", EstablishmentRole.Manager).Value;
            Assert.True((await catSvc.AddProductImageAsync(actor, prodSupremoId, uploadedImgUrl, 0, true)).IsSuccess);
            Assert.True((await catSvc.AddProductVariationAsync(actor, prodSupremoId, "300ml", 19.00m, null, 0)).IsSuccess);
            Assert.True((await catSvc.AddProductVariationAsync(actor, prodSupremoId, "500ml", 24.00m, null, 1)).IsSuccess);
        }

        var prodAguaRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/catalog/products", tokenA, new
        {
            categoryId = catA2Id,
            name = "Água Mineral Natural",
            description = "Garrafa 500ml gelada",
            basePrice = 5.00m,
            trackInventory = true,
            stockQuantity = 50
        }));
        Assert.Equal(HttpStatusCode.Created, prodAguaRes.StatusCode);

        // Catálogo Loja B (Adega)
        var catBRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/catalog/categories", tokenB, new { name = "Combos Destilados", description = "Whisky e energético" }));
        Assert.Equal(HttpStatusCode.Created, catBRes.StatusCode);
        var catBId = (await catBRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var prodWhiskyRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/catalog/products", tokenB, new
        {
            categoryId = catBId,
            name = "Combo Whisky Red + Gelo",
            description = "Garrafa 1L com 4 energéticos e gelo de coco",
            basePrice = 159.90m,
            trackInventory = true,
            stockQuantity = 10
        }));
        Assert.Equal(HttpStatusCode.Created, prodWhiskyRes.StatusCode);

        // Cenario 20: Chamada NÃO autenticada ao webhook deve retornar 401 Unauthorized
        var unauthRes = await _client.PostAsJsonAsync("/api/v1/public/whatsapp/evolution-webhook/acai-wa-iso", new
        {
            @event = "messages.upsert",
            data = new { key = new { id = "unauth-1", fromMe = false, remoteJid = "5516999990000@s.whatsapp.net" }, message = new { conversation = "Oi" } }
        });
        Assert.Equal(HttpStatusCode.Unauthorized, unauthRes.StatusCode);

        const string phoneA = "5516998887766";
        const string phoneB = "5516997776655";

        // Cenário 1: Saudação natural
        var r1 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-01", "Oi");
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        Assert.Contains("Açaí Tropical WA", _externalMockHandler.LastTextSentTo("inst-acai")!);

        // Cenário 2: Solicitação de cardápio
        var r2 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-02", "Quero ver o cardápio");
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        Assert.Contains("Açaís Especiais", _externalMockHandler.LastTextSentTo("inst-acai")!);

        // Cenário 3: Escolha de categoria
        var r3 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-03", "Açaís Especiais");
        Assert.Equal(HttpStatusCode.OK, r3.StatusCode);
        Assert.Contains("Açaí Supremo Morango", _externalMockHandler.LastTextSentTo("inst-acai")!);

        // Cenário 4: Pergunta sobre produto específico e preço
        var r4 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-04", "Quanto custa o Açaí Supremo Morango?");
        Assert.Equal(HttpStatusCode.OK, r4.StatusCode);
        var txt4 = _externalMockHandler.LastTextSentTo("inst-acai")!;
        Assert.Contains("Açaí Supremo Morango", txt4);
        Assert.Contains("19", txt4);

        // Cenário 5: Solicitação de foto real cadastrada (sendMedia deve ser chamado com base64 PNG real!)
        var r5 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-05", "Manda uma foto do Açaí Supremo Morango");
        Assert.Equal(HttpStatusCode.OK, r5.StatusCode);
        Assert.Contains(_externalMockHandler.SentMediaRecords, m => m.Instance == "inst-acai" && m.MimeType == "image/png" && m.MediaPayload.StartsWith("iVBOR", StringComparison.Ordinal));
        Assert.DoesNotContain(_externalMockHandler.SentMediaRecords, m => m.MimeType.Contains("svg", StringComparison.OrdinalIgnoreCase));

        // Produto sem foto não gera imagem falsa
        var mediaCountBefore = _externalMockHandler.SentMediaRecords.Count;
        var r5b = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-05b", "Manda foto da Água Mineral Natural");
        Assert.Equal(HttpStatusCode.OK, r5b.StatusCode);
        Assert.Equal(mediaCountBefore, _externalMockHandler.SentMediaRecords.Count);
        Assert.Contains("não tem foto", _externalMockHandler.LastTextSentTo("inst-acai")!, StringComparison.OrdinalIgnoreCase);

        // Cenário 6: Link da loja virtual
        var r6 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-06", "Me manda o link do site");
        Assert.Equal(HttpStatusCode.OK, r6.StatusCode);
        Assert.Contains("/loja/acai-wa-iso", _externalMockHandler.LastTextSentTo("inst-acai")!);

        // Cenário 7: Recomendação por orçamento / mais barato
        var r7 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-07", "Tenho até R$ 10,00 o que indica?");
        Assert.Equal(HttpStatusCode.OK, r7.StatusCode);
        Assert.Contains("Água Mineral Natural", _externalMockHandler.LastTextSentTo("inst-acai")!);

        // Cenário 8: Adição ao carrinho com confirmação de variação quando possui múltiplas variações
        var r8a = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-08a", "Quero Açaí Supremo Morango");
        Assert.Equal(HttpStatusCode.OK, r8a.StatusCode);
        Assert.Contains("300ml", _externalMockHandler.LastTextSentTo("inst-acai")!);

        var r8b = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-08b", "Quero 1 Açaí Supremo Morango 500ml");
        Assert.Equal(HttpStatusCode.OK, r8b.StatusCode);
        Assert.Contains("carrinho", _externalMockHandler.LastTextSentTo("inst-acai")!, StringComparison.OrdinalIgnoreCase);

        var r8c = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-08c", "Quero 1 Água Mineral Natural");
        Assert.Equal(HttpStatusCode.OK, r8c.StatusCode);

        // Cenário 9: Alteração de quantidade + remoção de item
        var r9a = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-09a", "Aumenta Água Mineral Natural para 3");
        Assert.Equal(HttpStatusCode.OK, r9a.StatusCode);
        Assert.Contains("3", _externalMockHandler.LastTextSentTo("inst-acai")!);

        var r9b = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-09b", "Remove Água Mineral Natural");
        Assert.Equal(HttpStatusCode.OK, r9b.StatusCode);
        Assert.Contains("removi", _externalMockHandler.LastTextSentTo("inst-acai")!, StringComparison.OrdinalIgnoreCase);

        // Cenário 10: Cálculo de frete por bairro real (Centro = R$ 6,50)
        var r10 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-10", "Qual o frete para bairro Centro?");
        Assert.Equal(HttpStatusCode.OK, r10.StatusCode);
        Assert.Contains("6,50", _externalMockHandler.LastTextSentTo("inst-acai")!);

        // Cenário 11: Formas de pagamento e PIX (chave real configurada da Loja A!)
        var r11 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-11", "Quais formas de pagamento e qual o PIX?");
        Assert.Equal(HttpStatusCode.OK, r11.StatusCode);
        Assert.Contains("pix-acai@tropical.com.br", _externalMockHandler.LastTextSentTo("inst-acai")!);

        // Cenário 12: Resumo antes da confirmação final
        var r12 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-12", "Quero fechar pedido entrega Rua das Flores 120 Centro pagando no PIX");
        Assert.Equal(HttpStatusCode.OK, r12.StatusCode);
        var txt12 = _externalMockHandler.LastTextSentTo("inst-acai")!;
        Assert.Contains("CONFIRMO", txt12);
        Assert.Contains("30,50", txt12); // 24,00 açaí 500ml + 6,50 frete Centro

        // Cenário 13: Confirmação e criação real do pedido
        var r13 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-13", "CONFIRMO");
        Assert.Equal(HttpStatusCode.OK, r13.StatusCode);
        var txt13 = _externalMockHandler.LastTextSentTo("inst-acai")!;
        Assert.Contains("Pedido confirmado", txt13, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#00", txt13);

        // Cenário 14: Mensagem duplicada (mesmo data.key.id) NÃO duplica pedido nem envia segunda resposta
        var sentCountBeforeDup = _externalMockHandler.SentTexts.Count;
        var r14 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-13", "CONFIRMO");
        Assert.Equal(HttpStatusCode.OK, r14.StatusCode);
        var dupJson = await r14.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(dupJson.GetProperty("ignored").GetBoolean());
        Assert.Equal("duplicate", dupJson.GetProperty("reason").GetString());
        Assert.Equal(sentCountBeforeDup, _externalMockHandler.SentTexts.Count);

        // Verificar no banco que só existe 1 pedido da Loja A criado via WhatsApp
        using (var scope = _app!.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(storeAId, TenantResolutionSource.PublicStoreSlug);
            var ordersA = await scope.ServiceProvider.GetRequiredService<IOrderRepository>().ListRecentAllAsync(20);
            Assert.Single(ordersA, o => o.CustomerPhone == phoneA && o.Channel == OrderChannel.WhatsApp);
        }

        // Cenário 15: Consulta de status do pedido
        var r15 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-15", "Qual o status do meu pedido?");
        Assert.Equal(HttpStatusCode.OK, r15.StatusCode);
        Assert.Contains("Recebido", _externalMockHandler.LastTextSentTo("inst-acai")!);

        // Cenário 17 + 21: Envio de Áudio + Transcrição com falha controlada vs sucesso OpenAI Whisper + Fallback Local se IA falhar
        var aiKeySave = await _client.SendAsync(AuthReq(HttpMethod.Put, "/api/v1/whatsapp/channel", tokenA, new
        {
            displayPhoneNumber = "5516991098863",
            isActive = true,
            aiEnabled = true,
            geminiApiKey = "sk-test-mock-openai-key"
        }));
        Assert.Equal(HttpStatusCode.OK, aiKeySave.StatusCode);

        _externalMockHandler.MockBase64AudioToReturn = Convert.ToBase64String(Encoding.UTF8.GetBytes("OggS-mock-audio-bytes"));
        _externalMockHandler.MockWhisperTranscript = "Quero ver o link da loja";
        _externalMockHandler.FailOpenAiChatCompletion = true; // Cenário 21: falha OpenAI Chat -> fallback local responde sem quebrar!

        var r17 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-17-audio", audioBase64: "fetch-via-bridge");
        Assert.Equal(HttpStatusCode.OK, r17.StatusCode);
        var j17 = await r17.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(j17.GetProperty("audioTranscribed").GetBoolean());
        Assert.Contains("/loja/acai-wa-iso", _externalMockHandler.LastTextSentTo("inst-acai")!);

        // Cenário 21b: Chamada real com OpenAI function calling ativo
        _externalMockHandler.FailOpenAiChatCompletion = false;
        _externalMockHandler.MockOpenAiToolCallThenReply = ("consultar_categorias", "Claro! Temos Açaís Especiais e Bebidas Geladas esperando por você!");
        var rLlm = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-llm-tools", "Me fale suas categorias");
        Assert.Equal(HttpStatusCode.OK, rLlm.StatusCode);
        Assert.Contains("Açaís Especiais", _externalMockHandler.LastTextSentTo("inst-acai")!);

        // Cenário 16: Solicitação de atendimento humano
        var r16 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-16", "Quero falar com atendente humano");
        Assert.Equal(HttpStatusCode.OK, r16.StatusCode);
        Assert.Contains("VOLTAR", _externalMockHandler.LastTextSentTo("inst-acai")!);

        // Simular atendente assumindo a conversa no painel (AssignedHuman) -> Cenário 18: bot silencia
        Guid convIdA;
        using (var scope = _app!.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(storeAId, TenantResolutionSource.PublicStoreSlug);
            var ch = (await scope.ServiceProvider.GetRequiredService<IWhatsAppChannelConfigRepository>().ListAllAsync()).First();
            var conv = await scope.ServiceProvider.GetRequiredService<IWhatsAppConversationRepository>().FindByCustomerPhoneAsync(ch.Id, phoneA);
            Assert.NotNull(conv);
            convIdA = conv!.Id;
        }
        var replyAdmRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/whatsapp/conversations/{convIdA}/reply", tokenA, new
        {
            messageText = "Oi! Aqui é o atendente humano, já estou vendo seu pedido."
        }));
        Assert.Equal(HttpStatusCode.OK, replyAdmRes.StatusCode);

        var countBeforeSilence = _externalMockHandler.SentTexts.Count;
        var r18 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-18", "Obrigado, pode confirmar?");
        Assert.Equal(HttpStatusCode.OK, r18.StatusCode);
        Assert.False((await r18.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("replied").GetBoolean());
        Assert.Equal(countBeforeSilence, _externalMockHandler.SentTexts.Count);

        // Cenário 19: Cliente digita VOLTAR -> sai da fila humana e volta para o bot automático
        var r19 = await PostSignedWebhookAsync("acai-wa-iso", secretA, phoneA, "msg-19", "VOLTAR");
        Assert.Equal(HttpStatusCode.OK, r19.StatusCode);
        Assert.True((await r19.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("replied").GetBoolean());
        Assert.Contains("automático", _externalMockHandler.LastTextSentTo("inst-acai")!, StringComparison.OrdinalIgnoreCase);

        // Cenário 22: Multi-loja simultâneo (Loja A Açaiteria + Loja B Adega -> zero vazamento cross-tenant!)
        _externalMockHandler.MockOpenAiToolCallThenReply = null;
        _externalMockHandler.FailOpenAiChatCompletion = true;
        var tA = PostSignedWebhookAsync("acai-wa-iso", secretA, "5516991112222", "iso-a1", "Quero ver o cardápio");
        var tB = PostSignedWebhookAsync("adega-wa-iso", secretB, phoneB, "iso-b1", "Quero ver o cardápio");
        await Task.WhenAll(tA, tB);
        Assert.Equal(HttpStatusCode.OK, tA.Result.StatusCode);
        Assert.Equal(HttpStatusCode.OK, tB.Result.StatusCode);

        var msgLastA = _externalMockHandler.LastTextSentTo("inst-acai")!;
        var msgLastB = _externalMockHandler.LastTextSentTo("inst-adega")!;
        Assert.Contains("Açaí Supremo", msgLastA, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Whisky", msgLastA, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Combo Whisky Red", msgLastB, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Açaí Supremo", msgLastB, StringComparison.OrdinalIgnoreCase);

        var tPixA = PostSignedWebhookAsync("acai-wa-iso", secretA, "5516991112222", "iso-a2", "Qual a chave PIX?");
        var tPixB = PostSignedWebhookAsync("adega-wa-iso", secretB, phoneB, "iso-b2", "Qual a chave PIX?");
        await Task.WhenAll(tPixA, tPixB);
        Assert.Equal(HttpStatusCode.OK, tPixA.Result.StatusCode);
        Assert.Equal(HttpStatusCode.OK, tPixB.Result.StatusCode);

        var msgPixA = _externalMockHandler.LastTextSentTo("inst-acai")!;
        var msgPixB = _externalMockHandler.LastTextSentTo("inst-adega")!;
        Assert.Contains("pix-acai@tropical.com.br", msgPixA);
        Assert.DoesNotContain("pix-adega@elite.com.br", msgPixA);
        Assert.Contains("pix-adega@elite.com.br", msgPixB);
        Assert.DoesNotContain("pix-acai@tropical.com.br", msgPixB);
        Assert.DoesNotContain("acai-wa-iso", msgPixB);
    }

    [Fact]
    public async Task NaturalConversationFlow_VariationMemory_NoFecharKeyword_KanbanArrival_AndVertexAqKey_ShouldWork()
    {
        var masterToken = await LoginMasterAsync();
        var plansRes = await _client!.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/master/plans", masterToken));
        var planId = (await plansRes.Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray().First(p => p.GetProperty("unlimitedEstablishments").GetBoolean()).GetProperty("id").GetGuid();

        var custRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/master/customers-subscriptions", masterToken, new
        {
            customerName = "Loja Kanban Nat",
            documentNumber = "44555666000181",
            billingEmail = "kanban@nat.com.br",
            phone = "16992223344",
            planId,
            startWithTrial = false
        }));
        Assert.Equal(HttpStatusCode.Created, custRes.StatusCode);
        var customerId = (await custRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customerId").GetGuid();

        var (storeId, token, secret) = await ProvisionIsolatedStoreAsync(
            masterToken, customerId, "Adega Natural WA LTDA", "Adega Natural WA", "adega-nat-wa", "55.666.777/0001-81",
            "adega", "admin@adeganat.local", "pix@adeganat.com.br", "inst-nat");

        var catRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/catalog/categories", token, new { name = "Cervejas" }));
        Assert.Equal(HttpStatusCode.Created, catRes.StatusCode);
        var catId = (await catRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var prodRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/catalog/products", token, new
        {
            categoryId = catId,
            name = "Heineken Gelada",
            description = "Cerveja trincando",
            basePrice = 12.00m,
            trackInventory = true,
            stockQuantity = 20
        }));
        Assert.Equal(HttpStatusCode.Created, prodRes.StatusCode);
        var prodId = (await prodRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using (var scope = _app!.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(storeId, TenantResolutionSource.PublicStoreSlug);
            var catSvc = scope.ServiceProvider.GetRequiredService<Modules.Catalog.Application.Services.CatalogManagementService>();
            var actor = User.CreateEstablishmentUser(storeId, "Admin", "admin@adeganat.local", "Store@123456", EstablishmentRole.Manager).Value;
            Assert.True((await catSvc.AddProductVariationAsync(actor, prodId, "Long Neck 330ml", 12.00m, null, 0)).IsSuccess);
            Assert.True((await catSvc.AddProductVariationAsync(actor, prodId, "Latão 473ml", 14.00m, null, 1)).IsSuccess);
        }

        const string phone = "5516993334455";

        // 1. Cliente pede de forma natural ("vou querer ...") -> bot pergunta variação e salva produto pendente
        var m1 = await PostSignedWebhookAsync("adega-nat-wa", secret, phone, "nat-1", "vou querer heneken gelada");
        Assert.Equal(HttpStatusCode.OK, m1.StatusCode);
        Assert.Contains("Latão 473ml", _externalMockHandler.LastTextSentTo("inst-nat")!);

        // 2. Cliente responde SÓ o tamanho ("Latão 473ml") -> lembra do produto e adiciona ao carrinho!
        var m2 = await PostSignedWebhookAsync("adega-nat-wa", secret, phone, "nat-2", "Latão 473ml");
        Assert.Equal(HttpStatusCode.OK, m2.StatusCode);
        Assert.Contains("Heineken Gelada (Latão 473ml)", _externalMockHandler.LastTextSentTo("inst-nat")!);

        // 3. Cliente manda endereço + pagamento SEM dizer "fechar pedido" -> gera resumo + calcula frete Centro (6,50 + 14,00 = 20,50)
        var m3 = await PostSignedWebhookAsync("adega-nat-wa", secret, phone, "nat-3", "Entrega na Rua Brasil 450, Centro, pagando no PIX");
        Assert.Equal(HttpStatusCode.OK, m3.StatusCode);
        var txt3 = _externalMockHandler.LastTextSentTo("inst-nat")!;
        Assert.Contains("CONFIRMO", txt3);
        Assert.True(txt3.Contains("20,50", StringComparison.Ordinal), $"Resumo inesperado:\n{txt3}");

        // 4. Cliente confirma ("Sim, pode fechar") -> cria pedido real e aparece no KANBAN da loja!
        var m4 = await PostSignedWebhookAsync("adega-nat-wa", secret, phone, "nat-4", "Sim, pode fechar");
        Assert.Equal(HttpStatusCode.OK, m4.StatusCode);
        Assert.Contains("Pedido confirmado", _externalMockHandler.LastTextSentTo("inst-nat")!);

        var kanbanRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/orders/kanban", token));
        Assert.Equal(HttpStatusCode.OK, kanbanRes.StatusCode);
        var kanbanJson = await kanbanRes.Content.ReadFromJsonAsync<JsonElement>();
        var receivedArr = kanbanJson.GetProperty("received").EnumerateArray().ToList();
        Assert.Contains(receivedArr, o =>
            o.GetProperty("customerPhone").GetString() == phone &&
            o.GetProperty("totalAmount").GetProperty("amount").GetDecimal() == 20.50m);

        // 5. Configurar chave Vertex Express ("AQ.Ab8...") -> deve chamar aiplatform.googleapis.com, fazer retry sem thinkingConfig se der 400 e passar grounding!
        var chRes = await _client.SendAsync(AuthReq(HttpMethod.Put, "/api/v1/whatsapp/channel", token, new
        {
            displayPhoneNumber = "5516991098863",
            isActive = true,
            aiEnabled = true,
            geminiApiKey = "AQ.MockExpressTestKey123456"
        }));
        Assert.Equal(HttpStatusCode.OK, chRes.StatusCode);

        _externalMockHandler.MockVertexExpressReply = "Olha que legal, a Heineken Gelada sai por R$ 14,00 e o seu pedido já chegou no Kanban!";
        var mAq = await PostSignedWebhookAsync("adega-nat-wa", secret, "5516994445566", "nat-aq-1", "Oi, tem heineken?");
        Assert.Equal(HttpStatusCode.OK, mAq.StatusCode);
        Assert.True(_externalMockHandler.HitVertexExpressEndpoint);
        Assert.Contains("Kanban", _externalMockHandler.LastTextSentTo("inst-nat")!);
    }

    [Fact]
    public async Task VisualMenuCard_And_DeterministicOptions1To6And0_ShouldWorkForExistingAndNewStores()
    {
        // 1. Existing seeded store generates valid PNG card dynamically
        var demoPngRes = await _client!.GetAsync("/api/v1/public/store/acai-demo/whatsapp-menu-card.png");
        Assert.Equal(HttpStatusCode.OK, demoPngRes.StatusCode);
        Assert.Equal("image/png", demoPngRes.Content.Headers.ContentType?.MediaType);
        var demoPngBytes = await demoPngRes.Content.ReadAsByteArrayAsync();
        Assert.True(demoPngBytes.Length > 2000);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, demoPngBytes[..4]);

        // 2. Provision brand-new store and verify immediate support without manual config
        var masterToken = await LoginMasterAsync();
        var plansRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/master/plans", masterToken));
        var planId = (await plansRes.Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray().First(p => p.GetProperty("unlimitedEstablishments").GetBoolean()).GetProperty("id").GetGuid();

        var custRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/master/customers-subscriptions", masterToken, new
        {
            customerName = "Grupo Menu Visual WA",
            documentNumber = "44555666000181",
            billingEmail = "menuvisual@pitako.com.br",
            phone = "16993334455",
            planId,
            startWithTrial = false
        }));
        Assert.Equal(HttpStatusCode.Created, custRes.StatusCode);
        var customerId = (await custRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customerId").GetGuid();

        var (storeId, adminToken, secret) = await ProvisionIsolatedStoreAsync(
            masterToken, customerId, "Açaí Menu Visual LTDA", "Açaí Menu Visual", "loja-menu-visual",
            "77.888.999/0001-81", "acaiteria", "admin@menuvisual.local", "pix@menuvisual.com.br", "inst-menu-vis");

        var newPngRes = await _client.GetAsync("/api/v1/public/store/loja-menu-visual/whatsapp-menu-card.png");
        Assert.Equal(HttpStatusCode.OK, newPngRes.StatusCode);
        var newPngBytes = await newPngRes.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, newPngBytes[..4]);

        var catRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/catalog/categories", adminToken, new { name = "Açaís", description = "Copos" }));
        Assert.Equal(HttpStatusCode.Created, catRes.StatusCode);
        var catId = (await catRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var prodRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/catalog/products", adminToken, new
        {
            categoryId = catId,
            name = "Combo Casal Promo",
            description = "2 copos 500ml",
            basePrice = 42.00m,
            promotionalPrice = 34.90m,
            isPromotion = true,
            isFeatured = true
        }));
        Assert.Equal(HttpStatusCode.Created, prodRes.StatusCode);

        // Simulator also previews generated card URL
        var simRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/whatsapp/training/test", adminToken, new { question = "Oi" }));
        Assert.Equal(HttpStatusCode.OK, simRes.StatusCode);
        var simJson = await simRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(simJson.GetProperty("imageUrls").EnumerateArray(), u => u.GetString()!.Contains("/api/v1/public/store/loja-menu-visual/whatsapp-menu-card.png"));

        const string phone = "5516995551234";

        // 3. Initial greeting sends real PNG menu card + text
        var mediaBeforeGreeting = _externalMockHandler.SentMediaRecords.Count(m => m.Instance == "inst-menu-vis");
        var greetRes = await PostSignedWebhookAsync("loja-menu-visual", secret, phone, "m-greet", "Oi");
        Assert.Equal(HttpStatusCode.OK, greetRes.StatusCode);
        Assert.Equal(mediaBeforeGreeting + 1, _externalMockHandler.SentMediaRecords.Count(m => m.Instance == "inst-menu-vis"));
        Assert.Contains(_externalMockHandler.SentMediaRecords, m => m.Instance == "inst-menu-vis" && m.MimeType == "image/png" && m.MediaPayload.StartsWith("iVBOR", StringComparison.Ordinal));
        Assert.Contains("/loja/loja-menu-visual", _externalMockHandler.LastTextSentTo("inst-menu-vis")!);

        // 4. Deterministic Options 1, 2, 3, 4
        Assert.Equal(HttpStatusCode.OK, (await PostSignedWebhookAsync("loja-menu-visual", secret, phone, "m-op1", "1")).StatusCode);
        Assert.Contains("Fazer Pedido", _externalMockHandler.LastTextSentTo("inst-menu-vis")!);
        Assert.Contains("/loja/loja-menu-visual", _externalMockHandler.LastTextSentTo("inst-menu-vis")!);

        Assert.Equal(HttpStatusCode.OK, (await PostSignedWebhookAsync("loja-menu-visual", secret, phone, "m-op2", "2")).StatusCode);
        Assert.Contains("Combo Casal Promo", _externalMockHandler.LastTextSentTo("inst-menu-vis")!);

        Assert.Equal(HttpStatusCode.OK, (await PostSignedWebhookAsync("loja-menu-visual", secret, phone, "m-op3", "3")).StatusCode);
        Assert.Contains("Rastrear meu Pedido", _externalMockHandler.LastTextSentTo("inst-menu-vis")!);

        Assert.Equal(HttpStatusCode.OK, (await PostSignedWebhookAsync("loja-menu-visual", secret, phone, "m-op4", "4")).StatusCode);
        var op4Txt = _externalMockHandler.LastTextSentTo("inst-menu-vis")!;
        Assert.Contains("Rua Teste, 100", op4Txt);
        Assert.Contains("pix@menuvisual.com.br", op4Txt);

        // 5. Option 5 transfers to human agent / ouvidoria
        Assert.Equal(HttpStatusCode.OK, (await PostSignedWebhookAsync("loja-menu-visual", secret, phone, "m-op5", "5")).StatusCode);
        Assert.Contains("0", _externalMockHandler.LastTextSentTo("inst-menu-vis")!);
        using (var scope = _app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(storeId, TenantResolutionSource.PublicStoreSlug);
            var ch = (await scope.ServiceProvider.GetRequiredService<IWhatsAppChannelConfigRepository>().ListAllAsync()).First();
            var conv = await scope.ServiceProvider.GetRequiredService<IWhatsAppConversationRepository>().FindByCustomerPhoneAsync(ch.Id, phone);
            Assert.Equal(WhatsAppConversationStatus.WaitingHuman, conv!.Status);
        }

        // 6. Option 0 returns from human queue to OpenBot AND resends PNG menu card
        var mediaBeforeZero = _externalMockHandler.SentMediaRecords.Count(m => m.Instance == "inst-menu-vis");
        Assert.Equal(HttpStatusCode.OK, (await PostSignedWebhookAsync("loja-menu-visual", secret, phone, "m-op0", "0")).StatusCode);
        Assert.Equal(mediaBeforeZero + 1, _externalMockHandler.SentMediaRecords.Count(m => m.Instance == "inst-menu-vis"));
        using (var scope = _app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(storeId, TenantResolutionSource.PublicStoreSlug);
            var ch = (await scope.ServiceProvider.GetRequiredService<IWhatsAppChannelConfigRepository>().ListAllAsync()).First();
            var conv = await scope.ServiceProvider.GetRequiredService<IWhatsAppConversationRepository>().FindByCustomerPhoneAsync(ch.Id, phone);
            Assert.Equal(WhatsAppConversationStatus.OpenBot, conv!.Status);
        }

        // 7. Option 6 closes session (Resolved) and Option 0 reopens into OpenBot cleanly
        Assert.Equal(HttpStatusCode.OK, (await PostSignedWebhookAsync("loja-menu-visual", secret, phone, "m-op6", "6")).StatusCode);
        Assert.Contains("Atendimento encerrado", _externalMockHandler.LastTextSentTo("inst-menu-vis")!);
        using (var scope = _app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(storeId, TenantResolutionSource.PublicStoreSlug);
            var ch = (await scope.ServiceProvider.GetRequiredService<IWhatsAppChannelConfigRepository>().ListAllAsync()).First();
            var conv = await scope.ServiceProvider.GetRequiredService<IWhatsAppConversationRepository>().FindByCustomerPhoneAsync(ch.Id, phone);
            Assert.Equal(WhatsAppConversationStatus.Resolved, conv!.Status);
        }

        Assert.Equal(HttpStatusCode.OK, (await PostSignedWebhookAsync("loja-menu-visual", secret, phone, "m-reopen0", "0")).StatusCode);
        using (var scope = _app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(storeId, TenantResolutionSource.PublicStoreSlug);
            var ch = (await scope.ServiceProvider.GetRequiredService<IWhatsAppChannelConfigRepository>().ListAllAsync()).First();
            var conv = await scope.ServiceProvider.GetRequiredService<IWhatsAppConversationRepository>().FindByCustomerPhoneAsync(ch.Id, phone);
            Assert.Equal(WhatsAppConversationStatus.OpenBot, conv!.Status);
        }
    }

    [Fact]
    public async Task NaturalAiDefault_CustomAttendantName_NoTruncation_And_InactivityWorker_ShouldWorkEndToEnd()
    {
        var masterToken = await LoginMasterAsync();
        var plansRes = await _client!.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/master/plans", masterToken));
        var planId = (await plansRes.Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray().First(p => p.GetProperty("unlimitedEstablishments").GetBoolean()).GetProperty("id").GetGuid();

        var baseDigits = $"{Random.Shared.Next(10, 89)}{Random.Shared.Next(100000, 999999)}0001";
        static string CalcCnpj(string d12)
        {
            int[] w1 = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
            int[] w2 = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
            var s1 = d12.Select((c, i) => (c - '0') * w1[i]).Sum() % 11;
            var dig1 = s1 < 2 ? 0 : 11 - s1;
            var d13 = d12 + dig1;
            var s2 = d13.Select((c, i) => (c - '0') * w2[i]).Sum() % 11;
            var dig2 = s2 < 2 ? 0 : 11 - s2;
            return d13 + dig2;
        }
        var freshCnpj = CalcCnpj(baseDigits);
        var formattedCnpj = $"{freshCnpj[..2]}.{freshCnpj[2..5]}.{freshCnpj[5..8]}/{freshCnpj[8..12]}-{freshCnpj[12..14]}";
        var storeCnpj = CalcCnpj($"{Random.Shared.Next(10, 89)}{Random.Shared.Next(100000, 999999)}0001");
        var formattedStoreCnpj = $"{storeCnpj[..2]}.{storeCnpj[2..5]}.{storeCnpj[5..8]}/{storeCnpj[8..12]}-{storeCnpj[12..14]}";

        var custRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/master/customers-subscriptions", masterToken, new
        {
            customerName = "Grupo IA Global WA",
            documentNumber = freshCnpj,
            billingEmail = $"iaglobal.{freshCnpj}@pitako.com.br",
            phone = "16997778899",
            planId,
            startWithTrial = false
        }));
        Assert.Equal(HttpStatusCode.Created, custRes.StatusCode);
        var customerId = (await custRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customerId").GetGuid();

        var (storeId, adminToken, secret) = await ProvisionIsolatedStoreAsync(
            masterToken, customerId, "Burger Gustavo LTDA", "Burger Gustavo", "burger-gustavo",
            formattedStoreCnpj, "hamburgueria", "admin@burgergustavo.local", "pix@burgergustavo.com.br", "inst-gustavo");

        // 1. Padrão do atendente deve vir como Gustavo
        var dashDefault = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/whatsapp/dashboard", adminToken))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Gustavo", dashDefault.GetProperty("chatAgentName").GetString());
        Assert.Equal("Gustavo", dashDefault.GetProperty("training").GetProperty("attendantName").GetString());

        // 2. Loja personaliza nome do atendente para Larissa via /whatsapp/training
        var saveTrain = await _client.SendAsync(AuthReq(HttpMethod.Put, "/api/v1/whatsapp/training", adminToken, new
        {
            assistantPersona = "Amigável e Acolhedor",
            attendantName = "Larissa",
            employeeRoleTitle = "Atendente Virtual",
            employeeDirectives = "Seja sempre gentil",
            welcomeGreeting = "",
            storeKnowledgeNotes = "Hambúrguer artesanal na brasa"
        }));
        Assert.Equal(HttpStatusCode.OK, saveTrain.StatusCode);

        var dashUpdated = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/whatsapp/dashboard", adminToken))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Larissa", dashUpdated.GetProperty("chatAgentName").GetString());
        Assert.Equal("Larissa", dashUpdated.GetProperty("training").GetProperty("attendantName").GetString());

        // 3. Configurar chave IA Global (Master) temporariamente neste teste (restaurado no finally para isolar outros testes)
        const string globalAiKeySetting = "platform.ai_api_key_protected";
        using (var scope = _app!.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetMasterScope();
            var settingRepo = scope.ServiceProvider.GetRequiredService<Pitako.Modules.MasterPanel.Application.Abstractions.IGlobalSettingRepository>();
            var protector = scope.ServiceProvider.GetRequiredService<IWhatsAppSecretProtector>();
            var protectedGlobal = protector.Protect("sk-global-master-test-key");
            var existingGlobal = await settingRepo.FindByKeyAsync(globalAiKeySetting);
            if (existingGlobal is null)
            {
                await settingRepo.AddAsync(new Pitako.Modules.MasterPanel.Domain.GlobalPlatformSetting(
                    Guid.NewGuid(), globalAiKeySetting, protectedGlobal, "Test Global Key", true));
            }
            else
            {
                existingGlobal.UpdateValue(protectedGlobal);
            }
            await settingRepo.SaveChangesAsync();
        }

        try
        {
            _externalMockHandler.MockOpenAiToolCallThenReply = ("consultar_categorias", "Boa noite! Sou a Larissa da Burger Gustavo. Como posso te ajudar hoje?");
            const string phone = "5516991119988";
            var mediaBeforeGreeting = _externalMockHandler.SentMediaRecords.Count(m => m.Instance == "inst-gustavo");

            var greetRes = await PostSignedWebhookAsync("burger-gustavo", secret, phone, "m-ai-greet", "Oi");
            Assert.Equal(HttpStatusCode.OK, greetRes.StatusCode);
            Assert.Equal(mediaBeforeGreeting, _externalMockHandler.SentMediaRecords.Count(m => m.Instance == "inst-gustavo")); // Não despeja cartão PNG 1..6 quando IA ativa!
            var replyTxt = _externalMockHandler.LastTextSentTo("inst-gustavo")!;
            Assert.Contains("Larissa", replyTxt);
            Assert.Contains("Burger Gustavo", replyTxt);

            // 4. Persistência > 1900 chars sem truncamento em AgentConversationState
            using (var scope = _app.Services.CreateScope())
            {
                var settingRepo = scope.ServiceProvider.GetRequiredService<Pitako.Modules.MasterPanel.Application.Abstractions.IGlobalSettingRepository>();
                var longState = await PitakoWhatsAppSalesAgentService.LoadAgentStateAsync(settingRepo, storeId, phone, CancellationToken.None);
                longState.PendingAddress = new string('A', 2400);
                await PitakoWhatsAppSalesAgentService.SaveAgentStateAsync(settingRepo, storeId, phone, longState, DateTimeOffset.UtcNow, CancellationToken.None);

                var reloaded = await PitakoWhatsAppSalesAgentService.LoadAgentStateAsync(settingRepo, storeId, phone, CancellationToken.None);
                Assert.Equal(2400, reloaded.PendingAddress?.Length);
            }

            // 5. Worker de inatividade: +5 min envia 1 único follow-up, +7 min NÃO duplica, +22 min encerra conversa e limpa/arquiva
            var scopeFactory = _app.Services.GetRequiredService<IServiceScopeFactory>();
            var mediaAndFollowNow = DateTimeOffset.UtcNow.AddMinutes(5);
            var sweep5 = await WhatsAppInactivityWorkerService.ProcessInactivitySweepAsync(scopeFactory, mediaAndFollowNow, CancellationToken.None);
            Assert.True(sweep5.FollowUpsSent >= 1);
            var followMsg = _externalMockHandler.LastTextSentTo("inst-gustavo")!;
            Assert.Contains("dúvida", followMsg, StringComparison.OrdinalIgnoreCase);

            // Segundo sweep aos +7 min não deve reenviar follow-up para essa conversa
            var countAfterFirstFollow = _externalMockHandler.SentTexts.Count(x => x.Instance == "inst-gustavo");
            await WhatsAppInactivityWorkerService.ProcessInactivitySweepAsync(scopeFactory, DateTimeOffset.UtcNow.AddMinutes(7), CancellationToken.None);
            Assert.Equal(countAfterFirstFollow, _externalMockHandler.SentTexts.Count(x => x.Instance == "inst-gustavo"));

            // Sweep aos +22 min encerra por inatividade
            var sweep22 = await WhatsAppInactivityWorkerService.ProcessInactivitySweepAsync(scopeFactory, DateTimeOffset.UtcNow.AddMinutes(22), CancellationToken.None);
            Assert.True(sweep22.SessionsClosed >= 1);
            Assert.Contains("encerrar", _externalMockHandler.LastTextSentTo("inst-gustavo")!, StringComparison.OrdinalIgnoreCase);

            using (var scope = _app.Services.CreateScope())
            {
                scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(storeId, TenantResolutionSource.PublicStoreSlug);
                var ch = (await scope.ServiceProvider.GetRequiredService<IWhatsAppChannelConfigRepository>().ListAllAsync()).First();
                var conv = await scope.ServiceProvider.GetRequiredService<IWhatsAppConversationRepository>().FindByCustomerPhoneAsync(ch.Id, phone);
                Assert.Equal(WhatsAppConversationStatus.Resolved, conv!.Status);
                Assert.True(conv.IsArchived);
            }

            // 6. Nova mensagem do cliente após encerramento por inatividade reseta flags e reabre em OpenBot
            var reopenRes = await PostSignedWebhookAsync("burger-gustavo", secret, phone, "m-ai-reopen", "Oi, voltei!");
            Assert.Equal(HttpStatusCode.OK, reopenRes.StatusCode);
            using (var scope = _app.Services.CreateScope())
            {
                scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(storeId, TenantResolutionSource.PublicStoreSlug);
                var settingRepo = scope.ServiceProvider.GetRequiredService<Pitako.Modules.MasterPanel.Application.Abstractions.IGlobalSettingRepository>();
                var st = await PitakoWhatsAppSalesAgentService.LoadAgentStateAsync(settingRepo, storeId, phone, CancellationToken.None);
                Assert.False(st.InactivityFollowUpSent);
                Assert.False(st.InactivityAutoClosed);

                var ch = (await scope.ServiceProvider.GetRequiredService<IWhatsAppChannelConfigRepository>().ListAllAsync()).First();
                var conv = await scope.ServiceProvider.GetRequiredService<IWhatsAppConversationRepository>().FindByCustomerPhoneAsync(ch.Id, phone);
                Assert.Equal(WhatsAppConversationStatus.OpenBot, conv!.Status);
            }

            // 7. Pedido explícito de gerente aciona WaitingHuman
            var mgrRes = await PostSignedWebhookAsync("burger-gustavo", secret, phone, "m-ai-mgr", "Quero falar com o gerente");
            Assert.Equal(HttpStatusCode.OK, mgrRes.StatusCode);
            Assert.Contains("gerente", _externalMockHandler.LastTextSentTo("inst-gustavo")!, StringComparison.OrdinalIgnoreCase);
            using (var scope = _app.Services.CreateScope())
            {
                scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(storeId, TenantResolutionSource.PublicStoreSlug);
                var ch = (await scope.ServiceProvider.GetRequiredService<IWhatsAppChannelConfigRepository>().ListAllAsync()).First();
                var conv = await scope.ServiceProvider.GetRequiredService<IWhatsAppConversationRepository>().FindByCustomerPhoneAsync(ch.Id, phone);
                Assert.Equal(WhatsAppConversationStatus.WaitingHuman, conv!.Status);
            }
            // 8. Chave AQ.* com Vertex 403 SERVICE_DISABLED deve cair no AI Studio (gemini-3.5-flash-lite) e preservar thoughtSignature em tool calls
            var putGlobalRes = await _client.SendAsync(AuthReq(HttpMethod.Put, "/api/v1/master/ai-settings", masterToken, new
            {
                apiKey = "AQ.MockAiStudioKey000111222"
            }));
            Assert.Equal(HttpStatusCode.OK, putGlobalRes.StatusCode);

            _externalMockHandler.MockVertex403ToAiStudioGemini35 = true;
            var phoneAqFallback = "5516991112299";
            var resAqFallback = await PostSignedWebhookAsync("burger-gustavo", secret, phoneAqFallback, "m-aq-fallback-1", "Quais categorias vocês têm?");
            Assert.Equal(HttpStatusCode.OK, resAqFallback.StatusCode);
            Assert.True(_externalMockHandler.HitAiStudioFallbackEndpoint);
            Assert.True(_externalMockHandler.PreservedThoughtSignatureOnToolResponse);
            Assert.Contains("Categorias testadas", _externalMockHandler.LastTextSentTo("inst-gustavo")!);

            // 9. Suporte multi-provedor: Groq (gsk_...), Anthropic Claude (sk-ant-...), OpenRouter (sk-or-...) e botão Remover Global
            await _client.SendAsync(AuthReq(HttpMethod.Put, "/api/v1/master/ai-settings", masterToken, new { apiKey = "gsk_MockGroqTestKey12345" }));
            var resGroq = await PostSignedWebhookAsync("burger-gustavo", secret, "5516992223344", "m-groq-1", "Qual a especialidade da casa?");
            Assert.Equal(HttpStatusCode.OK, resGroq.StatusCode);
            Assert.Contains("Resposta via Groq!", _externalMockHandler.LastTextSentTo("inst-gustavo")!);

            await _client.SendAsync(AuthReq(HttpMethod.Put, "/api/v1/master/ai-settings", masterToken, new { apiKey = "sk-ant-MockClaudeKey12345" }));
            var resClaude = await PostSignedWebhookAsync("burger-gustavo", secret, "5516992223355", "m-claude-1", "Tem categoria de burger?");
            Assert.Equal(HttpStatusCode.OK, resClaude.StatusCode);
            Assert.Contains("Resposta via Anthropic Claude!", _externalMockHandler.LastTextSentTo("inst-gustavo")!);

            await _client.SendAsync(AuthReq(HttpMethod.Put, "/api/v1/master/ai-settings", masterToken, new { apiKey = "sk-or-MockOpenRouterKey12345" }));
            var resOr = await PostSignedWebhookAsync("burger-gustavo", secret, "5516992223366", "m-or-1", "Qual o horário?");
            Assert.Equal(HttpStatusCode.OK, resOr.StatusCode);
            Assert.Contains("Resposta via OpenRouter!", _externalMockHandler.LastTextSentTo("inst-gustavo")!);

            // Remoção da chave Global pelo Master (apiKey = "")
            var removeGlobalRes = await _client.SendAsync(AuthReq(HttpMethod.Put, "/api/v1/master/ai-settings", masterToken, new { apiKey = "" }));
            Assert.Equal(HttpStatusCode.OK, removeGlobalRes.StatusCode);
            var removeJson = await removeGlobalRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(removeJson.GetProperty("hasGlobalAiKey").GetBoolean());
        }
        finally
        {
            _externalMockHandler.MockOpenAiToolCallThenReply = null;
            _externalMockHandler.MockVertex403ToAiStudioGemini35 = false;
            using var scope = _app.Services.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetMasterScope();
            var settingRepo = scope.ServiceProvider.GetRequiredService<Pitako.Modules.MasterPanel.Application.Abstractions.IGlobalSettingRepository>();
            var existingGlobal = await settingRepo.FindByKeyAsync(globalAiKeySetting);
            if (existingGlobal is not null)
            {
                existingGlobal.UpdateValue(string.Empty);
                await settingRepo.SaveChangesAsync();
            }
        }
    }

    private sealed class RecordingHttpMessageHandler : HttpMessageHandler
    {
        public record SentMediaRecord(string Instance, string MimeType, string MediaPayload);
        public record SentTextRecord(string Instance, string Text);

        public ConcurrentQueue<SentMediaRecord> SentMediaRecords { get; } = new();
        public ConcurrentQueue<SentTextRecord> SentTexts { get; } = new();
        public string? MockBase64AudioToReturn { get; set; }
        public string? MockWhisperTranscript { get; set; }
        public bool FailOpenAiChatCompletion { get; set; }
        public (string ToolName, string FinalReply)? MockOpenAiToolCallThenReply { get; set; }
        public string? MockVertexExpressReply { get; set; }
        public bool HitVertexExpressEndpoint { get; private set; }
        public bool MockVertex403ToAiStudioGemini35 { get; set; }
        public bool HitAiStudioFallbackEndpoint { get; private set; }
        public bool PreservedThoughtSignatureOnToolResponse { get; private set; }

        public string? LastTextSentTo(string instance) =>
            SentTexts.Where(x => x.Instance == instance).Select(x => x.Text).LastOrDefault();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;

            if (url.Contains("/webhook/set/", StringComparison.OrdinalIgnoreCase) ||
                url.Contains("/instance/", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk(new { ok = true, instance = new { state = "open" } });
            }

            if (url.Contains("/message/sendText/", StringComparison.OrdinalIgnoreCase))
            {
                var inst = Uri.UnescapeDataString(url.Split("/message/sendText/")[1].Split('?')[0]);
                var raw = await request.Content!.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(raw);
                var txt = doc.RootElement.GetProperty("text").GetString() ?? string.Empty;
                SentTexts.Enqueue(new SentTextRecord(inst, txt));
                return JsonOk(new { key = new { id = Guid.NewGuid().ToString("N") } });
            }

            if (url.Contains("/message/sendMedia/", StringComparison.OrdinalIgnoreCase))
            {
                var inst = Uri.UnescapeDataString(url.Split("/message/sendMedia/")[1].Split('?')[0]);
                var raw = await request.Content!.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(raw);
                var mime = doc.RootElement.GetProperty("mimetype").GetString() ?? string.Empty;
                var media = doc.RootElement.GetProperty("media").GetString() ?? string.Empty;
                SentMediaRecords.Enqueue(new SentMediaRecord(inst, mime, media));
                return JsonOk(new { key = new { id = Guid.NewGuid().ToString("N") } });
            }

            if (url.Contains("/chat/getBase64FromMediaMessage/", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk(new { base64 = MockBase64AudioToReturn ?? string.Empty, mimetype = "audio/ogg" });
            }

            if (url.Contains("api.openai.com/v1/audio/transcriptions", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk(new { text = MockWhisperTranscript ?? "Olá" });
            }

            if (url.Contains("aiplatform.googleapis.com/v1/publishers/google/models/", StringComparison.OrdinalIgnoreCase))
            {
                HitVertexExpressEndpoint = true;
                if (MockVertex403ToAiStudioGemini35)
                {
                    return new HttpResponseMessage(HttpStatusCode.Forbidden)
                    {
                        Content = new StringContent("{\"error\":{\"code\":403,\"status\":\"PERMISSION_DENIED\"}}")
                    };
                }

                var raw = await request.Content!.ReadAsStringAsync(cancellationToken);
                if (raw.Contains("thinkingConfig", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("thinkingConfig unsupported") };

                return JsonOk(new
                {
                    usageMetadata = new { promptTokenCount = 80, candidatesTokenCount = 24 },
                    candidates = new[]
                    {
                        new
                        {
                            content = new
                            {
                                parts = new[]
                                {
                                    new { text = MockVertexExpressReply ?? "Tudo certo aqui na loja!" }
                                }
                            }
                        }
                    }
                });
            }

            if (url.Contains("generativelanguage.googleapis.com/v1beta/models/", StringComparison.OrdinalIgnoreCase))
            {
                HitAiStudioFallbackEndpoint = true;
                if (request.Headers.Contains("x-goog-api-key") && url.Contains("key=AQ.", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    {
                        Content = new StringContent("{\"error\":{\"code\":401,\"status\":\"UNAUTHENTICATED\"}}")
                    };
                }

                var raw = await request.Content!.ReadAsStringAsync(cancellationToken);
                if (raw.Contains("thinkingConfig", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("thinkingConfig unsupported on 3.5") };

                if (raw.Contains("functionResponse", StringComparison.Ordinal))
                {
                    if (!raw.Contains("sig_mock_gemini35", StringComparison.Ordinal) ||
                        !raw.Contains("call_g35_mock_1", StringComparison.Ordinal))
                    {
                        return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("missing thoughtSignature or id") };
                    }

                    PreservedThoughtSignatureOnToolResponse = true;
                    return JsonOk(new
                    {
                        usageMetadata = new { promptTokenCount = 90, candidatesTokenCount = 25 },
                        candidates = new[]
                        {
                            new
                            {
                                content = new
                                {
                                    parts = new[]
                                    {
                                        new { text = "Categorias testadas com sucesso via Gemini 3.5!" }
                                    }
                                }
                            }
                        }
                    });
                }

                return JsonOk(new
                {
                    usageMetadata = new { promptTokenCount = 60, candidatesTokenCount = 15 },
                    candidates = new[]
                    {
                        new
                        {
                            content = new
                            {
                                parts = new[]
                                {
                                    new
                                    {
                                        functionCall = new { name = "consultar_categorias", args = new { }, id = "call_g35_mock_1" },
                                        thoughtSignature = "sig_mock_gemini35"
                                    }
                                }
                            }
                        }
                    }
                });
            }

            if (url.Contains("api.groq.com/openai/v1/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk(new
                {
                    usage = new { prompt_tokens = 40, completion_tokens = 12 },
                    choices = new[] { new { message = new { role = "assistant", content = "Resposta via Groq!" } } }
                });
            }

            if (url.Contains("openrouter.ai/api/v1/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk(new
                {
                    usage = new { prompt_tokens = 40, completion_tokens = 12 },
                    choices = new[] { new { message = new { role = "assistant", content = "Resposta via OpenRouter!" } } }
                });
            }

            if (url.Contains("api.anthropic.com/v1/messages", StringComparison.OrdinalIgnoreCase))
            {
                var raw = await request.Content!.ReadAsStringAsync(cancellationToken);
                if (!raw.Contains("tool_result", StringComparison.Ordinal))
                {
                    return JsonOk(new
                    {
                        usage = new { input_tokens = 35, output_tokens = 15 },
                        content = new object[]
                        {
                            new { type = "tool_use", id = "toolu_mock_1", name = "consultar_categorias", input = new { } }
                        }
                    });
                }

                return JsonOk(new
                {
                    usage = new { input_tokens = 70, output_tokens = 18 },
                    content = new object[]
                    {
                        new { type = "text", text = "Resposta via Anthropic Claude!" }
                    }
                });
            }

            if (url.Contains("api.openai.com/v1/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                if (FailOpenAiChatCompletion)
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("AI down") };

                var raw = await request.Content!.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(raw);
                var msgs = doc.RootElement.GetProperty("messages");
                var hasToolResponse = msgs.EnumerateArray().Any(m => m.GetProperty("role").GetString() == "tool");

                if (!hasToolResponse && MockOpenAiToolCallThenReply.HasValue)
                {
                    return JsonOk(new
                    {
                        usage = new { prompt_tokens = 120, completion_tokens = 30 },
                        choices = new[]
                        {
                            new
                            {
                                message = new
                                {
                                    role = "assistant",
                                    content = (string?)null,
                                    tool_calls = new[]
                                    {
                                        new
                                        {
                                            id = "call_mock_1",
                                            type = "function",
                                            function = new { name = MockOpenAiToolCallThenReply.Value.ToolName, arguments = "{}" }
                                        }
                                    }
                                }
                            }
                        }
                    });
                }

                return JsonOk(new
                {
                    usage = new { prompt_tokens = 150, completion_tokens = 45 },
                    choices = new[]
                    {
                        new
                        {
                            message = new
                            {
                                role = "assistant",
                                content = MockOpenAiToolCallThenReply?.FinalReply ?? "Posso te ajudar com seu pedido!"
                            }
                        }
                    }
                });
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage JsonOk(object obj) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(obj), Encoding.UTF8, "application/json")
            };
    }
}
