using System.Net;
using System.Text;
using Pitako.Modules.Marketplaces.Domain;
using Pitako.Modules.Marketplaces.Infrastructure.Gateways;
using Xunit;

namespace Pitako.IntegrationTests;

public sealed class IFoodHttpApiClientTests
{
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string PathAndQuery, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : null;
            Requests.Add((request.Method, request.RequestUri?.PathAndQuery ?? string.Empty, body));
            return responder(request, body);
        }
    }

    [Fact]
    public async Task IFoodHttpApiClient_ShouldAuthenticateCacheToken_HydrateOrderWithOptions_AndExecuteActions()
    {
        var oauthCalls = 0;
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            var path = req.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/authentication/v1.0/oauth/token", StringComparison.Ordinal))
            {
                oauthCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"accessToken":"ifood-tok-live-1","expiresIn":3600}""", Encoding.UTF8, "application/json")
                };
            }

            if (path.EndsWith("/merchant/v1.0/merchants", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""[{"id":"11111111-1111-1111-1111-111111111111","name":"Explos\u00e3o A\u00e7a\u00ed (Teste)","status":"AVAILABLE"}]""", Encoding.UTF8, "application/json")
                };
            }

            if (path.EndsWith("/events/v1.0/events:polling", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""[{"id":"evt-if-1","code":"PLC","fullCode":"PLACED","orderId":"ord-if-99","merchantId":"11111111-1111-1111-1111-111111111111","createdAt":"2026-12-06T20:00:00Z"}]""", Encoding.UTF8, "application/json")
                };
            }

            if (path.EndsWith("/order/v1.0/orders/ord-if-99", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                    {
                      "id":"ord-if-99",
                      "displayId":"4501",
                      "orderType":"DELIVERY",
                      "customer":{"name":"Ana Paula","phone":{"number":"0800 710 2020","localizer":"9911"}},
                      "delivery":{"deliveredBy":"IFOOD","deliveryAddress":{"formattedAddress":"Rua das Ac\u00e1cias, 120, Centro","complement":"Apto 2"}},
                      "total":{"deliveryFee":6.50,"benefits":2.00,"orderAmount":38.50},
                      "payments":{"methods":[{"method":"PIX","prepaid":true}]},
                      "items":[{"id":"it-1","externalCode":"ACAI-500","name":"Copo 500ml","quantity":1,"unitPrice":34.00,"totalPrice":34.00,"observations":"Caprichar no leite em p\u00f3","options":[{"name":"Leite Ninho","quantity":2}]}]
                    }
                    """, Encoding.UTF8, "application/json")
                };
            }

            if (path.Contains("/confirm", StringComparison.Ordinal) ||
                path.Contains("/acknowledgment", StringComparison.Ordinal) ||
                path.Contains("/interruptions", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.Accepted)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var clientId = Guid.NewGuid().ToString();
        var api = new IFoodHttpApiClient(() => new HttpClient(handler, disposeHandler: false), "https://ifood.mock.local");

        var merchRes = await api.ListMerchantsAsync(clientId, "secret-xyz");
        Assert.True(merchRes.IsSuccess);
        Assert.Single(merchRes.Value);
        Assert.Equal("Explos\u00e3o A\u00e7a\u00ed (Teste)", merchRes.Value[0].Name);

        var pollRes = await api.PollEventsAsync(clientId, "secret-xyz", ["11111111-1111-1111-1111-111111111111"]);
        Assert.True(pollRes.IsSuccess);
        Assert.Single(pollRes.Value);
        Assert.Equal("PLACED", pollRes.Value[0].FullCode);

        var orderRes = await api.GetOrderDetailsAsync(clientId, "secret-xyz", "ord-if-99");
        Assert.True(orderRes.IsSuccess);
        Assert.Equal("Ana Paula", orderRes.Value.CustomerName);
        Assert.Equal("0800 710 2020 (Localizador: 9911)", orderRes.Value.CustomerPhone);
        Assert.Contains("Rua das Ac\u00e1cias, 120", orderRes.Value.DeliveryAddressSummary);
        Assert.Equal(MarketplaceFulfillmentKind.PartnerDelivery, orderRes.Value.FulfillmentKind);
        Assert.Equal("iFood \u00b7 PIX (Pago Online iFood)", orderRes.Value.PaymentMethodLabel);
        Assert.Single(orderRes.Value.Items);
        Assert.Contains("+ 2x Leite Ninho", orderRes.Value.Items[0].CustomizationSummary);

        var confirmRes = await api.ExecuteOrderStatusTransitionAsync(clientId, "secret-xyz", "ord-if-99", "confirm");
        Assert.True(confirmRes.IsSuccess);

        var ackRes = await api.AcknowledgeEventsAsync(clientId, "secret-xyz", ["evt-if-1"]);
        Assert.True(ackRes.IsSuccess);

        var pauseRes = await api.ToggleMerchantPauseAsync(clientId, "secret-xyz", "11111111-1111-1111-1111-111111111111", true, "Teste pausa");
        Assert.True(pauseRes.IsSuccess);

        // OAuth2 token deve ter sido reutilizado em cache (1 \u00fanica chamada /oauth/token)
        Assert.Equal(1, oauthCalls);
    }
}
