using Pitako.Modules.Marketplaces.Domain;
using Pitako.SharedKernel.Results;

namespace Pitako.Modules.Marketplaces.Application.Abstractions;

public sealed record IFoodMerchantSummary(
    string Id,
    string Name,
    string? CorporateName,
    string? Status);

public sealed record IFoodPolledEvent(
    string Id,
    string Code,
    string FullCode,
    string OrderId,
    string MerchantId,
    DateTimeOffset CreatedAtUtc,
    string RawJson);

public sealed record IFoodOrderHydrationDto(
    string ExternalOrderId,
    string DisplayId,
    MarketplaceFulfillmentKind FulfillmentKind,
    string CustomerName,
    string? CustomerPhone,
    string? DeliveryAddressSummary,
    string? PaymentMethodLabel,
    decimal DeliveryFeeAmount,
    decimal DiscountAmount,
    decimal TotalAmount,
    IReadOnlyList<MarketplaceNormalizedOrderItem> Items,
    string RawJson);

/// <summary>
/// Cliente oficial HTTP para a API Merchant do iFood (OAuth2, Merchants, Polling/Ack, Detalhes e Ciclo de Pedido).
/// </summary>
public interface IIFoodPlatformClient
{
    Task<Result<string>> AuthenticateAsync(string clientId, string clientSecret, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<IFoodMerchantSummary>>> ListMerchantsAsync(string clientId, string clientSecret, CancellationToken cancellationToken = default);
    Task<Result<IFoodMerchantSummary>> GetMerchantByIdAsync(string clientId, string clientSecret, string merchantId, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<IFoodPolledEvent>>> PollEventsAsync(string clientId, string clientSecret, IReadOnlyList<string>? merchantIds = null, CancellationToken cancellationToken = default);
    Task<Result> AcknowledgeEventsAsync(string clientId, string clientSecret, IReadOnlyList<string> eventIds, CancellationToken cancellationToken = default);
    Task<Result<IFoodOrderHydrationDto>> GetOrderDetailsAsync(string clientId, string clientSecret, string orderId, CancellationToken cancellationToken = default);
    Task<Result<string>> ExecuteOrderStatusTransitionAsync(string clientId, string clientSecret, string orderId, string actionName, string? cancellationReason = null, CancellationToken cancellationToken = default);
    Task<Result<string>> ToggleMerchantPauseAsync(string clientId, string clientSecret, string merchantId, bool pauseStore, string? reason = null, CancellationToken cancellationToken = default);
    Task<Result<string>> UpdateCatalogItemStatusOrPriceAsync(string clientId, string clientSecret, string merchantId, string externalCode, bool? available, decimal? price, CancellationToken cancellationToken = default);
}
