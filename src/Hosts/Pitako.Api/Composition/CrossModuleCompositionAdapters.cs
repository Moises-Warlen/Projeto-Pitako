using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Pitako.Api.Endpoints;
using Pitako.Api.Realtime;
using Pitako.Api.Services;
using Pitako.Modules.Catalog.Application.Abstractions;
using Pitako.Modules.Catalog.Application.Services;
using Pitako.Modules.Catalog.Domain;
using Pitako.Modules.Coupons.Application.Abstractions;
using Pitako.Modules.DataLifecycle.Application.Abstractions;
using Pitako.Modules.DeliveryLogistics.Application.Abstractions;
using Pitako.Modules.DiningHall.Application.Abstractions;
using Pitako.Modules.Finance.Application.Abstractions;
using Pitako.Modules.Inventory.Application.Abstractions;
using Pitako.Modules.OfflineSync.Application.Abstractions;
using Pitako.Modules.OfflineSync.Domain;
using Pitako.Modules.Orders.Application.Abstractions;
using Pitako.Modules.Orders.Domain;
using Pitako.Modules.Printing.Application.Abstractions;
using Pitako.Modules.Printing.Domain;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.Reports.Application.Abstractions;
using Pitako.Modules.Reports.Domain;
using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Domain;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Api.Composition;

public sealed class SignalRRealtimeNotifiers(IHubContext<PitakoRealtimeHub> hubContext) :
    IOrderRealtimeNotifier,
    ICourierGpsRealtimeNotifier,
    IWaiterCallRealtimeNotifier,
    IInboxRealtimeNotifier
{
    public Task NotifyAsync(OrderRealtimeEvent realtimeEvent, CancellationToken cancellationToken = default) =>
        hubContext.Clients.Group(PitakoRealtimeHub.TenantModuleGroup(realtimeEvent.TenantId, Pitako.Modules.Security.Domain.SystemModules.Orders))
            .SendAsync("orderUpdated", realtimeEvent, cancellationToken);

    public Task NotifyLocationAsync(CourierGpsRealtimeEvent gpsEvent, CancellationToken cancellationToken = default) =>
        hubContext.Clients.Group(PitakoRealtimeHub.TenantModuleGroup(gpsEvent.TenantId, Pitako.Modules.Security.Domain.SystemModules.Delivery))
            .SendAsync("courierGpsUpdated", gpsEvent, cancellationToken);

    public Task NotifyAsync(WaiterCallRealtimeEvent realtimeEvent, CancellationToken cancellationToken = default) =>
        hubContext.Clients.Group(PitakoRealtimeHub.TenantModuleGroup(realtimeEvent.TenantId, Pitako.Modules.Security.Domain.SystemModules.DiningHall))
            .SendAsync("waiterCallUpdated", realtimeEvent, cancellationToken);

    public Task NotifyAsync(InboxRealtimeNotification notification, CancellationToken cancellationToken = default) =>
        hubContext.Clients.Group(PitakoRealtimeHub.TenantModuleGroup(notification.TenantId, Pitako.Modules.Security.Domain.SystemModules.WhatsApp))
            .SendAsync("whatsappInboxUpdated", notification, cancellationToken);
}

public sealed class CatalogSupplyCostLookupAdapter(ISupplyItemRepository supplyRepo) : ICatalogSupplyCostLookup
{
    public async Task<IReadOnlyDictionary<Guid, CatalogSupplyCostInfo>> GetSupplyCostsAsync(
        IEnumerable<Guid> supplyIds,
        CancellationToken cancellationToken = default)
    {
        var supplies = await supplyRepo.FindLookupByIdsAsync(supplyIds, cancellationToken);
        var map = new Dictionary<Guid, CatalogSupplyCostInfo>(supplies.Count);
        foreach (var (id, s) in supplies)
        {
            var unitCost = s.CalculateCostForUsage(1m, s.ContentUnitCode);
            map[id] = new CatalogSupplyCostInfo(
                id,
                s.Name,
                s.ContentUnitCode,
                unitCost.IsSuccess ? unitCost.Value : 0m,
                s.DefaultLossPercent);
        }
        return map;
    }
}

public sealed class TenantStoreBrandingAndPrintAdapter(
    ITenantRepository tenantRepo,
    IStoreVisualIdentityRepository identityRepo) :
    ISelfServiceBrandingProvider,
    IStorePrintIdentityProvider
{
    public async Task<SelfServiceStoreBranding?> GetBrandingAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var tenant = await tenantRepo.FindByIdAsync(tenantId, cancellationToken);
        if (tenant is null)
            return null;

        var visual = await identityRepo.FindByTenantIdForPublicViewAsync(tenantId, cancellationToken);
        var logoRef = !string.IsNullOrWhiteSpace(visual?.PublishedLogoUrl)
            ? visual!.PublishedLogoUrl
            : visual?.DraftLogoUrl;
        return new SelfServiceStoreBranding(
            tenant.Id,
            tenant.TradeName,
            logoRef,
            visual?.PublishedPrimaryColorHex ?? "#1E293B",
            visual?.PublishedSecondaryColorHex ?? "#F8FAFC",
            visual?.PublishedAccentColorHex ?? "#0F766E",
            UsesPitakoBranding: false);
    }

    public async Task<Result<PrintableStoreIdentity>> GetStorePrintIdentityAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var tenant = await tenantRepo.FindByIdAsync(tenantId, cancellationToken);
        if (tenant is null)
            return Result.Failure<PrintableStoreIdentity>(Error.NotFound("Print.TenantNotFound", "Estabelecimento não encontrado."));

        var visual = await identityRepo.FindByTenantIdForPublicViewAsync(tenantId, cancellationToken);
        var logoRef = visual?.PublishedLogoUrl ?? visual?.DraftLogoUrl;

        return PrintableStoreIdentity.Create(
            tenant.Id,
            tenant.TradeName,
            tenant.LegalName,
            tenant.Cnpj.Digits,
            logoRef,
            tenant.Address,
            tenant.ContactPhone);
    }
}

public sealed class SelfServiceOrderDispatcherAdapter(
    IOrderRepository orderRepo,
    IOrderRealtimeNotifier realtimeNotifier,
    CatalogManagementService catalogSvc,
    IInventoryOrderDeductionService inventoryDeduction,
    IGlobalSettingRepository settingRepo,
    IClock clock) : ISelfServiceOrderDispatcher
{
    public async Task<Result<SelfServiceDispatchedOrder>> DispatchAsync(
        SelfServiceOrderDispatchRequest request,
        CancellationToken cancellationToken = default)
    {
        var channel = request.ChannelCode.Contains("TOTEM", StringComparison.OrdinalIgnoreCase)
            ? OrderChannel.SelfServiceTotem
            : OrderChannel.QrCodeTable;

        var catalogStockItems = (!request.IsTestOrder && channel == OrderChannel.SelfServiceTotem)
            ? request.Lines
                .Where(l => l.ProductId.HasValue && l.ProductId.Value != Guid.Empty && l.Quantity > 0)
                .Select(l => (l.ProductId!.Value, (Guid?)null, l.Quantity))
                .ToList()
            : [];

        if (catalogStockItems.Count > 0)
        {
            var stockCheck = await catalogSvc.CheckCatalogStockAvailabilityAsync(catalogStockItems, cancellationToken);
            if (stockCheck.IsFailure)
                return Result.Failure<SelfServiceDispatchedOrder>(stockCheck.Error);
        }

        var cartRes = ShoppingCart.Create(
            request.TenantId,
            $"selfservice-{Guid.NewGuid():N}",
            clock.UtcNow.AddHours(1));
        if (cartRes.IsFailure)
            return Result.Failure<SelfServiceDispatchedOrder>(cartRes.Error);

        var cart = cartRes.Value;
        foreach (var line in request.Lines)
        {
            var kind = line.AcaiCupSizeId.HasValue ? CartItemKind.CustomAcaiCup : CartItemKind.CatalogProduct;
            var addRes = cart.AddItem(
                kind,
                line.ProductId,
                null,
                null,
                line.AcaiCupSizeId,
                null,
                line.ItemTitle,
                line.CustomizationSummary,
                "{}",
                line.UnitPrice,
                line.Quantity,
                false,
                line.CustomerNotes,
                clock.UtcNow,
                forceSeparateLine: true);
            if (addRes.IsFailure)
                return Result.Failure<SelfServiceDispatchedOrder>(addRes.Error);
        }

        var seq = await orderRepo.CountAllAsync(cancellationToken) + 1;
        var mode = request.FulfillmentModeCode.Equals("PICKUP", StringComparison.OrdinalIgnoreCase)
            || request.FulfillmentModeCode.Equals("CounterPickup", StringComparison.OrdinalIgnoreCase)
            ? FulfillmentMode.CounterPickup
            : request.FulfillmentModeCode.Equals("Delivery", StringComparison.OrdinalIgnoreCase)
                ? FulfillmentMode.Delivery
                : FulfillmentMode.DineIn;

        var orderNumber = request.IsTestOrder ? $"TESTE-SS-{seq:D4}" : $"SS-{seq:D5}";
        var orderRes = Order.CreateFromCart(
            cart,
            orderNumber,
            channel,
            mode,
            request.CustomerName,
            null,
            request.ReferenceTag,
            Money.Zero(),
            Money.Zero(),
            Money.Zero(),
            null,
            request.StoreUnitId,
            null,
            $"ss-{request.ChannelCode}-{request.PickupCallCode ?? "SS"}-{Guid.NewGuid():N}",
            clock.UtcNow,
            request.PaymentMethodLabel);
        if (orderRes.IsFailure)
            return Result.Failure<SelfServiceDispatchedOrder>(orderRes.Error);

        var order = orderRes.Value;
        if (request.ConfirmPaymentImmediately)
        {
            order.ConfirmPayment(Guid.Empty, $"Pagamento confirmado no {request.ChannelCode} ({request.PaymentMethodLabel ?? "Online"})", clock.UtcNow);
        }

        var holdForOnlinePayment = false;
        if (channel == OrderChannel.SelfServiceTotem &&
            !request.ConfirmPaymentImmediately &&
            !request.IsTestOrder &&
            !order.IsPaymentConfirmed &&
            !string.Equals(request.PaymentMethodLabel, "Pagar no Caixa", StringComparison.OrdinalIgnoreCase))
        {
            var requirePrepay = true;
            var hasMpToken = false;
            var opsRow = await settingRepo.FindByKeyAsync($"store_ops:{request.TenantId:N}", cancellationToken);
            if (opsRow is not null && !string.IsNullOrWhiteSpace(opsRow.Value))
            {
                try
                {
                    using var doc = JsonDocument.Parse(opsRow.Value);
                    if (doc.RootElement.TryGetProperty("requirePaymentBeforeKitchenForOnlineOrders", out var reqEl) &&
                        (reqEl.ValueKind == JsonValueKind.True || reqEl.ValueKind == JsonValueKind.False))
                    {
                        requirePrepay = reqEl.GetBoolean();
                    }
                    if (doc.RootElement.TryGetProperty("mercadoPagoAccessTokenEncrypted", out var tokEl) &&
                        tokEl.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(tokEl.GetString()))
                    {
                        hasMpToken = true;
                    }
                }
                catch { }
            }
            holdForOnlinePayment = requirePrepay && hasMpToken;
        }

        if (!holdForOnlinePayment)
        {
            var autoAcceptCfg = await KanbanAutoAcceptHelper.LoadConfigAsync(settingRepo, request.TenantId, cancellationToken);
            KanbanAutoAcceptHelper.ApplyIfEnabled(
                order,
                autoAcceptCfg,
                forceAcceptFromBinding: false,
                actorUserId: Guid.Empty,
                sourceLabel: request.ChannelCode,
                utcNow: clock.UtcNow);
        }

        await orderRepo.AddAsync(order, cancellationToken);
        await orderRepo.SaveChangesAsync(cancellationToken);

        if (holdForOnlinePayment)
        {
            var gateKey = $"mp_order_gate:{request.TenantId:N}:{order.Id:N}";
            var gateJson = JsonSerializer.Serialize(new PitakoMercadoPagoService.OrderPaymentGateState
            {
                AwaitingPayment = true,
                PaymentMethod = request.PaymentMethodLabel,
                Amount = order.TotalAmount.Amount,
                UpdatedAtUtc = clock.UtcNow
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

            var gateRec = await settingRepo.FindByKeyAsync(gateKey, cancellationToken);
            if (gateRec is null)
            {
                var g = new Pitako.Modules.MasterPanel.Domain.GlobalPlatformSetting(
                    Guid.NewGuid(), gateKey, gateJson, $"Trava pgto online Totem {order.OrderNumber}", true);
                g.SetCreatedAudit(clock.UtcNow);
                await settingRepo.AddAsync(g, cancellationToken);
            }
            else
            {
                gateRec.UpdateValue(gateJson);
            }
            await settingRepo.SaveChangesAsync(cancellationToken);
        }

        // Para pedidos de Totem (autoatendimento direto), baixa estoque de catálogo e ficha técnica imediatamente.
        // Mesa QR baixa no fechamento da comanda do Salão evitando dupla dedução.
        if (!request.IsTestOrder && channel == OrderChannel.SelfServiceTotem && catalogStockItems.Count > 0)
        {
            await catalogSvc.ValidateAndDecrementCatalogStockAsync(catalogStockItems, cancellationToken);

            var stockLines = catalogStockItems
                .GroupBy(x => x.Item1)
                .Select(g => new OrderStockLineInput(g.Key, g.Sum(x => x.Quantity)))
                .ToList();
            var syncActor = User.CreateEstablishmentUser(
                request.TenantId,
                "Autoatendimento Totem",
                $"totem-sync-{request.TenantId:N}@pitako.local",
                "TotemSync!2026",
                EstablishmentRole.Manager).Value;

            await inventoryDeduction.DeductForOrderSaleAsync(
                syncActor,
                order.Id,
                order.OrderNumber,
                stockLines,
                cancellationToken);

            var soldCounts = catalogStockItems
                .GroupBy(x => x.Item1)
                .Select(g => new PitakoOperationsEndpoints.PdvSoldProductCountReq(g.Key, g.Sum(x => x.Quantity), null))
                .ToList();
            await PitakoOperationsEndpoints.PdvSalesRankingHelper.IncrementCountsAsync(
                settingRepo,
                request.TenantId,
                soldCounts,
                clock.UtcNow,
                cancellationToken);
        }

        if (!holdForOnlinePayment)
        {
            await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(
                order.TenantId,
                order.Id,
                order.OrderNumber,
                "OrderPlaced",
                order.Status,
                clock.UtcNow), cancellationToken);
        }

        return Result.Success(new SelfServiceDispatchedOrder(order.Id, order.OrderNumber));
    }
}

public sealed class TenantKnowledgeProviderAdapter(
    ITenantRepository tenantRepo,
    ICategoryRepository categoryRepo,
    IProductRepository productRepo,
    ICouponRepository couponRepo,
    IOrderRepository orderRepo) : ITenantKnowledgeProvider
{
    public async Task<GroundedTenantKnowledgeSnapshot?> GetSnapshotForCustomerAsync(
        Guid tenantId,
        string customerPhone,
        CancellationToken cancellationToken = default)
    {
        var tenant = await tenantRepo.FindByIdAsync(tenantId, cancellationToken);
        if (tenant is null)
            return null;

        var categories = (await categoryRepo.ListOrderedAsync(cancellationToken)).ToDictionary(c => c.Id, c => c.Name);
        var products = await productRepo.ListAllOrderedAsync(cancellationToken);
        var coupons = await couponRepo.ListAllAsync(cancellationToken);
        var orders = await orderRepo.ListKanbanActiveAsync(cancellationToken);

        var menuItems = products.Select(p => new GroundedMenuItem(
            p.Name,
            p.BasePrice.Amount,
            p.Status == CatalogItemStatus.Active,
            categories.TryGetValue(p.CategoryId, out var catName) ? catName : null)).ToList();

        var activeCoupons = coupons.Where(c => c.IsActive).Select(c => c.Code).ToList();
        var normalizedDigits = new string((customerPhone ?? string.Empty).Where(char.IsDigit).ToArray());
        var lastOrder = orders
            .Where(o => !string.IsNullOrWhiteSpace(o.CustomerPhone) &&
                        new string(o.CustomerPhone.Where(char.IsDigit).ToArray()) == normalizedDigits)
            .OrderByDescending(o => o.PlacedAtUtc)
            .FirstOrDefault();

        return new GroundedTenantKnowledgeSnapshot(
            tenant.Id,
            tenant.TradeName,
            "Consulte o horário atualizado na loja",
            $"/loja/{tenant.Slug}",
            menuItems,
            activeCoupons,
            lastOrder is null
                ? null
                : new GroundedOrderFact(lastOrder.OrderNumber, lastOrder.Status.ToString(), lastOrder.TotalAmount.Amount));
    }
}

public sealed class MultiModuleReportDataAggregator(
    ITenantRepository tenantRepo,
    IOrderRepository orderRepo,
    IFinancialEntryRepository financeRepo,
    IStockBalanceRepository stockRepo,
    ISupplyItemRepository supplyRepo,
    IClock clock) : IReportDataAggregator
{
    public async Task<Result<ReportDataset>> BuildDatasetAsync(
        Guid tenantId,
        ReportQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var tenant = await tenantRepo.FindByIdAsync(tenantId, cancellationToken);
        if (tenant is null)
            return Result.Failure<ReportDataset>(Error.NotFound("Report.TenantNotFound", "Estabelecimento não encontrado."));

        var now = clock.UtcNow;

        if (filter.Category == ReportCategory.InventoryValuationAndLowStock)
        {
            var stocks = await stockRepo.ListAllWithLotsAsync(cancellationToken);
            var supplies = await supplyRepo.FindLookupByIdsAsync(stocks.Select(s => s.SupplyItemId), cancellationToken);

            var columns = new[] { "Insumo", "Saldo", "Mínimo", "Situação" };
            var rows = stocks.Select(s =>
            {
                var name = supplies.TryGetValue(s.SupplyItemId, out var sup) ? sup.Name : s.SupplyItemId.ToString();
                var minQty = s.MinimumStockQuantity;
                var status = s.QuantityOnHand <= minQty ? "ABAIXO_MINIMO" : "OK";
                return (IReadOnlyList<string>)[name, s.QuantityOnHand.ToString("0.###"), minQty.ToString("0.###"), status];
            }).ToList();

            var lowStockCount = rows.Count(r => r[3] == "ABAIXO_MINIMO");
            return ReportDataset.Create(
                tenant.Id,
                filter.Category,
                "Estoque e Itens Abaixo do Mínimo",
                tenant.TradeName,
                tenant.Cnpj.Digits,
                filter.PeriodStartUtc,
                filter.PeriodEndUtc,
                now,
                columns,
                rows,
                new Dictionary<string, decimal> { ["TotalInsumos"] = rows.Count, ["ItensAbaixoMinimo"] = lowStockCount });
        }

        var orders = await orderRepo.ListKanbanActiveAsync(cancellationToken);
        var entries = await financeRepo.ListAllInPeriodAsync(filter.PeriodStartUtc, filter.PeriodEndUtc, cancellationToken);

        var orderColumns = new[] { "Pedido", "Canal", "Status", "ValorTotal", "DataUtc" };
        var orderRows = orders
            .Where(o => o.PlacedAtUtc >= filter.PeriodStartUtc && o.PlacedAtUtc <= filter.PeriodEndUtc)
            .Select(o => (IReadOnlyList<string>)
            [
                o.OrderNumber,
                o.Channel.ToString(),
                o.Status.ToString(),
                o.TotalAmount.Amount.ToString("0.00"),
                o.PlacedAtUtc.ToString("yyyy-MM-dd HH:mm")
            ])
            .ToList();

        var totalOrders = orders.Sum(o => o.TotalAmount.Amount);
        var receivables = entries.Where(e => e.Kind == Modules.Finance.Domain.FinancialEntryKind.Receivable).Sum(e => e.OriginalAmount.Amount);
        var payables = entries.Where(e => e.Kind == Modules.Finance.Domain.FinancialEntryKind.Payable).Sum(e => e.OriginalAmount.Amount);

        return ReportDataset.Create(
            tenant.Id,
            filter.Category,
            $"Relatório Operacional — {filter.Category}",
            tenant.TradeName,
            tenant.Cnpj.Digits,
            filter.PeriodStartUtc,
            filter.PeriodEndUtc,
            now,
            orderColumns,
            orderRows,
            new Dictionary<string, decimal>
            {
                ["TotalPedidosAtivos"] = totalOrders,
                ["TotalReceberPeriodo"] = receivables,
                ["TotalPagarPeriodo"] = payables
            });
    }
}

public sealed class MultiModuleTenantDataLifecycleGateway(
    ICategoryRepository categoryRepo,
    IProductRepository productRepo,
    IOrderRepository orderRepo,
    ITenantRepository tenantRepo,
    IClock clock) : ITenantDataLifecycleGateway
{
    public async Task<Result<int>> ImportMigratedCatalogItemsAsync(
        Guid tenantId,
        IReadOnlyList<MigratedCatalogItemInput> items,
        CancellationToken cancellationToken = default)
    {
        var existingCats = (await categoryRepo.ListOrderedAsync(cancellationToken))
            .ToDictionary(c => c.Name.Trim().ToUpperInvariant(), c => c);

        var importedCount = 0;
        var nextOrder = existingCats.Count + 1;

        foreach (var item in items)
        {
            var catKey = item.CategoryName.Trim().ToUpperInvariant();
            if (!existingCats.TryGetValue(catKey, out var category))
            {
                var catRes = Category.Create(tenantId, item.CategoryName.Trim(), null, null, nextOrder++);
                if (catRes.IsFailure)
                    return Result.Failure<int>(catRes.Error);

                category = catRes.Value;
                await categoryRepo.AddAsync(category, cancellationToken);
                existingCats[catKey] = category;
            }

            var priceRes = Money.Create(item.UnitPriceAmount);
            if (priceRes.IsFailure)
                return Result.Failure<int>(priceRes.Error);

            var prodRes = Product.Create(
                tenantId,
                category.Id,
                item.ItemTitle,
                priceRes.Value,
                item.Description,
                item.ExternalSku,
                ProductSaleMode.Unit,
                false,
                importedCount + 1);
            if (prodRes.IsFailure)
                return Result.Failure<int>(prodRes.Error);

            await productRepo.AddAsync(prodRes.Value, cancellationToken);
            importedCount++;
        }

        await categoryRepo.SaveChangesAsync(cancellationToken);
        await productRepo.SaveChangesAsync(cancellationToken);
        return Result.Success(importedCount);
    }

    public async Task<Result<TenantBackupBundle>> ExtractTenantBackupAsync(
        Guid tenantId,
        bool includeCatalog,
        bool includeOrders,
        bool includeCustomers,
        CancellationToken cancellationToken = default)
    {
        var tenant = await tenantRepo.FindByIdAsync(tenantId, cancellationToken);
        if (tenant is null)
            return Result.Failure<TenantBackupBundle>(Error.NotFound("Backup.TenantNotFound", "Estabelecimento não localizado."));

        var categories = includeCatalog ? await categoryRepo.ListOrderedAsync(cancellationToken) : [];
        var products = includeCatalog ? await productRepo.ListAllOrderedAsync(cancellationToken) : [];
        var orders = includeOrders ? await orderRepo.ListKanbanActiveAsync(cancellationToken) : [];

        var json = JsonSerializer.Serialize(new
        {
            tenantId,
            tenantTradeName = tenant.TradeName,
            categories = categories.Select(c => new { c.Id, c.Name, c.DisplayOrder }),
            products = products.Select(p => new { p.Id, p.CategoryId, p.Name, Price = p.BasePrice.Amount, p.Sku }),
            ordersCount = orders.Count,
            customersIncluded = includeCustomers
        });

        return Result.Success(new TenantBackupBundle(
            tenantId,
            clock.UtcNow,
            includeCatalog,
            includeOrders,
            includeCustomers,
            json));
    }

    public async Task<Result> RestoreTenantBackupAsync(
        Guid tenantId,
        TenantBackupBundle bundle,
        CancellationToken cancellationToken = default)
    {
        if (bundle.TenantId != tenantId)
            return Result.Failure(Error.Forbidden("Backup.CrossTenantRestoreForbidden", "Backup não pertence ao estabelecimento ativo."));

        if (string.IsNullOrWhiteSpace(bundle.DataPayloadJson))
            return Result.Failure(Error.Validation("Backup.EmptyPayload", "Arquivo de backup não contém payload JSON válido."));

        try
        {
            using var doc = JsonDocument.Parse(bundle.DataPayloadJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("tenantId", out var tidProp) &&
                tidProp.ValueKind == JsonValueKind.String &&
                Guid.TryParse(tidProp.GetString(), out var payloadTenantId) &&
                payloadTenantId != tenantId)
            {
                return Result.Failure(Error.Forbidden("Backup.CrossTenantRestoreForbidden", "Payload do backup pertence a outro estabelecimento."));
            }

            if (bundle.IncludesCatalog && root.TryGetProperty("categories", out var catsEl) && catsEl.ValueKind == JsonValueKind.Array)
            {
                var existingCats = (await categoryRepo.ListOrderedAsync(cancellationToken))
                    .ToDictionary(c => c.Name.Trim().ToUpperInvariant(), c => c);
                var existingById = existingCats.Values.ToDictionary(c => c.Id, c => c);
                var restoredCatIdMap = new Dictionary<Guid, Guid>();

                foreach (var cEl in catsEl.EnumerateArray())
                {
                    var name = cEl.TryGetProperty("Name", out var np) ? np.GetString() : (cEl.TryGetProperty("name", out var np2) ? np2.GetString() : null);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var order = cEl.TryGetProperty("DisplayOrder", out var dp) && dp.TryGetInt32(out var ord) ? ord : 0;
                    Guid.TryParse(cEl.TryGetProperty("Id", out var idp) ? idp.GetString() : null, out var srcCatId);

                    var key = name.Trim().ToUpperInvariant();
                    if ((srcCatId != Guid.Empty && existingById.TryGetValue(srcCatId, out var cat)) ||
                        existingCats.TryGetValue(key, out cat))
                    {
                        if (srcCatId != Guid.Empty) restoredCatIdMap[srcCatId] = cat.Id;
                        continue;
                    }

                    var catRes = Category.Create(tenantId, name.Trim(), null, null, order);
                    if (catRes.IsSuccess)
                    {
                        await categoryRepo.AddAsync(catRes.Value, cancellationToken);
                        existingCats[key] = catRes.Value;
                        if (srcCatId != Guid.Empty) restoredCatIdMap[srcCatId] = catRes.Value.Id;
                    }
                }
                await categoryRepo.SaveChangesAsync(cancellationToken);

                if (root.TryGetProperty("products", out var prodsEl) && prodsEl.ValueKind == JsonValueKind.Array)
                {
                    var existingProds = (await productRepo.ListAllOrderedAsync(cancellationToken))
                        .ToDictionary(p => p.Name.Trim().ToUpperInvariant(), p => p);
                    foreach (var pEl in prodsEl.EnumerateArray())
                    {
                        var pName = pEl.TryGetProperty("Name", out var np) ? np.GetString() : (pEl.TryGetProperty("name", out var np2) ? np2.GetString() : null);
                        if (string.IsNullOrWhiteSpace(pName) || existingProds.ContainsKey(pName.Trim().ToUpperInvariant()))
                            continue;

                        Guid.TryParse(pEl.TryGetProperty("CategoryId", out var cp) ? cp.GetString() : null, out var srcCatId);
                        var targetCatId = restoredCatIdMap.TryGetValue(srcCatId, out var mappedId)
                            ? mappedId
                            : (existingCats.Values.FirstOrDefault()?.Id ?? Guid.Empty);
                        if (targetCatId == Guid.Empty) continue;

                        var price = pEl.TryGetProperty("Price", out var pp) && pp.TryGetDecimal(out var dec) ? dec : 0m;
                        var sku = pEl.TryGetProperty("Sku", out var sp) ? sp.GetString() : null;
                        var moneyRes = Money.Create(Math.Max(0m, price));
                        if (moneyRes.IsFailure) continue;

                        var prodRes = Product.Create(tenantId, targetCatId, pName.Trim(), moneyRes.Value, null, sku, ProductSaleMode.Unit, false, existingProds.Count + 1);
                        if (prodRes.IsSuccess)
                        {
                            await productRepo.AddAsync(prodRes.Value, cancellationToken);
                            existingProds[pName.Trim().ToUpperInvariant()] = prodRes.Value;
                        }
                    }
                    await productRepo.SaveChangesAsync(cancellationToken);
                }
            }
        }
        catch (JsonException)
        {
            return Result.Failure(Error.Validation("Backup.InvalidJson", "Payload JSON do backup está corrompido."));
        }

        return Result.Success();
    }

    public async Task<Result<string>> ExportSubjectPortabilityJsonAsync(
        Guid tenantId,
        string subjectIdentifier,
        CancellationToken cancellationToken = default)
    {
        var orders = await orderRepo.ListBySubjectTrackedAsync(subjectIdentifier, cancellationToken);
        var normalized = subjectIdentifier.Trim();
        var matched = orders
            .Select(o => new { o.OrderNumber, o.PlacedAtUtc, Total = o.TotalAmount.Amount, o.Status })
            .ToList();

        var json = JsonSerializer.Serialize(new
        {
            tenantId,
            subjectIdentifier = normalized,
            exportedAtUtc = clock.UtcNow,
            orders = matched
        });
        return Result.Success(json);
    }

    public async Task<Result<int>> AnonymizeSubjectPiiAsync(
        Guid tenantId,
        string subjectIdentifier,
        string anonymousToken,
        CancellationToken cancellationToken = default)
    {
        var normalized = subjectIdentifier.Trim();
        var orders = await orderRepo.ListBySubjectTrackedAsync(normalized, cancellationToken);
        var affected = 0;
        foreach (var order in orders)
        {
            order.AnonymizeCustomerPii(anonymousToken);
            affected++;
        }

        if (affected > 0)
            await orderRepo.SaveChangesAsync(cancellationToken);

        return Result.Success(affected);
    }
}

public sealed class OfflineOperationServerApplierAdapter(
    IOfflineTerminalRepository terminalRepo,
    IClock clock) : IOfflineOperationServerApplier
{
    public async Task<OfflineApplyResult> ApplyAsync(
        Guid tenantId,
        OfflineSyncOperation operation,
        bool forceOnConflict,
        CancellationToken cancellationToken = default)
    {
        var terminal = await terminalRepo.FindByIdAsync(operation.OfflineTerminalId, cancellationToken);
        if (terminal is not null &&
            operation.CatalogSnapshotVersionUsed < terminal.CatalogSnapshotVersion &&
            !forceOnConflict)
        {
            return new OfflineApplyResult(
                OfflineApplyOutcomeKind.Conflict,
                null,
                $"Snapshot de catálogo v{operation.CatalogSnapshotVersionUsed} desatualizado frente à versão v{terminal.CatalogSnapshotVersion}.");
        }

        if (string.IsNullOrWhiteSpace(operation.PayloadJson))
        {
            return new OfflineApplyResult(
                OfflineApplyOutcomeKind.ValidationRejected,
                null,
                "Payload offline vazio.");
        }

        _ = clock.UtcNow;
        return new OfflineApplyResult(
            OfflineApplyOutcomeKind.Applied,
            operation.Id,
            forceOnConflict ? "Aplicado com resolução auditada." : "Sincronizado no servidor.");
    }
}

/// <summary>
/// Adaptador temporário no host que desativa a baixa automática de estoque na criação e cancelamento de pedidos.
/// </summary>
public sealed class DisabledInventoryOrderDeductionAdapter : IInventoryOrderDeductionService
{
    public Task<Result<StockOrderDeductionSummary>> DeductForOrderSaleAsync(
        User actor,
        Guid orderId,
        string orderReferenceLabel,
        IEnumerable<OrderStockLineInput> orderLines,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Result<StockOrderDeductionSummary>.Success(new StockOrderDeductionSummary(0, 0)));

    public Task<Result<int>> ReverseOrderDeductionAsync(
        User actor,
        Guid orderId,
        string reason,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Result<int>.Success(0));
}

/// <summary>
/// Aplica o limite de sessões simultâneas definido no plano comercial do estabelecimento contratante.
/// </summary>
public sealed class CommercialPlanSessionQuotaPolicy(
    ITenantRepository tenantRepo,
    ISubscriptionRepository subscriptionRepo,
    ICommercialPlanRepository planRepo) : ISessionQuotaPolicy
{
    public async Task<int?> GetMaxConcurrentSessionsAsync(User user, CancellationToken cancellationToken = default)
    {
        if (user.Scope != UserScope.Establishment || !user.TenantId.HasValue)
            return null;

        var tenant = await tenantRepo.FindByIdAsync(user.TenantId.Value, cancellationToken);
        if (tenant?.CustomerAccountId is null)
            return null;

        var sub = await subscriptionRepo.FindLatestByCustomerIdAsync(tenant.CustomerAccountId.Value, cancellationToken);
        if (sub is null)
            return null;

        var plan = await planRepo.FindByIdAsync(sub.PlanId, cancellationToken);
        if (plan is null || plan.ConcurrentSessionsLimit.IsUnlimited)
            return null;

        return plan.ConcurrentSessionsLimit.MaxAllowed;
    }
}
