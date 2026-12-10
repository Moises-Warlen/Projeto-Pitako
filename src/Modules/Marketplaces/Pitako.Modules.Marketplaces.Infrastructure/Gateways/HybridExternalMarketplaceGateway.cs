using System.Text.Json;
using Pitako.Modules.Marketplaces.Application.Abstractions;
using Pitako.Modules.Marketplaces.Domain;
using Pitako.SharedKernel.Results;

namespace Pitako.Modules.Marketplaces.Infrastructure.Gateways;

/// <summary>
/// Gateway híbrido oficial de Marketplaces:
/// executa chamadas HTTP reais para iFood quando há Client ID UUID + Client Secret válidos configurados,
/// preservando o comportamento explícito de indisponibilidade para credenciais sintéticas ou provedores sem API externa configurada.
/// </summary>
public sealed class HybridExternalMarketplaceGateway(
    IIFoodPlatformClient ifoodClient,
    ISecretProtector secretProtector) : IMarketplaceRemoteGateway
{
    private readonly UnavailableExternalMarketplaceGateway _unavailableFallback = new();

    public async Task<Result<string>> ExecuteRemoteActionAsync(
        MarketplacePartnerAccount account,
        MarketplaceStoreBinding binding,
        MarketplaceActionKind action,
        string? targetExternalId,
        string payloadJson,
        CancellationToken cancellationToken = default)
    {
        if (binding.Provider != MarketplaceProvider.IFood || !Guid.TryParse(account.ClientOrMerchantIdentifier.Trim(), out _))
        {
            return await _unavailableFallback.ExecuteRemoteActionAsync(
                account, binding, action, targetExternalId, payloadJson, cancellationToken);
        }

        string clientSecret;
        try
        {
            clientSecret = secretProtector.Unprotect(account.EncryptedCredentialsBlob);
        }
        catch
        {
            clientSecret = string.Empty;
        }

        if (string.IsNullOrWhiteSpace(clientSecret))
        {
            return await _unavailableFallback.ExecuteRemoteActionAsync(
                account, binding, action, targetExternalId, payloadJson, cancellationToken);
        }

        var clientId = account.ClientOrMerchantIdentifier.Trim();
        switch (action)
        {
            case MarketplaceActionKind.ConfirmOrder:
                return await ifoodClient.ExecuteOrderStatusTransitionAsync(
                    clientId, clientSecret, targetExternalId ?? string.Empty, "confirm", null, cancellationToken);

            case MarketplaceActionKind.DispatchOrder:
                return await ifoodClient.ExecuteOrderStatusTransitionAsync(
                    clientId, clientSecret, targetExternalId ?? string.Empty, "dispatch", null, cancellationToken);

            case MarketplaceActionKind.CancelOrder:
                return await ifoodClient.ExecuteOrderStatusTransitionAsync(
                    clientId, clientSecret, targetExternalId ?? string.Empty, "requestCancellation", ExtractString(payloadJson, "reason"), cancellationToken);

            case MarketplaceActionKind.ToggleStoreOpenClose:
                var pause = ExtractBoolOrFallback(payloadJson, "pauseStore", "paused", defaultValue: false);
                var reason = ExtractString(payloadJson, "reason");
                return await ifoodClient.ToggleMerchantPauseAsync(
                    clientId, clientSecret, binding.ExternalMerchantId, pause, reason, cancellationToken);

            case MarketplaceActionKind.ToggleItemAvailability:
                var available = HasJsonProperty(payloadJson, "available")
                    ? ExtractBool(payloadJson, "available")
                    : !ExtractBool(payloadJson, "paused");
                return await ifoodClient.UpdateCatalogItemStatusOrPriceAsync(
                    clientId, clientSecret, binding.ExternalMerchantId, targetExternalId ?? string.Empty, available, null, cancellationToken);

            case MarketplaceActionKind.SyncItemPrice:
                var price = ExtractDecimal(payloadJson, "price");
                return await ifoodClient.UpdateCatalogItemStatusOrPriceAsync(
                    clientId, clientSecret, binding.ExternalMerchantId, targetExternalId ?? string.Empty, null, price, cancellationToken);

            default:
                return await _unavailableFallback.ExecuteRemoteActionAsync(
                    account, binding, action, targetExternalId, payloadJson, cancellationToken);
        }
    }

    private static bool HasJsonProperty(string json, string key)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(key, out _);
        }
        catch { return false; }
    }

    private static bool ExtractBoolOrFallback(string json, string primaryKey, string fallbackKey, bool defaultValue) =>
        HasJsonProperty(json, primaryKey)
            ? ExtractBool(json, primaryKey)
            : (HasJsonProperty(json, fallbackKey) ? ExtractBool(json, fallbackKey) : defaultValue);

    private static bool ExtractBool(string json, string key)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(key, out var p))
                return p.ValueKind == JsonValueKind.True;
        }
        catch { }
        return false;
    }

    private static decimal? ExtractDecimal(string json, string key)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(key, out var p) && p.TryGetDecimal(out var dec))
                return dec;
        }
        catch { }
        return null;
    }

    private static string? ExtractString(string json, string key)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String)
                return p.GetString();
        }
        catch { }
        return null;
    }
}
