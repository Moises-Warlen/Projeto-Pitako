using System.Text.Json;
using System.Text.Json.Nodes;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Orders.Domain;

namespace Pitako.Api.Services;

public sealed record KanbanAutoAcceptConfig(
    bool AutoAcceptKanbanOrders = false,
    bool AutoAcceptIncludeMarketplaces = true,
    string AutoAcceptTargetStatus = "Accepted");

/// <summary>
/// Centraliza leitura, salvamento parcial e aplicação do Aceite Automático no Kanban
/// em todos os canais da loja (Cardápio Digital, WhatsApp, Totem, Mesa QR e Marketplaces/iFood).
/// </summary>
public static class KanbanAutoAcceptHelper
{
    public static async Task<KanbanAutoAcceptConfig> LoadConfigAsync(
        IGlobalSettingRepository settingRepo,
        Guid tenantId,
        CancellationToken ct = default)
    {
        var setting = await settingRepo.FindByKeyAsync($"store_ops:{tenantId:N}", ct);
        if (setting is null || string.IsNullOrWhiteSpace(setting.Value))
            return new KanbanAutoAcceptConfig();

        try
        {
            using var doc = JsonDocument.Parse(setting.Value);
            var root = doc.RootElement;
            var enabled = ReadBool(root, "AutoAcceptKanbanOrders") ?? ReadBool(root, "autoAcceptKanbanOrders") ?? false;
            var includeMp = ReadBool(root, "AutoAcceptIncludeMarketplaces") ?? ReadBool(root, "autoAcceptIncludeMarketplaces") ?? true;
            var target = ReadStr(root, "AutoAcceptTargetStatus") ?? ReadStr(root, "autoAcceptTargetStatus") ?? "Accepted";
            var normalizedTarget = string.Equals(target, "InPreparation", StringComparison.OrdinalIgnoreCase)
                ? "InPreparation"
                : "Accepted";
            return new KanbanAutoAcceptConfig(enabled, includeMp, normalizedTarget);
        }
        catch
        {
            return new KanbanAutoAcceptConfig();
        }
    }

    public static async Task<KanbanAutoAcceptConfig> SavePartialAsync(
        IGlobalSettingRepository settingRepo,
        Guid tenantId,
        bool autoAcceptKanbanOrders,
        bool? autoAcceptIncludeMarketplaces,
        string? autoAcceptTargetStatus,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var key = $"store_ops:{tenantId:N}";
        var existing = await settingRepo.FindByKeyAsync(key, ct);
        var current = await LoadConfigAsync(settingRepo, tenantId, ct);

        var nextIncludeMp = autoAcceptIncludeMarketplaces ?? current.AutoAcceptIncludeMarketplaces;
        var nextTarget = string.IsNullOrWhiteSpace(autoAcceptTargetStatus)
            ? current.AutoAcceptTargetStatus
            : (string.Equals(autoAcceptTargetStatus.Trim(), "InPreparation", StringComparison.OrdinalIgnoreCase)
                ? "InPreparation"
                : "Accepted");

        JsonObject jsonObj;
        try
        {
            jsonObj = existing is not null && !string.IsNullOrWhiteSpace(existing.Value)
                ? (JsonNode.Parse(existing.Value)?.AsObject() ?? new JsonObject())
                : new JsonObject();
        }
        catch
        {
            jsonObj = new JsonObject();
        }

        jsonObj["AutoAcceptKanbanOrders"] = autoAcceptKanbanOrders;
        jsonObj["AutoAcceptIncludeMarketplaces"] = nextIncludeMp;
        jsonObj["AutoAcceptTargetStatus"] = nextTarget;

        var serialized = jsonObj.ToJsonString();
        if (existing is null)
        {
            var created = new GlobalPlatformSetting(Guid.NewGuid(), key, serialized, $"Configurações operacionais tenant {tenantId:N}", true);
            created.SetCreatedAudit(utcNow);
            await settingRepo.AddAsync(created, ct);
        }
        else
        {
            existing.UpdateValue(serialized);
        }

        await settingRepo.SaveChangesAsync(ct);
        return new KanbanAutoAcceptConfig(autoAcceptKanbanOrders, nextIncludeMp, nextTarget);
    }

    public static bool ApplyIfEnabled(
        Order order,
        KanbanAutoAcceptConfig config,
        bool forceAcceptFromBinding,
        Guid? actorUserId,
        string sourceLabel,
        DateTimeOffset utcNow)
    {
        var shouldAccept = order.Channel == OrderChannel.Marketplace
            ? forceAcceptFromBinding || (config.AutoAcceptKanbanOrders && config.AutoAcceptIncludeMarketplaces)
            : config.AutoAcceptKanbanOrders;

        if (!shouldAccept)
            return false;

        var changed = false;
        var reason = $"Aceite automático ({sourceLabel})";
        if (order.Status == OrderStatus.Received)
        {
            var res = order.TransitionTo(OrderStatus.Accepted, actorUserId ?? Guid.Empty, reason, utcNow);
            if (res.IsSuccess) changed = true;
        }

        if (config.AutoAcceptKanbanOrders &&
            string.Equals(config.AutoAcceptTargetStatus, "InPreparation", StringComparison.OrdinalIgnoreCase) &&
            order.Status == OrderStatus.Accepted)
        {
            var prepRes = order.TransitionTo(OrderStatus.InPreparation, actorUserId ?? Guid.Empty, $"{reason} → Em Preparo", utcNow);
            if (prepRes.IsSuccess) changed = true;
        }

        return changed;
    }

    private static bool? ReadBool(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var p)) return null;
        return p.ValueKind == JsonValueKind.True ? true : p.ValueKind == JsonValueKind.False ? false : null;
    }

    private static string? ReadStr(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var p)) return null;
        return p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    }
}
