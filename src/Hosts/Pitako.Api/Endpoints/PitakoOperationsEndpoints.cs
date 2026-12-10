using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pitako.Api.Security;
using Pitako.Api.Services;
using Pitako.Modules.AcaiBuilder.Domain;
using Pitako.Modules.Catalog.Application.Abstractions;
using Pitako.Modules.Catalog.Application.Services;
using Pitako.Modules.Catalog.Domain;
using Pitako.Modules.DeliveryLogistics.Application.Abstractions;
using Pitako.Modules.DeliveryLogistics.Application.Services;
using Pitako.Modules.DeliveryLogistics.Domain;
using Pitako.Modules.DiningHall.Application.Abstractions;
using Pitako.Modules.DiningHall.Application.Services;
using Pitako.Modules.DiningHall.Domain;
using Pitako.Modules.Finance.Application.Abstractions;
using Pitako.Modules.Finance.Domain;
using Pitako.Modules.Inventory.Application.Abstractions;
using Pitako.Modules.Inventory.Application.Services;
using Pitako.Modules.Marketplaces.Application.Abstractions;
using Pitako.Modules.Marketplaces.Application.Services;
using Pitako.Modules.Marketplaces.Domain;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Orders.Application.Abstractions;
using Pitako.Modules.Orders.Application.Services;
using Pitako.Modules.Orders.Domain;
using Pitako.Modules.PdvCashier.Application.Abstractions;
using Pitako.Modules.PdvCashier.Application.Services;
using Pitako.Modules.PdvCashier.Domain;
using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Application.Services;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Domain;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Application.Services;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Api.Endpoints;

public static class PitakoOperationsEndpoints
{
    public static void MapOperationalExtensions(RouteGroupBuilder v1)
    {
        MapTotemEndpoints(v1);
        MapDiningExtendedEndpoints(v1);
        MapFinanceExtendedEndpoints(v1);
        MapPdvExtendedEndpoints(v1);
        MapOrdersPixAndDeliveryRouteEndpoints(v1);
        MapMarketplacesExtendedEndpoints(v1);
        MapPaymentGatewayAndPointEndpoints(v1);
    }

    private static void MapTotemEndpoints(RouteGroupBuilder v1)
    {
        var totem = v1.MapGroup("/totem");

        totem.MapGet("/terminals", async (ApiSecurityGuard guard, ITotemTerminalRepository repo, HttpContext http, CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null) return err;
            var list = await repo.ListAllAsync(ct);
            return Results.Ok(list.Select(t => new
            {
                t.Id,
                t.TerminalCode,
                t.DisplayName,
                status = t.Status.ToString(),
                defaultChoice = t.DefaultFulfillmentChoice.ToString(),
                t.IdleTimeoutSeconds,
                t.LastHeartbeatUtc
            }));
        });

        totem.MapPost("/terminals", async (RegisterTotemReq req, ApiSecurityGuard guard, TotemSelfServiceService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null) return err;
            return ToHttp(await svc.RegisterTerminalAsync(user!, req.TerminalCode, req.DisplayName, req.DefaultChoice, req.RequireCustomerName, req.RequireTableOrPagerNumber, req.IdleTimeoutSeconds, null, ct), StatusCodes.Status201Created);
        });

        var pubTotem = v1.MapGroup("/public/totem/{slug}").RequireRateLimiting("public-interactive");

        pubTotem.MapPost("/start", async (
            string slug,
            StartTotemSessionReq req,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            ITotemTerminalRepository terminalRepo,
            TotemSelfServiceService svc,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou inativo no momento."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);

            var terminals = await terminalRepo.ListAllAsync(ct);
            var targetTerminal = !string.IsNullOrWhiteSpace(req.TerminalCode)
                ? terminals.FirstOrDefault(t => t.TerminalCode.Equals(req.TerminalCode.Trim(), StringComparison.OrdinalIgnoreCase))
                : terminals.FirstOrDefault(t => t.Status == TotemTerminalStatus.Active) ?? terminals.FirstOrDefault();

            if (targetTerminal is null)
            {
                var actor = User.CreateEstablishmentUser(tenant.Id, "Totem Auto", $"totem@{tenant.Slug}.local", "TotemAuto!2026", EstablishmentRole.Administrator).Value;
                var reg = await svc.RegisterTerminalAsync(actor, "TOTEM-01", "Totem Salão Principal", TotemFulfillmentChoice.CounterPickup, false, false, 120, null, ct);
                if (reg.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(reg.Error);
                targetTerminal = reg.Value;
            }

            var res = await svc.StartSessionAsync(targetTerminal.TerminalCode, req.Choice, req.CustomerName, req.PagerOrTableTag, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            return Results.Created($"/api/v1/public/totem/{slug}/sessions/{res.Value.Session.SessionToken}", new
            {
                sessionToken = res.Value.Session.SessionToken,
                fulfillmentChoice = res.Value.Session.FulfillmentChoice.ToString(),
                idleTimeoutSeconds = res.Value.Terminal.IdleTimeoutSeconds,
                terminalCode = res.Value.Terminal.TerminalCode,
                storeBranding = res.Value.StoreBranding
            });
        });

        pubTotem.MapPost("/sessions/{sessionToken}/items", async (
            string slug,
            string sessionToken,
            PublicAddCartItemReq req,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            TotemSelfServiceService svc,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou inativo no momento."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);

            Result<TotemOrderSession> res;
            if ((req.Kind ?? "catalog").Equals("acai", StringComparison.OrdinalIgnoreCase) && req.AcaiCup is not null)
            {
                res = await svc.AddCustomAcaiAsync(
                    sessionToken,
                    req.AcaiCup.CupSizeId,
                    req.AcaiCup.BaseFlavorIds,
                    req.AcaiCup.FreeToppings,
                    req.AcaiCup.PaidAddons,
                    req.Quantity,
                    req.Notes,
                    ct);
            }
            else if (req.ProductId.HasValue)
            {
                res = await svc.AddCatalogProductAsync(sessionToken, req.ProductId.Value, req.VariationId, req.Modifiers, req.Quantity, req.Notes, ct);
            }
            else
            {
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Totem.InvalidItem", "Produto deve ser informado."));
            }

            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            return Results.Ok(ToTotemSessionDto(res.Value));
        });

        pubTotem.MapDelete("/sessions/{sessionToken}/lines/{lineId:guid}", async (
            string slug,
            string sessionToken,
            Guid lineId,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            TotemSelfServiceService svc,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou inativo no momento."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var res = await svc.RemoveLineAsync(sessionToken, lineId, ct);
            return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Ok(ToTotemSessionDto(res.Value));
        });

        pubTotem.MapPut("/sessions/{sessionToken}/fulfillment", async (
            string slug,
            string sessionToken,
            UpdateTotemFulfillmentReq req,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            TotemSelfServiceService svc,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou inativo no momento."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var res = await svc.UpdateFulfillmentChoiceAsync(sessionToken, req.Choice, ct);
            return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Ok(ToTotemSessionDto(res.Value));
        });

        pubTotem.MapPost("/sessions/{sessionToken}/checkout", async (
            string slug,
            string sessionToken,
            ConfirmTotemCheckoutReq req,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            TotemSelfServiceService svc,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            IOrderRealtimeNotifier realtimeNotifier,
            IGlobalSettingRepository settingRepo,
            PitakoMercadoPagoService mpService,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IInboxRealtimeNotifier inboxNotifier,
            AuthenticationService authSvc,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou inativo no momento."));

            var wantsTestOrder = req.IsTestOrder || !string.IsNullOrWhiteSpace(req.TestModeToken);
            if (wantsTestOrder)
            {
                var allowed = await PitakoTestModeHelper.ValidateAsync(req.TestModeToken, tenant.Id, http, protector, authSvc, clock, ct);
                if (!allowed)
                    return ApiSecurityGuard.ProblemFromError(Error.Forbidden("TestOrder.AdminOnly", "Apenas o Administrador da loja pode realizar pedidos em Modo Teste."));
            }

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var clampedInstallments = Math.Clamp(req.Installments, 1, 12);
            var res = await svc.ConfirmCheckoutAsync(sessionToken, req.PaymentChoice, req.IdempotencyKey, ct, clampedInstallments, req.CardLast4, req.CardBrand, wantsTestOrder, req.FulfillmentChoice);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            var r = res.Value;
            var mpCfg = await mpService.GetStoreConfigAsync(tenant.Id, ct);
            var order = await orderRepo.FindByOrderNumberAsync(r.DispatchedOrderNumber, ct);

            string? mpPaymentId = null;
            string? pixCode = null;
            string? pixQrCodeBase64 = null;
            string? threeDsUrl = null;
            string? cardPaymentStatus = null;

            if (!wantsTestOrder && order is not null && !order.IsPaymentConfirmed)
            {
                if (req.PaymentChoice is TotemPaymentChoice.OnlineCreditCard or TotemPaymentChoice.OnlineDebitCard &&
                    !string.IsNullOrWhiteSpace(req.MercadoPagoCardToken) &&
                    mpCfg.HasAccessToken)
                {
                    var cardRes = await mpService.CreateTokenizedCardPaymentForOrderAsync(
                        tenant,
                        order,
                        req.MercadoPagoCardToken!,
                        req.PaymentMethodId,
                        clampedInstallments,
                        req.PayerEmail,
                        req.PayerDocNumber,
                        PitakoV1Endpoints.BuildMercadoPagoWebhookUrl(http, tenant.Slug),
                        ct);
                    mpPaymentId = cardRes.PaymentId;
                    cardPaymentStatus = cardRes.Status;
                    threeDsUrl = cardRes.ThreeDsUrl;
                    if (cardRes.IsApproved)
                    {
                        var gwActor = User.CreateEstablishmentUser(tenant.Id, "Totem Online MP", $"totem-mp@{tenant.Slug}.local", "TotemMp!2026", EstablishmentRole.Manager).Value;
                        await ReleaseOrderAfterPaymentConfirmedAsync(
                            tenant, order, gwActor, $"Cartão Totem aprovado MP #{cardRes.PaymentId}", cardRes.PaymentId,
                            tenantRepo, orderSvc, orderRepo, settingRepo, realtimeNotifier, mpService, channelRepo, convRepo, protector, configuration, inboxNotifier, clock, ct);
                        order = await orderRepo.FindByOrderNumberAsync(r.DispatchedOrderNumber, ct) ?? order;
                    }
                }
                else if (req.PaymentChoice == TotemPaymentChoice.PixOnTotem)
                {
                    if (mpCfg.HasAccessToken)
                    {
                        var pixRes = await mpService.CreatePixPaymentForOrderAsync(
                            tenant,
                            order,
                            req.PayerEmail,
                            PitakoV1Endpoints.BuildMercadoPagoWebhookUrl(http, tenant.Slug),
                            ct);
                        if (pixRes.Ok)
                        {
                            mpPaymentId = pixRes.PaymentId;
                            pixCode = pixRes.QrCode;
                            pixQrCodeBase64 = pixRes.QrCodeBase64;
                        }
                    }
                    if (string.IsNullOrWhiteSpace(pixCode))
                    {
                        var pixKeyOverride = await PitakoPixPayloadGenerator.ResolveConfiguredPixKeyAsync(settingRepo, tenant.Id, ct);
                        pixCode = PitakoPixPayloadGenerator.BuildBrCode(tenant, r.DispatchedOrderNumber, r.Session.ItemsSubtotal.Amount, pixKeyOverride);
                    }
                }
            }
            else if (!wantsTestOrder && req.PaymentChoice == TotemPaymentChoice.PixOnTotem)
            {
                var pixKeyOverride = await PitakoPixPayloadGenerator.ResolveConfiguredPixKeyAsync(settingRepo, tenant.Id, ct);
                pixCode = PitakoPixPayloadGenerator.BuildBrCode(tenant, r.DispatchedOrderNumber, r.Session.ItemsSubtotal.Amount, pixKeyOverride);
            }

            var isPaymentConfirmed = wantsTestOrder || (order?.IsPaymentConfirmed ?? false);
            var awaitingPayment = !isPaymentConfirmed &&
                req.PaymentChoice != TotemPaymentChoice.PayAtCashier &&
                mpCfg.HasAccessToken &&
                mpCfg.RequirePaymentBeforeKitchenForOnlineOrders;

            return Results.Ok(new
            {
                orderId = order?.Id,
                r.PickupCallCode,
                r.DispatchedOrderNumber,
                fulfillmentChoice = r.Session.FulfillmentChoice.ToString(),
                itemsSubtotal = r.Session.ItemsSubtotal.Amount,
                paymentChoice = wantsTestOrder ? "TestMode" : r.Session.PaymentChoice?.ToString(),
                isPaymentConfirmed,
                awaitingPayment,
                isTestOrder = wantsTestOrder,
                installments = wantsTestOrder ? 1 : clampedInstallments,
                pixBrCode = pixCode,
                pixQrCodeBase64,
                mpPaymentId,
                cardPaymentStatus,
                threeDsUrl,
                hasMercadoPagoPoint = mpCfg.HasAccessToken && !string.IsNullOrWhiteSpace(mpCfg.PointDeviceId),
                hasMercadoPagoOnline = mpCfg.HasAccessToken,
                mercadoPagoPublicKey = mpCfg.PublicKey,
                storeBranding = r.StoreBranding
            });
        });

        pubTotem.MapGet("/orders/{orderNumber}/payment-status", async (
            string slug,
            string orderNumber,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            IGlobalSettingRepository settingRepo,
            IOrderRealtimeNotifier realtimeNotifier,
            PitakoMercadoPagoService mpService,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IInboxRealtimeNotifier inboxNotifier,
            IClock clock,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);

            var order = await orderRepo.FindByOrderNumberAsync(orderNumber, ct);
            if (order is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Order.NotFound", "Pedido não encontrado."));

            if (!order.IsPaymentConfirmed)
            {
                var mpCheck = await mpService.CheckOrderPixStatusAsync(tenant, order, ct);
                if (mpCheck.IsApproved)
                {
                    var gwActor = User.CreateEstablishmentUser(tenant.Id, "Mercado Pago PIX", $"mp-pix@{tenant.Slug}.local", "MpPix!2026", EstablishmentRole.Manager).Value;
                    await ReleaseOrderAfterPaymentConfirmedAsync(
                        tenant, order, gwActor, $"PIX MP #{mpCheck.PaymentId} aprovado no Totem", mpCheck.PaymentId,
                        tenantRepo, orderSvc, orderRepo, settingRepo, realtimeNotifier, mpService, channelRepo, convRepo, protector, configuration, inboxNotifier, clock, ct);
                    order = await orderRepo.FindByOrderNumberAsync(orderNumber, ct) ?? order;
                }
            }

            return Results.Ok(new
            {
                order.OrderNumber,
                isPaymentConfirmed = order.IsPaymentConfirmed,
                status = order.Status.ToString()
            });
        });

        pubTotem.MapPost("/sessions/{sessionToken}/point/intent", async (
            string slug,
            string sessionToken,
            TotemPointIntentReq req,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            ITotemOrderSessionRepository sessionRepo,
            IOrderRepository orderRepo,
            PitakoMercadoPagoService mpService,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento inativo."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var sess = await sessionRepo.FindBySessionTokenAsync(sessionToken.Trim(), ct);
            if (sess is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Totem.SessionNotFound", "Sessão do totem não encontrada."));

            var order = !string.IsNullOrWhiteSpace(sess.DispatchedOrderNumber)
                ? await orderRepo.FindByOrderNumberAsync(sess.DispatchedOrderNumber, ct)
                : null;
            var amount = order?.TotalAmount.Amount ?? sess.ItemsSubtotal.Amount;
            if (amount <= 0m)
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Payment.ZeroAmount", "Valor da sessão do Totem inválido."));

            var res = await mpService.CreatePointPaymentIntentAsync(
                tenant,
                deviceIdOverride: null,
                amount,
                req.PaymentType,
                $"Totem {order?.OrderNumber ?? sess.PickupCallCode ?? tenant.TradeName}",
                kind: "order",
                orderId: order?.Id,
                orderNumber: order?.OrderNumber,
                tabId: null,
                ct);

            return res.Ok
                ? Results.Ok(res)
                : ApiSecurityGuard.ProblemFromError(Error.Conflict("Point.Unavailable", res.ErrorMessage ?? "Não foi possível enviar para a maquininha Point."));
        });

        pubTotem.MapGet("/point/intent/{intentId}", async (
            string slug,
            string intentId,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            IGlobalSettingRepository settingRepo,
            IOrderRealtimeNotifier realtimeNotifier,
            PitakoMercadoPagoService mpService,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IInboxRealtimeNotifier inboxNotifier,
            IClock clock,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);

            var st = await mpService.GetPointPaymentIntentStatusAsync(tenant.Id, intentId, ct);
            if (!st.Found)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Point.IntentNotFound", st.ErrorMessage ?? "Cobrança não encontrada."));

            if (st.IsApproved && st.OrderId.HasValue)
            {
                var order = await orderRepo.FindByIdAsync(st.OrderId.Value, ct);
                if (order is not null && !order.IsPaymentConfirmed)
                {
                    var gwActor = User.CreateEstablishmentUser(tenant.Id, "Maquininha Point Totem", $"point-totem@{tenant.Slug}.local", "PointTotem!2026", EstablishmentRole.Manager).Value;
                    await ReleaseOrderAfterPaymentConfirmedAsync(
                        tenant, order, gwActor, $"Aprovado na Maquininha Point ({st.PaymentType}) #{st.MpPaymentId ?? intentId}", st.MpPaymentId,
                        tenantRepo, orderSvc, orderRepo, settingRepo, realtimeNotifier, mpService, channelRepo, convRepo, protector, configuration, inboxNotifier, clock, ct);
                }
            }

            return Results.Ok(st);
        });
    }

    private static void MapDiningExtendedEndpoints(RouteGroupBuilder v1)
    {
        var dining = v1.MapGroup("/dining");

        dining.MapGet("/overview", async (
            ApiSecurityGuard guard,
            IDiningSectorRepository sectorRepo,
            IDiningTableRepository tableRepo,
            IDiningTabRepository tabRepo,
            ITableReservationRepository resRepo,
            IWaiterCallRepository callRepo,
            IGlobalSettingRepository settingRepo,
            ITenantRepository tenantRepo,
            ISelfServiceBrandingProvider brandingProvider,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId ?? Guid.Empty;
            var waiterCallConfig = await DiningWaiterCallConfigHelper.LoadAsync(settingRepo, tenantId, ct);
            var tenant = tenantId != Guid.Empty ? await tenantRepo.FindByIdAsync(tenantId, ct) : null;
            var storeBranding = tenantId != Guid.Empty ? await brandingProvider.GetBrandingAsync(tenantId, ct) : null;

            var sectors = await sectorRepo.ListOrderedAsync(ct);
            var tables = new List<DiningTable>();
            var reservations = new List<TableReservation>();
            foreach (var s in sectors)
            {
                var st = await tableRepo.ListBySectorAsync(s.Id, ct);
                tables.AddRange(st);
                foreach (var t in st)
                    reservations.AddRange(await resRepo.ListForTableAsync(t.Id, ct));
            }
            var openTabs = await tabRepo.ListOpenTabsAsync(ct);
            var waiterCalls = await callRepo.ListPendingAsync(ct);
            var serviceChargeConfig = await DiningServiceChargeConfigHelper.LoadAsync(settingRepo, tenantId, ct);

            return Results.Ok(new
            {
                sectors = sectors.Select(s => new { s.Id, s.Name, s.DisplayOrder }),
                tables = tables.Select(t => new { t.Id, t.SectorId, t.TableCode, t.Capacity, t.QrCodeToken, status = t.Status.ToString(), t.CurrentTabId }),
                openTabs = openTabs.Select(tb => ToTabDto(tb)),
                reservations = reservations.OrderByDescending(r => r.ReservedForUtc).Take(30).Select(r => new
                {
                    r.Id,
                    r.DiningTableId,
                    r.CustomerName,
                    r.CustomerPhone,
                    r.PartySize,
                    r.ReservedForUtc,
                    r.DurationMinutes,
                    status = r.Status.ToString(),
                    r.Notes
                }),
                waiterCalls = waiterCalls.Select(w => new
                {
                    w.Id,
                    w.DiningTableId,
                    w.TableCode,
                    callType = w.CallType.ToString(),
                    status = w.Status.ToString(),
                    w.CustomerNotes,
                    w.RequestedAtUtc
                }),
                waiterCallConfig = new
                {
                    enabled = waiterCallConfig.Enabled,
                    staffLabel = waiterCallConfig.StaffLabel
                },
                serviceChargeConfig = new
                {
                    enabled = serviceChargeConfig.Enabled,
                    percent = serviceChargeConfig.Percent
                },
                storeSlug = tenant?.Slug,
                storeBranding
            });
        });

        dining.MapPut("/tables/{id:guid}", async (
            Guid id,
            UpdateTableReq req,
            ApiSecurityGuard guard,
            DiningHallManagementService svc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var res = await svc.UpdateTableAsync(user!, id, req.SectorId, req.TableCode, req.Capacity, req.IsActive, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            var t = res.Value;
            return Results.Ok(new { t.Id, t.SectorId, t.TableCode, t.Capacity, t.QrCodeToken, status = t.Status.ToString(), t.CurrentTabId });
        });

        dining.MapDelete("/tables/{id:guid}", async (
            Guid id,
            ApiSecurityGuard guard,
            DiningHallManagementService svc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, PermissionAction.Edit, ct);
            if (err is not null) return err;

            return ToHttp(await svc.DeleteTableAsync(user!, id, ct));
        });

        dining.MapPut("/service-charge-config", async (
            UpdateDiningServiceChargeConfigReq req,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IDiningTabRepository tabRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, PermissionAction.Edit, ct);
            if (err is not null) return err;
            if (user!.EstablishmentRole != EstablishmentRole.Administrator)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Dining.AdminOnlyConfig", "Apenas o Administrador da loja pode alterar a gorjeta das mesas."));

            var saved = await DiningServiceChargeConfigHelper.SaveAsync(
                settingRepo,
                user!.TenantId!.Value,
                req.Enabled,
                req.Percent,
                clock.UtcNow,
                ct);

            var effectivePct = saved.Enabled ? saved.Percent : 0m;
            var openTabs = await tabRepo.ListOpenTabsAsync(ct);
            var updatedAny = false;
            foreach (var openTab in openTabs)
            {
                if (openTab.PaidAmount.Amount > 0m) continue;
                var tracked = await tabRepo.FindByIdAsync(openTab.Id, ct);
                if (tracked is not null)
                {
                    tracked.UpdateServiceCharge(
                        effectivePct,
                        saved.Enabled ? $"Taxa de serviço/gorjeta ativada ({saved.Percent:0.##}%)" : "Taxa de serviço/gorjeta desabilitada no salão",
                        user.Id,
                        clock.UtcNow);
                    updatedAny = true;
                }
            }
            if (updatedAny)
                await tabRepo.SaveChangesAsync(ct);

            return Results.Ok(new { enabled = saved.Enabled, percent = saved.Percent });
        });

        dining.MapPut("/waiter-call-config", async (
            UpdateDiningWaiterCallConfigReq req,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, PermissionAction.Edit, ct);
            if (err is not null) return err;
            if (user!.EstablishmentRole != EstablishmentRole.Administrator)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Dining.AdminOnlyConfig", "Apenas o Administrador da loja pode alterar o chamado nas mesas."));

            var saved = await DiningWaiterCallConfigHelper.SaveAsync(
                settingRepo,
                user!.TenantId!.Value,
                req.Enabled,
                req.StaffLabel,
                clock.UtcNow,
                ct);

            return Results.Ok(new { enabled = saved.Enabled, staffLabel = saved.StaffLabel });
        });

        dining.MapPost("/reservations", async (CreateReservationReq req, ApiSecurityGuard guard, DiningHallManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null) return err;
            return ToHttp(await svc.CreateReservationAsync(user!, req.TableId, req.CustomerName, req.CustomerPhone, req.PartySize, req.ReservedForUtc, req.DurationMinutes, req.Notes, ct), StatusCodes.Status201Created);
        });

        dining.MapPost("/tabs", async (OpenTabReq req, ApiSecurityGuard guard, DiningHallManagementService svc, IGlobalSettingRepository settingRepo, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null) return err;
            decimal effectiveServicePct;
            if (req.ServiceChargePercent.HasValue)
            {
                effectiveServicePct = req.ServiceChargePercent.Value;
            }
            else
            {
                var scCfg = await DiningServiceChargeConfigHelper.LoadAsync(settingRepo, user!.TenantId!.Value, ct);
                effectiveServicePct = scCfg.Enabled ? scCfg.Percent : 0m;
            }
            var res = await svc.OpenTabAsync(user!, req.CustomerName, req.GuestCount, req.DiningTableId, effectiveServicePct, ct);
            return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Json(ToTabDto(res.Value), statusCode: StatusCodes.Status201Created);
        });

        dining.MapPost("/tabs/{id:guid}/items", async (Guid id, AddTabItemReq req, ApiSecurityGuard guard, DiningHallManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null) return err;
            var res = await svc.AddTabItemAsync(user!, id, req.ProductId, req.ItemTitle, req.CustomizationSummary ?? "", req.UnitPrice, req.Quantity, ct);
            return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Ok(ToTabDto(res.Value));
        });

        dining.MapDelete("/tabs/{id:guid}/items/{itemId:guid}", async (Guid id, Guid itemId, string? reason, ApiSecurityGuard guard, DiningHallManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null) return err;
            var res = await svc.CancelTabItemAsync(user!, id, itemId, string.IsNullOrWhiteSpace(reason) ? "Cancelado no salão" : reason, ct);
            return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Ok(ToTabDto(res.Value));
        });

        dining.MapPost("/tabs/{id:guid}/transfer", async (Guid id, TransferTabReq req, ApiSecurityGuard guard, DiningHallManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null) return err;
            var res = await svc.TransferTabToTableAsync(user!, id, req.TargetTableId, ct);
            return res.IsFailure ? ApiSecurityGuard.ProblemFromError(res.Error) : Results.Ok(ToTabDto(res.Value));
        });

        dining.MapGet("/tabs/{id:guid}/split/{payersCount:int}", async (Guid id, int payersCount, ApiSecurityGuard guard, DiningHallManagementService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null) return err;
            var res = await svc.CalculateEqualSplitAsync(user!, id, payersCount, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            return Results.Ok(res.Value.Select(s => new { s.PayerIndex, amount = s.Amount.Amount }));
        });

        dining.MapPost("/tables/{id:guid}/release", async (
            Guid id,
            ApiSecurityGuard guard,
            DiningHallManagementService svc,
            IQrTableSessionRepository sessionRepo,
            IWaiterCallRepository callRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var res = await svc.ReleaseEmptyTableOrTabAsync(user!, id, null, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            var utcNow = clock.UtcNow;
            var activeSess = await sessionRepo.FindActiveByTableAsync(id, ct);
            if (activeSess is not null)
            {
                activeSess.Close(utcNow);
                await sessionRepo.SaveChangesAsync(ct);
            }

            var pendingCalls = (await callRepo.ListPendingAsync(ct)).Where(c => c.DiningTableId == id).ToList();
            if (pendingCalls.Count > 0)
            {
                foreach (var pc in pendingCalls)
                {
                    var trackedCall = await callRepo.FindByIdAsync(pc.Id, ct);
                    trackedCall?.Complete(user!.Id, utcNow);
                }
                await callRepo.SaveChangesAsync(ct);
            }

            return Results.Ok(new { releasedTableId = res.Value ?? id });
        });

        dining.MapPost("/tabs/{id:guid}/release", async (
            Guid id,
            ApiSecurityGuard guard,
            DiningHallManagementService svc,
            IQrTableSessionRepository sessionRepo,
            IWaiterCallRepository callRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var res = await svc.ReleaseEmptyTableOrTabAsync(user!, null, id, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            var utcNow = clock.UtcNow;
            if (res.Value.HasValue)
            {
                var activeSess = await sessionRepo.FindActiveByTableAsync(res.Value.Value, ct);
                if (activeSess is not null)
                {
                    activeSess.Close(utcNow);
                    await sessionRepo.SaveChangesAsync(ct);
                }
            }

            var pendingCalls = (await callRepo.ListPendingAsync(ct))
                .Where(c => c.DiningTabId == id || (res.Value.HasValue && c.DiningTableId == res.Value.Value))
                .ToList();
            if (pendingCalls.Count > 0)
            {
                foreach (var pc in pendingCalls)
                {
                    var trackedCall = await callRepo.FindByIdAsync(pc.Id, ct);
                    trackedCall?.Complete(user!.Id, utcNow);
                }
                await callRepo.SaveChangesAsync(ct);
            }

            return Results.Ok(new { releasedTabId = id, releasedTableId = res.Value });
        });

        dining.MapPost("/tabs/{id:guid}/pay", async (
            Guid id,
            PayTabReq req,
            ApiSecurityGuard guard,
            DiningHallManagementService svc,
            IDiningTabRepository tabRepo,
            IDiningTableRepository tableRepo,
            ICashRegisterRepository regRepo,
            PdvCashierService pdvSvc,
            CatalogManagementService catalogSvc,
            IInventoryOrderDeductionService inventoryDeduction,
            IOrderRepository orderRepo,
            IOrderRealtimeNotifier orderRealtimeNotifier,
            IWaiterCallRepository callRepo,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, PermissionAction.Edit, ct);
            if (err is not null) return err;

            if (req.ApplyServiceCharge.HasValue || req.CustomServiceChargePercent.HasValue)
            {
                var preTab = await tabRepo.FindByIdAsync(id, ct);
                if (preTab is not null && preTab.PaidAmount.Amount == 0m)
                {
                    var targetPct = req.ApplyServiceCharge == false
                        ? 0m
                        : (req.CustomServiceChargePercent ?? (preTab.ServiceChargePercent > 0m ? preTab.ServiceChargePercent : 10m));
                    if (Math.Abs(targetPct - preTab.ServiceChargePercent) > 0.001m)
                    {
                        var scRes = await svc.UpdateTabServiceChargeAsync(
                            user!,
                            id,
                            Math.Clamp(targetPct, 0m, 30m),
                            req.ApplyServiceCharge == false ? "Gorjeta removida no recebimento" : "Gorjeta ajustada no recebimento",
                            ct);
                        if (scRes.IsFailure)
                            return ApiSecurityGuard.ProblemFromError(scRes.Error);
                    }
                }
            }

            var currentBeforePay = await tabRepo.FindByIdAsync(id, ct);
            if (currentBeforePay is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Tab.NotFound", "Comanda não encontrada."));

            var payAmount = req.Amount > 0m ? req.Amount : currentBeforePay.RemainingBalance.Amount;
            var res = await svc.RegisterTabPaymentAsync(user!, id, payAmount, ct);
            if (res.IsFailure)
                return ApiSecurityGuard.ProblemFromError(res.Error);

            await SettleDiningTabEffectsAsync(
                res.Value,
                user!,
                payAmount,
                req.PaymentMethod,
                req.TenderedAmount,
                req.CashRegisterSessionId,
                tableRepo,
                regRepo,
                pdvSvc,
                catalogSvc,
                inventoryDeduction,
                orderRepo,
                orderRealtimeNotifier,
                callRepo,
                settingRepo,
                clock,
                ct);

            return Results.Ok(ToTabDto(res.Value));
        });

        dining.MapPost("/waiter-calls/{id:guid}/acknowledge", async (Guid id, ApiSecurityGuard guard, QrTableSelfServiceService qrSvc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null) return err;
            return ToHttp(await qrSvc.AcknowledgeWaiterCallAsync(user!, id, ct));
        });

        dining.MapPost("/waiter-calls/{id:guid}/complete", async (Guid id, ApiSecurityGuard guard, QrTableSelfServiceService qrSvc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.DiningHall, ct);
            if (err is not null) return err;
            return ToHttp(await qrSvc.CompleteWaiterCallAsync(user!, id, ct));
        });

        v1.MapGet("/public/qr/{slug}/{token}/summary", async (
            string slug,
            string token,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            QrTableSelfServiceService qrSvc,
            IGlobalSettingRepository settingRepo,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou inativo no momento."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var serviceChargeCfg = await DiningServiceChargeConfigHelper.LoadAsync(settingRepo, tenant.Id, ct);
            var res = await qrSvc.GetBrowseSummaryByQrTokenAsync(token, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            var waiterCfg = await DiningWaiterCallConfigHelper.LoadAsync(settingRepo, tenant.Id, ct);

            return Results.Ok(new
            {
                sessionToken = res.Value.SessionToken,
                tableCode = res.Value.Table.TableCode,
                tab = res.Value.OpenTab is not null ? ToTabDto(res.Value.OpenTab) : null,
                storeBranding = res.Value.StoreBranding,
                waiterCallConfig = new
                {
                    enabled = waiterCfg.Enabled,
                    staffLabel = waiterCfg.StaffLabel
                },
                serviceChargeConfig = new
                {
                    enabled = serviceChargeCfg.Enabled,
                    percent = serviceChargeCfg.Percent
                }
            });
        }).RequireRateLimiting("public-interactive");

        v1.MapPost("/public/qr/{slug}/{token}/items", async (string slug, string token, PublicAddCartItemReq req, ITenantRepository tenantRepo, ITenantContextSetter setter, QrTableSelfServiceService qrSvc, IGlobalSettingRepository settingRepo, CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou inativo no momento."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var serviceChargeCfg = await DiningServiceChargeConfigHelper.LoadAsync(settingRepo, tenant.Id, ct);
            var sessRes = await qrSvc.StartOrResumeByQrTokenAsync(
                token,
                defaultServiceChargePercent: serviceChargeCfg.Enabled ? serviceChargeCfg.Percent : 0m,
                cancellationToken: ct);
            if (sessRes.IsFailure) return ApiSecurityGuard.ProblemFromError(sessRes.Error);

            if (!req.ProductId.HasValue)
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Qr.ProductRequired", "Produto é obrigatório."));

            var res = await qrSvc.AddCatalogProductAsync(sessRes.Value.Session.SessionToken, req.ProductId.Value, req.VariationId, req.Modifiers, req.Quantity, req.Notes, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            var waiterCfg = await DiningWaiterCallConfigHelper.LoadAsync(settingRepo, tenant.Id, ct);
            return Results.Ok(new
            {
                sessionToken = res.Value.Session.SessionToken,
                tableCode = res.Value.Table.TableCode,
                tab = ToTabDto(res.Value.OpenTab),
                waiterCallConfig = new
                {
                    enabled = waiterCfg.Enabled,
                    staffLabel = waiterCfg.StaffLabel
                },
                serviceChargeConfig = new
                {
                    enabled = serviceChargeCfg.Enabled,
                    percent = serviceChargeCfg.Percent
                }
            });
        }).RequireRateLimiting("public-interactive");
    }

    private static void MapFinanceExtendedEndpoints(RouteGroupBuilder v1)
    {
        var finance = v1.MapGroup("/finance");

        finance.MapGet("/entries", async (ApiSecurityGuard guard, IFinancialEntryRepository entryRepo, IClock clock, HttpContext http, CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Finance, ct);
            if (err is not null) return err;

            var entries = await entryRepo.ListAllInPeriodAsync(clock.UtcNow.AddDays(-90), clock.UtcNow.AddDays(90), ct);
            return Results.Ok(entries.OrderByDescending(e => e.DueDateUtc).Select(e => new
            {
                e.Id,
                e.EntryCode,
                kind = (int)e.Kind,
                kindName = e.Kind.ToString(),
                dreCategory = (int)e.DreCategory,
                dreCategoryName = e.DreCategory.ToString(),
                e.CounterpartyName,
                e.Description,
                e.ReferenceDocument,
                originalAmount = e.OriginalAmount.Amount,
                feeOrAdjustmentAmount = e.FeeOrAdjustmentAmount.Amount,
                settledAmount = e.SettledAmount.Amount,
                status = (int)e.Status,
                statusName = e.Status.ToString(),
                e.DueDateUtc,
                e.SettledAtUtc,
                e.PaymentMethodName
            }));
        });

        finance.MapGet("/gateways", async (ApiSecurityGuard guard, IPaymentGatewayConfigRepository repo, HttpContext http, CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Finance, ct);
            if (err is not null) return err;

            var list = await repo.ListAllAsync(ct);
            return Results.Ok(list.Select(g => new
            {
                g.Id,
                provider = g.Provider.ToString(),
                g.MerchantAccountCode,
                g.DefaultMdrPercent,
                g.SettlementDays,
                g.IsActive
            }));
        });
    }

    private static void MapPdvExtendedEndpoints(RouteGroupBuilder v1)
    {
        var pdv = v1.MapGroup("/pdv");

        pdv.MapGet("/sessions/open", async (
            ApiSecurityGuard guard,
            ICashRegisterRepository regRepo,
            IPdvSaleRepository saleRepo,
            IUserRepository userRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Pdv, ct);
            if (err is not null) return err;

            var open = await regRepo.ListOpenAsync(ct);
            var active = open.FirstOrDefault();
            var sales = active is null ? [] : await saleRepo.ListBySessionAsync(active.Id, ct);

            Dictionary<Guid, string> operatorMap = [];
            if (active is not null && user?.TenantId is { } tid)
            {
                var users = await userRepo.ListByTenantAsync(tid, ct);
                operatorMap = users.ToDictionary(u => u.Id, u => u.FullName);
            }

            var totalSupply = active is null
                ? 0m
                : active.Movements.Where(m => m.MovementType == CashMovementType.CashSupply).Sum(m => m.Amount.Amount);
            var totalCashSales = active is null
                ? 0m
                : active.Movements.Where(m => m.MovementType == CashMovementType.SalePayment && m.PaymentMethod == PaymentMethod.Cash).Sum(m => m.Amount.Amount);
            var totalWithdrawals = active is null
                ? 0m
                : active.Movements.Where(m => m.MovementType == CashMovementType.CashWithdrawal).Sum(m => m.Amount.Amount);
            var totalReversals = active is null
                ? 0m
                : active.Movements.Where(m => m.MovementType == CashMovementType.PaymentReversal && m.PaymentMethod == PaymentMethod.Cash).Sum(m => m.Amount.Amount);

            return Results.Ok(new
            {
                activeSession = active is null ? null : new
                {
                    active.Id,
                    active.TerminalCode,
                    active.OpenedAtUtc,
                    openingBalance = active.OpeningBalance.Amount,
                    expectedCashBalance = active.ExpectedCashBalance.Amount,
                    movementsCount = active.Movements.Count,
                    totalSupply,
                    totalCashSales,
                    totalInflows = totalSupply + totalCashSales,
                    totalWithdrawals,
                    totalReversals,
                    movements = active.Movements
                        .OrderByDescending(m => m.OccurredAtUtc)
                        .Select(m =>
                        {
                            var isFundoTroco = m.MovementType == CashMovementType.CashSupply &&
                                m.Reason.Contains("troco", StringComparison.OrdinalIgnoreCase);
                            var typeLabel = m.MovementType switch
                            {
                                CashMovementType.CashSupply => isFundoTroco ? "Fundo de Troco" : "Suprimento",
                                CashMovementType.CashWithdrawal => "Sangria",
                                CashMovementType.SalePayment => m.PaymentMethod == PaymentMethod.Cash ? "Venda (Dinheiro)" : $"Venda ({m.PaymentMethod})",
                                CashMovementType.PaymentReversal => "Estorno",
                                _ => m.MovementType.ToString()
                            };
                            var isOutflow = m.MovementType == CashMovementType.CashWithdrawal || m.MovementType == CashMovementType.PaymentReversal;
                            return new
                            {
                                m.Id,
                                movementType = m.MovementType.ToString(),
                                typeLabel,
                                paymentMethod = m.PaymentMethod.ToString(),
                                amount = m.Amount.Amount,
                                signedAmount = isOutflow ? -m.Amount.Amount : m.Amount.Amount,
                                m.Reason,
                                actorName = operatorMap.TryGetValue(m.ActorUserId, out var opName) ? opName : "Operador",
                                m.OccurredAtUtc
                            };
                        })
                },
                sales = sales.Select(s => new
                {
                    s.Id,
                    s.ReceiptNumber,
                    grossAmount = s.GrossAmount.Amount,
                    discountAmount = s.DiscountAmount.Amount,
                    netAmount = s.NetAmount.Amount,
                    status = s.Status.ToString(),
                    s.SettledAtUtc,
                    customerName = string.IsNullOrWhiteSpace(s.CustomerName) ? "Consumidor" : s.CustomerName,
                    customerCpf = s.CustomerCpf,
                    operatorName = string.IsNullOrWhiteSpace(s.OperatorName) ? "Caixa" : s.OperatorName,
                    payments = s.Payments.Select(p => new { method = p.Method.ToString(), amount = p.AllocatedAmount.Amount, change = p.ChangeAmount.Amount })
                })
            });
        });

        pdv.MapGet("/sales/history", async (
            string? periodPreset,
            string? startDate,
            string? endDate,
            string? customerName,
            string? customerCpf,
            string? paymentMethod,
            string? operatorName,
            string? status,
            string? search,
            int? page,
            int? pageSize,
            ApiSecurityGuard guard,
            IPdvSaleRepository saleRepo,
            IOrderRepository orderRepo,
            IProductRepository productRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Pdv, PermissionAction.View, ct);
            if (err is not null) return err;

            DateOnly? parsedStart = DateOnly.TryParse(startDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var sd) ? sd : null;
            DateOnly? parsedEnd = DateOnly.TryParse(endDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var ed) ? ed : null;

            var window = PdvCashierService.ResolvePeriodWindow(periodPreset, parsedStart, parsedEnd, clock.UtcNow);
            var pdvSales = await saleRepo.ListAllForCurrentTenantAsync(ct);
            var recentOrders = await orderRepo.ListRecentAllAsync(5000, ct);
            var products = await productRepo.ListAllOrderedAsync(ct);

            var imageByProductId = products.ToDictionary(
                p => p.Id,
                p => p.Images.FirstOrDefault(i => i.IsPrimary)?.ImageUrl
                     ?? p.Images.OrderBy(i => i.DisplayOrder).FirstOrDefault()?.ImageUrl);

            var linkedOrderIds = pdvSales
                .Where(s => s.OrderId.HasValue && s.OrderId.Value != Guid.Empty)
                .Select(s => s.OrderId!.Value)
                .ToHashSet();

            var unified = new List<PdvSaleHistoryItemDto>(pdvSales.Count + recentOrders.Count);

            foreach (var s in pdvSales)
            {
                var isSalao = !string.IsNullOrWhiteSpace(s.IdempotencyKey) &&
                              s.IdempotencyKey.StartsWith("dining-tab-close:", StringComparison.OrdinalIgnoreCase);
                unified.Add(new PdvSaleHistoryItemDto(
                    s.Id,
                    s.ReceiptNumber,
                    s.CashRegisterSessionId,
                    s.OrderId,
                    s.SettledAtUtc,
                    s.CancelledAtUtc,
                    s.CancellationReason,
                    s.Status.ToString(),
                    s.GrossAmount.Amount,
                    s.DiscountAmount.Amount,
                    s.NetAmount.Amount,
                    string.IsNullOrWhiteSpace(s.CustomerName) ? "Consumidor" : s.CustomerName!,
                    s.CustomerCpf,
                    string.IsNullOrWhiteSpace(s.OperatorName) ? (isSalao ? "Salão" : "Caixa") : s.OperatorName!,
                    s.OperatorUserId,
                    EnrichSnapshotImagesJson(s.ItemsSnapshotJson, imageByProductId),
                    s.Payments.Select(p => new PdvSaleHistoryPaymentDto(
                        p.Method.ToString(),
                        p.AllocatedAmount.Amount,
                        p.TenderedAmount.Amount,
                        p.ChangeAmount.Amount)).ToList(),
                    "PdvSale",
                    isSalao ? "Salão" : "PDV Balcão"));
            }

            foreach (var ord in recentOrders)
            {
                if (ord.OrderNumber.StartsWith("TESTE-", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (linkedOrderIds.Contains(ord.Id))
                    continue;

                if (ord.Channel is OrderChannel.QrCodeTable or OrderChannel.TableWaiter)
                {
                    var settledInSalao = ord.StatusHistory.Any(h =>
                        h.Reason.Contains("Pago no Salão", StringComparison.OrdinalIgnoreCase));
                    if (settledInSalao)
                        continue;

                    if (ord.Status != OrderStatus.Cancelled && !ord.IsPaymentConfirmed)
                        continue;
                }

                var channelLabel = MapOrderChannelLabel(ord);
                var normalizedMethod = NormalizeOrderPaymentMethod(ord.PaymentMethod);
                var netTotal = ord.TotalAmount.Amount;
                var discountTotal = ord.ItemsDiscount.Amount + ord.DeliveryDiscount.Amount;
                var grossTotal = netTotal + discountTotal;

                unified.Add(new PdvSaleHistoryItemDto(
                    ord.Id,
                    ord.OrderNumber,
                    Guid.Empty,
                    ord.Id,
                    ord.PlacedAtUtc,
                    ord.CancelledAtUtc,
                    ord.CancellationReason,
                    ord.Status == OrderStatus.Cancelled ? "Cancelled" : "Settled",
                    grossTotal,
                    discountTotal,
                    netTotal,
                    string.IsNullOrWhiteSpace(ord.CustomerName) ? "Consumidor" : ord.CustomerName,
                    null,
                    channelLabel,
                    Guid.Empty,
                    BuildOrderSnapshotJson(ord, imageByProductId),
                    [new PdvSaleHistoryPaymentDto(normalizedMethod, netTotal, netTotal, 0m)],
                    "Order",
                    channelLabel));
            }

            var result = PdvCashierService.BuildSalesHistoryResult(
                unified,
                new PdvSalesHistoryQuery(
                    periodPreset,
                    parsedStart,
                    parsedEnd,
                    customerName,
                    customerCpf,
                    paymentMethod,
                    operatorName,
                    status,
                    page ?? 1,
                    pageSize ?? 10,
                    search),
                window);

            return Results.Ok(result);
        });

        pdv.MapPost("/sales/{saleId:guid}/cancel", async (
            Guid saleId,
            CancelPdvSaleReq req,
            ApiSecurityGuard guard,
            PdvCashierService svc,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            CatalogManagementService catalogSvc,
            IDiningTabRepository tabRepo,
            IDiningTableRepository tableRepo,
            IQrTableSessionRepository sessionRepo,
            IWaiterCallRepository callRepo,
            IClock clock,
            IInventoryOrderDeductionService inventoryDeduction,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Pdv, PermissionAction.Cancel, ct);
            if (err is not null) return err;

            var reason = string.IsNullOrWhiteSpace(req.Reason) ? "Cancelamento solicitado no PDV" : req.Reason.Trim();
            var cancelRes = await svc.CancelSaleAsync(user!, saleId, reason, ct);
            if (cancelRes.IsFailure)
            {
                if (cancelRes.Error.Code == "PdvSale.NotFound")
                {
                    var order = await orderRepo.FindByIdAsync(saleId, ct);
                    if (order is not null)
                    {
                        var syncActor = user!.HasPermission(SystemModules.Orders, PermissionAction.Cancel)
                            ? user
                            : User.CreateEstablishmentUser(
                                user!.TenantId ?? Guid.Empty,
                                user.FullName,
                                $"pdv-cancel-{user.Id:N}@pitako.local",
                                "PdvCancel!2026",
                                EstablishmentRole.Manager).Value;

                        var cancelOrderRes = await orderSvc.TransitionKanbanStatusAsync(syncActor, order.Id, OrderStatus.Cancelled, reason, ct);
                        if (cancelOrderRes.IsFailure)
                            return ApiSecurityGuard.ProblemFromError(cancelOrderRes.Error);

                        if (!order.OrderNumber.StartsWith("TESTE-", StringComparison.OrdinalIgnoreCase))
                        {
                            var restoreItems = order.Items
                                .Where(i => i.ProductId.HasValue && i.ProductId.Value != Guid.Empty && i.Quantity > 0)
                                .Select(i => (i.ProductId!.Value, i.VariationId, i.Quantity))
                                .ToList();
                            if (restoreItems.Count > 0)
                                await catalogSvc.RestoreCatalogStockAsync(restoreItems, ct);
                        }

                        await SyncCancelledOrderWithDiningTableAsync(
                            cancelOrderRes.Value,
                            reason,
                            user!.Id,
                            tabRepo,
                            tableRepo,
                            orderRepo,
                            sessionRepo,
                            callRepo,
                            clock,
                            ct);

                        return Results.Ok(new
                        {
                            id = order.Id,
                            receiptNumber = order.OrderNumber,
                            status = "Cancelled",
                            cancelledAtUtc = order.CancelledAtUtc,
                            cancellationReason = order.CancellationReason
                        });
                    }
                }
                return ApiSecurityGuard.ProblemFromError(cancelRes.Error);
            }

            var sale = cancelRes.Value;
            var linkedOrder = sale.OrderId.HasValue
                ? await orderRepo.FindByIdAsync(sale.OrderId.Value, ct)
                : null;
            var isPdvCreatedOrder = linkedOrder is { Channel: OrderChannel.PdvCounter };

            if (isPdvCreatedOrder && linkedOrder is not null &&
                linkedOrder.Status is not (OrderStatus.Cancelled or OrderStatus.Completed))
            {
                User? syncActor = null;
                if (user!.HasPermission(SystemModules.Orders, PermissionAction.Cancel))
                {
                    syncActor = user;
                }
                else if (user.TenantId is Guid actorTid && actorTid != Guid.Empty)
                {
                    var synthRes = User.CreateEstablishmentUser(
                        actorTid,
                        user.FullName,
                        $"pdv-cancel-{user.Id:N}@pitako.local",
                        "PdvCancel!2026",
                        EstablishmentRole.Manager);
                    if (synthRes.IsSuccess)
                        syncActor = synthRes.Value;
                }

                if (syncActor is not null)
                    await orderSvc.TransitionKanbanStatusAsync(syncActor, linkedOrder.Id, OrderStatus.Cancelled, reason, ct);
            }

            if ((!sale.OrderId.HasValue || isPdvCreatedOrder) && !string.IsNullOrWhiteSpace(sale.ItemsSnapshotJson))
            {
                try
                {
                    var parsedLines = JsonSerializer.Deserialize<List<PdvSaleSnapshotItemDto>>(
                        sale.ItemsSnapshotJson,
                        new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    var restoreItems = (parsedLines ?? [])
                        .Where(x => x.ProductId.HasValue && x.ProductId.Value != Guid.Empty && x.Quantity > 0)
                        .Select(x => (x.ProductId!.Value, x.VariationId, (int)Math.Round(x.Quantity)))
                        .Where(x => x.Item3 > 0)
                        .ToList();

                    if (restoreItems.Count > 0)
                        await catalogSvc.RestoreCatalogStockAsync(restoreItems, ct);
                }
                catch
                {
                }
            }

            if (!sale.OrderId.HasValue || isPdvCreatedOrder)
            {
                await inventoryDeduction.ReverseOrderDeductionAsync(user!, sale.Id, reason, ct);
            }

            return Results.Ok(new
            {
                sale.Id,
                sale.ReceiptNumber,
                status = sale.Status.ToString(),
                sale.CancelledAtUtc,
                sale.CancellationReason
            });
        });

        pdv.MapPost("/sessions/{id:guid}/supply", async (Guid id, CashMovementReq req, ApiSecurityGuard guard, PdvCashierService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Pdv, ct);
            if (err is not null) return err;
            return ToHttp(await svc.RegisterCashSupplyAsync(user!, id, req.Amount, req.Reason, ct));
        });

        pdv.MapPost("/sessions/{id:guid}/withdrawal", async (Guid id, CashMovementReq req, ApiSecurityGuard guard, PdvCashierService svc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Pdv, ct);
            if (err is not null) return err;
            return ToHttp(await svc.RegisterCashWithdrawalAsync(user!, id, req.Amount, req.Reason, ct));
        });

        pdv.MapGet("/catalog", async (
            ApiSecurityGuard guard,
            IProductRepository productRepo,
            IOrderRepository orderRepo,
            IGlobalSettingRepository settingRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Pdv, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId ?? Guid.Empty;
            var allProducts = await productRepo.ListAllOrderedAsync(ct);
            var orderSalesCounts = await orderRepo.GetProductSalesCountsAsync(ct);
            var pdvSalesCounts = await PdvSalesRankingHelper.LoadCountsAsync(settingRepo, tenantId, ct);

            static bool IsVariationSellable(ProductVariation v) =>
                v.IsActive && (!v.TrackInventory || v.StockQuantity > 0);

            var sellable = allProducts
                .Where(p => p.CanReceiveOrders())
                .Where(p =>
                {
                    var activeVars = p.Variations.Where(v => v.IsActive).ToList();
                    if (activeVars.Count > 0)
                        return activeVars.Any(IsVariationSellable) && (!p.TrackInventory || p.StockQuantity > 0);
                    return !p.TrackInventory || p.StockQuantity > 0;
                })
                .Select(p =>
                {
                    var orderCount = orderSalesCounts.TryGetValue(p.Id, out var oc) ? oc : 0;
                    var pdvCount = pdvSalesCounts.TryGetValue(p.Id, out var pc) ? pc : 0;
                    var totalSales = orderCount + pdvCount;
                    var activeVars = p.Variations
                        .Where(IsVariationSellable)
                        .OrderBy(v => v.DisplayOrder)
                        .ToList();
                    var firstVar = activeVars.FirstOrDefault();
                    var effectivePrice = p.PromotionalPrice?.Amount
                        ?? firstVar?.Price.Amount
                        ?? p.BasePrice.Amount;
                    var internalCode = !string.IsNullOrWhiteSpace(p.Sku)
                        ? p.Sku.Trim().ToUpperInvariant()
                        : p.Id.ToString("N")[..6].ToUpperInvariant();
                    var barcode = PdvSalesRankingHelper.ExtractBarcode(p.Sku, p.TagsCsv);
                    var primaryImg = p.Images.FirstOrDefault(i => i.IsPrimary)?.ImageUrl
                        ?? p.Images.OrderBy(i => i.DisplayOrder).FirstOrDefault()?.ImageUrl;

                    return new
                    {
                        id = p.Id,
                        name = p.Name,
                        description = p.Description,
                        sku = p.Sku,
                        code = internalCode,
                        barcode,
                        basePrice = p.BasePrice.Amount,
                        promotionalPrice = p.PromotionalPrice?.Amount,
                        effectivePrice,
                        primaryImageUrl = primaryImg,
                        trackInventory = p.TrackInventory,
                        stockQuantity = p.StockQuantity,
                        salesCount = totalSales,
                        isFeatured = p.IsFeatured,
                        displayOrder = p.DisplayOrder,
                        status = p.Status.ToString(),
                        variations = activeVars.Select(v => new
                        {
                            v.Id,
                            variationName = v.Name,
                            price = v.Price.Amount,
                            v.Sku,
                            isActive = v.IsActive,
                            v.TrackInventory,
                            v.StockQuantity
                        })
                    };
                })
                .OrderByDescending(p => p.salesCount)
                .ThenByDescending(p => p.isFeatured)
                .ThenBy(p => p.displayOrder)
                .ThenBy(p => p.name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var bestSellers = sellable.Take(6).ToList();

            return Results.Ok(new
            {
                bestSellers,
                products = sellable
            });
        });
    }

    private static string MapOrderChannelLabel(Order order) => order.Channel switch
    {
        OrderChannel.OwnDeliveryMenu => "Cardápio Digital",
        OrderChannel.WhatsApp => "WhatsApp",
        OrderChannel.SelfServiceTotem => "Totem",
        OrderChannel.QrCodeTable => "Mesa QR",
        OrderChannel.TableWaiter => "Salão",
        OrderChannel.PdvCounter => "PDV Balcão",
        OrderChannel.Marketplace => order.OrderNumber.Split('-')[0].ToUpperInvariant() switch
        {
            "IF" => "iFood",
            "99" => "99Food",
            "RP" => "Rappi",
            "AQ" => "Aiqfome",
            "MD" => "MenuDino",
            "DP" => "Delivery Próprio",
            _ => "Delivery"
        },
        _ => order.Channel.ToString()
    };

    private static string NormalizeOrderPaymentMethod(string? rawPayment)
    {
        if (string.IsNullOrWhiteSpace(rawPayment))
            return "Online";
        var s = rawPayment.ToLowerInvariant();
        if (s.Contains("pix")) return "Pix";
        if (s.Contains("débito") || s.Contains("debito") || s.Contains("debit")) return "DebitCard";
        if (s.Contains("crédito") || s.Contains("credito") || s.Contains("credit") || s.Contains("cartão") || s.Contains("cartao") || s.Contains("card")) return "CreditCard";
        if (s.Contains("vale") || s.Contains("refeição") || s.Contains("refeicao") || s.Contains("voucher") || s.Contains("meal")) return "MealVoucher";
        if (s.Contains("dinheiro") || s.Contains("espécie") || s.Contains("especie") || s.Contains("cash") || s.Contains("troco")) return "Cash";
        return "Online";
    }

    private static string? EnrichSnapshotImagesJson(string? json, IReadOnlyDictionary<Guid, string?> imageByProductId)
    {
        if (string.IsNullOrWhiteSpace(json) || imageByProductId.Count == 0)
            return json;
        try
        {
            var items = JsonSerializer.Deserialize<List<PdvHistorySnapshotLineMutable>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (items is null || items.Count == 0)
                return json;

            var changed = false;
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.ImgSrc) &&
                    item.ProductId.HasValue &&
                    imageByProductId.TryGetValue(item.ProductId.Value, out var url) &&
                    !string.IsNullOrWhiteSpace(url))
                {
                    item.ImgSrc = url;
                    changed = true;
                }
            }
            return changed ? JsonSerializer.Serialize(items, new JsonSerializerOptions(JsonSerializerDefaults.Web)) : json;
        }
        catch
        {
            return json;
        }
    }

    private static string BuildOrderSnapshotJson(Order order, IReadOnlyDictionary<Guid, string?> imageByProductId)
    {
        var lines = order.Items.Select(i =>
        {
            string? img = null;
            if (i.ProductId.HasValue && imageByProductId.TryGetValue(i.ProductId.Value, out var url))
                img = url;
            return new PdvHistorySnapshotLineMutable
            {
                Id = i.Id.ToString(),
                ProductId = i.ProductId,
                VariationId = i.VariationId,
                ImgSrc = img,
                Title = i.ItemTitle,
                Detail = i.CustomizationSummaryText ?? string.Empty,
                Note = i.CustomerNotes,
                Quantity = i.Quantity,
                UnitPrice = i.UnitPrice.Amount,
                Total = i.LineSubtotal.Amount
            };
        }).ToList();

        if (order.NetDeliveryFee.Amount > 0m)
        {
            lines.Add(new PdvHistorySnapshotLineMutable
            {
                Id = $"fee-{order.Id:N}",
                Title = "Taxa de Entrega",
                Detail = order.DeliveryAddressSummary ?? "Delivery",
                Quantity = 1,
                UnitPrice = order.NetDeliveryFee.Amount,
                Total = order.NetDeliveryFee.Amount
            });
        }

        return JsonSerializer.Serialize(lines, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    private sealed class PdvHistorySnapshotLineMutable
    {
        public string? Id { get; set; }
        public Guid? ProductId { get; set; }
        public Guid? VariationId { get; set; }
        public string? ImgSrc { get; set; }
        public string? Title { get; set; }
        public string? Detail { get; set; }
        public string? Note { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal Total { get; set; }
    }

    internal static class PdvSalesRankingHelper
    {
        private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

        public static string? ExtractBarcode(string? sku, string? tagsCsv)
        {
            if (!string.IsNullOrWhiteSpace(tagsCsv))
            {
                foreach (var token in tagsCsv.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var colonIdx = token.IndexOf(':');
                    if (colonIdx > 0)
                    {
                        var prefix = token[..colonIdx].Trim().ToLowerInvariant();
                        var val = token[(colonIdx + 1)..].Trim();
                        if (prefix is "ean" or "bar" or "barcode" or "gtin" && val.Length >= 4)
                            return val;
                    }
                    else if (Regex.IsMatch(token, @"^\d{8,14}$"))
                    {
                        return token;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(sku) && Regex.IsMatch(sku.Trim(), @"^\d{8,14}$"))
                return sku.Trim();

            return null;
        }

        public static string? UpsertBarcodeTag(string? existingTagsCsv, string? barcode)
        {
            var tokens = (existingTagsCsv ?? string.Empty)
                .Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(token =>
                {
                    var colonIdx = token.IndexOf(':');
                    if (colonIdx <= 0) return true;
                    var prefix = token[..colonIdx].Trim().ToLowerInvariant();
                    return prefix is not ("ean" or "bar" or "barcode" or "gtin");
                })
                .ToList();

            var cleanBarcode = (barcode ?? string.Empty).Trim().Replace(",", string.Empty).Replace(";", string.Empty);
            if (!string.IsNullOrWhiteSpace(cleanBarcode))
                tokens.Add($"ean:{cleanBarcode}");

            return tokens.Count == 0 ? null : string.Join(",", tokens);
        }

        public static async Task<Dictionary<Guid, int>> LoadCountsAsync(
            IGlobalSettingRepository repo,
            Guid tenantId,
            CancellationToken ct)
        {
            var result = new Dictionary<Guid, int>();
            if (tenantId == Guid.Empty) return result;

            var row = await repo.FindByKeyAsync($"pdv_product_sales:{tenantId:N}", ct);
            if (row is null || string.IsNullOrWhiteSpace(row.Value))
                return result;

            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, int>>(row.Value, JsonOpts);
                if (parsed is not null)
                {
                    foreach (var kv in parsed)
                    {
                        if (Guid.TryParse(kv.Key, out var pid) && kv.Value > 0)
                            result[pid] = kv.Value;
                    }
                }
            }
            catch
            {
            }
            return result;
        }

        public static async Task IncrementCountsAsync(
            IGlobalSettingRepository repo,
            Guid tenantId,
            IReadOnlyList<PdvSoldProductCountReq>? items,
            DateTimeOffset utcNow,
            CancellationToken ct)
        {
            if (tenantId == Guid.Empty || items is null || items.Count == 0)
                return;

            var counts = await LoadCountsAsync(repo, tenantId, ct);
            var changed = false;
            foreach (var it in items)
            {
                if (it.ProductId == Guid.Empty || it.Quantity <= 0)
                    continue;
                counts[it.ProductId] = (counts.TryGetValue(it.ProductId, out var cur) ? cur : 0) + it.Quantity;
                changed = true;
            }
            if (!changed) return;

            var rawMap = counts
                .OrderByDescending(kv => kv.Value)
                .Take(50)
                .ToDictionary(kv => kv.Key.ToString("N"), kv => kv.Value);
            var json = JsonSerializer.Serialize(rawMap, JsonOpts);
            var key = $"pdv_product_sales:{tenantId:N}";
            var existing = await repo.FindByKeyAsync(key, ct);
            if (existing is null)
            {
                var created = new GlobalPlatformSetting(Guid.NewGuid(), key, json, $"Ranking vendas PDV {tenantId:N}", false);
                created.SetCreatedAudit(utcNow);
                await repo.AddAsync(created, ct);
            }
            else
            {
                existing.UpdateValue(json);
                existing.SetUpdatedAudit(utcNow);
            }
            await repo.SaveChangesAsync(ct);
        }
    }

    public sealed record UpdateDiningWaiterCallConfigReq(bool Enabled, string? StaffLabel = null);
    public sealed record DiningWaiterCallConfigDto(bool Enabled, string StaffLabel);

    internal static class DiningWaiterCallConfigHelper
    {
        private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

        public static string NormalizeLabel(string? raw)
        {
            var trimmed = string.IsNullOrWhiteSpace(raw) ? "Garçom" : raw.Trim();
            return trimmed.Length > 40 ? trimmed[..40].Trim() : trimmed;
        }

        public static async Task<DiningWaiterCallConfigDto> LoadAsync(
            IGlobalSettingRepository repo,
            Guid tenantId,
            CancellationToken ct)
        {
            if (tenantId == Guid.Empty)
                return new DiningWaiterCallConfigDto(true, "Garçom");

            var row = await repo.FindByKeyAsync($"dining_waiter_call_config:{tenantId:N}", ct);
            if (row is null || string.IsNullOrWhiteSpace(row.Value))
                return new DiningWaiterCallConfigDto(true, "Garçom");

            try
            {
                var parsed = JsonSerializer.Deserialize<DiningWaiterCallConfigDto>(row.Value, JsonOpts);
                if (parsed is not null)
                    return new DiningWaiterCallConfigDto(parsed.Enabled, NormalizeLabel(parsed.StaffLabel));
            }
            catch
            {
            }

            return new DiningWaiterCallConfigDto(true, "Garçom");
        }

        public static async Task<DiningWaiterCallConfigDto> SaveAsync(
            IGlobalSettingRepository repo,
            Guid tenantId,
            bool enabled,
            string? staffLabel,
            DateTimeOffset utcNow,
            CancellationToken ct)
        {
            var normalized = new DiningWaiterCallConfigDto(enabled, NormalizeLabel(staffLabel));
            var json = JsonSerializer.Serialize(normalized, JsonOpts);
            var key = $"dining_waiter_call_config:{tenantId:N}";
            var existing = await repo.FindByKeyAsync(key, ct);
            if (existing is null)
            {
                var created = new GlobalPlatformSetting(Guid.NewGuid(), key, json, $"Configuração chamado mesa {tenantId:N}", false);
                created.SetCreatedAudit(utcNow);
                await repo.AddAsync(created, ct);
            }
            else
            {
                existing.UpdateValue(json);
                existing.SetUpdatedAudit(utcNow);
            }
            await repo.SaveChangesAsync(ct);
            return normalized;
        }
    }

    public sealed record UpdateDiningServiceChargeConfigReq(bool Enabled, decimal Percent);
    public sealed record DiningServiceChargeConfigDto(bool Enabled, decimal Percent);

    internal static class DiningServiceChargeConfigHelper
    {
        private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

        public static async Task<DiningServiceChargeConfigDto> LoadAsync(
            IGlobalSettingRepository repo,
            Guid tenantId,
            CancellationToken ct)
        {
            if (tenantId == Guid.Empty)
                return new DiningServiceChargeConfigDto(false, 10m);

            var row = await repo.FindByKeyAsync($"dining_service_charge_config:{tenantId:N}", ct);
            if (row is null || string.IsNullOrWhiteSpace(row.Value))
                return new DiningServiceChargeConfigDto(false, 10m);

            try
            {
                var parsed = JsonSerializer.Deserialize<DiningServiceChargeConfigDto>(row.Value, JsonOpts);
                if (parsed is not null)
                    return new DiningServiceChargeConfigDto(parsed.Enabled, Math.Clamp(parsed.Percent, 0m, 30m));
            }
            catch
            {
            }

            return new DiningServiceChargeConfigDto(false, 10m);
        }

        public static async Task<DiningServiceChargeConfigDto> SaveAsync(
            IGlobalSettingRepository repo,
            Guid tenantId,
            bool enabled,
            decimal percent,
            DateTimeOffset utcNow,
            CancellationToken ct)
        {
            var clamped = decimal.Round(Math.Clamp(percent, 0m, 30m), 2, MidpointRounding.ToEven);
            var normalized = new DiningServiceChargeConfigDto(enabled, clamped);
            var json = JsonSerializer.Serialize(normalized, JsonOpts);
            var key = $"dining_service_charge_config:{tenantId:N}";
            var existing = await repo.FindByKeyAsync(key, ct);
            if (existing is null)
            {
                var created = new GlobalPlatformSetting(Guid.NewGuid(), key, json, $"Taxa de serviço/gorjeta salão {tenantId:N}", false);
                created.SetCreatedAudit(utcNow);
                await repo.AddAsync(created, ct);
            }
            else
            {
                existing.UpdateValue(json);
                existing.SetUpdatedAudit(utcNow);
            }
            await repo.SaveChangesAsync(ct);
            return normalized;
        }
    }

    private sealed record RecordedTabPaymentDto(int Method, decimal Amount, decimal Tendered, decimal Change);

    internal static async Task SettleDiningTabEffectsAsync(
        DiningTab tab,
        User operatorUser,
        decimal recordedAmount,
        int? paymentMethodCode,
        decimal? tenderedAmount,
        Guid? cashRegisterSessionId,
        IDiningTableRepository tableRepo,
        ICashRegisterRepository regRepo,
        PdvCashierService pdvSvc,
        CatalogManagementService catalogSvc,
        IInventoryOrderDeductionService inventoryDeduction,
        IOrderRepository orderRepo,
        IOrderRealtimeNotifier orderRealtimeNotifier,
        IWaiterCallRepository callRepo,
        IGlobalSettingRepository settingRepo,
        IClock clock,
        CancellationToken ct)
    {
        var tenantId = operatorUser.TenantId ?? tab.TenantId;
        if (tenantId == Guid.Empty) return;

        var utcNow = clock.UtcNow;
        var methodInt = paymentMethodCode is 1 or 2 or 3 or 4 or 5 or 9 ? paymentMethodCode.Value : (int)PaymentMethod.Pix;
        var effectiveTendered = methodInt == (int)PaymentMethod.Cash && tenderedAmount.HasValue && tenderedAmount.Value >= recordedAmount
            ? decimal.Round(tenderedAmount.Value, 2, MidpointRounding.ToEven)
            : decimal.Round(recordedAmount, 2, MidpointRounding.ToEven);
        var changeGiven = methodInt == (int)PaymentMethod.Cash
            ? Math.Max(0m, decimal.Round(effectiveTendered - recordedAmount, 2, MidpointRounding.ToEven))
            : 0m;

        var jsonOpts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var payKey = $"tab_payments:{tab.Id:N}";
        var paySetting = await settingRepo.FindByKeyAsync(payKey, ct);
        var paymentList = new List<RecordedTabPaymentDto>();
        if (paySetting is not null && !string.IsNullOrWhiteSpace(paySetting.Value))
        {
            try
            {
                paymentList = JsonSerializer.Deserialize<List<RecordedTabPaymentDto>>(paySetting.Value, jsonOpts) ?? [];
            }
            catch
            {
                paymentList = [];
            }
        }
        paymentList.Add(new RecordedTabPaymentDto(methodInt, decimal.Round(recordedAmount, 2, MidpointRounding.ToEven), effectiveTendered, changeGiven));
        var updatedJson = JsonSerializer.Serialize(paymentList, jsonOpts);
        if (paySetting is null)
        {
            var created = new GlobalPlatformSetting(Guid.NewGuid(), payKey, updatedJson, $"Pagamentos comanda {tab.TabCode}", false);
            created.SetCreatedAudit(utcNow);
            await settingRepo.AddAsync(created, ct);
        }
        else
        {
            paySetting.UpdateValue(updatedJson);
            paySetting.SetUpdatedAudit(utcNow);
        }
        await settingRepo.SaveChangesAsync(ct);

        if (tab.Status != DiningTabStatus.Closed)
            return;

        DiningTable? linkedTable = tab.DiningTableId.HasValue
            ? await tableRepo.FindByIdAsync(tab.DiningTableId.Value, ct)
            : null;

        var needsElevatedSyncActor =
            !operatorUser.HasPermission(SystemModules.Pdv, PermissionAction.Create) ||
            !operatorUser.HasPermission(SystemModules.Catalog, PermissionAction.Edit) ||
            !operatorUser.HasPermission(SystemModules.Inventory, PermissionAction.Edit) ||
            !operatorUser.HasPermission(SystemModules.Orders, PermissionAction.Edit);

        var syncActor = needsElevatedSyncActor
            ? User.CreateEstablishmentUser(
                tenantId,
                operatorUser.FullName,
                $"salao-sync-{operatorUser.Id:N}@pitako.local",
                "SalaoSync!2026",
                EstablishmentRole.Manager).Value
            : operatorUser;

        // 1. Baixa automática no catálogo, fichas técnicas/estoque e ranking de vendas
        var activeProductItems = tab.Items
            .Where(i => i.Status != DiningTabItemStatus.Cancelled && i.ProductId.HasValue && i.ProductId.Value != Guid.Empty && i.Quantity > 0)
            .ToList();

        if (activeProductItems.Count > 0)
        {
            var stockTuples = activeProductItems
                .Select(i => (i.ProductId!.Value, (Guid?)null, i.Quantity))
                .ToList();
            await catalogSvc.ValidateAndDecrementCatalogStockAsync(stockTuples, ct);

            var stockLines = activeProductItems
                .GroupBy(i => i.ProductId!.Value)
                .Select(g => new OrderStockLineInput(g.Key, g.Sum(x => x.Quantity)))
                .ToList();
            await inventoryDeduction.DeductForOrderSaleAsync(
                syncActor,
                tab.Id,
                tab.TabCode,
                stockLines,
                ct);

            var soldCounts = activeProductItems
                .GroupBy(i => i.ProductId!.Value)
                .Select(g => new PdvSoldProductCountReq(g.Key, g.Sum(x => x.Quantity), null))
                .ToList();
            await PdvSalesRankingHelper.IncrementCountsAsync(settingRepo, tenantId, soldCounts, utcNow, ct);
        }

        // 2. Tradução da(s) forma(s) de pagamento e confirmação no Kanban (/pedidos)
        static string LabelForMethod(int m) => m switch
        {
            1 => "Dinheiro",
            2 => "PIX",
            3 => "Cartão Débito",
            4 => "Cartão Crédito",
            5 => "Vale Refeição",
            _ => "Outros"
        };
        var paymentLabel = string.Join(" + ", paymentList.Select(p => LabelForMethod(p.Method)).Distinct());
        if (string.IsNullOrWhiteSpace(paymentLabel))
            paymentLabel = LabelForMethod(methodInt);

        var recentOrders = await orderRepo.ListRecentAllAsync(250, ct);
        var matchedOrders = recentOrders
            .Where(o =>
                o.Status != OrderStatus.Cancelled &&
                ((o.IdempotencyKey != null &&
                  (string.Equals(o.IdempotencyKey, $"ss-QrCodeTable-{tab.TabCode}", StringComparison.OrdinalIgnoreCase) ||
                   o.IdempotencyKey.StartsWith($"ss-QrCodeTable-{tab.TabCode}-", StringComparison.OrdinalIgnoreCase))) ||
                 (linkedTable is not null &&
                  o.Channel is OrderChannel.QrCodeTable or OrderChannel.TableWaiter &&
                  string.Equals(o.DeliveryAddressSummary, $"Mesa {linkedTable.TableCode}", StringComparison.OrdinalIgnoreCase) &&
                  o.PlacedAtUtc >= tab.OpenedAtUtc.AddMinutes(-2))))
            .ToList();

        Guid? primaryOrderId = matchedOrders.FirstOrDefault()?.Id;
        if (matchedOrders.Count > 0)
        {
            var updatedOrders = new List<Order>(matchedOrders.Count);
            foreach (var match in matchedOrders)
            {
                var trackedOrder = await orderRepo.FindByIdAsync(match.Id, ct);
                if (trackedOrder is null) continue;
                trackedOrder.ConfirmPayment(
                    operatorUser.Id,
                    $"Pago no Salão ({paymentLabel}) · Comanda {tab.TabCode}",
                    utcNow,
                    paymentLabel);
                updatedOrders.Add(trackedOrder);
            }
            if (updatedOrders.Count > 0)
            {
                await orderRepo.SaveChangesAsync(ct);
                foreach (var ord in updatedOrders)
                {
                    await orderRealtimeNotifier.NotifyAsync(
                        new OrderRealtimeEvent(ord.TenantId, ord.Id, ord.OrderNumber, "OrderPaymentConfirmed", ord.Status, utcNow),
                        ct);
                }
            }
        }

        // 3. Registro automático no Histórico de Vendas (PDV)
        Guid? resolvedSessionId = null;
        if (cashRegisterSessionId.HasValue && cashRegisterSessionId.Value != Guid.Empty)
        {
            var requestedSession = await regRepo.FindByIdAsync(cashRegisterSessionId.Value, ct);
            if (requestedSession is not null && requestedSession.Status == CashRegisterStatus.Open)
                resolvedSessionId = requestedSession.Id;
        }
        if (!resolvedSessionId.HasValue)
        {
            var openSessions = await regRepo.ListOpenAsync(ct);
            resolvedSessionId = openSessions.FirstOrDefault()?.Id;
        }
        if (!resolvedSessionId.HasValue)
        {
            var openRes = await pdvSvc.OpenSessionAsync(syncActor, "SALAO-01", 0m, null, ct);
            if (openRes.IsSuccess)
            {
                resolvedSessionId = openRes.Value.Id;
            }
            else
            {
                var fallbackOpen = await regRepo.ListOpenAsync(ct);
                resolvedSessionId = fallbackOpen.FirstOrDefault()?.Id;
            }
        }

        if (resolvedSessionId.HasValue)
        {
            var snapshotLines = tab.Items
                .Where(i => i.Status != DiningTabItemStatus.Cancelled)
                .Select(i => new
                {
                    id = i.Id.ToString(),
                    productId = i.ProductId,
                    variationId = (Guid?)null,
                    imgSrc = (string?)null,
                    title = i.ItemTitle,
                    detail = string.IsNullOrWhiteSpace(i.CustomizationSummary) ? $"Mesa {linkedTable?.TableCode ?? tab.TabCode}" : i.CustomizationSummary,
                    note = (string?)null,
                    quantity = i.Quantity,
                    unitPrice = i.UnitPrice.Amount,
                    total = i.LineSubtotal.Amount
                })
                .ToList();

            if (tab.ServiceChargeAmount.Amount > 0m)
            {
                snapshotLines.Add(new
                {
                    id = $"tip-{tab.Id:N}",
                    productId = (Guid?)null,
                    variationId = (Guid?)null,
                    imgSrc = (string?)null,
                    title = $"Taxa de Serviço / Gorjeta ({tab.ServiceChargePercent:0.##}%)",
                    detail = $"Comanda {tab.TabCode}",
                    note = (string?)null,
                    quantity = 1,
                    unitPrice = tab.ServiceChargeAmount.Amount,
                    total = tab.ServiceChargeAmount.Amount
                });
            }

            var targetTotal = tab.TotalAmount.Amount;
            var allocInputs = paymentList
                .Where(p => p.Amount > 0m)
                .Select(p => new PdvPaymentAllocationInput((PaymentMethod)p.Method, p.Amount, Math.Max(p.Amount, p.Tendered)))
                .ToList();

            if (allocInputs.Count == 0 && targetTotal > 0m)
            {
                allocInputs.Add(new PdvPaymentAllocationInput((PaymentMethod)methodInt, targetTotal, Math.Max(targetTotal, effectiveTendered)));
            }
            else if (allocInputs.Count > 0)
            {
                var diff = decimal.Round(targetTotal - allocInputs.Sum(x => x.AllocatedAmount), 2, MidpointRounding.ToEven);
                if (diff != 0m)
                {
                    var last = allocInputs[^1];
                    var adjustedAlloc = Math.Max(0.01m, last.AllocatedAmount + diff);
                    allocInputs[^1] = new PdvPaymentAllocationInput(last.Method, adjustedAlloc, Math.Max(adjustedAlloc, last.TenderedAmount ?? adjustedAlloc));
                }
            }

            if (targetTotal > 0m && allocInputs.Count > 0)
            {
                var customerTitle = linkedTable is not null
                    ? $"Mesa {linkedTable.TableCode} · {tab.CustomerName}"
                    : $"{tab.TabCode} · {tab.CustomerName}";

                await pdvSvc.SettleSaleAsync(
                    syncActor,
                    new SettlePdvSaleRequest(
                        resolvedSessionId.Value,
                        targetTotal,
                        allocInputs,
                        OrderId: primaryOrderId,
                        DiscountAmount: 0m,
                        DiscountReason: null,
                        DiscountApprover: null,
                        IdempotencyKey: $"dining-tab-close:{tab.Id:N}",
                        CustomerName: customerTitle,
                        CustomerCpf: null,
                        OperatorName: operatorUser.FullName,
                        ItemsSnapshotJson: JsonSerializer.Serialize(snapshotLines, jsonOpts)),
                    ct);
            }
        }

        // 4. Conclui notificações de pedido de conta dessa comanda
        var pendingCalls = await callRepo.ListPendingAsync(ct);
        var callsToResolve = pendingCalls
            .Where(w => w.DiningTabId == tab.Id)
            .ToList();
        if (callsToResolve.Count > 0)
        {
            foreach (var wc in callsToResolve)
            {
                var trackedCall = await callRepo.FindByIdAsync(wc.Id, ct);
                trackedCall?.Complete(operatorUser.Id, utcNow);
            }
            await callRepo.SaveChangesAsync(ct);
        }
    }

    internal static async Task SyncCancelledOrderWithDiningTableAsync(
        Order cancelledOrder,
        string reason,
        Guid actorUserId,
        IDiningTabRepository tabRepo,
        IDiningTableRepository tableRepo,
        IOrderRepository orderRepo,
        IQrTableSessionRepository sessionRepo,
        IWaiterCallRepository callRepo,
        IClock clock,
        CancellationToken ct)
    {
        if (cancelledOrder.Channel is not (OrderChannel.QrCodeTable or OrderChannel.TableWaiter))
            return;

        var openTabs = await tabRepo.ListOpenTabsAsync(ct);
        if (openTabs.Count == 0)
            return;

        DiningTab? matchedSummary = null;
        DiningTable? matchedTable = null;

        foreach (var t in openTabs)
        {
            if (!string.IsNullOrWhiteSpace(cancelledOrder.IdempotencyKey) &&
                (string.Equals(cancelledOrder.IdempotencyKey, $"ss-QrCodeTable-{t.TabCode}", StringComparison.OrdinalIgnoreCase) ||
                 cancelledOrder.IdempotencyKey.StartsWith($"ss-QrCodeTable-{t.TabCode}-", StringComparison.OrdinalIgnoreCase) ||
                 cancelledOrder.IdempotencyKey.StartsWith($"ss-TableWaiter-{t.TabCode}-", StringComparison.OrdinalIgnoreCase)))
            {
                matchedSummary = t;
                matchedTable = t.DiningTableId.HasValue ? await tableRepo.FindByIdAsync(t.DiningTableId.Value, ct) : null;
                break;
            }
        }

        if (matchedSummary is null && !string.IsNullOrWhiteSpace(cancelledOrder.DeliveryAddressSummary))
        {
            foreach (var t in openTabs)
            {
                if (!t.DiningTableId.HasValue) continue;
                var tbl = await tableRepo.FindByIdAsync(t.DiningTableId.Value, ct);
                if (tbl is not null &&
                    string.Equals(cancelledOrder.DeliveryAddressSummary.Trim(), $"Mesa {tbl.TableCode}", StringComparison.OrdinalIgnoreCase))
                {
                    matchedSummary = t;
                    matchedTable = tbl;
                    break;
                }
            }
        }

        if (matchedSummary is null)
            return;

        var trackedTab = await tabRepo.FindByIdAsync(matchedSummary.Id, ct);
        if (trackedTab is null || trackedTab.Status is DiningTabStatus.Closed or DiningTabStatus.Cancelled)
            return;

        var utcNow = clock.UtcNow;
        var cancelReason = string.IsNullOrWhiteSpace(reason) ? "Pedido cancelado no painel" : reason.Trim();

        foreach (var ordItem in cancelledOrder.Items)
        {
            var titleTrim = (ordItem.ItemTitle ?? string.Empty).Trim();
            var matchItem = trackedTab.Items
                .FirstOrDefault(i =>
                    i.Status != DiningTabItemStatus.Cancelled &&
                    ordItem.ProductId.HasValue &&
                    i.ProductId == ordItem.ProductId &&
                    i.Quantity == ordItem.Quantity &&
                    string.Equals(i.ItemTitle.Trim(), titleTrim, StringComparison.OrdinalIgnoreCase))
                ?? trackedTab.Items.FirstOrDefault(i =>
                    i.Status != DiningTabItemStatus.Cancelled &&
                    i.Quantity == ordItem.Quantity &&
                    string.Equals(i.ItemTitle.Trim(), titleTrim, StringComparison.OrdinalIgnoreCase))
                ?? trackedTab.Items.FirstOrDefault(i =>
                    i.Status != DiningTabItemStatus.Cancelled &&
                    string.Equals(i.ItemTitle.Trim(), titleTrim, StringComparison.OrdinalIgnoreCase));

            if (matchItem is not null)
            {
                trackedTab.CancelItem(matchItem.Id, cancelReason, actorUserId, utcNow);
            }
        }

        var remainingActiveItems = trackedTab.Items.Count(i => i.Status != DiningTabItemStatus.Cancelled);
        var recentOrders = await orderRepo.ListRecentAllAsync(250, ct);
        var linkedTableCode = matchedTable?.TableCode;
        var hasOtherActiveOrder = recentOrders.Any(o =>
            o.Id != cancelledOrder.Id &&
            o.Status != OrderStatus.Cancelled &&
            o.PlacedAtUtc >= trackedTab.OpenedAtUtc.AddMinutes(-2) &&
            ((o.IdempotencyKey != null &&
              (string.Equals(o.IdempotencyKey, $"ss-QrCodeTable-{trackedTab.TabCode}", StringComparison.OrdinalIgnoreCase) ||
               o.IdempotencyKey.StartsWith($"ss-QrCodeTable-{trackedTab.TabCode}-", StringComparison.OrdinalIgnoreCase) ||
               o.IdempotencyKey.StartsWith($"ss-TableWaiter-{trackedTab.TabCode}-", StringComparison.OrdinalIgnoreCase))) ||
             (!string.IsNullOrWhiteSpace(linkedTableCode) &&
              o.Channel is OrderChannel.QrCodeTable or OrderChannel.TableWaiter &&
              string.Equals(o.DeliveryAddressSummary?.Trim(), $"Mesa {linkedTableCode}", StringComparison.OrdinalIgnoreCase))));

        if (remainingActiveItems == 0 && !hasOtherActiveOrder && trackedTab.PaidAmount.Amount == 0m)
        {
            DiningTable? trackedTable = trackedTab.DiningTableId.HasValue
                ? await tableRepo.FindByIdAsync(trackedTab.DiningTableId.Value, ct)
                : null;
            trackedTab.CancelWithoutConsumption(actorUserId, trackedTable, utcNow);
            await tabRepo.SaveChangesAsync(ct);

            if (trackedTable is not null)
            {
                var activeSess = await sessionRepo.FindActiveByTableAsync(trackedTable.Id, ct);
                if (activeSess is not null)
                {
                    activeSess.Close(utcNow);
                    await sessionRepo.SaveChangesAsync(ct);
                }
            }

            var pendingCalls = (await callRepo.ListPendingAsync(ct))
                .Where(c => c.DiningTabId == trackedTab.Id || (trackedTable is not null && c.DiningTableId == trackedTable.Id))
                .ToList();
            if (pendingCalls.Count > 0)
            {
                foreach (var pc in pendingCalls)
                {
                    var trackedCall = await callRepo.FindByIdAsync(pc.Id, ct);
                    trackedCall?.Complete(actorUserId, utcNow);
                }
                await callRepo.SaveChangesAsync(ct);
            }
        }
        else
        {
            await tabRepo.SaveChangesAsync(ct);
        }
    }

    public sealed record PdvSoldProductCountReq(Guid ProductId, int Quantity, Guid? VariationId = null);
    public sealed record CancelPdvSaleReq(string? Reason = null);
    public sealed record PdvSaleSnapshotItemDto(
        Guid? ProductId = null,
        Guid? VariationId = null,
        string? Title = null,
        string? Detail = null,
        decimal Quantity = 0m,
        decimal UnitPrice = 0m,
        decimal Total = 0m);

    private static void MapOrdersPixAndDeliveryRouteEndpoints(RouteGroupBuilder v1)
    {
        v1.MapGet("/orders/all", async (
            ApiSecurityGuard guard,
            IOrderRepository orderRepo,
            IMarketplaceInboundEventRepository inboundRepo,
            IMarketplaceStoreBindingRepository bindingRepo,
            PitakoMercadoPagoService mpService,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Orders, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId ?? Guid.Empty;
            var awaitingIds = tenantId != Guid.Empty
                ? await mpService.ListAwaitingPaymentOrderIdsAsync(tenantId, ct)
                : [];
            var list = await orderRepo.ListRecentAllAsync(500, ct);
            var recentInbound = await inboundRepo.ListRecentAsync(500, ct);
            var storeBindings = await bindingRepo.ListAllAsync(ct);

            var bindingsById = storeBindings.ToDictionary(b => b.Id);
            var bindingsByProvMerch = storeBindings
                .GroupBy(b => $"{b.Provider}:{b.ExternalMerchantId}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var inboundByOrderId = recentInbound
                .Where(e => e.InternalOrderId.HasValue)
                .GroupBy(e => e.InternalOrderId!.Value)
                .ToDictionary(g => g.Key, g => g.First());

            var inboundByIdempKey = recentInbound
                .GroupBy(e => $"mp-{e.Provider}-{e.ExternalEventId}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            static string CustomerOrderGroupKey(Order ord)
            {
                var digits = new string((ord.CustomerPhone ?? string.Empty).Where(char.IsDigit).ToArray());
                if (digits.Length >= 8) return $"p:{digits}";
                return $"n:{(ord.CustomerName ?? "cliente").Trim().ToLowerInvariant()}";
            }

            static string FormatProviderName(MarketplaceProvider prov) => prov switch
            {
                MarketplaceProvider.IFood => "iFood",
                MarketplaceProvider.Food99 => "99Food",
                MarketplaceProvider.MenuDino => "MenuDino",
                MarketplaceProvider.OwnDeliveryWebhook => "Delivery Externo",
                MarketplaceProvider.Rappi => "Rappi",
                MarketplaceProvider.Aiqfome => "Aiqfome",
                MarketplaceProvider.DeliveryMuch => "Delivery Much",
                MarketplaceProvider.Keeta => "Keeta",
                MarketplaceProvider.FoodToSave => "Food To Save",
                _ => prov.ToString()
            };

            (string SourceKey, string SourceCategory, string SourceLabel, string? SourceProvider, string? SourceMerchantId) ResolveOrigin(Order ord)
            {
                if (ord.Channel == OrderChannel.Marketplace)
                {
                    MarketplaceInboundEvent? ev = null;
                    if (!inboundByOrderId.TryGetValue(ord.Id, out ev) && !string.IsNullOrWhiteSpace(ord.IdempotencyKey))
                        inboundByIdempKey.TryGetValue(ord.IdempotencyKey, out ev);

                    if (ev is not null)
                    {
                        MarketplaceStoreBinding? binding = null;
                        if (ev.StoreBindingId.HasValue)
                            bindingsById.TryGetValue(ev.StoreBindingId.Value, out binding);
                        if (binding is null)
                            bindingsByProvMerch.TryGetValue($"{ev.Provider}:{ev.ExternalMerchantId}", out binding);

                        var provDisplay = FormatProviderName(ev.Provider);
                        var storeName = binding?.ExternalStoreName;
                        var label = !string.IsNullOrWhiteSpace(storeName) ? $"{provDisplay} · {storeName}" : provDisplay;
                        var key = $"mp:{ev.Provider}:{ev.ExternalMerchantId}";
                        return (key, provDisplay, label, ev.Provider.ToString(), ev.ExternalMerchantId);
                    }

                    var num = ord.OrderNumber ?? string.Empty;
                    if (num.StartsWith("IF-", StringComparison.OrdinalIgnoreCase)) return ("mp:IFood", "iFood", "iFood", "IFood", null);
                    if (num.StartsWith("99-", StringComparison.OrdinalIgnoreCase)) return ("mp:Food99", "99Food", "99Food", "Food99", null);
                    if (num.StartsWith("MD-", StringComparison.OrdinalIgnoreCase)) return ("mp:MenuDino", "MenuDino", "MenuDino", "MenuDino", null);
                    if (num.StartsWith("DP-", StringComparison.OrdinalIgnoreCase)) return ("mp:OwnDeliveryWebhook", "Delivery Externo", "Delivery Externo", "OwnDeliveryWebhook", null);
                    if (num.StartsWith("RP-", StringComparison.OrdinalIgnoreCase)) return ("mp:Rappi", "Rappi", "Rappi", "Rappi", null);
                    if (num.StartsWith("AQ-", StringComparison.OrdinalIgnoreCase)) return ("mp:Aiqfome", "Aiqfome", "Aiqfome", "Aiqfome", null);
                    return ("mp:Other", "Marketplace", "Marketplace", null, null);
                }

                return ord.Channel switch
                {
                    OrderChannel.WhatsApp => ("whatsapp", "WhatsApp", "WhatsApp", "WhatsApp", null),
                    OrderChannel.OwnDeliveryMenu => ("own_delivery", "Cardápio Próprio", "Cardápio Próprio", "OwnDeliveryMenu", null),
                    OrderChannel.PdvCounter => ("pdv", "PDV / Balcão", "PDV / Balcão", "PdvCounter", null),
                    OrderChannel.SelfServiceTotem => ("totem", "Totem", "Totem", "SelfServiceTotem", null),
                    OrderChannel.QrCodeTable => ("salao_qr", "Mesa QR", "Mesa QR", "QrCodeTable", null),
                    OrderChannel.TableWaiter => ("salao", "Salão / Garçom", "Salão / Garçom", "TableWaiter", null),
                    _ => ("other", ord.Channel.ToString(), ord.Channel.ToString(), ord.Channel.ToString(), null)
                };
            }

            var countsByCustomer = list
                .Where(o => o.Status != OrderStatus.Cancelled)
                .GroupBy(CustomerOrderGroupKey)
                .ToDictionary(g => g.Key, g => g.Count());

            return Results.Ok(list.Take(250).Select(o =>
            {
                var key = CustomerOrderGroupKey(o);
                var totalCustomerOrders = countsByCustomer.TryGetValue(key, out var cnt) ? cnt : 1;
                var origin = ResolveOrigin(o);
                string? pickupCallCode = null;
                if (o.Channel == OrderChannel.SelfServiceTotem && !string.IsNullOrWhiteSpace(o.IdempotencyKey))
                {
                    const string prefix = "ss-SelfServiceTotem-";
                    if (o.IdempotencyKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var tail = o.IdempotencyKey[prefix.Length..];
                        var lastDash = tail.LastIndexOf('-');
                        if (lastDash > 0)
                            pickupCallCode = tail[..lastDash];
                    }
                }
                return new
                {
                    o.Id,
                    o.OrderNumber,
                    pickupCallCode,
                    isTestOrder = o.OrderNumber.StartsWith("TESTE-", StringComparison.OrdinalIgnoreCase),
                    channel = o.Channel.ToString(),
                    sourceKey = origin.SourceKey,
                    sourceCategory = origin.SourceCategory,
                    sourceLabel = origin.SourceLabel,
                    sourceProvider = origin.SourceProvider,
                    sourceMerchantId = origin.SourceMerchantId,
                    fulfillmentMode = o.FulfillmentMode.ToString(),
                    fulfillmentModeCode = (int)o.FulfillmentMode,
                    status = o.Status.ToString(),
                    statusCode = (int)o.Status,
                    o.CustomerName,
                    o.CustomerPhone,
                    customerOrderCount = totalCustomerOrders,
                    customerPreviousOrdersCount = Math.Max(0, totalCustomerOrders - 1),
                    o.DeliveryAddressSummary,
                    o.DestinationLatitude,
                    o.DestinationLongitude,
                    deliveryPinCode = o.DeliveryPinCode,
                    o.PaymentMethod,
                    o.IsPaymentConfirmed,
                    awaitingOnlinePayment = !o.IsPaymentConfirmed && awaitingIds.Contains(o.Id),
                    itemsSubtotal = o.ItemsSubtotal.Amount,
                    itemsDiscount = o.ItemsDiscount.Amount,
                    netDeliveryFee = o.NetDeliveryFee.Amount,
                    totalAmount = o.TotalAmount.Amount,
                    o.PlacedAtUtc,
                    o.CompletedAtUtc,
                    o.CancelledAtUtc,
                    cancellationReason = o.CancellationReason,
                    items = o.Items.Select(i => new { i.Id, i.ItemTitle, i.CustomizationSummaryText, i.Quantity, lineSubtotal = i.LineSubtotal.Amount, i.CustomerNotes })
                };
            }));
        });

        v1.MapPost("/orders/{id:guid}/confirm-payment", async (
            Guid id,
            ConfirmOrderPaymentReq? req,
            ApiSecurityGuard guard,
            OrderManagementService svc,
            IOrderRepository orderRepo,
            ITenantRepository tenantRepo,
            IOrderRealtimeNotifier realtimeNotifier,
            PitakoMercadoPagoService mpService,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IInboxRealtimeNotifier inboxNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Orders, ct);
            if (err is not null) return err;

            var tenant = user!.TenantId.HasValue ? await tenantRepo.FindByIdAsync(user.TenantId.Value, ct) : null;
            var order = await orderRepo.FindByIdAsync(id, ct);
            if (order is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Order.NotFound", "Pedido não encontrado."));

            if (tenant is not null)
            {
                await ReleaseOrderAfterPaymentConfirmedAsync(
                    tenant, order, user, req?.Notes ?? "Pagamento confirmado manualmente pelo operador", null,
                    tenantRepo, svc, orderRepo, settingRepo, realtimeNotifier, mpService, channelRepo, convRepo, protector, configuration, inboxNotifier, clock, ct);
                order = await orderRepo.FindByIdAsync(id, ct) ?? order;
                return Results.Ok(new { order.Id, order.OrderNumber, order.IsPaymentConfirmed });
            }

            var res = await svc.ConfirmPaymentAsync(user!, id, req?.Notes, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            return Results.Ok(new { res.Value.Id, res.Value.OrderNumber, res.Value.IsPaymentConfirmed });
        });

        v1.MapGet("/public/store/{slug}/orders/{orderNumber}/pix", async (
            string slug,
            string orderNumber,
            string? phone,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            IOrderRepository orderRepo,
            IGlobalSettingRepository settingRepo,
            PitakoMercadoPagoService mpService,
            HttpContext http,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou inativo no momento."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var order = await orderRepo.FindByOrderNumberAsync(orderNumber, ct);
            if (order is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Order.NotFound", "Pedido não encontrado."));

            var storedDigits = new string((order.CustomerPhone ?? string.Empty).Where(char.IsDigit).ToArray());
            var inputDigits = new string((phone ?? string.Empty).Where(char.IsDigit).ToArray());
            var phoneVerified = !string.IsNullOrWhiteSpace(storedDigits) &&
                (storedDigits.Length >= 4
                    ? inputDigits.Length >= 4 && storedDigits.EndsWith(inputDigits, StringComparison.Ordinal)
                    : inputDigits.Length > 0 && string.Equals(storedDigits, inputDigits, StringComparison.Ordinal));
            if (!phoneVerified)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Order.PhoneVerificationRequired", "Informe os 4 últimos dígitos do telefone do pedido para visualizar o PIX."));

            string? pixCode = null;
            string? pixQrCodeBase64 = null;
            string? mpPaymentId = null;
            string? pixTicketUrl = null;

            var mpCfg = await mpService.GetStoreConfigAsync(tenant.Id, ct);
            if (mpCfg.HasAccessToken && !order.IsPaymentConfirmed)
            {
                var mpPix = await mpService.CreatePixPaymentForOrderAsync(
                    tenant, order, null, PitakoV1Endpoints.BuildMercadoPagoWebhookUrl(http, tenant.Slug), ct);
                if (mpPix.Ok)
                {
                    mpPaymentId = mpPix.PaymentId;
                    pixCode = mpPix.QrCode;
                    pixQrCodeBase64 = mpPix.QrCodeBase64;
                    pixTicketUrl = mpPix.TicketUrl;
                }
            }

            var pixKeyOverride = await PitakoPixPayloadGenerator.ResolveConfiguredPixKeyAsync(settingRepo, tenant.Id, ct);
            if (string.IsNullOrWhiteSpace(pixCode))
                pixCode = PitakoPixPayloadGenerator.BuildBrCode(tenant, order.OrderNumber, order.TotalAmount.Amount, pixKeyOverride);

            return Results.Ok(new
            {
                order.OrderNumber,
                amount = order.TotalAmount.Amount,
                isPaymentConfirmed = order.IsPaymentConfirmed,
                pixBrCode = pixCode,
                pixQrCodeBase64,
                pixTicketUrl,
                mpPaymentId,
                hasMercadoPagoOnline = mpCfg.HasAccessToken,
                pixKeyDisplay = !string.IsNullOrWhiteSpace(pixKeyOverride) ? pixKeyOverride : tenant.Cnpj.Formatted
            });
        }).RequireRateLimiting("public-order-tracking");

        v1.MapPost("/public/store/{slug}/orders/{orderNumber}/verify-pix", async (
            string slug,
            string orderNumber,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            IOrderRealtimeNotifier realtimeNotifier,
            IGlobalSettingRepository settingRepo,
            PitakoMercadoPagoService mpService,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IInboxRealtimeNotifier inboxNotifier,
            AuthenticationService authSvc,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou inativo no momento."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var order = await orderRepo.FindByOrderNumberAsync(orderNumber, ct);
            if (order is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Order.NotFound", "Pedido não encontrado."));

            if (!order.IsPaymentConfirmed)
            {
                var operatorUser = await guard.TryGetAuthenticatedStoreOperatorAsync(http, tenant.Id, ct);
                var isAuthorizedOperator = operatorUser is not null &&
                    (operatorUser.HasPermission(SystemModules.Orders, PermissionAction.Edit) ||
                     operatorUser.HasPermission(SystemModules.Pdv, PermissionAction.Create) ||
                     operatorUser.HasPermission(SystemModules.Finance, PermissionAction.Edit));
                var testModeHeader = http.Request.Headers["X-Pitako-Test-Mode"].FirstOrDefault();
                var isSandboxTestOrder = order.OrderNumber.StartsWith("TESTE-", StringComparison.OrdinalIgnoreCase) &&
                    await PitakoTestModeHelper.ValidateAsync(testModeHeader, tenant.Id, http, protector, authSvc, clock, ct);

                if (isAuthorizedOperator)
                {
                    await ReleaseOrderAfterPaymentConfirmedAsync(
                        tenant, order, operatorUser!, "Confirmação manual PIX pelo operador", null,
                        tenantRepo, orderSvc, orderRepo, settingRepo, realtimeNotifier, mpService, channelRepo, convRepo, protector, configuration, inboxNotifier, clock, ct);
                    order = await orderRepo.FindByOrderNumberAsync(orderNumber, ct) ?? order;
                }
                else if (isSandboxTestOrder)
                {
                    var testActor = User.CreateEstablishmentUser(tenant.Id, "Modo Teste PIX", $"pix-teste@{tenant.Slug}.local", "PixConfirm!2026", EstablishmentRole.Manager).Value;
                    await ReleaseOrderAfterPaymentConfirmedAsync(
                        tenant, order, testActor, "Confirmação simulada PIX (Modo Teste)", null,
                        tenantRepo, orderSvc, orderRepo, settingRepo, realtimeNotifier, mpService, channelRepo, convRepo, protector, configuration, inboxNotifier, clock, ct);
                    order = await orderRepo.FindByOrderNumberAsync(orderNumber, ct) ?? order;
                }
                else
                {
                    var mpPix = await mpService.CheckOrderPixStatusAsync(tenant, order, ct);
                    if (mpPix.IsApproved)
                    {
                        var gwActor = User.CreateEstablishmentUser(tenant.Id, "Mercado Pago PIX", $"mp-pix@{tenant.Slug}.local", "MpPix!2026", EstablishmentRole.Manager).Value;
                        await ReleaseOrderAfterPaymentConfirmedAsync(
                            tenant, order, gwActor, $"PIX aprovado Mercado Pago #{mpPix.PaymentId}", mpPix.PaymentId,
                            tenantRepo, orderSvc, orderRepo, settingRepo, realtimeNotifier, mpService, channelRepo, convRepo, protector, configuration, inboxNotifier, clock, ct);
                        order = await orderRepo.FindByOrderNumberAsync(orderNumber, ct) ?? order;
                    }
                    else
                    {
                        return Results.Ok(new
                        {
                            order.OrderNumber,
                            isPaymentConfirmed = false,
                            requiresConfirmation = true,
                            mpPaymentId = mpPix.PaymentId,
                            pixStatus = mpPix.Status,
                            pixQrCodeBase64 = mpPix.QrCodeBase64,
                            status = "Aguardando confirmação da loja ou conciliação bancária",
                            message = "PIX ainda aguardando conferência pela loja ou gateway configurado."
                        });
                    }
                }
            }

            return Results.Ok(new { order.OrderNumber, isPaymentConfirmed = true, status = "Pagamento PIX Confirmado" });
        }).RequireRateLimiting("public-interactive");

        v1.MapPost("/public/store/{slug}/orders/{orderNumber}/pay-online-card", async (
            string slug,
            string orderNumber,
            PayOnlineCardPublicReq req,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            IOrderRealtimeNotifier realtimeNotifier,
            IGlobalSettingRepository settingRepo,
            PitakoMercadoPagoService mpService,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IInboxRealtimeNotifier inboxNotifier,
            AuthenticationService authSvc,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou inativo no momento."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);
            var order = await orderRepo.FindByOrderNumberAsync(orderNumber, ct);
            if (order is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Order.NotFound", "Pedido não encontrado."));

            var operatorUser = await guard.TryGetAuthenticatedStoreOperatorAsync(http, tenant.Id, ct);
            var isAuthorizedOperator = operatorUser is not null &&
                (operatorUser.HasPermission(SystemModules.Orders, PermissionAction.Edit) ||
                 operatorUser.HasPermission(SystemModules.Pdv, PermissionAction.Create) ||
                 operatorUser.HasPermission(SystemModules.Finance, PermissionAction.Edit));
            var testModeHeader = http.Request.Headers["X-Pitako-Test-Mode"].FirstOrDefault();
            var isSandboxTestOrder = order.OrderNumber.StartsWith("TESTE-", StringComparison.OrdinalIgnoreCase) &&
                await PitakoTestModeHelper.ValidateAsync(testModeHeader, tenant.Id, http, protector, authSvc, clock, ct);

            var cleanLast4 = new string((req.CardLast4 ?? "").Where(char.IsDigit).ToArray());
            if (cleanLast4.Length > 4) cleanLast4 = cleanLast4[^4..];
            var installments = req.PaymentType.Contains("Débito", StringComparison.OrdinalIgnoreCase) ? 1 : Math.Clamp(req.Installments, 1, 12);
            var brand = string.IsNullOrWhiteSpace(req.CardBrand) ? "Cartão" : req.CardBrand.Trim();
            var label = $"{req.PaymentType} ({brand} ****{(cleanLast4.Length == 4 ? cleanLast4 : "0000")}{(installments > 1 ? $" · {installments}x" : "")})";

            if (!isAuthorizedOperator && !isSandboxTestOrder)
            {
                var mpCfg = await mpService.GetStoreConfigAsync(tenant.Id, ct);
                if (!mpCfg.HasAccessToken || string.IsNullOrWhiteSpace(req.MercadoPagoCardToken))
                {
                    return ApiSecurityGuard.ProblemFromError(Error.Forbidden(
                        "Payment.OnlineGatewayRequired",
                        "Confirmação de cartão online requer tokenização Mercado Pago ou operador autenticado da loja."));
                }

                if (order.IsPaymentConfirmed)
                {
                    return Results.Ok(new
                    {
                        order.OrderNumber,
                        isPaymentConfirmed = true,
                        paymentMethod = order.PaymentMethod ?? label,
                        status = "Pagamento já confirmado anteriormente"
                    });
                }

                var cardRes = await mpService.CreateTokenizedCardPaymentForOrderAsync(
                    tenant,
                    order,
                    req.MercadoPagoCardToken!,
                    req.PaymentMethodId,
                    installments,
                    req.PayerEmail,
                    req.PayerDocNumber,
                    PitakoV1Endpoints.BuildMercadoPagoWebhookUrl(http, tenant.Slug),
                    ct);

                if (!cardRes.Ok)
                    return ApiSecurityGuard.ProblemFromError(Error.Validation("Payment.CardFailed", cardRes.ErrorMessage ?? "Pagamento no cartão não autorizado."));

                if (!cardRes.IsApproved)
                {
                    return Results.Ok(new
                    {
                        order.OrderNumber,
                        isPaymentConfirmed = false,
                        mpPaymentId = cardRes.PaymentId,
                        paymentStatus = cardRes.Status,
                        statusDetail = cardRes.StatusDetail,
                        threeDsUrl = cardRes.ThreeDsUrl,
                        status = $"Pagamento {cardRes.Status}: {cardRes.StatusDetail ?? "aguardando processamento"}"
                    });
                }

                var gwActor = User.CreateEstablishmentUser(tenant.Id, "Mercado Pago Cartão", $"mp-card@{tenant.Slug}.local", "MpCard!2026", EstablishmentRole.Manager).Value;
                await ReleaseOrderAfterPaymentConfirmedAsync(
                    tenant, order, gwActor, $"Cartão MP #{cardRes.PaymentId} aprovado ({label})", cardRes.PaymentId,
                    tenantRepo, orderSvc, orderRepo, settingRepo, realtimeNotifier, mpService, channelRepo, convRepo, protector, configuration, inboxNotifier, clock, ct);

                return Results.Ok(new
                {
                    order.OrderNumber,
                    isPaymentConfirmed = true,
                    mpPaymentId = cardRes.PaymentId,
                    paymentMethod = label,
                    status = "Pagamento Online Aprovado"
                });
            }

            if (!order.IsPaymentConfirmed)
            {
                var actor = operatorUser ?? User.CreateEstablishmentUser(tenant.Id, "Modo Teste Cartão", $"card-teste@{tenant.Slug}.local", "CardPay!2026", EstablishmentRole.Manager).Value;
                await ReleaseOrderAfterPaymentConfirmedAsync(
                    tenant, order, actor, $"Pagamento online aprovado ({label})", null,
                    tenantRepo, orderSvc, orderRepo, settingRepo, realtimeNotifier, mpService, channelRepo, convRepo, protector, configuration, inboxNotifier, clock, ct);
            }

            return Results.Ok(new { order.OrderNumber, isPaymentConfirmed = true, paymentMethod = label, status = "Pagamento Online Aprovado" });
        }).RequireRateLimiting("public-checkout");

        var delivery = v1.MapGroup("/delivery");

        delivery.MapGet("/couriers", async (
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IDeliveryCourierRepository courierRepo,
            IDeliveryDispatchRunRepository runRepo,
            IDeliveryHubRepository hubRepo,
            IUserRepository userRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, ct);
            if (err is not null) return err;

            var tenant = user!.TenantId.HasValue
                ? await tenantRepo.FindByIdAsync(user.TenantId.Value, ct)
                : null;
            var couriers = await courierRepo.ListAllAsync(ct);
            var runs = await runRepo.ListRecentAsync(30, ct);
            var activeOrderIds = await runRepo.ListActiveOrderIdsAsync(ct);
            var transferLogs = await hubRepo.ListRecentTransferLogsAsync(30, ct);
            var occurrences = await hubRepo.ListOccurrencesAsync(30, ct);
            var tenantUsers = user.TenantId.HasValue
                ? await userRepo.ListByTenantAsync(user.TenantId.Value, ct)
                : Array.Empty<User>();
            var courierUsers = tenantUsers
                .Where(u => u.IsActive && u.EstablishmentRole == EstablishmentRole.Courier)
                .OrderBy(u => u.FullName)
                .Select(u => new { u.Id, u.FullName, email = u.Email })
                .ToList();

            return Results.Ok(new
            {
                storeSlug = tenant?.Slug ?? string.Empty,
                storeName = tenant?.TradeName ?? string.Empty,
                couriers = couriers.Select(c =>
                {
                    var allowGps = c.IsActive && c.Availability != CourierAvailabilityStatus.Offline;
                    var hasFreshGps = allowGps &&
                                      c.LastKnownLatitude.HasValue &&
                                      c.LastKnownLongitude.HasValue &&
                                      c.LastLocationAtUtc.HasValue &&
                                      (DateTimeOffset.UtcNow - c.LastLocationAtUtc.Value) <= TimeSpan.FromMinutes(10);
                    return new
                    {
                        c.Id,
                        c.FullName,
                        c.Phone,
                        vehicleType = c.VehicleType.ToString(),
                        vehicleTypeCode = (int)c.VehicleType,
                        status = c.Availability.ToString(),
                        isActive = c.IsActive,
                        c.LicensePlate,
                        c.DocumentNumber,
                        c.PhotoUrl,
                        commissionMode = c.CommissionMode.ToString(),
                        commissionModeCode = (int)c.CommissionMode,
                        fixedCommissionAmount = c.FixedCommission.Amount,
                        c.FreightCommissionPercentage,
                        dailyRateAmount = c.DailyRate.Amount,
                        perKmRateAmount = c.PerKmRate.Amount,
                        c.LinkedUserId,
                        hasLiveGps = hasFreshGps,
                        lastKnownLatitude = allowGps ? c.LastKnownLatitude : null,
                        lastKnownLongitude = allowGps ? c.LastKnownLongitude : null,
                        lastLocationAtUtc = allowGps ? c.LastLocationAtUtc : null
                    };
                }),
                courierUsers,
                activeOrderIds,
                recentRuns = runs.Select(r => new
                {
                    r.Id,
                    r.CourierId,
                    r.RunCode,
                    status = r.Status.ToString(),
                    startedAtUtc = r.DispatchedAtUtc,
                    r.CompletedAtUtc,
                    r.CancelledAtUtc,
                    r.CancellationReason,
                    totalEstimatedDistanceKm = r.TotalEstimatedDistanceKm,
                    courierCommissionAmount = r.TotalCommission.Amount,
                    r.AssignedAtUtc,
                    stops = r.Stops.OrderBy(s => s.StopSequence).Select(s => new
                    {
                        s.Id,
                        s.StopSequence,
                        s.OrderId,
                        orderNumber = s.OrderNumberSnapshot,
                        customerName = s.CustomerNameSnapshot,
                        s.DestinationAddress,
                        s.DestinationLatitude,
                        s.DestinationLongitude,
                        distanceFromPreviousKm = s.LegDistanceKm,
                        commissionAmount = s.CourierCommission.Amount,
                        status = s.Status.ToString(),
                        failureReason = s.ResolutionNotes,
                        s.CompletedAtUtc
                    })
                }),
                transferLogs = transferLogs.Select(t => new
                {
                    t.Id,
                    t.OrderId,
                    t.OrderNumber,
                    sourceRunId = t.FromRunId,
                    targetRunId = t.ToRunId,
                    t.FromCourierName,
                    t.ToCourierName,
                    t.Reason,
                    t.TransferredAtUtc
                }),
                occurrences = occurrences.Select(o => new
                {
                    o.Id,
                    o.DispatchRunId,
                    dispatchStopId = o.StopId,
                    o.OrderId,
                    o.OrderNumber,
                    o.CourierId,
                    o.CourierName,
                    reasonCode = o.ReasonCode.ToString(),
                    o.ReasonLabel,
                    o.Details,
                    o.PhotoUrl,
                    o.Latitude,
                    o.Longitude,
                    resolutionStatus = o.ResolutionStatus.ToString(),
                    o.ResolutionNotes,
                    reportedAtUtc = o.OccurredAtUtc,
                    o.ResolvedAtUtc
                })
            });
        });

        delivery.MapPost("/couriers", async (
            RegisterCourierReq req,
            ApiSecurityGuard guard,
            CourierDispatchAndGpsService svc,
            Pitako.Modules.Security.Application.Services.UserAuthorizationService userAuth,
            IUserRepository userRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Create, ct);
            if (err is not null) return err;

            var (resolvedLinkedUserId, userErr) = await PitakoDeliveryFleetEndpoints.ResolveOrProvisionCourierUserAsync(
                user!,
                req.LinkedUserId,
                req.FullName,
                req.LoginEmail,
                req.LoginPassword,
                userAuth,
                userRepo,
                http,
                ct);
            if (userErr is not null) return userErr;

            var res = await svc.RegisterCourierAsync(
                user!,
                req.FullName,
                req.Phone,
                req.VehicleType,
                req.CommissionMode,
                req.FixedCommissionAmount,
                req.FreightCommissionPercentage,
                resolvedLinkedUserId,
                req.LicensePlate,
                ct,
                req.DocumentNumber,
                req.PhotoUrl,
                req.DailyRateAmount,
                req.PerKmRateAmount);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            var c = res.Value;
            return Results.Created($"/api/v1/delivery/couriers/{c.Id}", new
            {
                c.Id,
                c.FullName,
                c.Phone,
                vehicleType = c.VehicleType.ToString(),
                status = c.Availability.ToString(),
                c.IsActive,
                c.LicensePlate,
                c.DocumentNumber,
                c.PhotoUrl,
                commissionMode = c.CommissionMode.ToString(),
                fixedCommissionAmount = c.FixedCommission.Amount,
                c.FreightCommissionPercentage,
                dailyRateAmount = c.DailyRate.Amount,
                perKmRateAmount = c.PerKmRate.Amount,
                c.LinkedUserId
            });
        });

        delivery.MapPost("/dispatch-runs/optimize", async (
            OptimizeDispatchRunReq req,
            ApiSecurityGuard guard,
            CourierDispatchAndGpsService svc,
            IOrderRealtimeNotifier realtimeNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Create, ct);
            if (err is not null) return err;

            var stops = req.Stops.Select(s => new DispatchStopInput(
                s.OrderId ?? Guid.NewGuid(),
                s.OrderNumber,
                s.CustomerName,
                s.DestinationAddress,
                s.DestinationLatitude,
                s.DestinationLongitude,
                Money.Create(Math.Max(0m, s.DeliveryFee)).Value)).ToList();

            var res = await svc.CreateAndOptimizeDispatchRunAsync(user!, req.CourierId, req.OriginLatitude, req.OriginLongitude, stops, req.Notes, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            var r = res.Value;
            await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(r.TenantId, r.Id, r.RunCode, "DispatchRunOptimized", OrderStatus.Ready, clock.UtcNow), ct);
            return Results.Created($"/api/v1/delivery/dispatch-runs/{r.Id}", new
            {
                r.Id,
                r.CourierId,
                r.RunCode,
                status = r.Status.ToString(),
                totalPlannedDistanceKm = r.TotalEstimatedDistanceKm,
                courierCommissionAmount = r.TotalCommission.Amount,
                r.AssignedAtUtc,
                stops = r.Stops.OrderBy(s => s.StopSequence).Select(s => new
                {
                    s.Id,
                    sequenceNumber = s.StopSequence,
                    s.OrderId,
                    orderNumber = s.OrderNumberSnapshot,
                    customerName = s.CustomerNameSnapshot,
                    s.DestinationAddress,
                    s.DestinationLatitude,
                    s.DestinationLongitude,
                    distanceFromPreviousKm = s.LegDistanceKm,
                    status = s.Status.ToString()
                })
            });
        });

        delivery.MapPost("/dispatch-runs/{runId:guid}/start", async (
            Guid runId,
            ApiSecurityGuard guard,
            CourierDispatchAndGpsService svc,
            IDeliveryDispatchRunRepository runRepo,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            IOrderRealtimeNotifier realtimeNotifier,
            IDeliveryHubRepository hubRepo,
            IGlobalSettingRepository settingRepo,
            ITenantRepository tenantRepo,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IInboxRealtimeNotifier inboxNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var startRes = await svc.StartRunAsync(user!, runId, ct);
            if (startRes.IsFailure) return ApiSecurityGuard.ProblemFromError(startRes.Error);

            var tenantId = user!.TenantId ?? Guid.Empty;
            await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(tenantId, runId, string.Empty, "DispatchRunStarted", OrderStatus.Dispatched, clock.UtcNow), ct);
            var hubState = await DeliveryHubPersistenceHelper.LoadAsync(hubRepo, settingRepo, tenantId, clock.UtcNow, ct);

            var run = await runRepo.FindByIdAsync(runId, ct);
            if (run is not null)
            {
                foreach (var stop in run.Stops)
                {
                    var ordRes = await orderSvc.TransitionLogisticsOrderStatusAsync(user!, stop.OrderId, OrderStatus.Dispatched, "Saiu para entrega no romaneio", false, ct);
                    var ord = ordRes.IsSuccess ? ordRes.Value : await orderRepo.FindByIdAsync(stop.OrderId, ct);
                    if (ord is not null && hubState.Settings.WhatsappNotifyOnDispatch && tenantId != Guid.Empty)
                    {
                        var pinRes = await orderSvc.EnsureAndGetDeliveryPinAsync(ord.Id, ct);
                        var pinCode = pinRes.IsSuccess ? pinRes.Value.DeliveryPinCode : ord.DeliveryPinCode;
                        var pinPart = hubState.Settings.RequireDeliveryPin && !string.IsNullOrWhiteSpace(pinCode)
                            ? $" Seu PIN de confirmação na entrega é: {pinCode}."
                            : string.Empty;
                        try
                        {
                            await PitakoStoreSuiteEndpoints.TryNotifyCustomerOrderUpdateAsync(
                                tenantId,
                                ord,
                                $"🛵 Seu pedido #{ord.OrderNumber.TrimStart('#')} saiu para entrega!{pinPart}",
                                tenantRepo,
                                channelRepo,
                                convRepo,
                                clock.UtcNow,
                                ct,
                                settingRepo,
                                protector,
                                configuration,
                                inboxNotifier);
                        }
                        catch { /* notificação WhatsApp não bloqueia saída da rota */ }
                    }
                }
            }

            return Results.Ok(new { started = true, runId });
        });

        delivery.MapPost("/dispatch-runs/{runId:guid}/stops/{stopId:guid}/resolve", async (
            Guid runId,
            Guid stopId,
            ResolveDispatchStopReq? req,
            ApiSecurityGuard guard,
            CourierDispatchAndGpsService svc,
            IDeliveryDispatchRunRepository runRepo,
            IDeliveryHubRepository hubRepo,
            IGlobalSettingRepository settingRepo,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            ISecurityAuditRepository auditRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var existingRun = await runRepo.FindByIdAsync(runId, ct);
            if (existingRun is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Dispatch.NotFound", "Rota não encontrada."));
            var targetStop = existingRun.Stops.FirstOrDefault(s => s.Id == stopId);
            if (targetStop is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Dispatch.StopNotFound", "Parada não encontrada."));

            var delivered = req?.Delivered ?? true;
            var adminOverride = req?.AdminOverride == true && user!.EstablishmentRole != EstablishmentRole.Courier;
            var tenantId = user!.TenantId ?? Guid.Empty;
            var hubState = await DeliveryHubPersistenceHelper.LoadAsync(hubRepo, settingRepo, tenantId, clock.UtcNow, ct);

            var pinVerified = false;
            if (delivered && hubState.Settings.RequireDeliveryPin)
            {
                if (!adminOverride)
                {
                    var pinRes = await orderSvc.VerifyDeliveryPinForOrderAsync(targetStop.OrderId, req?.PinCode, ct);
                    if (pinRes.IsFailure)
                        return ApiSecurityGuard.ProblemFromError(pinRes.Error);
                    pinVerified = true;
                }
            }

            if (delivered && hubState.Settings.RequireDeliveryPhoto && string.IsNullOrWhiteSpace(req?.PhotoUrl) && !adminOverride)
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Delivery.PhotoRequired", "A loja exige comprovante fotográfico para finalizar a entrega."));

            var res = await svc.ResolveStopAsync(user!, runId, stopId, delivered, req?.Notes, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            var stop = res.Value.Stops.FirstOrDefault(s => s.Id == stopId);
            if (delivered && stop is not null)
            {
                var trRes = await orderSvc.TransitionLogisticsOrderStatusAsync(user!, stop.OrderId, OrderStatus.Completed, req?.Notes ?? "Entrega confirmada no painel", true, ct);
                if (trRes.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(trRes.Error);

                var confRes = DeliveryConfirmation.Create(
                    tenantId,
                    stop.OrderId,
                    res.Value.Id,
                    res.Value.CourierId,
                    stop.OrderNumberSnapshot,
                    pinVerified ? req?.PinCode : (adminOverride ? "OVERRIDE-ADMIN" : "BAIXA-PAINEL"),
                    pinVerified,
                    req?.PhotoUrl,
                    req?.Latitude,
                    req?.Longitude,
                    adminOverride ? $"[Override Admin por {user.FullName}] {req?.Notes}".Trim() : req?.Notes,
                    clock.UtcNow);
                if (confRes.IsSuccess)
                {
                    await hubRepo.AddConfirmationAsync(confRes.Value, ct);
                    await hubRepo.SaveChangesAsync(ct);
                }

                if (adminOverride)
                {
                    await auditRepo.AddAsync(new SecurityAuditLog(
                        Guid.NewGuid(), SecurityEventType.LogisticsOperation, UserScope.Establishment, tenantId, user.Id, null, user.Email, http.Connection.RemoteIpAddress?.ToString(), true, $"Delivery.PinOverrideCompleted: Baixa sem PIN de {stop.OrderNumberSnapshot}", clock.UtcNow), ct);
                }
            }

            return Results.Ok(new
            {
                runId = res.Value.Id,
                runStatus = res.Value.Status.ToString(),
                completedAtUtc = res.Value.CompletedAtUtc,
                pinVerified
            });
        });

        delivery.MapPost("/dispatch-runs/{runId:guid}/complete-all", async (
            Guid runId,
            ApiSecurityGuard guard,
            CourierDispatchAndGpsService svc,
            IDeliveryDispatchRunRepository runRepo,
            IDeliveryCourierRepository courierRepo,
            IDeliveryHubRepository hubRepo,
            IGlobalSettingRepository settingRepo,
            OrderManagementService orderSvc,
            ISecurityAuditRepository auditRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            CompleteAllDispatchReq? req = null;
            if ((http.Request.ContentLength ?? 0) > 0)
            {
                try { req = await JsonSerializer.DeserializeAsync<CompleteAllDispatchReq>(http.Request.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web), ct); }
                catch { /* ignora payload vazio */ }
            }

            var run = await runRepo.FindByIdAsync(runId, ct);
            if (run is null) return ApiSecurityGuard.ProblemFromError(Error.NotFound("Dispatch.NotFound", "Rota não encontrada."));

            if (user!.EstablishmentRole == EstablishmentRole.Courier)
            {
                var courier = await courierRepo.FindByIdAsync(run.CourierId, ct);
                if (courier is null || courier.LinkedUserId != user.Id)
                    return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Courier.CannotOperateAnotherCourier", "Entregador só pode finalizar sua própria rota."));
            }

            var pendingBefore = run.Stops.Where(s => s.Status == DeliveryStopStatus.Pending).OrderBy(s => s.StopSequence).ToList();
            var tenantId = user.TenantId ?? Guid.Empty;
            var hubState = await DeliveryHubPersistenceHelper.LoadAsync(hubRepo, settingRepo, tenantId, clock.UtcNow, ct);
            var adminOverride = req?.AdminOverride == true && user.EstablishmentRole != EstablishmentRole.Courier;

            if (hubState.Settings.RequireDeliveryPin && !adminOverride)
            {
                if (pendingBefore.Count > 1)
                {
                    return ApiSecurityGuard.ProblemFromError(Error.Validation(
                        "Delivery.PinPerStopRequired",
                        "Com PIN de entrega ativo, confirme cada parada individualmente informando o PIN do cliente (ou use baixa administrativa da loja)."));
                }
                if (pendingBefore.Count == 1)
                {
                    var pinRes = await orderSvc.VerifyDeliveryPinForOrderAsync(pendingBefore[0].OrderId, req?.PinCode, ct);
                    if (pinRes.IsFailure)
                        return ApiSecurityGuard.ProblemFromError(pinRes.Error);
                }
            }

            if (run.Status == DispatchRunStatus.Assigned)
            {
                var startRes = await svc.StartRunAsync(user!, runId, ct);
                if (startRes.IsFailure) return ApiSecurityGuard.ProblemFromError(startRes.Error);
            }

            run = await runRepo.FindByIdAsync(runId, ct);
            if (run is null) return ApiSecurityGuard.ProblemFromError(Error.NotFound("Dispatch.NotFound", "Rota não encontrada."));

            var pendingStops = run.Stops.Where(s => s.Status == DeliveryStopStatus.Pending).OrderBy(s => s.StopSequence).ToList();
            foreach (var stop in pendingStops)
            {
                var stopRes = await svc.ResolveStopAsync(user!, runId, stop.Id, true, req?.Notes ?? "Entrega confirmada em baixa da rota", ct);
                if (stopRes.IsSuccess)
                {
                    await orderSvc.TransitionLogisticsOrderStatusAsync(user!, stop.OrderId, OrderStatus.Completed, req?.Notes ?? "Baixa coletiva na rota", true, ct);
                    var confRes = DeliveryConfirmation.Create(
                        tenantId,
                        stop.OrderId,
                        runId,
                        run.CourierId,
                        stop.OrderNumberSnapshot,
                        adminOverride ? "OVERRIDE-ADMIN" : (req?.PinCode ?? "BAIXA-ROTA"),
                        !adminOverride && hubState.Settings.RequireDeliveryPin,
                        null,
                        null,
                        null,
                        req?.Notes ?? "Baixa coletiva de rota",
                        clock.UtcNow);
                    if (confRes.IsSuccess)
                        await hubRepo.AddConfirmationAsync(confRes.Value, ct);
                }
            }
            await hubRepo.SaveChangesAsync(ct);

            if (adminOverride && pendingStops.Count > 0)
            {
                await auditRepo.AddAsync(new SecurityAuditLog(
                    Guid.NewGuid(), SecurityEventType.LogisticsOperation, UserScope.Establishment, tenantId, user.Id, null, user.Email, http.Connection.RemoteIpAddress?.ToString(), true, $"Delivery.BulkRouteOverride: Baixa coletiva sem PIN ({pendingStops.Count} paradas)", clock.UtcNow), ct);
            }

            var updatedRun = await runRepo.FindByIdAsync(runId, ct);
            return Results.Ok(new
            {
                runId,
                runStatus = updatedRun?.Status.ToString() ?? "Completed",
                settledStops = pendingStops.Count,
                completedAtUtc = updatedRun?.CompletedAtUtc
            });
        });

        delivery.MapGet("/hub-ops", async (
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IDeliveryPolicyRepository policyRepo,
            IDeliveryCourierRepository courierRepo,
            IMarketplaceStoreBindingRepository bindingRepo,
            IDeliveryHubRepository hubRepo,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.View, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId ?? Guid.Empty;
            var tenant = tenantId != Guid.Empty ? await tenantRepo.FindByIdAsync(tenantId, ct) : null;
            var policy = await policyRepo.FindEffectivePolicyAsync(null, ct);
            var couriers = await courierRepo.ListAllAsync(ct);
            var bindings = await bindingRepo.ListAllAsync(ct);
            var state = await DeliveryHubPersistenceHelper.LoadAsync(hubRepo, settingRepo, tenantId, clock.UtcNow, ct);

            // GPS real exclusivamente de entregadores online/ativos com sinal recente (LGPD: corta rastreio quando Offline).
            var gpsPositions = couriers.Select(c =>
            {
                var allowGps = c.IsActive && c.Availability != CourierAvailabilityStatus.Offline;
                var hasFreshGps = allowGps &&
                                  c.LastKnownLatitude.HasValue &&
                                  c.LastKnownLongitude.HasValue &&
                                  c.LastLocationAtUtc.HasValue &&
                                  (clock.UtcNow - c.LastLocationAtUtc.Value) <= TimeSpan.FromMinutes(10);
                return new
                {
                    courierId = c.Id,
                    courierName = c.FullName,
                    status = c.Availability.ToString(),
                    vehicleType = c.VehicleType.ToString(),
                    hasLiveGps = hasFreshGps,
                    latitude = allowGps ? c.LastKnownLatitude : null,
                    longitude = allowGps ? c.LastKnownLongitude : null,
                    batteryPct = (int?)null,
                    lastPingUtc = allowGps ? c.LastLocationAtUtc : null
                };
            });

            return Results.Ok(new
            {
                storeSlug = tenant?.Slug ?? string.Empty,
                storeName = tenant?.TradeName ?? "Loja",
                settings = state.Settings,
                shifts = state.Shifts,
                chatMessages = state.ChatMessages.TakeLast(40),
                externalRequests = Array.Empty<ExternalFleetDispatchDto>(),
                confirmations = state.Confirmations.TakeLast(30),
                gpsPositions,
                policy = policy is null ? null : new
                {
                    mode = policy.CalculationMode.ToString(),
                    fixedAmount = policy.BaseFee.Amount,
                    freeOverAmount = policy.FreeShippingThreshold?.Amount,
                    estimatedMinutes = policy.BaseEstimatedMinutes,
                    maxRadiusKm = policy.MaxRadiusKm
                },
                integrations = bindings.Select(b => new
                {
                    b.Id,
                    provider = b.Provider.ToString(),
                    b.ExternalStoreName,
                    status = b.Status.ToString(),
                    b.AutoAcceptOrders,
                    b.LastSyncUtc
                })
            });
        });

        delivery.MapPut("/hub-ops/settings", async (
            DeliveryHubSettingsReq req,
            ApiSecurityGuard guard,
            IDeliveryHubRepository hubRepo,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Administer, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId ?? Guid.Empty;
            await DeliveryHubPersistenceHelper.LoadAsync(hubRepo, settingRepo, tenantId, clock.UtcNow, ct);
            var settings = await hubRepo.FindSettingsAsync(ct);
            if (settings is null)
            {
                settings = DeliveryHubSettings.CreateDefault(tenantId);
                await hubRepo.AddSettingsAsync(settings, ct);
            }

            settings.Update(
                req.AutoDispatchEnabled,
                req.SlaTargetMinutes,
                req.AutoSyncMarketplaces,
                req.RequireDeliveryPin ?? settings.RequireDeliveryPin,
                req.RequireDeliveryPhoto ?? settings.RequireDeliveryPhoto,
                req.WhatsappNotifyOnDispatch ?? settings.WhatsappNotifyOnDispatch);
            await hubRepo.SaveChangesAsync(ct);
            return Results.Ok(DeliveryHubPersistenceHelper.ToSettingsDto(settings));
        });

        delivery.MapPost("/hub-ops/auto-dispatch", async (
            ApiSecurityGuard guard,
            CourierDispatchAndGpsService dispatchSvc,
            IDeliveryCourierRepository courierRepo,
            IDeliveryDispatchRunRepository runRepo,
            IDeliveryPolicyRepository policyRepo,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            IDeliveryHubRepository hubRepo,
            ITenantRepository tenantRepo,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IInboxRealtimeNotifier inboxNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Create, ct);
            if (err is not null) return err;

            var couriers = (await courierRepo.ListAllAsync(ct))
                .Where(c => c.IsActive && c.CanAcceptDispatch())
                .ToList();
            if (couriers.Count == 0)
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Dispatch.NoCourier", "Nenhum motoboy próprio ativo e disponível para despacho."));

            var activeOrderIds = await runRepo.ListActiveOrderIdsAsync(ct);
            var allOrders = await orderRepo.ListRecentAllAsync(250, ct);
            var pendingDelivery = allOrders
                .Where(o => o.FulfillmentMode == FulfillmentMode.Delivery &&
                            !activeOrderIds.Contains(o.Id) &&
                            o.Status >= OrderStatus.Received &&
                            o.Status <= OrderStatus.Ready)
                .OrderByDescending(o => o.Status == OrderStatus.Ready)
                .ThenBy(o => o.PlacedAtUtc)
                .ToList();

            if (pendingDelivery.Count == 0)
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Dispatch.NoOrders", "Nenhum pedido de entrega disponível aguardando despacho."));

            var policy = await policyRepo.FindEffectivePolicyAsync(null, ct);
            var tenantId = user!.TenantId ?? Guid.Empty;
            var tenant = tenantId != Guid.Empty ? await tenantRepo.FindByIdAsync(tenantId, ct) : null;
            var originLat = policy?.OriginLatitude ?? -20.5386;
            var originLng = policy?.OriginLongitude ?? -47.4008;
            var hubState = await DeliveryHubPersistenceHelper.LoadAsync(hubRepo, settingRepo, tenantId, clock.UtcNow, ct);

            // Geocodifica pedidos sem coordenada real persistida
            var geoInputs = new List<(Order Order, double Lat, double Lng)>();
            foreach (var ord in pendingDelivery)
            {
                var lat = ord.DestinationLatitude;
                var lng = ord.DestinationLongitude;
                if (!lat.HasValue || !lng.HasValue)
                {
                    var geo = await DeliveryGeocodingHelper.TryGeocodeAddressAsync(
                        ord.DeliveryAddressSummary ?? tenant?.Address,
                        settingRepo,
                        protector,
                        configuration,
                        ct);
                    if (geo.HasValue)
                    {
                        lat = geo.Value.Latitude;
                        lng = geo.Value.Longitude;
                        ord.SetDestinationCoordinates(lat, lng);
                        await orderRepo.SaveChangesAsync(ct);
                    }
                }
                geoInputs.Add((ord, lat ?? originLat, lng ?? originLng));
            }

            // Agrupamento geográfico por setor/proximidade entre motoboys disponíveis (sem limite de paradas)
            var clusters = DeliveryGeoClusterer.PartitionByProximity(
                originLat,
                originLng,
                geoInputs,
                x => (x.Lat, x.Lng),
                couriers.Count);
            var createdRuns = new List<DeliveryDispatchRun>();
            for (int cIdx = 0; cIdx < clusters.Count && cIdx < couriers.Count; cIdx++)
            {
                var slice = clusters[cIdx];
                if (slice.Count == 0) continue;

                var stops = slice.Select(item => new DispatchStopInput(
                    item.Order.Id,
                    item.Order.OrderNumber,
                    item.Order.CustomerName,
                    item.Order.DeliveryAddressSummary ?? tenant?.Address ?? "Endereço de entrega",
                    item.Lat,
                    item.Lng,
                    item.Order.NetDeliveryFee)).ToList();

                var runRes = await dispatchSvc.CreateAndOptimizeDispatchRunAsync(user!, couriers[cIdx].Id, originLat, originLng, stops, "Despacho Automático Frota Própria", ct);
                if (runRes.IsFailure) continue;

                await dispatchSvc.StartRunAsync(user!, runRes.Value.Id, ct);
                foreach (var item in slice)
                {
                    await orderSvc.TransitionLogisticsOrderStatusAsync(user!, item.Order.Id, OrderStatus.Dispatched, "Saiu para entrega (Auto-despacho)", false, ct);
                    if (hubState.Settings.WhatsappNotifyOnDispatch && tenantId != Guid.Empty)
                    {
                        var pinRes = await orderSvc.EnsureAndGetDeliveryPinAsync(item.Order.Id, ct);
                        var pinCode = pinRes.IsSuccess ? pinRes.Value.DeliveryPinCode : item.Order.DeliveryPinCode;
                        var pinPart = hubState.Settings.RequireDeliveryPin && !string.IsNullOrWhiteSpace(pinCode)
                            ? $" Seu PIN de confirmação: {pinCode}."
                            : string.Empty;
                        try
                        {
                            await PitakoStoreSuiteEndpoints.TryNotifyCustomerOrderUpdateAsync(
                                tenantId,
                                item.Order,
                                $"🛵 Seu pedido #{item.Order.OrderNumber.TrimStart('#')} saiu para entrega!{pinPart}",
                                tenantRepo,
                                channelRepo,
                                convRepo,
                                clock.UtcNow,
                                ct,
                                settingRepo,
                                protector,
                                configuration,
                                inboxNotifier);
                        }
                        catch { }
                    }
                }
                createdRuns.Add(runRes.Value);
            }

            if (createdRuns.Count == 0)
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Dispatch.Failed", "Não foi possível gerar rotas automáticas para os pedidos selecionados."));

            return Results.Ok(new
            {
                runId = createdRuns[0].Id,
                runCode = createdRuns[0].RunCode,
                routesCreated = createdRuns.Count,
                courierName = string.Join(", ", createdRuns.Select(r => couriers.First(c => c.Id == r.CourierId).FullName)),
                dispatchedOrders = createdRuns.Sum(r => r.Stops.Count),
                totalEstimatedDistanceKm = createdRuns.Sum(r => r.TotalEstimatedDistanceKm)
            });
        });

        delivery.MapPost("/hub-ops/shifts", async (
            DeliveryShiftReq req,
            ApiSecurityGuard guard,
            IDeliveryHubRepository hubRepo,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Create, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId ?? Guid.Empty;
            await DeliveryHubPersistenceHelper.LoadAsync(hubRepo, settingRepo, tenantId, clock.UtcNow, ct);

            if (!string.IsNullOrWhiteSpace(req.DeleteId))
            {
                if (!Guid.TryParse(req.DeleteId, out var deleteGuid))
                    return ApiSecurityGuard.ProblemFromError(Error.Validation("DeliveryShift.InvalidId", "Identificador de escala inválido."));
                var existing = await hubRepo.FindShiftByIdAsync(deleteGuid, ct);
                if (existing is not null)
                {
                    hubRepo.RemoveShift(existing);
                    await hubRepo.SaveChangesAsync(ct);
                }
            }
            else if (!string.IsNullOrWhiteSpace(req.ToggleId))
            {
                if (!Guid.TryParse(req.ToggleId, out var toggleGuid))
                    return ApiSecurityGuard.ProblemFromError(Error.Validation("DeliveryShift.InvalidId", "Identificador de escala inválido."));
                var existing = await hubRepo.FindShiftByIdAsync(toggleGuid, ct);
                if (existing is not null)
                {
                    existing.ToggleActive();
                    await hubRepo.SaveChangesAsync(ct);
                }
            }
            else
            {
                var rateRes = Money.Create(Math.Max(0m, req.DailyRate));
                if (rateRes.IsFailure) return ApiSecurityGuard.ProblemFromError(rateRes.Error);
                var shiftRes = DeliveryShift.Create(tenantId, req.CourierId, req.CourierName, req.ShiftWindow, rateRes.Value, req.DaysCsv, true);
                if (shiftRes.IsFailure) return ApiSecurityGuard.ProblemFromError(shiftRes.Error);
                await hubRepo.AddShiftAsync(shiftRes.Value, ct);
                await hubRepo.SaveChangesAsync(ct);
            }

            var updated = await hubRepo.ListShiftsAsync(ct);
            return Results.Ok(updated.Select(DeliveryHubPersistenceHelper.ToShiftDto));
        });

        delivery.MapPost("/hub-ops/chat", async (
            DeliveryChatReq req,
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            IDeliveryHubRepository hubRepo,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;
            if (string.IsNullOrWhiteSpace(req.Message))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Chat.Empty", "Mensagem é obrigatória."));

            var tenantId = user!.TenantId ?? Guid.Empty;
            await DeliveryHubPersistenceHelper.LoadAsync(hubRepo, settingRepo, tenantId, clock.UtcNow, ct);

            var senderRole = string.IsNullOrWhiteSpace(req.SenderRole) ? "Loja / Despacho" : req.SenderRole.Trim();
            var courierName = req.CourierName;
            var courierId = req.CourierId;

            if (user.EstablishmentRole == EstablishmentRole.Courier)
            {
                var selfCourier = await PitakoDeliveryFleetEndpoints.ResolveCourierForUserAsync(user, courierRepo, ct);
                if (selfCourier is null)
                    return PitakoDeliveryFleetEndpoints.BuildProfileNotLinkedError(user);
                courierId = selfCourier.Id;
                courierName = selfCourier.FullName;
                senderRole = "Motoboy";
            }

            var msgRes = DeliveryChatMessage.Create(tenantId, courierId, user.Id, courierName, senderRole, req.OrderNumber, req.Message, clock.UtcNow);
            if (msgRes.IsFailure) return ApiSecurityGuard.ProblemFromError(msgRes.Error);

            await hubRepo.AddChatMessageAsync(msgRes.Value, ct);
            await hubRepo.SaveChangesAsync(ct);
            return Results.Ok(DeliveryHubPersistenceHelper.ToChatDto(msgRes.Value));
        });

        delivery.MapPost("/hub-ops/request-external-fleet", async (
            ExternalFleetReq _,
            ApiSecurityGuard guard,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Administer, ct);
            if (err is not null) return err;
            return ApiSecurityGuard.ProblemFromError(Error.Validation(
                "Delivery.OwnFleetOnly",
                "Operação logística configurada exclusivamente para motoboys próprios."));
        });

        delivery.MapPost("/hub-ops/confirm-delivery", async (
            ConfirmDeliveryReq req,
            ApiSecurityGuard guard,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            IDeliveryDispatchRunRepository runRepo,
            CourierDispatchAndGpsService dispatchSvc,
            IDeliveryHubRepository hubRepo,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Create, ct);
            if (err is not null) return err;

            var order = await orderRepo.FindByIdAsync(req.OrderId, ct);
            if (order is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Order.NotFound", "Pedido não encontrado."));

            var tenantId = user!.TenantId ?? Guid.Empty;
            var state = await DeliveryHubPersistenceHelper.LoadAsync(hubRepo, settingRepo, tenantId, clock.UtcNow, ct);
            var adminOverride = req.AdminOverride && user.EstablishmentRole != EstablishmentRole.Courier;
            var pinVerified = false;
            if (state.Settings.RequireDeliveryPin && !adminOverride)
            {
                var pinRes = await orderSvc.VerifyDeliveryPinForOrderAsync(order.Id, req.ConfirmationCode, ct);
                if (pinRes.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(pinRes.Error);
                pinVerified = true;
            }

            // Unifica baixa direta com o romaneio ativo caso o pedido pertença a uma rota aberta
            var activeRun = await runRepo.FindActiveRunByOrderIdAsync(order.Id, ct);
            Guid? runId = activeRun?.Id;
            Guid? courierId = activeRun?.CourierId;
            if (activeRun is not null)
            {
                var pendingStop = activeRun.Stops.FirstOrDefault(s => s.OrderId == order.Id && s.Status == DeliveryStopStatus.Pending);
                if (pendingStop is not null)
                {
                    var resStop = await dispatchSvc.ResolveStopAsync(user, activeRun.Id, pendingStop.Id, true, req.Notes ?? "Baixa confirmada no hub", ct);
                    if (resStop.IsFailure)
                        return ApiSecurityGuard.ProblemFromError(resStop.Error);
                }
            }

            var trRes = await orderSvc.TransitionLogisticsOrderStatusAsync(user, order.Id, OrderStatus.Completed, req.Notes ?? "Entrega confirmada no hub", true, ct);
            if (trRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(trRes.Error);

            var confRes = DeliveryConfirmation.Create(
                tenantId,
                order.Id,
                runId,
                courierId,
                order.OrderNumber,
                req.ConfirmationCode,
                pinVerified,
                req.PhotoUrl,
                req.Latitude,
                req.Longitude,
                req.Notes,
                clock.UtcNow);
            if (confRes.IsFailure) return ApiSecurityGuard.ProblemFromError(confRes.Error);

            await hubRepo.AddConfirmationAsync(confRes.Value, ct);
            await hubRepo.SaveChangesAsync(ct);
            return Results.Ok(DeliveryHubPersistenceHelper.ToConfirmationDto(confRes.Value));
        });

        PitakoDeliveryFleetEndpoints.MapDeliveryFleetAndCourierEndpoints(delivery, v1, v1.MapGroup("/master"));
    }

    private static void MapMarketplacesExtendedEndpoints(RouteGroupBuilder v1)
    {
        var mp = v1.MapGroup("/marketplaces");

        mp.MapGet("/overview", async (
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            MarketplaceHubService hubSvc,
            IMarketplacePartnerAccountRepository accRepo,
            IMarketplaceStoreBindingRepository bindRepo,
            IMarketplaceInboundEventRepository eventRepo,
            IMarketplaceCatalogMappingRepository mapRepo,
            IMarketplaceBulkJobRepository jobRepo,
            Services.IFoodIntegrationCoordinator ifoodCoordinator,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, ct);
            if (err is not null) return err;

            if (user!.TenantId.HasValue)
            {
                await ifoodCoordinator.EnsureEffectiveIFoodAccountForCurrentTenantAsync(user.TenantId.Value, ct);
            }
            var platformIFood = await ifoodCoordinator.ResolveGlobalCredentialsAsync(ct);
            var publicApiBase = PitakoIFoodEndpoints.ResolvePublicApiUrl(configuration, http);

            var tenant = user!.TenantId.HasValue ? await tenantRepo.FindByIdAsync(user.TenantId.Value, ct) : null;
            var capabilities = hubSvc.ListCapabilitiesMatrix();
            var accounts = await accRepo.ListAllAsync(ct);
            var bindings = await bindRepo.ListAllAsync(ct);
            var events = await eventRepo.ListRecentAsync(40, ct);
            var mappings = await mapRepo.ListAllAsync(ct);
            var jobs = await jobRepo.ListRecentAsync(20, ct);

            return Results.Ok(new
            {
                storeSlug = tenant?.Slug ?? "",
                storeTradeName = tenant?.TradeName ?? "",
                platformIFood = new
                {
                    configured = platformIFood.Configured,
                    source = platformIFood.Source,
                    clientId = platformIFood.ClientId,
                    maskedSecret = platformIFood.MaskedSecret,
                    accountLabel = platformIFood.AccountLabel,
                    mode = platformIFood.Mode,
                    centralizedWebhookUrl = $"{publicApiBase}/api/v1/public/webhooks/marketplaces/ifood",
                    storeWebhookUrl = $"{publicApiBase}/api/v1/public/webhooks/marketplaces/ifood/{tenant?.Slug ?? "slug-da-loja"}"
                },
                capabilities = capabilities.Select(c => new
                {
                    provider = (int)c.Provider,
                    providerKey = c.Provider.ToString(),
                    c.DisplayName,
                    authKind = c.AuthKind.ToString(),
                    c.SupportsOrderConfirmation,
                    c.SupportsOrderDispatch,
                    c.SupportsOrderCancellation,
                    c.SupportsItemPauseToggle,
                    c.SupportsCatalogPriceSync,
                    c.SupportsStoreOpenCloseToggle,
                    c.SupportsWebhookHmacSignature,
                    c.SupportsBulkMenuActions
                }),
                accounts = accounts.Select(a => new
                {
                    a.Id,
                    provider = (int)a.Provider,
                    providerName = a.Provider.ToString(),
                    a.AccountLabel,
                    a.ClientOrMerchantIdentifier,
                    a.IsActive,
                    a.LastHealthCheckUtc
                }),
                bindings = bindings.Select(b => new
                {
                    b.Id,
                    b.PartnerAccountId,
                    provider = (int)b.Provider,
                    providerName = b.Provider.ToString(),
                    b.ExternalMerchantId,
                    b.ExternalStoreName,
                    status = b.Status.ToString(),
                    statusCode = (int)b.Status,
                    b.AutoAcceptOrders,
                    b.LastSyncUtc,
                    b.LastError
                }),
                inboundEvents = events.Select(e => new
                {
                    e.Id,
                    provider = e.Provider.ToString(),
                    e.ExternalEventId,
                    e.ExternalOrderId,
                    e.ExternalMerchantId,
                    e.EventType,
                    syncStatus = e.SyncStatus.ToString(),
                    e.SignatureVerified,
                    e.NormalizedCustomerName,
                    normalizedTotal = e.NormalizedTotal.Amount,
                    e.InternalOrderId,
                    e.FailureReason,
                    e.ReceivedAtUtc
                }),
                mappings = mappings.Select(m => new
                {
                    m.Id,
                    m.StoreBindingId,
                    m.InternalProductId,
                    m.InternalItemTitle,
                    m.ExternalSkuCode,
                    lastSyncedPrice = m.LastSyncedPrice.Amount,
                    isPausedExternally = m.IsPausedAtPartner
                }),
                bulkJobs = jobs.Select(j => new
                {
                    j.Id,
                    operationType = j.OperationType.ToString(),
                    j.OperationSummary,
                    j.TotalTargets,
                    j.SucceededCount,
                    j.FailedCount,
                    j.CreatedAtUtc
                })
            });
        });

        mp.MapPost("/accounts", async (ConnectMarketplaceAccountReq req, ApiSecurityGuard guard, MarketplaceHubService hubSvc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, ct);
            if (err is not null) return err;
            var res = await hubSvc.ConnectPartnerAccountAsync(user!, req.Provider, req.AccountLabel, req.ClientOrMerchantIdentifier, req.RawSecretPayload, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            var a = res.Value;
            return Results.Created($"/api/v1/marketplaces/accounts/{a.Id}", new
            {
                a.Id,
                provider = (int)a.Provider,
                providerName = a.Provider.ToString(),
                a.AccountLabel,
                a.ClientOrMerchantIdentifier,
                a.IsActive
            });
        });

        mp.MapPost("/bindings", async (BindMarketplaceStoreReq req, ApiSecurityGuard guard, MarketplaceHubService hubSvc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, ct);
            if (err is not null) return err;
            var res = await hubSvc.BindExternalStoreAsync(user!, req.PartnerAccountId, req.ExternalMerchantId, req.ExternalStoreName, null, req.AutoAcceptOrders, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            var b = res.Value;
            return Results.Created($"/api/v1/marketplaces/bindings/{b.Id}", new
            {
                b.Id,
                b.PartnerAccountId,
                provider = (int)b.Provider,
                providerName = b.Provider.ToString(),
                b.ExternalMerchantId,
                b.ExternalStoreName,
                status = b.Status.ToString(),
                b.AutoAcceptOrders
            });
        });

        mp.MapPost("/catalog-mappings", async (MapMarketplaceCatalogReq req, ApiSecurityGuard guard, MarketplaceHubService hubSvc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, ct);
            if (err is not null) return err;
            var res = await hubSvc.MapCatalogProductAsync(user!, req.StoreBindingId, req.InternalProductId, req.InternalItemTitle, req.ExternalSkuCode, req.CurrentPrice, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            var m = res.Value;
            return Results.Created($"/api/v1/marketplaces/catalog-mappings/{m.Id}", new
            {
                m.Id,
                m.StoreBindingId,
                m.InternalProductId,
                m.InternalItemTitle,
                m.ExternalSkuCode,
                lastSyncedPrice = m.LastSyncedPrice.Amount
            });
        });

        mp.MapPost("/bindings/{id:guid}/toggle-store", async (Guid id, ToggleMarketplaceStoreReq req, ApiSecurityGuard guard, MarketplaceBulkSyncService bulkSvc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, ct);
            if (err is not null) return err;
            return ToHttp(await bulkSvc.BulkToggleStoresOpenCloseAsync(user!, [id], req.PauseStore, req.Reason, ct));
        });

        mp.MapPost("/bindings/bulk-toggle", async (
            BulkToggleMarketplaceStoresReq req,
            ApiSecurityGuard guard,
            IMarketplaceStoreBindingRepository bindRepo,
            MarketplaceBulkSyncService bulkSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, ct);
            if (err is not null) return err;

            var allBindings = await bindRepo.ListAllAsync(ct);
            var targetIds = req.BindingIds is { Count: > 0 }
                ? req.BindingIds.Distinct().ToList()
                : allBindings.Select(b => b.Id).ToList();

            if (targetIds.Count == 0)
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Marketplace.NoBindings", "Nenhuma loja vinculada para pausar/reabrir."));

            var res = await bulkSvc.BulkToggleStoresOpenCloseAsync(user!, targetIds, req.PauseStore, req.Reason, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            var j = res.Value;
            return Results.Ok(new
            {
                j.Id,
                j.TotalTargets,
                j.SucceededCount,
                j.FailedCount,
                errors = j.Items.Where(i => i.Outcome != MarketplaceBulkItemOutcome.Succeeded).Select(i => $"{i.ExternalStoreName}: {i.ErrorMessage}").ToList()
            });
        });

        mp.MapDelete("/bindings/{id:guid}", async (Guid id, ApiSecurityGuard guard, MarketplaceHubService hubSvc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, PermissionAction.Delete, ct);
            if (err is not null) return err;
            return ToHttp(await hubSvc.UnbindExternalStoreAsync(user!, id, ct));
        });

        mp.MapDelete("/accounts/{id:guid}", async (Guid id, ApiSecurityGuard guard, MarketplaceHubService hubSvc, HttpContext http, CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, PermissionAction.Delete, ct);
            if (err is not null) return err;
            return ToHttp(await hubSvc.RemovePartnerAccountAsync(user!, id, ct));
        });

        mp.MapPatch("/bindings/{id:guid}/auto-accept", async (
            Guid id,
            ToggleMarketplaceAutoAcceptReq req,
            ApiSecurityGuard guard,
            MarketplaceHubService hubSvc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, ct);
            if (err is not null) return err;
            var res = await hubSvc.UpdateStoreBindingAutoAcceptAsync(user!, id, req.AutoAcceptOrders, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            return Results.Ok(new
            {
                res.Value.Id,
                res.Value.AutoAcceptOrders,
                res.Value.ExternalStoreName
            });
        });

        mp.MapPost("/bindings/{id:guid}/simulate-order", async (
            Guid id,
            SimulateMarketplaceOrderReq? req,
            ApiSecurityGuard guard,
            IMarketplaceStoreBindingRepository bindRepo,
            IMarketplacePartnerAccountRepository accRepo,
            IMarketplaceInboundEventRepository eventRepo,
            ISecretProtector secretProtector,
            MarketplaceHubService hubSvc,
            IOrderRepository orderRepo,
            IProductRepository productRepo,
            CatalogManagementService catalogSvc,
            IInventoryOrderDeductionService inventoryDeduction,
            IGlobalSettingRepository settingRepo,
            IOrderRealtimeNotifier realtimeNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Marketplaces, ct);
            if (err is not null) return err;

            var binding = await bindRepo.FindByIdAsync(id, ct);
            if (binding is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Marketplace.StoreBindingNotFound", "Loja externa vinculada não encontrada."));

            var account = await accRepo.FindByIdAsync(binding.PartnerAccountId, ct);
            if (account is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Marketplace.AccountNotFound", "Conta parceira não encontrada."));

            var extOrderCode = req?.ExternalOrderCode ?? $"MK-{Random.Shared.Next(1000, 9999)}";
            var customer = string.IsNullOrWhiteSpace(req?.CustomerName) ? $"Cliente {binding.Provider}" : req.CustomerName.Trim();
            var itemTitle = string.IsNullOrWhiteSpace(req?.ItemTitle) ? "Açaí Especial 500ml" : req.ItemTitle.Trim();
            var unitPrice = req?.UnitPrice > 0 ? req.UnitPrice : 26.90m;
            var deliveryFee = req?.DeliveryFee >= 0 ? req.DeliveryFee : 5.00m;
            var total = unitPrice + deliveryFee;

            var rawPayload = BuildProviderSampleOrderJson(binding.Provider, extOrderCode, customer, itemTitle, unitPrice, deliveryFee, total);
            var rawSecret = secretProtector.Unprotect(account.EncryptedCredentialsBlob);
            var hmacHex = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(rawSecret.Trim()), Encoding.UTF8.GetBytes(rawPayload))).ToLowerInvariant();
            var eventId = $"evt-{Guid.NewGuid():N}";

            var inboundRes = await hubSvc.ReceiveAndNormalizeWebhookAsync(
                binding.Provider,
                eventId,
                binding.ExternalMerchantId,
                "ORDER_CREATED",
                rawPayload,
                $"sha256={hmacHex}",
                ct);

            if (inboundRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(inboundRes.Error);

            var order = await DispatchNormalizedMarketplaceOrderAsync(
                binding.TenantId,
                binding,
                inboundRes.Value,
                customer,
                itemTitle,
                unitPrice,
                deliveryFee,
                orderRepo,
                productRepo,
                catalogSvc,
                inventoryDeduction,
                settingRepo,
                realtimeNotifier,
                clock,
                ct);

            if (!inboundRes.Value.InternalOrderId.HasValue)
            {
                inboundRes.Value.MarkDispatchedOrAcknowledged(MarketplaceOrderSyncStatus.AcknowledgedAtPartner, order.Id, clock.UtcNow);
                await eventRepo.SaveChangesAsync(ct);
            }

            return Results.Created($"/api/v1/orders/{order.Id}", new
            {
                inboundEventId = inboundRes.Value.Id,
                orderId = order.Id,
                orderNumber = order.OrderNumber,
                provider = binding.Provider.ToString(),
                status = order.Status.ToString(),
                totalAmount = order.TotalAmount.Amount
            });
        });

        v1.MapPost("/public/webhooks/marketplaces/{provider}/{slug}", async (
            string provider,
            string slug,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            MarketplaceHubService hubSvc,
            IMarketplaceStoreBindingRepository bindRepo,
            IMarketplaceInboundEventRepository eventRepo,
            Services.IFoodIntegrationCoordinator ifoodCoordinator,
            IOrderRepository orderRepo,
            IProductRepository productRepo,
            CatalogManagementService catalogSvc,
            IInventoryOrderDeductionService inventoryDeduction,
            IGlobalSettingRepository settingRepo,
            IOrderRealtimeNotifier realtimeNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            if (!Enum.TryParse<MarketplaceProvider>(provider, true, out var parsedProvider))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Marketplace.UnknownProvider", $"Provedor '{provider}' desconhecido."));

            using var reader = new StreamReader(http.Request.Body, Encoding.UTF8);
            var rawBody = await reader.ReadToEndAsync(ct);

            var merchantId = http.Request.Headers["X-Merchant-Id"].FirstOrDefault();
            var rawEventIdHeader = http.Request.Headers["X-Event-Id"].FirstOrDefault();
            var eventId = !string.IsNullOrWhiteSpace(rawEventIdHeader)
                ? rawEventIdHeader.Trim()
                : $"wh-sha-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawBody ?? string.Empty)))[..24].ToLowerInvariant()}";
            var signature = http.Request.Headers["X-Hub-Signature-256"].FirstOrDefault()
                ?? http.Request.Headers["X-IFood-Signature"].FirstOrDefault()
                ?? http.Request.Headers["X-Signature"].FirstOrDefault()
                ?? http.Request.Headers["X-Api-Key"].FirstOrDefault()
                ?? http.Request.Headers.Authorization.FirstOrDefault()?.Replace("Bearer ", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();

            if (parsedProvider == MarketplaceProvider.IFood)
            {
                var ifoodRes = await ifoodCoordinator.ProcessIFoodWebhookPayloadAsync(rawBody ?? string.Empty, slug, merchantId, eventId, signature, ct);
                if (ifoodRes.IsFailure) return ApiSecurityGuard.ProblemFromError(ifoodRes.Error);
                return Results.Ok(new
                {
                    status = "ok",
                    provider = parsedProvider.ToString(),
                    received = ifoodRes.Value.ReceivedCount,
                    keepAlive = ifoodRes.Value.KeepAliveCount,
                    processedOrders = ifoodRes.Value.ProcessedOrdersCount,
                    createdOrderNumbers = ifoodRes.Value.CreatedOrderNumbers,
                    orderNumber = ifoodRes.Value.CreatedOrderNumbers.FirstOrDefault()
                });
            }

            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);

            if (string.IsNullOrWhiteSpace(signature))
            {
                return ApiSecurityGuard.ProblemFromError(Error.Unauthorized(
                    "Marketplace.ApiKeyRequired",
                    $"Envie o cabeçalho de assinatura/chave (X-Hub-Signature-256, X-Signature, X-Api-Key ou Authorization: Bearer) para {parsedProvider}."));
            }

            string? extractedPhone = null;
            string? extractedAddress = null;
            decimal extractedDeliveryFee = 0m;
            string? extractedPaymentMethod = null;

            if (!string.IsNullOrWhiteSpace(rawBody))
            {
                try
                {
                    using var doc = JsonDocument.Parse(rawBody);
                    var r = doc.RootElement;
                    if (string.IsNullOrWhiteSpace(merchantId) && r.TryGetProperty("merchantId", out var mpProp))
                        merchantId = mpProp.GetString();

                    if (r.TryGetProperty("customerPhone", out var ph1) || r.TryGetProperty("telefone", out ph1))
                        extractedPhone = ph1.ValueKind == JsonValueKind.String ? ph1.GetString() : ph1.GetRawText();

                    if (r.TryGetProperty("deliveryAddress", out var adr1) || r.TryGetProperty("endereco", out adr1) || r.TryGetProperty("enderecoEntrega", out adr1))
                    {
                        if (adr1.ValueKind == JsonValueKind.String) extractedAddress = adr1.GetString();
                        else if (adr1.ValueKind == JsonValueKind.Object) extractedAddress = adr1.GetRawText();
                    }

                    if (r.TryGetProperty("deliveryFee", out var df1) || r.TryGetProperty("taxaEntrega", out df1))
                    {
                        if (df1.ValueKind == JsonValueKind.Number && df1.TryGetDecimal(out var dVal)) extractedDeliveryFee = dVal;
                    }

                    if (r.TryGetProperty("paymentMethod", out var pm1) || r.TryGetProperty("formaPagamento", out pm1))
                        extractedPaymentMethod = pm1.ValueKind == JsonValueKind.String ? pm1.GetString() : null;
                }
                catch { /* parsed below by connector */ }
            }

            if (string.IsNullOrWhiteSpace(merchantId))
            {
                var matchingBindings = (await bindRepo.ListAllAsync(ct))
                    .Where(b => b.TenantId == tenant.Id && b.Provider == parsedProvider)
                    .ToList();
                if (matchingBindings.Count > 1)
                {
                    return ApiSecurityGuard.ProblemFromError(Error.Conflict(
                        "Marketplace.AmbiguousMerchantId",
                        $"Múltiplas lojas {parsedProvider} conectadas neste estabelecimento; informe merchantId no webhook."));
                }
                merchantId = matchingBindings.FirstOrDefault()?.ExternalMerchantId ?? string.Empty;
            }

            var res = await hubSvc.ReceiveAndNormalizeWebhookAsync(parsedProvider, eventId, merchantId, "WEBHOOK_ORDER", rawBody ?? string.Empty, signature, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            var binding = res.Value.StoreBindingId.HasValue ? await bindRepo.FindByIdAsync(res.Value.StoreBindingId.Value, ct) : null;
            var order = await DispatchNormalizedMarketplaceOrderAsync(
                tenant.Id,
                binding,
                res.Value,
                res.Value.NormalizedCustomerName ?? $"Cliente {parsedProvider}",
                "Pedido Externo",
                Math.Max(0m, res.Value.NormalizedTotal.Amount),
                Math.Max(0m, extractedDeliveryFee),
                orderRepo,
                productRepo,
                catalogSvc,
                inventoryDeduction,
                settingRepo,
                realtimeNotifier,
                clock,
                ct,
                extractedPhone,
                extractedAddress,
                extractedPaymentMethod);

            if (!res.Value.InternalOrderId.HasValue)
            {
                res.Value.MarkDispatchedOrAcknowledged(MarketplaceOrderSyncStatus.AcknowledgedAtPartner, order.Id, clock.UtcNow);
                await eventRepo.SaveChangesAsync(ct);
            }

            return Results.Ok(new
            {
                inboundEventId = res.Value.Id,
                orderNumber = order.OrderNumber,
                provider = parsedProvider.ToString(),
                status = order.Status.ToString()
            });
        }).RequireRateLimiting("webhook-ingress");
    }

    internal static async Task<Order> DispatchNormalizedMarketplaceOrderAsync(
        Guid tenantId,
        MarketplaceStoreBinding? binding,
        MarketplaceInboundEvent inbound,
        string customerName,
        string fallbackItemTitle,
        decimal fallbackUnitPrice,
        decimal deliveryFeeAmount,
        IOrderRepository orderRepo,
        IProductRepository productRepo,
        CatalogManagementService catalogSvc,
        IInventoryOrderDeductionService inventoryDeduction,
        IGlobalSettingRepository settingRepo,
        IOrderRealtimeNotifier realtimeNotifier,
        IClock clock,
        CancellationToken ct,
        string? customerPhone = null,
        string? deliveryAddressSummary = null,
        string? paymentMethodLabel = null,
        string? customOrderIdempotencyKey = null)
    {
        var resolvedIdemKey = !string.IsNullOrWhiteSpace(customOrderIdempotencyKey)
            ? customOrderIdempotencyKey.Trim()
            : $"mp-{inbound.Provider}-{inbound.ExternalEventId}";
        var existingByKey = await orderRepo.FindByIdempotencyKeyAsync(resolvedIdemKey, ct);
        if (existingByKey is not null)
            return existingByKey;

        var utcNow = clock.UtcNow;
        var cart = ShoppingCart.Create(tenantId, $"mp-{Guid.NewGuid():N}", utcNow.AddHours(1)).Value;
        var items = new List<MarketplaceNormalizedOrderItem>();
        try
        {
            items = JsonSerializer.Deserialize<List<MarketplaceNormalizedOrderItem>>(inbound.NormalizedItemsJson) ?? [];
        }
        catch { /* fallback item used below */ }

        if (items.Count == 0)
        {
            items.Add(new MarketplaceNormalizedOrderItem("MK-SKU-01", fallbackItemTitle, 1, fallbackUnitPrice, "Padrão Marketplace"));
        }

        var catalogProducts = await productRepo.ListAllOrderedAsync(ct);
        Product? ResolveCatalogProduct(MarketplaceNormalizedOrderItem line)
        {
            var sku = line.ExternalSku?.Trim();
            if (!string.IsNullOrWhiteSpace(sku))
            {
                var bySku = catalogProducts.FirstOrDefault(p =>
                    string.Equals(p.Sku?.Trim(), sku, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.Id.ToString("N")[..6], sku, StringComparison.OrdinalIgnoreCase));
                if (bySku is not null) return bySku;
            }
            var title = line.Title?.Trim();
            if (!string.IsNullOrWhiteSpace(title))
            {
                return catalogProducts.FirstOrDefault(p =>
                    string.Equals(p.Name.Trim(), title, StringComparison.OrdinalIgnoreCase));
            }
            return null;
        }

        foreach (var item in items)
        {
            var matchedProd = ResolveCatalogProduct(item);
            cart.AddItem(
                CartItemKind.CatalogProduct,
                matchedProd?.Id,
                matchedProd?.CategoryId,
                null,
                null,
                null,
                item.Title,
                item.CustomizationSummary,
                "{}",
                Money.Create(Math.Max(0m, item.UnitPriceAmount)).Value,
                Math.Max(1, item.Quantity),
                false,
                item.Notes,
                utcNow,
                forceSeparateLine: true);
        }

        var seq = await orderRepo.CountAllAsync(ct) + 1;
        var prefix = inbound.Provider switch
        {
            MarketplaceProvider.IFood => "IF",
            MarketplaceProvider.Food99 => "99",
            MarketplaceProvider.Rappi => "RP",
            MarketplaceProvider.Aiqfome => "AQ",
            MarketplaceProvider.MenuDino => "MD",
            MarketplaceProvider.OwnDeliveryWebhook => "DP",
            _ => "MK"
        };
        var orderNumber = $"{prefix}-{seq:D4}";
        var fulfillment = inbound.NormalizedFulfillment == MarketplaceFulfillmentKind.CounterPickup
            ? FulfillmentMode.CounterPickup
            : FulfillmentMode.Delivery;
        var addressText = !string.IsNullOrWhiteSpace(deliveryAddressSummary)
            ? deliveryAddressSummary.Trim()
            : $"{inbound.Provider} · Pedido {inbound.ExternalOrderId}";

        var order = Order.CreateFromCart(
            cart,
            orderNumber,
            OrderChannel.Marketplace,
            fulfillment,
            customerName,
            customerPhone,
            addressText,
            Money.Create(Math.Max(0m, deliveryFeeAmount)).Value,
            Money.Zero(),
            Money.Zero(),
            null,
            binding?.StoreUnitId,
            null,
            resolvedIdemKey,
            utcNow,
            !string.IsNullOrWhiteSpace(paymentMethodLabel) ? paymentMethodLabel.Trim() : $"{inbound.Provider} (Online)").Value;

        order.ConfirmPayment(Guid.Empty, $"Pago online via {inbound.Provider}", utcNow);
        var autoAcceptCfg = await Services.KanbanAutoAcceptHelper.LoadConfigAsync(settingRepo, tenantId, ct);
        Services.KanbanAutoAcceptHelper.ApplyIfEnabled(
            order,
            autoAcceptCfg,
            forceAcceptFromBinding: binding?.AutoAcceptOrders == true,
            actorUserId: Guid.Empty,
            sourceLabel: inbound.Provider.ToString(),
            utcNow: utcNow);

        await orderRepo.AddAsync(order, ct);
        await orderRepo.SaveChangesAsync(ct);

        var matchedLines = order.Items
            .Where(i => i.ProductId.HasValue && i.ProductId.Value != Guid.Empty && i.Quantity > 0)
            .ToList();
        if (matchedLines.Count > 0)
        {
            var stockTuples = matchedLines
                .Select(i => (i.ProductId!.Value, i.VariationId, i.Quantity))
                .ToList();
            try
            {
                await catalogSvc.ValidateAndDecrementCatalogStockAsync(stockTuples, ct);
            }
            catch { /* não bloqueia recebimento de pedido externo já pago no marketplace */ }

            var syncActor = User.CreateEstablishmentUser(
                tenantId,
                $"Integração {inbound.Provider}",
                $"mp-sync-{tenantId:N}@pitako.local",
                "MarketplaceSync!2026",
                EstablishmentRole.Manager).Value;
            var stockLines = matchedLines
                .GroupBy(i => i.ProductId!.Value)
                .Select(g => new OrderStockLineInput(g.Key, g.Sum(x => x.Quantity)))
                .ToList();
            try
            {
                await inventoryDeduction.DeductForOrderSaleAsync(syncActor, order.Id, order.OrderNumber, stockLines, ct);
            }
            catch { /* mantém pedido visível no Kanban mesmo se insumo estiver zerado */ }

            var soldCounts = matchedLines
                .GroupBy(i => i.ProductId!.Value)
                .Select(g => new PdvSoldProductCountReq(g.Key, g.Sum(x => x.Quantity), null))
                .ToList();
            await PdvSalesRankingHelper.IncrementCountsAsync(settingRepo, tenantId, soldCounts, utcNow, ct);
        }

        await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(
            order.TenantId,
            order.Id,
            order.OrderNumber,
            "OrderPlaced",
            order.Status,
            utcNow), ct);

        return order;
    }

    private static string BuildProviderSampleOrderJson(
        MarketplaceProvider provider,
        string extOrderCode,
        string customer,
        string itemTitle,
        decimal unitPrice,
        decimal deliveryFee,
        decimal total) => provider switch
        {
            MarketplaceProvider.Food99 => JsonSerializer.Serialize(new
            {
                orderNo = extOrderCode,
                pickupCode = extOrderCode[^4..],
                buyerName = customer,
                freightAmount = deliveryFee,
                promoAmount = 0m,
                payAmount = total,
                deliverType = "DELIVERY",
                dishes = new[] { new { dishCode = "SKU-99-01", dishName = itemTitle, count = 1, price = unitPrice, customization = "Padrão" } }
            }),
            MarketplaceProvider.Rappi => JsonSerializer.Serialize(new
            {
                order_id = extOrderCode,
                short_code = extOrderCode[^4..],
                client_name = customer,
                delivery_fee = deliveryFee,
                discount_value = 0m,
                total_value = total,
                delivery_method = "DELIVERY",
                items = new[] { new { sku = "SKU-RP-01", name = itemTitle, units = 1, price = unitPrice, customization = "Padrão" } }
            }),
            MarketplaceProvider.Aiqfome => JsonSerializer.Serialize(new
            {
                pedido_id = extOrderCode,
                codigo = extOrderCode[^4..],
                cliente_nome = customer,
                taxa_entrega = deliveryFee,
                desconto = 0m,
                valor_total = total,
                modalidade = "DELIVERY",
                itens = new[] { new { codigo_pdv = "SKU-AQ-01", nome = itemTitle, quantidade = 1, valor_unitario = unitPrice, customization = "Padrão" } }
            }),
            MarketplaceProvider.DeliveryMuch => JsonSerializer.Serialize(new
            {
                orderCode = extOrderCode,
                shortCode = extOrderCode[^4..],
                customer,
                shipping = deliveryFee,
                voucher = 0m,
                totalValue = total,
                fulfillment = "DELIVERY",
                products = new[] { new { code = "SKU-DM-01", title = itemTitle, qty = 1, unitValue = unitPrice } }
            }),
            MarketplaceProvider.Keeta => JsonSerializer.Serialize(new
            {
                orderSn = extOrderCode,
                daySeq = extOrderCode[^4..],
                recipientName = customer,
                deliveryAmount = deliveryFee,
                discountAmount = 0m,
                orderAmount = total,
                deliveryMode = "DELIVERY",
                skuList = new[] { new { outerSkuId = "SKU-KT-01", skuName = itemTitle, quantity = 1, price = unitPrice } }
            }),
            MarketplaceProvider.FoodToSave => JsonSerializer.Serialize(new
            {
                bagOrderCode = extOrderCode,
                pickupPin = extOrderCode[^4..],
                consumerName = customer,
                deliveryFee,
                discount = 0m,
                totalAmount = total,
                pickupType = "TAKEOUT",
                bags = new[] { new { bagSku = "BAG-FTS-01", bagTitle = itemTitle, quantity = 1, bagPrice = unitPrice } }
            }),
            MarketplaceProvider.MenuDino => JsonSerializer.Serialize(new
            {
                orderId = extOrderCode,
                shortCode = extOrderCode[^4..],
                customerName = customer,
                customerPhone = "16999112233",
                deliveryAddress = "Av. Centro, 150 — MenuDino",
                deliveryFee,
                discount = 0m,
                totalAmount = total,
                orderType = "DELIVERY",
                items = new[] { new { sku = "SKU-MD-01", name = itemTitle, quantity = 1, unitPrice, customization = "Pedido MenuDino" } }
            }),
            MarketplaceProvider.OwnDeliveryWebhook => JsonSerializer.Serialize(new
            {
                orderId = extOrderCode,
                shortCode = extOrderCode[^4..],
                customerName = customer,
                customerPhone = "16999887766",
                deliveryAddress = "Rua Comercial, 400 — Delivery Próprio",
                deliveryFee,
                discount = 0m,
                totalAmount = total,
                fulfillment = "STORE_DELIVERY",
                paymentMethod = "PIX Online (Site Próprio)",
                items = new[] { new { sku = "SKU-DP-01", name = itemTitle, quantity = 1, unitPrice, customization = "Cardápio Próprio Externo" } }
            }),
            _ => JsonSerializer.Serialize(new
            {
                orderId = extOrderCode,
                displayId = extOrderCode[^4..],
                customerName = customer,
                deliveryFee,
                discounts = 0m,
                totalAmount = total,
                orderType = "DELIVERY",
                items = new[] { new { externalCode = "SKU-IF-01", name = itemTitle, quantity = 1, unitPrice, customization = "Padrão" } }
            })
        };

    private static object ToTotemSessionDto(TotemOrderSession s) => new
    {
        s.Id,
        s.SessionToken,
        fulfillmentChoice = s.FulfillmentChoice.ToString(),
        status = s.Status.ToString(),
        itemsSubtotal = s.ItemsSubtotal.Amount,
        lines = s.Lines.Select(l => new
        {
            l.Id,
            l.ProductId,
            l.ItemTitle,
            l.CustomizationSummary,
            unitPrice = l.UnitPrice.Amount,
            l.Quantity,
            lineSubtotal = l.LineSubtotal.Amount,
            l.CustomerNotes
        })
    };

    private static object ToTabDto(DiningTab tb) => new
    {
        tb.Id,
        tb.TabCode,
        tb.DiningTableId,
        tb.CustomerName,
        tb.GuestCount,
        tb.ServiceChargePercent,
        status = tb.Status.ToString(),
        origin = tb.Origin.ToString(),
        itemsSubtotal = tb.ItemsSubtotal.Amount,
        serviceChargeAmount = tb.ServiceChargeAmount.Amount,
        totalAmount = tb.TotalAmount.Amount,
        paidAmount = tb.PaidAmount.Amount,
        remainingBalance = Math.Max(0m, tb.TotalAmount.Amount - tb.PaidAmount.Amount),
        tb.OpenedAtUtc,
        items = tb.Items.Where(i => i.Status != DiningTabItemStatus.Cancelled).Select(i => new
        {
            i.Id,
            i.ProductId,
            i.ItemTitle,
            i.CustomizationSummary,
            unitPrice = i.UnitPrice.Amount,
            i.Quantity,
            lineSubtotal = i.LineSubtotal.Amount
        })
    };

    private static void MapPaymentGatewayAndPointEndpoints(RouteGroupBuilder v1)
    {
        v1.MapPost("/public/webhooks/mercadopago/{slug}", async (
            string slug,
            ITenantRepository tenantRepo,
            ITenantContextSetter setter,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            DiningHallManagementService diningSvc,
            IDiningTabRepository tabRepo,
            IDiningTableRepository tableRepo,
            ICashRegisterRepository regRepo,
            PdvCashierService pdvSvc,
            CatalogManagementService catalogSvc,
            IInventoryOrderDeductionService inventoryDeduction,
            IWaiterCallRepository callRepo,
            IOrderRealtimeNotifier realtimeNotifier,
            IGlobalSettingRepository settingRepo,
            PitakoMercadoPagoService mpService,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IInboxRealtimeNotifier inboxNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var tenant = await tenantRepo.FindBySlugAsync(slug.Trim().ToLowerInvariant(), ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));
            if (tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento inativo."));

            setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug);

            string rawBody;
            using (var reader = new StreamReader(http.Request.Body, Encoding.UTF8))
                rawBody = await reader.ReadToEndAsync(ct);

            var headers = http.Request.Headers
                .ToDictionary(k => k.Key, v => v.Value.ToString(), StringComparer.OrdinalIgnoreCase);

            var res = await mpService.VerifyWebhookAndResolveOrderAsync(tenant, rawBody, headers, ct);
            if (!res.SignatureValid)
                return Results.Unauthorized();

            if (!res.AuthoritativeApproved)
            {
                return Results.Ok(new
                {
                    received = true,
                    approved = false,
                    status = res.Status,
                    paymentId = res.PaymentId
                });
            }

            if (res.OrderId.HasValue)
            {
                var order = await orderRepo.FindByIdAsync(res.OrderId.Value, ct);
                if (order is not null && !order.IsPaymentConfirmed)
                {
                    var gwActor = User.CreateEstablishmentUser(tenant.Id, "Webhook Mercado Pago", $"mp-wh@{tenant.Slug}.local", "MpWh!2026", EstablishmentRole.Manager).Value;
                    await ReleaseOrderAfterPaymentConfirmedAsync(
                        tenant, order, gwActor,
                        $"Webhook Mercado Pago aprovado #{res.PaymentId} ({res.PaymentMethodId ?? "online"})",
                        res.PaymentId,
                        tenantRepo, orderSvc, orderRepo, settingRepo, realtimeNotifier, mpService, channelRepo, convRepo, protector, configuration, inboxNotifier, clock, ct);
                }
            }
            else if (res.TabId.HasValue)
            {
                var tab = await tabRepo.FindByIdAsync(res.TabId.Value, ct);
                if (tab is not null && tab.RemainingBalance.Amount > 0m)
                {
                    var gwActor = User.CreateEstablishmentUser(tenant.Id, "Webhook Mercado Pago", $"mp-wh@{tenant.Slug}.local", "MpWh!2026", EstablishmentRole.Manager).Value;
                    var payAmount = tab.RemainingBalance.Amount;
                    var payRes = await diningSvc.RegisterTabPaymentAsync(gwActor, tab.Id, payAmount, ct);
                    if (payRes.IsSuccess)
                    {
                        var methodCode = string.Equals(res.PaymentMethodId, "pix", StringComparison.OrdinalIgnoreCase) ? 2 : 4;
                        await SettleDiningTabEffectsAsync(
                            payRes.Value, gwActor, payAmount, methodCode, null, null,
                            tableRepo, regRepo, pdvSvc, catalogSvc, inventoryDeduction, orderRepo, realtimeNotifier, callRepo, settingRepo, clock, ct);
                    }
                }
            }

            return Results.Ok(new
            {
                received = true,
                approved = true,
                paymentId = res.PaymentId,
                orderId = res.OrderId,
                tabId = res.TabId
            });
        }).RequireRateLimiting("webhook-ingress");

        var point = v1.MapGroup("/payments/point");

        point.MapGet("/devices", async (
            ApiSecurityGuard guard,
            PitakoMercadoPagoService mpService,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, ct: ct);
            if (err is not null) return err;
            if (!CanOperatePoint(user!))
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Point.Forbidden", "Sem permissão para listar maquininhas Point."));

            var (ok, devices, errorMessage) = await mpService.ListPointDevicesAsync(user!.TenantId!.Value, ct);
            return ok
                ? Results.Ok(new { devices })
                : ApiSecurityGuard.ProblemFromError(Error.Conflict("Point.DevicesError", errorMessage ?? "Falha ao listar maquininhas Point."));
        });

        point.MapPost("/intent", async (
            CreatePointIntentReq req,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IDiningTabRepository tabRepo,
            IOrderRepository orderRepo,
            PitakoMercadoPagoService mpService,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, ct: ct);
            if (err is not null) return err;
            if (!CanOperatePoint(user!))
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Point.Forbidden", "Sem permissão para enviar cobrança para maquininha Point."));

            var tenant = await tenantRepo.FindByIdAsync(user!.TenantId!.Value, ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));

            var kind = string.IsNullOrWhiteSpace(req.Kind) ? "pdv" : req.Kind.Trim().ToLowerInvariant();
            var amount = req.Amount;
            string? orderNumber = null;

            if (kind == "tab" && req.TabId.HasValue)
            {
                var tab = await tabRepo.FindByIdAsync(req.TabId.Value, ct);
                if (tab is null)
                    return ApiSecurityGuard.ProblemFromError(Error.NotFound("DiningTab.NotFound", "Comanda não encontrada."));
                if (tab.RemainingBalance.Amount <= 0m)
                    return ApiSecurityGuard.ProblemFromError(Error.Conflict("DiningTab.AlreadyPaid", "Comanda já está quitada."));
                amount = amount > 0m ? Math.Min(amount, tab.RemainingBalance.Amount) : tab.RemainingBalance.Amount;
            }
            else if (kind == "order" && req.OrderId.HasValue)
            {
                var order = await orderRepo.FindByIdAsync(req.OrderId.Value, ct);
                if (order is null)
                    return ApiSecurityGuard.ProblemFromError(Error.NotFound("Order.NotFound", "Pedido não encontrado."));
                amount = order.TotalAmount.Amount;
                orderNumber = order.OrderNumber;
            }

            if (amount <= 0m)
                return ApiSecurityGuard.ProblemFromError(Error.Validation("Point.InvalidAmount", "Informe um valor maior que zero."));

            var res = await mpService.CreatePointPaymentIntentAsync(
                tenant,
                req.DeviceId,
                amount,
                req.PaymentType,
                req.Description,
                kind,
                req.OrderId,
                orderNumber,
                req.TabId,
                ct);

            return res.Ok
                ? Results.Ok(res)
                : ApiSecurityGuard.ProblemFromError(Error.Conflict("Point.IntentError", res.ErrorMessage ?? "Não foi possível enviar cobrança para maquininha Point."));
        });

        point.MapGet("/intent/{intentId}", async (
            string intentId,
            ApiSecurityGuard guard,
            ITenantRepository tenantRepo,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            DiningHallManagementService diningSvc,
            IDiningTabRepository tabRepo,
            IDiningTableRepository tableRepo,
            ICashRegisterRepository regRepo,
            PdvCashierService pdvSvc,
            CatalogManagementService catalogSvc,
            IInventoryOrderDeductionService inventoryDeduction,
            IWaiterCallRepository callRepo,
            IOrderRealtimeNotifier realtimeNotifier,
            IGlobalSettingRepository settingRepo,
            PitakoMercadoPagoService mpService,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IInboxRealtimeNotifier inboxNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, ct: ct);
            if (err is not null) return err;
            if (!CanOperatePoint(user!))
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Point.Forbidden", "Sem permissão para consultar maquininha Point."));

            var tenant = await tenantRepo.FindByIdAsync(user!.TenantId!.Value, ct);
            if (tenant is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Store.NotFound", "Loja não encontrada."));

            var st = await mpService.GetPointPaymentIntentStatusAsync(tenant.Id, intentId, ct);
            if (!st.Found)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Point.IntentNotFound", st.ErrorMessage ?? "Cobrança Point não encontrada."));

            if (st.IsApproved)
            {
                if (st.OrderId.HasValue)
                {
                    var order = await orderRepo.FindByIdAsync(st.OrderId.Value, ct);
                    if (order is not null && !order.IsPaymentConfirmed)
                    {
                        await ReleaseOrderAfterPaymentConfirmedAsync(
                            tenant, order, user, $"Aprovado na Maquininha Point ({st.PaymentType}) #{st.MpPaymentId ?? intentId}", st.MpPaymentId,
                            tenantRepo, orderSvc, orderRepo, settingRepo, realtimeNotifier, mpService, channelRepo, convRepo, protector, configuration, inboxNotifier, clock, ct);
                    }
                }
                else if (st.TabId.HasValue && st.Amount > 0m)
                {
                    var payRes = await diningSvc.RegisterTabPaymentAsync(user, st.TabId.Value, st.Amount, ct);
                    if (payRes.IsSuccess)
                    {
                        var methodCode = st.PaymentType == "debit_card" ? 3 : st.PaymentType == "qr" ? 2 : 4;
                        await SettleDiningTabEffectsAsync(
                            payRes.Value, user, st.Amount, methodCode, null, null,
                            tableRepo, regRepo, pdvSvc, catalogSvc, inventoryDeduction, orderRepo, realtimeNotifier, callRepo, settingRepo, clock, ct);
                    }
                }
            }

            return Results.Ok(st);
        });
    }

    private static bool CanOperatePoint(User user) =>
        user.HasPermission(SystemModules.Pdv, PermissionAction.Create) ||
        user.HasPermission(SystemModules.Orders, PermissionAction.Edit) ||
        user.HasPermission(SystemModules.DiningHall, PermissionAction.Edit) ||
        user.HasPermission(SystemModules.Finance, PermissionAction.Edit) ||
        user.HasPermission(SystemModules.Tenants, PermissionAction.Edit);

    internal static async Task ReleaseOrderAfterPaymentConfirmedAsync(
        Tenant tenant,
        Order order,
        User actor,
        string confirmNotes,
        string? mpPaymentId,
        ITenantRepository tenantRepo,
        OrderManagementService orderSvc,
        IOrderRepository orderRepo,
        IGlobalSettingRepository settingRepo,
        IOrderRealtimeNotifier realtimeNotifier,
        PitakoMercadoPagoService mpService,
        IWhatsAppChannelConfigRepository channelRepo,
        IWhatsAppConversationRepository convRepo,
        IWhatsAppSecretProtector protector,
        IConfiguration configuration,
        IInboxRealtimeNotifier inboxNotifier,
        IClock clock,
        CancellationToken ct)
    {
        var gate = await mpService.GetOrderGateStateAsync(tenant.Id, order.Id, ct);
        var wasHeld = gate is { AwaitingPayment: true };

        if (!order.IsPaymentConfirmed)
        {
            await orderSvc.ConfirmPaymentAsync(actor, order.Id, confirmNotes, ct);
            order = await orderRepo.FindByIdAsync(order.Id, ct) ?? order;
        }

        await mpService.ClearOrderAwaitingPaymentAsync(tenant.Id, order.Id, mpPaymentId, ct);

        if (wasHeld)
        {
            await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(
                order.TenantId,
                order.Id,
                order.OrderNumber,
                order.Channel == OrderChannel.SelfServiceTotem ? "OrderPlaced" : "OrderCreated",
                order.Status,
                clock.UtcNow), ct);

            var autoAcceptCfg = await Services.KanbanAutoAcceptHelper.LoadConfigAsync(settingRepo, tenant.Id, ct);
            if (Services.KanbanAutoAcceptHelper.ApplyIfEnabled(
                order,
                autoAcceptCfg,
                forceAcceptFromBinding: false,
                actorUserId: actor.Id,
                sourceLabel: order.Channel.ToString(),
                utcNow: clock.UtcNow))
            {
                await orderRepo.SaveChangesAsync(ct);
                await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(
                    order.TenantId,
                    order.Id,
                    order.OrderNumber,
                    "OrderStatusChanged",
                    order.Status,
                    clock.UtcNow), ct);
            }
        }

        await PitakoStoreSuiteEndpoints.TryNotifyCustomerOrderUpdateAsync(
            tenant.Id,
            order,
            $"Pagamento confirmado para seu pedido #{order.OrderNumber.TrimStart('#')}! Já estamos cuidando dele para você.",
            tenantRepo,
            channelRepo,
            convRepo,
            clock.UtcNow,
            ct,
            settingRepo,
            protector,
            configuration,
            inboxNotifier);
    }

    private static IResult ToHttp<T>(Result<T> result, int successCode = StatusCodes.Status200OK) =>
        result.IsFailure ? ApiSecurityGuard.ProblemFromError(result.Error) : Results.Json(result.Value, statusCode: successCode);

    private static IResult ToHttp(Result result) =>
        result.IsFailure ? ApiSecurityGuard.ProblemFromError(result.Error) : Results.Ok(new { success = true });
}

internal static class PitakoPixPayloadGenerator
{
    public static async Task<string?> ResolveConfiguredPixKeyAsync(
        IGlobalSettingRepository settingRepo,
        Guid tenantId,
        CancellationToken ct = default)
    {
        var setting = await settingRepo.FindByKeyAsync($"store_ops:{tenantId:N}", ct);
        if (setting is null || string.IsNullOrWhiteSpace(setting.Value))
            return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(setting.Value);
            if (doc.RootElement.TryGetProperty("pixKey", out var el) && el.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var val = el.GetString()?.Trim();
                return string.IsNullOrWhiteSpace(val) ? null : val;
            }
        }
        catch { }
        return null;
    }

    public static string BuildBrCode(Tenant tenant, string orderNumber, decimal amount, string? overridePixKey = null)
    {
        var rawKey = !string.IsNullOrWhiteSpace(overridePixKey)
            ? overridePixKey.Trim()
            : (!string.IsNullOrWhiteSpace(tenant.Cnpj.Digits) ? tenant.Cnpj.Digits : "00000000000191");
        var gui = Tlv("00", "br.gov.bcb.pix") + Tlv("01", rawKey);
        var merchantAccountInfo = Tlv("26", gui);
        var merchantName = TruncateAscii(tenant.TradeName, 25);
        if (string.IsNullOrWhiteSpace(merchantName)) merchantName = "LOJA PITAKO";
        var merchantCity = ResolveCityAscii(tenant.Address);
        var txId = TruncateAscii(new string(orderNumber.Where(char.IsLetterOrDigit).ToArray()), 25);
        if (string.IsNullOrEmpty(txId)) txId = "PEDIDO01";

        var payloadWithoutCrc =
            Tlv("00", "01") +
            merchantAccountInfo +
            Tlv("52", "0000") +
            Tlv("53", "986") +
            Tlv("54", amount.ToString("0.00", CultureInfo.InvariantCulture)) +
            Tlv("58", "BR") +
            Tlv("59", merchantName) +
            Tlv("60", merchantCity) +
            Tlv("62", Tlv("05", txId)) +
            "6304";

        return payloadWithoutCrc + ComputeCrc16Ccitt(payloadWithoutCrc);
    }

    private static string ResolveCityAscii(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return "BRASIL";
        var parts = address.Split(new[] { ',', '-', '/' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            var token = parts[i].Trim();
            if (token.Length >= 3 && token.Length <= 25 && !token.All(char.IsDigit) && !string.Equals(token, "BR", StringComparison.OrdinalIgnoreCase))
            {
                var ascii = TruncateAscii(token.ToUpperInvariant(), 15);
                if (ascii.Length >= 3)
                    return ascii;
            }
        }
        return "BRASIL";
    }

    private static string Tlv(string id, string value) => $"{id}{value.Length:D2}{value}";

    private static string TruncateAscii(string input, int maxLen)
    {
        var norm = (input ?? "LOJA").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var ch in norm)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark && ch < 128)
                sb.Append(ch);
        }
        var cleaned = sb.ToString().Trim();
        return cleaned.Length > maxLen ? cleaned[..maxLen] : cleaned;
    }

    private static string ComputeCrc16Ccitt(string input)
    {
        ushort crc = 0xFFFF;
        foreach (var b in Encoding.ASCII.GetBytes(input))
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        return crc.ToString("X4", CultureInfo.InvariantCulture);
    }
}

public sealed record RegisterTotemReq(string TerminalCode, string DisplayName, TotemFulfillmentChoice DefaultChoice = TotemFulfillmentChoice.CounterPickup, bool RequireCustomerName = false, bool RequireTableOrPagerNumber = false, int IdleTimeoutSeconds = 120);
public sealed record StartTotemSessionReq(string? TerminalCode = null, TotemFulfillmentChoice? Choice = null, string? CustomerName = null, string? PagerOrTableTag = null);
public sealed record UpdateTotemFulfillmentReq(TotemFulfillmentChoice Choice);
public sealed record ConfirmTotemCheckoutReq(TotemPaymentChoice PaymentChoice, string? IdempotencyKey = null, int Installments = 1, string? CardLast4 = null, string? CardBrand = null, string? TestModeToken = null, bool IsTestOrder = false, TotemFulfillmentChoice? FulfillmentChoice = null, string? MercadoPagoCardToken = null, string? PaymentMethodId = null, string? PayerEmail = null, string? PayerDocNumber = null);
public sealed record PayOnlineCardPublicReq(string PaymentType, int Installments = 1, string? CardLast4 = null, string? CardBrand = null, string? MercadoPagoCardToken = null, string? PaymentMethodId = null, string? PayerEmail = null, string? PayerDocNumber = null);
public sealed record TotemPointIntentReq(string PaymentType = "credit_card");
public sealed record CreatePointIntentReq(decimal Amount, string PaymentType = "credit_card", string? Kind = "pdv", Guid? OrderId = null, Guid? TabId = null, string? DeviceId = null, string? Description = null);
public sealed record QrOnlineCardReq(string PaymentType, string MercadoPagoCardToken, string? PaymentMethodId = null, int Installments = 1, int? SplitCount = null, string? PayerEmail = null, string? PayerDocNumber = null);

internal static class PitakoTestModeHelper
{
    public static string Issue(IWhatsAppSecretProtector protector, Guid tenantId, Guid userId, DateTimeOffset utcNow)
    {
        var raw = $"TESTMODE|{tenantId:N}|{userId:N}|{utcNow.AddHours(6):O}";
        return protector.Protect(raw);
    }

    public static async Task<bool> ValidateAsync(
        string? testModeToken,
        Guid targetTenantId,
        HttpContext http,
        IWhatsAppSecretProtector protector,
        AuthenticationService authSvc,
        IClock clock,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(testModeToken))
        {
            try
            {
                var unprotected = protector.Unprotect(testModeToken.Trim());
                var parts = unprotected.Split('|');
                if (parts.Length == 4 &&
                    parts[0] == "TESTMODE" &&
                    Guid.TryParseExact(parts[1], "N", out var tokenTenantId) &&
                    tokenTenantId == targetTenantId &&
                    Guid.TryParseExact(parts[2], "N", out var tokenUserId) &&
                    DateTimeOffset.TryParse(parts[3], out var expiresAt) &&
                    expiresAt > clock.UtcNow)
                {
                    var userRepo = http.RequestServices.GetService<IUserRepository>();
                    if (userRepo is not null)
                    {
                        var issuerUser = await userRepo.FindByIdAsync(tokenUserId, ct);
                        if (issuerUser is null || !issuerUser.IsActive ||
                            issuerUser.TenantId != targetTenantId ||
                            issuerUser.EstablishmentRole != EstablishmentRole.Administrator)
                        {
                            return false;
                        }
                    }
                    return true;
                }
            }
            catch
            {
                // Ignora token adulterado e tenta Bearer JWT de Admin
            }
        }

        var authHeader = http.Request.Headers.Authorization.ToString();
        if (authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var rawJwt = authHeader["Bearer ".Length..].Trim();
            var userRes = await authSvc.ValidateActiveAccessTokenAsync(rawJwt, ct);
            if (userRes.IsSuccess &&
                userRes.Value.Scope == UserScope.Establishment &&
                userRes.Value.TenantId == targetTenantId &&
                userRes.Value.EstablishmentRole == EstablishmentRole.Administrator)
            {
                return true;
            }
        }

        return false;
    }
}

public sealed record CreateReservationReq(Guid TableId, string CustomerName, string CustomerPhone, int PartySize, DateTimeOffset ReservedForUtc, int DurationMinutes = 90, string? Notes = null);
public sealed record UpdateTableReq(Guid SectorId, string TableCode, int Capacity, bool IsActive = true);
public sealed record OpenTabReq(string CustomerName, int GuestCount = 1, Guid? DiningTableId = null, decimal? ServiceChargePercent = null);
public sealed record AddTabItemReq(Guid? ProductId, string ItemTitle, string? CustomizationSummary, decimal UnitPrice, int Quantity = 1);
public sealed record TransferTabReq(Guid TargetTableId);
public sealed record PayTabReq(decimal Amount, int? PaymentMethod = null, decimal? TenderedAmount = null, Guid? CashRegisterSessionId = null, bool? ApplyServiceCharge = null, decimal? CustomServiceChargePercent = null);
public sealed record CashMovementReq(decimal Amount, string Reason);
public sealed record ConfirmOrderPaymentReq(string? Notes = null);
public sealed record RegisterCourierReq(string FullName, string Phone, CourierVehicleType VehicleType = CourierVehicleType.Motorcycle, CourierCommissionMode CommissionMode = CourierCommissionMode.FixedPerDelivery, decimal FixedCommissionAmount = 6m, decimal FreightCommissionPercentage = 0m, string? LicensePlate = null, Guid? LinkedUserId = null, string? DocumentNumber = null, string? PhotoUrl = null, decimal DailyRateAmount = 0m, decimal PerKmRateAmount = 0m, string? LoginEmail = null, string? LoginPassword = null);
public sealed record OptimizeStopDto(Guid? OrderId, string OrderNumber, string CustomerName, string DestinationAddress, double DestinationLatitude, double DestinationLongitude, decimal DeliveryFee);
public sealed record OptimizeDispatchRunReq(Guid CourierId, double OriginLatitude, double OriginLongitude, IReadOnlyList<OptimizeStopDto> Stops, string? Notes = null);
public sealed record ResolveDispatchStopReq(bool Delivered = true, string? Notes = null, string? PinCode = null, bool AdminOverride = false, string? PhotoUrl = null, double? Latitude = null, double? Longitude = null);
public sealed record CompleteAllDispatchReq(string? PinCode = null, bool AdminOverride = false, string? Notes = null);
public sealed record ConnectMarketplaceAccountReq(MarketplaceProvider Provider, string AccountLabel, string ClientOrMerchantIdentifier, string RawSecretPayload);
public sealed record BindMarketplaceStoreReq(Guid PartnerAccountId, string ExternalMerchantId, string ExternalStoreName, bool AutoAcceptOrders = false);
public sealed record MapMarketplaceCatalogReq(Guid StoreBindingId, Guid InternalProductId, string InternalItemTitle, string ExternalSkuCode, decimal CurrentPrice);
public sealed record ToggleMarketplaceStoreReq(bool PauseStore, string? Reason = null);
public sealed record ToggleMarketplaceAutoAcceptReq(bool AutoAcceptOrders);
public sealed record BulkToggleMarketplaceStoresReq(IReadOnlyList<Guid>? BindingIds, bool PauseStore, string? Reason = null);
public sealed record SimulateMarketplaceOrderReq(string? ExternalOrderCode = null, string? CustomerName = null, string? ItemTitle = null, decimal UnitPrice = 26.90m, decimal DeliveryFee = 5.00m);

public sealed record DeliveryHubSettingsDto(bool AutoDispatchEnabled, int SlaTargetMinutes, bool ExternalHubActive, string ExternalHubPartner, bool AutoSyncMarketplaces, bool RequireDeliveryPin = true, bool RequireDeliveryPhoto = false, bool WhatsappNotifyOnDispatch = true);
public sealed record DeliveryShiftDto(string Id, Guid? CourierId, string CourierName, string ShiftWindow, decimal DailyRate, string DaysCsv, bool Active);
public sealed record DeliveryChatMessageDto(string Id, Guid? CourierId, string CourierName, string SenderRole, string? OrderNumber, string Message, DateTimeOffset SentAtUtc);
public sealed record ExternalFleetDispatchDto(string ProtocolCode, string Provider, string OrderNumber, decimal EstimatedFee, string Status, DateTimeOffset RequestedAtUtc);
public sealed record DeliveryConfirmationDto(Guid OrderId, string OrderNumber, string ConfirmationCode, string Notes, DateTimeOffset ConfirmedAtUtc);
public sealed record DeliveryHubStateDto(
    DeliveryHubSettingsDto Settings,
    List<DeliveryShiftDto> Shifts,
    List<DeliveryChatMessageDto> ChatMessages,
    List<ExternalFleetDispatchDto> ExternalRequests,
    List<DeliveryConfirmationDto> Confirmations);

public sealed record DeliveryHubSettingsReq(bool AutoDispatchEnabled, int SlaTargetMinutes = 35, bool ExternalHubActive = false, string? ExternalHubPartner = null, bool AutoSyncMarketplaces = true, bool? RequireDeliveryPin = null, bool? RequireDeliveryPhoto = null, bool? WhatsappNotifyOnDispatch = null);
public sealed record DeliveryShiftReq(Guid? CourierId, string? CourierName, string? ShiftWindow, decimal DailyRate = 85m, string? DaysCsv = null, string? ToggleId = null, string? DeleteId = null);
public sealed record DeliveryChatReq(Guid? CourierId, string? CourierName, string? SenderRole, string? OrderNumber, string Message);
public sealed record ExternalFleetReq(string? Provider, string? OrderNumber, decimal EstimatedFee = 9.90m);
public sealed record ConfirmDeliveryReq(Guid OrderId, string? ConfirmationCode = null, string? Notes = null, bool AdminOverride = false, string? PhotoUrl = null, double? Latitude = null, double? Longitude = null);

internal static class DeliveryHubPersistenceHelper
{
    private static string LegacyKeyFor(Guid tenantId) => $"delivery:hub:{tenantId:N}";

    public static DeliveryHubSettingsDto ToSettingsDto(DeliveryHubSettings s) =>
        new(s.AutoDispatchEnabled, s.SlaTargetMinutes, false, "Motoboys Próprios", s.AutoSyncMarketplaces, s.RequireDeliveryPin, s.RequireDeliveryPhoto, s.WhatsappNotifyOnDispatch);

    public static DeliveryShiftDto ToShiftDto(DeliveryShift s) =>
        new(s.Id.ToString("D"), s.CourierId, s.CourierName, s.ShiftWindow, s.DailyRate.Amount, s.DaysCsv, s.Active);

    public static DeliveryChatMessageDto ToChatDto(DeliveryChatMessage m) =>
        new(m.Id.ToString("D"), m.CourierId, m.CourierName, m.SenderRole, m.OrderNumber, m.Message, m.SentAtUtc);

    public static DeliveryConfirmationDto ToConfirmationDto(DeliveryConfirmation c) =>
        new(c.OrderId, c.OrderNumber, c.ConfirmationCode, c.Notes, c.ConfirmedAtUtc);

    public static async Task<DeliveryHubStateDto> LoadAsync(
        IDeliveryHubRepository hubRepo,
        IGlobalSettingRepository legacyRepo,
        Guid tenantId,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var settings = await hubRepo.FindSettingsAsync(ct);
        if (settings is null && tenantId != Guid.Empty)
        {
            settings = DeliveryHubSettings.CreateDefault(tenantId);

            // Migração única e segura de dados legados armazenados em master.global_settings
            var legacyRec = await legacyRepo.FindByKeyAsync(LegacyKeyFor(tenantId), ct);
            DeliveryHubStateDto? legacy = null;
            if (!string.IsNullOrWhiteSpace(legacyRec?.Value))
            {
                try { legacy = JsonSerializer.Deserialize<DeliveryHubStateDto>(legacyRec.Value); }
                catch { /* ignora JSON legado corrompido */ }
            }

            if (legacy?.Settings is not null)
            {
                settings.Update(
                    legacy.Settings.AutoDispatchEnabled,
                    legacy.Settings.SlaTargetMinutes,
                    legacy.Settings.AutoSyncMarketplaces,
                    true,
                    false,
                    true);
            }
            await hubRepo.AddSettingsAsync(settings, ct);

            if (legacy?.Shifts is { Count: > 0 })
            {
                foreach (var sh in legacy.Shifts)
                {
                    var money = Money.Create(Math.Max(0m, sh.DailyRate));
                    if (money.IsSuccess)
                    {
                        var shRes = DeliveryShift.Create(tenantId, sh.CourierId, sh.CourierName, sh.ShiftWindow, money.Value, sh.DaysCsv, sh.Active);
                        if (shRes.IsSuccess)
                            await hubRepo.AddShiftAsync(shRes.Value, ct);
                    }
                }
            }
            else
            {
                var defaultShift = DeliveryShift.Create(tenantId, null, "Escala Noite Padrão", "18:00 - 23:30", Money.Create(90m).Value, "Sex, Sáb, Dom", true);
                if (defaultShift.IsSuccess)
                    await hubRepo.AddShiftAsync(defaultShift.Value, ct);
            }

            if (legacy?.ChatMessages is { Count: > 0 })
            {
                foreach (var msg in legacy.ChatMessages)
                {
                    var mRes = DeliveryChatMessage.Create(tenantId, msg.CourierId, null, msg.CourierName, msg.SenderRole, msg.OrderNumber, msg.Message, msg.SentAtUtc);
                    if (mRes.IsSuccess)
                        await hubRepo.AddChatMessageAsync(mRes.Value, ct);
                }
            }

            if (legacy?.Confirmations is { Count: > 0 })
            {
                foreach (var conf in legacy.Confirmations)
                {
                    var cRes = DeliveryConfirmation.Create(tenantId, conf.OrderId, null, null, conf.OrderNumber, conf.ConfirmationCode, false, null, null, null, conf.Notes, conf.ConfirmedAtUtc);
                    if (cRes.IsSuccess)
                        await hubRepo.AddConfirmationAsync(cRes.Value, ct);
                }
            }

            await hubRepo.SaveChangesAsync(ct);
        }

        var shifts = await hubRepo.ListShiftsAsync(ct);
        var chats = await hubRepo.ListRecentChatMessagesAsync(60, ct);
        var confs = await hubRepo.ListRecentConfirmationsAsync(50, ct);

        return new DeliveryHubStateDto(
            settings is not null ? ToSettingsDto(settings) : ToSettingsDto(DeliveryHubSettings.CreateDefault(tenantId)),
            shifts.Select(ToShiftDto).ToList(),
            chats.Select(ToChatDto).ToList(),
            [],
            confs.Select(ToConfirmationDto).ToList());
    }
}
