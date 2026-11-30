using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Pitako.Api;
using Pitako.Api.Bootstrap;
using Pitako.Api.Composition;
using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Domain;
using Pitako.MultiTenancy;
using Xunit;

namespace Pitako.IntegrationTests;

public sealed class WhatsAppConversationManagementE2ETests : IAsyncLifetime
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

    private async Task<string> LoginStoreAsync(string slug, string email, string password)
    {
        var res = await _client!.PostAsJsonAsync("/api/v1/auth/login-store", new
        {
            storeSlug = slug,
            email,
            password
        });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
    }

    [Fact]
    public async Task AllTenMandatoryScenarios_Pagination_AutoArchive_Search_AutoReopen_Cleanup_Delete_Permissions_And_TenantIsolation()
    {
        var adminToken = await LoginStoreAsync("acai-demo", "admin@tropicalexpress.com.br", "Store@12345");

        // Preparar usuários com papéis diferentes (Atendente sem Delete vs Cozinha sem WhatsApp) + 2ª loja isolada
        var attendantEmail = $"atendente.chat.{Guid.NewGuid():N}@tropical.com.br";
        var kitchenEmail = $"cozinha.chat.{Guid.NewGuid():N}@tropical.com.br";

        var createAtt = await _client!.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/store/users", adminToken, new
        {
            fullName = "Atendente Clara",
            email = attendantEmail,
            password = "Att@12345",
            role = 4 // EstablishmentRole.Attendant -> View | Create (sem Delete)
        }));
        Assert.Equal(HttpStatusCode.Created, createAtt.StatusCode);

        var createKit = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/store/users", adminToken, new
        {
            fullName = "Cozinheiro Leo",
            email = kitchenEmail,
            password = "Kit@12345",
            role = 6 // EstablishmentRole.Kitchen -> sem WhatsApp
        }));
        Assert.Equal(HttpStatusCode.Created, createKit.StatusCode);

        var attendantToken = await LoginStoreAsync("acai-demo", attendantEmail, "Att@12345");
        var kitchenToken = await LoginStoreAsync("acai-demo", kitchenEmail, "Kit@12345");

        // Limpa/garante ponto de partida obtendo contagem prévia de seed
        var initialRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/whatsapp/conversations?tab=all_open&page=1&pageSize=5", adminToken));
        Assert.Equal(HttpStatusCode.OK, initialRes.StatusCode);
        var initialCount = (await initialRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32();

        // Garante exatamente 5 conversas abertas na loja acai-demo (criando o que faltar via Chat Vitrine)
        var createdConvIds = new List<Guid>();
        var phones = new List<string>();
        var neededToReachFive = Math.Max(0, 5 - initialCount);
        for (var i = 1; i <= neededToReachFive; i++)
        {
            var phone = $"169970000{i:00}";
            phones.Add(phone);
            var msgRes = await _client.PostAsJsonAsync("/api/v1/public/store/acai-demo/chat", new
            {
                customerName = $"Cliente Paginação {i:00}",
                customerPhone = phone,
                message = $"Olá quero um atendente para dúvida {i:00}"
            });
            Assert.Equal(HttpStatusCode.OK, msgRes.StatusCode);
            var convId = (await msgRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("conversationId").GetGuid();
            createdConvIds.Add(convId);
            await Task.Delay(20); // ordenação determinística de timestamps
        }

        // Cenário 1: Criar 5 conversas e verificar a primeira página (máximo 5, 1 página)
        var page1With5Res = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/whatsapp/conversations?tab=all_open&page=1&pageSize=5", adminToken));
        Assert.Equal(HttpStatusCode.OK, page1With5Res.StatusCode);
        var p1FiveJson = await page1With5Res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5, p1FiveJson.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, p1FiveJson.GetProperty("totalPages").GetInt32());
        Assert.Equal(5, p1FiveJson.GetProperty("items").GetArrayLength());

        // Cenário 2: Criar a sexta conversa e verificar a segunda página
        var phone6 = "16997000099";
        var msg6Res = await _client.PostAsJsonAsync("/api/v1/public/store/acai-demo/chat", new
        {
            customerName = "Cliente Sexto VIP",
            customerPhone = phone6,
            message = "Quero falar com atendente urgente sexta conversa"
        });
        Assert.Equal(HttpStatusCode.OK, msg6Res.StatusCode);
        var conv6Id = (await msg6Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("conversationId").GetGuid();

        var p1SixRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/whatsapp/conversations?tab=all_open&page=1&pageSize=5", adminToken));
        var p1SixJson = await p1SixRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(6, p1SixJson.GetProperty("totalCount").GetInt32());
        Assert.Equal(2, p1SixJson.GetProperty("totalPages").GetInt32());
        Assert.Equal(5, p1SixJson.GetProperty("items").GetArrayLength());
        // Mais recente vem primeiro na página 1
        Assert.Equal(conv6Id, p1SixJson.GetProperty("items")[0].GetProperty("id").GetGuid());

        var p2SixRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/whatsapp/conversations?tab=all_open&page=2&pageSize=5", adminToken));
        var p2SixJson = await p2SixRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, p2SixJson.GetProperty("page").GetInt32());
        Assert.Single(p2SixJson.GetProperty("items").EnumerateArray());

        // Cenário 3: Resolver uma conversa e verificar arquivamento automático, metadata e remoção da lista principal
        var replyBeforeResolve = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/whatsapp/conversations/{conv6Id}/reply", attendantToken, new
        {
            messageText = "Atendimento concluído pela Atendente Clara!"
        }));
        Assert.Equal(HttpStatusCode.OK, replyBeforeResolve.StatusCode);

        var resolveRes = await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/whatsapp/conversations/{conv6Id}/resolve", attendantToken));
        Assert.Equal(HttpStatusCode.OK, resolveRes.StatusCode);
        var resolvedPayload = await resolveRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(resolvedPayload.GetProperty("resolved").GetBoolean());
        Assert.True(resolvedPayload.GetProperty("archived").GetBoolean());
        var resolvedConv = resolvedPayload.GetProperty("conversation");
        Assert.Equal("Resolved", resolvedConv.GetProperty("status").GetString());
        Assert.True(resolvedConv.GetProperty("isArchived").GetBoolean());
        Assert.Equal("Atendente Clara", resolvedConv.GetProperty("resolvedByUserName").GetString());
        Assert.NotEqual(JsonValueKind.Null, resolvedConv.GetProperty("resolvedAtUtc").ValueKind);

        // Não deve aparecer na aba Todas/Abertas
        var openAfterResolveRes = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/whatsapp/conversations?tab=all_open&page=1&pageSize=5", adminToken));
        var openAfterResolveJson = await openAfterResolveRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5, openAfterResolveJson.GetProperty("totalCount").GetInt32());
        Assert.DoesNotContain(openAfterResolveJson.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetGuid() == conv6Id);

        // Cenário 4: Pesquisar a conversa arquivada por nome, telefone e conteúdo de mensagem
        var searchArchByName = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/whatsapp/conversations?tab=archived&search=Sexto&page=1&pageSize=5", adminToken));
        var archNameJson = await searchArchByName.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, archNameJson.GetProperty("totalCount").GetInt32());
        Assert.Equal(conv6Id, archNameJson.GetProperty("items")[0].GetProperty("id").GetGuid());

        var searchArchByMsg = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/whatsapp/conversations?tab=archived&search=concluído&page=1&pageSize=5", adminToken));
        var archMsgJson = await searchArchByMsg.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, archMsgJson.GetProperty("totalCount").GetInt32());
        Assert.Equal("Atendente Clara", archMsgJson.GetProperty("items")[0].GetProperty("resolvedByUserName").GetString());

        // Live alerts não deve listar conversa arquivada como não lida
        var alertsArchived = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/store/live-alerts", adminToken))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(alertsArchived.GetProperty("unreadConversations").EnumerateArray(), x => x.GetProperty("id").GetGuid() == conv6Id);

        // Cenário 5 & 6: Cliente envia nova mensagem na conversa arquivada -> reabre automaticamente para Aguardando Atendimento mantendo TODO o histórico!
        var reopenInboundRes = await _client.PostAsJsonAsync("/api/v1/public/store/acai-demo/chat", new
        {
            customerName = "Cliente Sexto VIP",
            customerPhone = phone6,
            message = "Oi voltei com mais uma dúvida sobre o pedido!"
        });
        Assert.Equal(HttpStatusCode.OK, reopenInboundRes.StatusCode);
        var reopenInboundJson = await reopenInboundRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(conv6Id, reopenInboundJson.GetProperty("conversationId").GetGuid()); // Mesma conversa, sem duplicar!

        var detailAfterReopen = await (await _client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/whatsapp/conversations/{conv6Id}", adminToken))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(detailAfterReopen.GetProperty("isArchived").GetBoolean());
        Assert.Equal("WaitingHuman", detailAfterReopen.GetProperty("status").GetString());
        // Histórico preservado: primeira mensagem inbound + resposta atendente + nova mensagem inbound = >= 3 mensagens
        var msgsArr = detailAfterReopen.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("contentText").GetString()!).ToList();
        Assert.True(msgsArr.Count >= 3);
        Assert.Contains(msgsArr, t => t.Contains("sexta conversa"));
        Assert.Contains(msgsArr, t => t.Contains("Atendimento concluído pela Atendente Clara"));
        Assert.Contains(msgsArr, t => t.Contains("voltei com mais uma dúvida"));

        // Sai de Arquivadas e volta na principal + live-alerts notifica atendentes
        var archAfterReopen = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/whatsapp/conversations?tab=archived&search=Sexto", adminToken))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, archAfterReopen.GetProperty("totalCount").GetInt32());

        var alertsReopened = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/store/live-alerts", adminToken))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(alertsReopened.GetProperty("unreadConversations").EnumerateArray(), x => x.GetProperty("id").GetGuid() == conv6Id);

        // Cenário 9: Permissões de usuários
        // Atendente NÃO pode excluir conversa (403) nem limpar em lote (403)
        var attDelForbidden = await _client.SendAsync(AuthReq(HttpMethod.Delete, $"/api/v1/whatsapp/conversations/{conv6Id}", attendantToken));
        Assert.Equal(HttpStatusCode.Forbidden, attDelForbidden.StatusCode);

        var attCleanupForbidden = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/whatsapp/conversations/cleanup", attendantToken, new
        {
            conversationIds = new[] { conv6Id }
        }));
        Assert.Equal(HttpStatusCode.Forbidden, attCleanupForbidden.StatusCode);

        // Cozinha não tem acesso ao módulo WhatsApp (403)
        var kitForbidden = await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/whatsapp/conversations", kitchenToken));
        Assert.Equal(HttpStatusCode.Forbidden, kitForbidden.StatusCode);

        // Cenário 7: Excluir uma conversa específica sem afetar as demais
        var targetDeleteId = createdConvIds[0];
        var otherConvId = createdConvIds[1];
        var adminDelRes = await _client.SendAsync(AuthReq(HttpMethod.Delete, $"/api/v1/whatsapp/conversations/{targetDeleteId}?reason=TesteUnitario", adminToken));
        Assert.Equal(HttpStatusCode.OK, adminDelRes.StatusCode);

        var deletedGetRes = await _client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/whatsapp/conversations/{targetDeleteId}", adminToken));
        Assert.Equal(HttpStatusCode.NotFound, deletedGetRes.StatusCode);

        var intactOtherRes = await _client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/whatsapp/conversations/{otherConvId}", adminToken));
        Assert.Equal(HttpStatusCode.OK, intactOtherRes.StatusCode);

        // Cenário 8: Limpar conversas (somente resolvidas/arquivadas, nunca apaga abertas)
        // Arquivar createdConvIds[1], deixar conv6Id ABERTA em WaitingHuman e enviar ambas ao endpoint de cleanup
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/whatsapp/conversations/{otherConvId}/resolve", adminToken))).StatusCode);
        var cleanupRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/whatsapp/conversations/cleanup", adminToken, new
        {
            conversationIds = new[] { otherConvId, conv6Id },
            reason = "Limpeza periódica"
        }));
        Assert.Equal(HttpStatusCode.OK, cleanupRes.StatusCode);
        var cleanupJson = await cleanupRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, cleanupJson.GetProperty("deletedCount").GetInt32());
        Assert.Equal(1, cleanupJson.GetProperty("skippedOpenCount").GetInt32());
        // conv6Id (aberta) continua intacta!
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/whatsapp/conversations/{conv6Id}", adminToken))).StatusCode);

        // Cenário 10: Isolamento multi-tenant entre estabelecimentos + validação de auditoria
        var masterToken = await LoginSaasAsync("master@pitako.com.br", "Master@12345");
        var plansJson = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/master/plans", masterToken))).Content.ReadFromJsonAsync<JsonElement>();
        var planId = plansJson[0].GetProperty("id").GetGuid();

        var custRes = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/master/customers-subscriptions", masterToken, new
        {
            customerName = "Loja Isolada Chat Group",
            documentNumber = "11444777000161",
            billingEmail = "chat.isolada@pitako.com.br",
            phone = "16991234567",
            planId,
            startWithTrial = false
        }));
        Assert.Equal(HttpStatusCode.Created, custRes.StatusCode);
        var custId = (await custRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("customerId").GetGuid();

        var store2Res = await _client.SendAsync(AuthReq(HttpMethod.Post, "/api/v1/store/establishments", masterToken, new
        {
            customerAccountId = custId,
            legalName = "Pizzaria Chat Isolado LTDA",
            tradeName = "Pizzaria Chat Isolado",
            slug = "chat-isolado-loja2",
            cnpj = "22.333.444/0001-81",
            segmentCode = "pizzaria"
        }));
        Assert.Equal(HttpStatusCode.Created, store2Res.StatusCode);
        var store2Id = (await store2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tenant").GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.Created, (await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/master/establishments/{store2Id}/admin-user", masterToken, new
        {
            fullName = "Admin Loja 2",
            email = "admin@chatisolado.com.br",
            password = "Loja2@12345",
            role = 1
        }))).StatusCode);

        var store2Token = await LoginStoreAsync("chat-isolado-loja2", "admin@chatisolado.com.br", "Loja2@12345");

        // Loja 2 não vê NADA da Loja 1 nem consegue acessar/reabrir/excluir conv6Id
        var store2ListJson = await (await _client.SendAsync(AuthReq(HttpMethod.Get, "/api/v1/whatsapp/conversations?tab=all_open&page=1&pageSize=5", store2Token))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, store2ListJson.GetProperty("totalCount").GetInt32());

        Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(AuthReq(HttpMethod.Get, $"/api/v1/whatsapp/conversations/{conv6Id}", store2Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(AuthReq(HttpMethod.Post, $"/api/v1/whatsapp/conversations/{conv6Id}/reopen", store2Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(AuthReq(HttpMethod.Delete, $"/api/v1/whatsapp/conversations/{conv6Id}", store2Token))).StatusCode);

        // Verifica que auditoria de resolução, reabertura, exclusão individual e limpeza foi gravada no banco
        using var scope = _app!.Services.CreateScope();
        var secAuditRepo = scope.ServiceProvider.GetRequiredService<ISecurityAuditRepository>();
        var tenantRepo = scope.ServiceProvider.GetRequiredService<ITenantRepository>();
        var acaiTenant = (await tenantRepo.FindBySlugAsync("acai-demo"))!;
        var audits = await secAuditRepo.ListByTenantAsync(acaiTenant.Id);
        Assert.Contains(audits, a => a.EventType == SecurityEventType.WhatsAppConversationOperation && a.ActionDescription.Contains("arquivada automaticamente"));
        Assert.Contains(audits, a => a.EventType == SecurityEventType.WhatsAppConversationOperation && a.ActionDescription.Contains("reaberta automaticamente"));
        Assert.Contains(audits, a => a.EventType == SecurityEventType.WhatsAppConversationOperation && a.ActionDescription.Contains("Exclusão lógica individual"));
        Assert.Contains(audits, a => a.EventType == SecurityEventType.WhatsAppConversationOperation && a.ActionDescription.Contains("Limpeza em lote"));
    }

    private async Task<string> LoginSaasAsync(string email, string password)
    {
        var res = await _client!.PostAsJsonAsync("/api/v1/auth/login-saas", new { email, password });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
    }
}
