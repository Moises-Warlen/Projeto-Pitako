using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pitako.Api.Security;
using Pitako.Modules.DeliveryLogistics.Application.Abstractions;
using Pitako.Modules.DeliveryLogistics.Application.Services;
using Pitako.Modules.DeliveryLogistics.Domain;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Orders.Application.Abstractions;
using Pitako.Modules.Orders.Application.Services;
using Pitako.Modules.Orders.Domain;
using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Application.Services;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Api.Endpoints;

public sealed record UpdateCourierReq(
    string FullName,
    string Phone,
    CourierVehicleType VehicleType = CourierVehicleType.Motorcycle,
    CourierCommissionMode CommissionMode = CourierCommissionMode.FixedPerDelivery,
    decimal FixedCommissionAmount = 6m,
    decimal FreightCommissionPercentage = 0m,
    Guid? LinkedUserId = null,
    string? LicensePlate = null,
    string? DocumentNumber = null,
    string? PhotoUrl = null,
    decimal DailyRateAmount = 0m,
    decimal PerKmRateAmount = 0m,
    string? LoginEmail = null,
    string? LoginPassword = null);

public sealed record CourierStatusReq(string Action);
public sealed record CancelDispatchRunReq(string Reason);
public sealed record TransferDispatchStopReq(Guid TargetCourierId, double? OriginLatitude = null, double? OriginLongitude = null, string? Reason = null);
public sealed record ReorderDispatchStopsReq(IReadOnlyList<Guid> OrderedStopIds, double? OriginLatitude = null, double? OriginLongitude = null);
public sealed record CourierGpsPingReq(double Latitude, double Longitude, Guid? ActiveDispatchRunId = null, decimal? SpeedKmh = null);
public sealed record CourierGpsBatchReq(IReadOnlyList<CourierGpsSyncItemReq> Pings);
public sealed record CourierGpsSyncItemReq(double Latitude, double Longitude, Guid? ActiveDispatchRunId = null, decimal? SpeedKmh = null, DateTimeOffset? RecordedAtUtc = null);
public sealed record CourierConfirmDeliveryReq(string? PinCode = null, string? PhotoUrl = null, double? Latitude = null, double? Longitude = null, string? Notes = null);
public sealed record CourierOccurrenceReq(DeliveryOccurrenceReason ReasonCode, string? CustomLabel = null, string? Details = null, string? PhotoUrl = null, double? Latitude = null, double? Longitude = null);
public sealed record ResolveOccurrenceReq(DeliveryOccurrenceResolution ResolutionStatus, string? Notes = null);
public sealed record AddAdjustmentReq(Guid CourierId, DeliveryAdjustmentKind Kind, decimal Amount, string Description);
public sealed record CloseSettlementReq(Guid CourierId, DateTimeOffset PeriodStartUtc, DateTimeOffset PeriodEndUtc, string? Notes = null);
public sealed record MarkSettlementPaidReq(string? Notes = null);
public sealed record GeocodeAddressReq(string Address, string? Neighborhood = null, string? City = null, string? ZipCode = null, Guid? OrderId = null);
public sealed record SetOrderCoordinatesReq(double Latitude, double Longitude);
public sealed record RouteWaypointReq(double Latitude, double Longitude);
public sealed record ComputeRouteGeometryReq(double OriginLatitude, double OriginLongitude, IReadOnlyList<RouteWaypointReq> Waypoints);
public sealed record SaveMasterMapsSettingsReq(string? GoogleMapsApiKey, string? ProviderMode = "GoogleWithOsmFallback");

public sealed record UnifiedCourierSettlementRow(
    Guid CourierId,
    string CourierName,
    string Phone,
    string VehicleType,
    string? LicensePlate,
    int RunsCount,
    int DeliveredStopsCount,
    int FailedStopsCount,
    decimal TotalDistanceKm,
    decimal CommissionTotal,
    decimal ShiftsTotal,
    decimal BonusesTotal,
    decimal DeductionsTotal,
    decimal AdvancesTotal,
    decimal CashCollected,
    decimal NetPayable);

public sealed record UnifiedFleetSettlementSummary(
    IReadOnlyList<UnifiedCourierSettlementRow> CourierRows,
    IReadOnlyList<DeliveryDispatchRun> ValidRuns,
    int TotalDeliveredStops,
    decimal TotalDistanceKm,
    decimal TotalCommissions,
    decimal TotalShifts,
    decimal TotalBonuses,
    decimal TotalDeductions,
    decimal TotalAdvances,
    decimal TotalCashCollected,
    decimal TotalNetPayable);

internal static class DeliverySettlementCalculator
{
    public static async Task<UnifiedFleetSettlementSummary> ComputeAsync(
        IReadOnlyList<DeliveryCourier> couriers,
        IDeliveryDispatchRunRepository runRepo,
        IDeliveryHubRepository hubRepo,
        IOrderRepository orderRepo,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        Guid? filterCourierId,
        string? runStatusFilter,
        CancellationToken ct)
    {
        var allRuns = await runRepo.ListByPeriodAsync(fromUtc, toUtc, ct);
        var validRuns = allRuns
            .Where(r => r.Status != DispatchRunStatus.Cancelled)
            .ToList();

        if (filterCourierId.HasValue && filterCourierId.Value != Guid.Empty)
            validRuns = validRuns.Where(r => r.CourierId == filterCourierId.Value).ToList();

        if (!string.IsNullOrWhiteSpace(runStatusFilter) && !runStatusFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
            validRuns = validRuns.Where(r => r.Status.ToString().Equals(runStatusFilter.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

        var shifts = await hubRepo.ListShiftsAsync(ct);
        var activeShiftSumAll = shifts.Where(s => s.Active).Sum(s => s.DailyRate.Amount);
        var adjustments = await hubRepo.ListAdjustmentsAsync(filterCourierId, fromUtc, toUtc, ct);

        // Carrega pedidos de paradas entregues para apuração fiel de valores recebidos em dinheiro
        var deliveredOrderIds = validRuns
            .SelectMany(r => r.Stops)
            .Where(s => s.Status == DeliveryStopStatus.Delivered)
            .Select(s => s.OrderId)
            .Distinct()
            .ToList();

        var recentOrders = await orderRepo.ListRecentAllAsync(500, ct);
        var orderMap = recentOrders.ToDictionary(o => o.Id);
        foreach (var oid in deliveredOrderIds)
        {
            if (!orderMap.ContainsKey(oid))
            {
                var fetched = await orderRepo.FindByIdAsync(oid, ct);
                if (fetched is not null)
                    orderMap[oid] = fetched;
            }
        }

        var targetCouriers = filterCourierId.HasValue && filterCourierId.Value != Guid.Empty
            ? couriers.Where(c => c.Id == filterCourierId.Value).ToList()
            : couriers.ToList();

        var rows = new List<UnifiedCourierSettlementRow>();
        foreach (var courier in targetCouriers)
        {
            var cRuns = validRuns.Where(r => r.CourierId == courier.Id).ToList();
            var deliveredStops = cRuns.SelectMany(r => r.Stops).Where(s => s.Status == DeliveryStopStatus.Delivered).ToList();
            var failedStops = cRuns.SelectMany(r => r.Stops).Where(s => s.Status == DeliveryStopStatus.Failed).ToList();

            var commTotal = decimal.Round(deliveredStops.Sum(s => s.CourierCommission.Amount), 2, MidpointRounding.ToEven);
            var distKm = decimal.Round(cRuns.Sum(r => r.TotalEstimatedDistanceKm), 2, MidpointRounding.ToEven);

            var courierShifts = shifts.Where(s => s.Active && (s.CourierId == courier.Id || s.CourierName.Equals(courier.FullName, StringComparison.OrdinalIgnoreCase))).ToList();
            var shiftsTotal = decimal.Round(courierShifts.Sum(s => s.DailyRate.Amount), 2, MidpointRounding.ToEven);
            if (shiftsTotal == 0m && courier.DailyRate.Amount > 0m && deliveredStops.Count > 0)
                shiftsTotal = courier.DailyRate.Amount;

            var cAdjs = adjustments.Where(a => a.CourierId == courier.Id).ToList();
            var bonuses = decimal.Round(cAdjs.Where(a => a.Kind == DeliveryAdjustmentKind.Bonus).Sum(a => a.Amount.Amount), 2, MidpointRounding.ToEven);
            var deductions = decimal.Round(cAdjs.Where(a => a.Kind == DeliveryAdjustmentKind.Deduction).Sum(a => a.Amount.Amount), 2, MidpointRounding.ToEven);
            var advances = decimal.Round(cAdjs.Where(a => a.Kind == DeliveryAdjustmentKind.Advance).Sum(a => a.Amount.Amount), 2, MidpointRounding.ToEven);

            decimal cash = 0m;
            foreach (var st in deliveredStops)
            {
                if (orderMap.TryGetValue(st.OrderId, out var ord) &&
                    (ord.PaymentMethod?.Contains("Dinheiro", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    cash += ord.TotalAmount.Amount;
                }
            }
            cash = decimal.Round(cash, 2, MidpointRounding.ToEven);

            var netPayable = decimal.Round(commTotal + shiftsTotal + bonuses - deductions - advances, 2, MidpointRounding.ToEven);

            rows.Add(new UnifiedCourierSettlementRow(
                courier.Id,
                courier.FullName,
                courier.Phone,
                courier.VehicleType.ToString(),
                courier.LicensePlate,
                cRuns.Count,
                deliveredStops.Count,
                failedStops.Count,
                distKm,
                commTotal,
                shiftsTotal,
                bonuses,
                deductions,
                advances,
                cash,
                netPayable));
        }

        // Inclui diárias gerais não vinculadas a um courierId específico quando sem filtro de motoboy
        var unlinkedShifts = (!filterCourierId.HasValue || filterCourierId.Value == Guid.Empty)
            ? decimal.Round(Math.Max(0m, activeShiftSumAll - rows.Sum(r => r.ShiftsTotal)), 2, MidpointRounding.ToEven)
            : 0m;

        var totalCommissions = decimal.Round(rows.Sum(r => r.CommissionTotal), 2, MidpointRounding.ToEven);
        var totalShifts = decimal.Round(rows.Sum(r => r.ShiftsTotal) + unlinkedShifts, 2, MidpointRounding.ToEven);
        var totalBonuses = decimal.Round(rows.Sum(r => r.BonusesTotal), 2, MidpointRounding.ToEven);
        var totalDeductions = decimal.Round(rows.Sum(r => r.DeductionsTotal), 2, MidpointRounding.ToEven);
        var totalAdvances = decimal.Round(rows.Sum(r => r.AdvancesTotal), 2, MidpointRounding.ToEven);
        var totalCash = decimal.Round(rows.Sum(r => r.CashCollected), 2, MidpointRounding.ToEven);
        var totalNet = decimal.Round(totalCommissions + totalShifts + totalBonuses - totalDeductions - totalAdvances, 2, MidpointRounding.ToEven);

        return new UnifiedFleetSettlementSummary(
            rows,
            validRuns,
            rows.Sum(r => r.DeliveredStopsCount),
            decimal.Round(rows.Sum(r => r.TotalDistanceKm), 2, MidpointRounding.ToEven),
            totalCommissions,
            totalShifts,
            totalBonuses,
            totalDeductions,
            totalAdvances,
            totalCash,
            totalNet);
    }
}

internal static class DeliveryGeocodingHelper
{
    public const string GlobalGoogleMapsKeySetting = "maps:google:apikey_encrypted";
    public const string GlobalGoogleMapsMaskedSetting = "maps:google:apikey_masked";
    public const string GlobalGoogleMapsProviderSetting = "maps:geocoding:provider";

    private static readonly HttpClient SharedGeoHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    static DeliveryGeocodingHelper()
    {
        SharedGeoHttp.DefaultRequestHeaders.UserAgent.ParseAdd("PitakoLogistics/1.0");
    }

    public static async Task<string?> ResolveGoogleMapsKeyAsync(
        IGlobalSettingRepository settingRepo,
        IWhatsAppSecretProtector protector,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var enc = (await settingRepo.FindByKeyAsync(GlobalGoogleMapsKeySetting, ct))?.Value;
        if (!string.IsNullOrWhiteSpace(enc))
        {
            try
            {
                var raw = protector.Unprotect(enc);
                if (!string.IsNullOrWhiteSpace(raw)) return raw.Trim();
            }
            catch { }
        }

        var env = configuration["PITAKO_GOOGLE_MAPS_API_KEY"] ?? Environment.GetEnvironmentVariable("PITAKO_GOOGLE_MAPS_API_KEY");
        return string.IsNullOrWhiteSpace(env) ? null : env.Trim();
    }

    public static async Task<(double Latitude, double Longitude, string Provider)?> TryGeocodeAddressAsync(
        string? fullAddress,
        IGlobalSettingRepository settingRepo,
        IWhatsAppSecretProtector protector,
        IConfiguration configuration,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(fullAddress))
            return null;

        var query = fullAddress.Trim();
        var googleKey = await ResolveGoogleMapsKeyAsync(settingRepo, protector, configuration, ct);

        if (!string.IsNullOrWhiteSpace(googleKey))
        {
            try
            {
                var url = $"https://maps.googleapis.com/maps/api/geocode/json?address={Uri.EscapeDataString(query + ", Brasil")}&key={Uri.EscapeDataString(googleKey)}";
                var json = await SharedGeoHttp.GetFromJsonAsync<JsonElement>(url, ct);
                if (json.TryGetProperty("status", out var statusProp) &&
                    statusProp.GetString() == "OK" &&
                    json.TryGetProperty("results", out var results) &&
                    results.ValueKind == JsonValueKind.Array &&
                    results.GetArrayLength() > 0 &&
                    results[0].TryGetProperty("geometry", out var geom) &&
                    geom.TryGetProperty("location", out var loc) &&
                    loc.TryGetProperty("lat", out var latProp) && latProp.TryGetDouble(out var lat) &&
                    loc.TryGetProperty("lng", out var lngProp) && lngProp.TryGetDouble(out var lng))
                {
                    return (Math.Round(lat, 6), Math.Round(lng, 6), "GoogleMaps");
                }
            }
            catch
            {
                // Fallback para OpenStreetMap Nominatim abaixo
            }
        }

        try
        {
            var url = $"https://nominatim.openstreetmap.org/search?format=jsonv2&limit=1&countrycodes=br&q={Uri.EscapeDataString(query)}";
            var json = await SharedGeoHttp.GetFromJsonAsync<JsonElement>(url, ct);
            if (json.ValueKind == JsonValueKind.Array && json.GetArrayLength() > 0)
            {
                var first = json[0];
                var latStr = first.TryGetProperty("lat", out var lp) ? lp.GetString() : null;
                var lonStr = first.TryGetProperty("lon", out var lnp) ? lnp.GetString() : null;
                if (double.TryParse(latStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lat) &&
                    double.TryParse(lonStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lng))
                {
                    return (Math.Round(lat, 6), Math.Round(lng, 6), "OpenStreetMap");
                }
            }
        }
        catch
        {
            // Rede externa indisponível em dev/teste: retorna null com segurança sem travar checkout
        }

        return null;
    }

    public static List<(double Latitude, double Longitude)> DecodeGooglePolyline(string encoded)
    {
        var points = new List<(double Latitude, double Longitude)>();
        if (string.IsNullOrWhiteSpace(encoded)) return points;
        int index = 0, lat = 0, lng = 0;
        while (index < encoded.Length)
        {
            int b, shift = 0, result = 0;
            do
            {
                b = encoded[index++] - 63;
                result |= (b & 0x1f) << shift;
                shift += 5;
            } while (b >= 0x20 && index < encoded.Length);
            lat += (result & 1) != 0 ? ~(result >> 1) : (result >> 1);

            if (index >= encoded.Length) break;
            shift = 0; result = 0;
            do
            {
                b = encoded[index++] - 63;
                result |= (b & 0x1f) << shift;
                shift += 5;
            } while (b >= 0x20 && index < encoded.Length);
            lng += (result & 1) != 0 ? ~(result >> 1) : (result >> 1);

            points.Add((Math.Round(lat / 1e5, 6), Math.Round(lng / 1e5, 6)));
        }
        return points;
    }

    public static async Task<(IReadOnlyList<(double Latitude, double Longitude)> Points, string Provider)> TryComputeStreetGeometryAsync(
        (double Latitude, double Longitude) origin,
        IReadOnlyList<(double Latitude, double Longitude)> waypoints,
        IGlobalSettingRepository settingRepo,
        IWhatsAppSecretProtector protector,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var ordered = new List<(double Latitude, double Longitude)>(waypoints.Count + 1) { origin };
        ordered.AddRange(waypoints);
        if (waypoints.Count == 0)
            return (ordered, "DirectWaypoints");

        var googleKey = await ResolveGoogleMapsKeyAsync(settingRepo, protector, configuration, ct);
        if (!string.IsNullOrWhiteSpace(googleKey))
        {
            try
            {
                var dest = waypoints[^1];
                var via = waypoints.Count > 1
                    ? "&waypoints=" + Uri.EscapeDataString(string.Join("|", waypoints.Take(waypoints.Count - 1).Select(w =>
                        $"{w.Latitude.ToString(System.Globalization.CultureInfo.InvariantCulture)},{w.Longitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}")))
                    : string.Empty;
                var origStr = $"{origin.Latitude.ToString(System.Globalization.CultureInfo.InvariantCulture)},{origin.Longitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
                var destStr = $"{dest.Latitude.ToString(System.Globalization.CultureInfo.InvariantCulture)},{dest.Longitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
                var url = $"https://maps.googleapis.com/maps/api/directions/json?origin={origStr}&destination={destStr}{via}&mode=driving&key={Uri.EscapeDataString(googleKey)}";
                var json = await SharedGeoHttp.GetFromJsonAsync<JsonElement>(url, ct);
                if (json.TryGetProperty("status", out var st) && st.GetString() == "OK" &&
                    json.TryGetProperty("routes", out var routes) &&
                    routes.ValueKind == JsonValueKind.Array &&
                    routes.GetArrayLength() > 0 &&
                    routes[0].TryGetProperty("overview_polyline", out var poly) &&
                    poly.TryGetProperty("points", out var ptsProp))
                {
                    var decoded = DecodeGooglePolyline(ptsProp.GetString() ?? string.Empty);
                    if (decoded.Count >= 2)
                        return (decoded, "GoogleDirections");
                }
            }
            catch
            {
                // Fallback para OSRM real abaixo
            }
        }

        try
        {
            var coordList = string.Join(";", ordered.Select(p =>
                $"{p.Longitude.ToString(System.Globalization.CultureInfo.InvariantCulture)},{p.Latitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
            var osrmUrl = $"https://router.project-osrm.org/route/v1/driving/{coordList}?overview=full&geometries=geojson";
            var json = await SharedGeoHttp.GetFromJsonAsync<JsonElement>(osrmUrl, ct);
            if (json.TryGetProperty("code", out var codeProp) &&
                string.Equals(codeProp.GetString(), "Ok", StringComparison.OrdinalIgnoreCase) &&
                json.TryGetProperty("routes", out var routes) &&
                routes.ValueKind == JsonValueKind.Array &&
                routes.GetArrayLength() > 0 &&
                routes[0].TryGetProperty("geometry", out var geom) &&
                geom.TryGetProperty("coordinates", out var coords) &&
                coords.ValueKind == JsonValueKind.Array)
            {
                var pts = new List<(double Latitude, double Longitude)>(coords.GetArrayLength());
                foreach (var c in coords.EnumerateArray())
                {
                    if (c.ValueKind == JsonValueKind.Array && c.GetArrayLength() >= 2 &&
                        c[1].TryGetDouble(out var pLat) && c[0].TryGetDouble(out var pLng))
                    {
                        pts.Add((Math.Round(pLat, 6), Math.Round(pLng, 6)));
                    }
                }
                if (pts.Count >= 2)
                    return (pts, "OpenStreetMapOSRM");
            }
        }
        catch
        {
            // Rede externa indisponível -> devolve waypoints reais ordenados sem inventar pontos
        }

        return (ordered, "DirectWaypoints");
    }
}

public static class PitakoDeliveryFleetEndpoints
{
    internal static IResult BuildProfileNotLinkedError(User user)
    {
        var msg = user.EstablishmentRole == EstablishmentRole.Courier
            ? "Sua conta ainda não está vinculada a um motoboy cadastrado pela loja."
            : $"Você entrou no /entregador com a conta de administrador/equipe ({user.Email}). Entre pelo link com o e-mail e senha do motoboy ou vincule este usuário em Pedidos -> Rotas & GPS -> Frota Própria.";
        return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Courier.ProfileNotLinked", msg));
    }

    internal static async Task<DeliveryCourier?> ResolveCourierForUserAsync(
        User user,
        IDeliveryCourierRepository courierRepo,
        CancellationToken ct,
        bool autoCreateIfMissing = true)
    {
        var existing = await courierRepo.FindByLinkedUserIdAsync(user.Id, ct);
        if (existing is not null)
            return existing;

        if (user.EstablishmentRole != EstablishmentRole.Courier || !user.TenantId.HasValue)
            return null;

        var all = await courierRepo.ListAllAsync(ct);
        var cleanName = user.FullName.Trim();
        var matchingUnlinked = all.FirstOrDefault(c =>
            c.IsActive &&
            !c.LinkedUserId.HasValue &&
            c.FullName.Trim().Equals(cleanName, StringComparison.OrdinalIgnoreCase));

        if (matchingUnlinked is not null)
        {
            matchingUnlinked.LinkUser(user.Id);
            await courierRepo.SaveChangesAsync(ct);
            return matchingUnlinked;
        }

        if (!autoCreateIfMissing)
            return null;

        var autoRes = DeliveryCourier.Create(
            user.TenantId.Value,
            cleanName,
            "Não informado",
            CourierVehicleType.Motorcycle,
            CourierCommissionMode.FixedPerDelivery,
            Money.Create(6m).Value,
            linkedUserId: user.Id);

        if (autoRes.IsFailure)
            return null;

        await courierRepo.AddAsync(autoRes.Value, ct);
        await courierRepo.SaveChangesAsync(ct);
        return autoRes.Value;
    }

    internal static async Task<(Guid? LinkedUserId, IResult? ErrorResult)> ResolveOrProvisionCourierUserAsync(
        User actor,
        Guid? explicitLinkedUserId,
        string courierFullName,
        string? loginEmail,
        string? loginPassword,
        Pitako.Modules.Security.Application.Services.UserAuthorizationService userAuth,
        IUserRepository userRepo,
        HttpContext http,
        CancellationToken ct)
    {
        if (explicitLinkedUserId.HasValue && explicitLinkedUserId.Value != Guid.Empty)
            return (explicitLinkedUserId.Value, null);

        if (string.IsNullOrWhiteSpace(loginEmail))
            return (null, null);

        var tenantId = actor.TenantId ?? Guid.Empty;
        if (tenantId == Guid.Empty)
            return (null, ApiSecurityGuard.ProblemFromError(Error.Forbidden("Tenant.Required", "Tenant inválido.")));

        var cleanEmail = loginEmail.Trim();
        var existing = await userRepo.FindByEmailAsync(UserScope.Establishment, tenantId, cleanEmail.ToUpperInvariant(), ct);
        if (existing is not null)
        {
            if (existing.EstablishmentRole != EstablishmentRole.Courier)
                return (null, ApiSecurityGuard.ProblemFromError(Error.Conflict("Courier.EmailInUseByOtherRole", "Já existe um usuário com este e-mail em outra função. Use outro e-mail ou vincule manualmente.")));
            return (existing.Id, null);
        }

        if (!actor.HasPermission(SystemModules.Security, PermissionAction.Create))
            return (null, ApiSecurityGuard.ProblemFromError(Error.Forbidden("Security.UserCreateForbidden", "Sem permissão para criar novo login de acesso (/admin -> Equipe).")));

        if (string.IsNullOrWhiteSpace(loginPassword) || loginPassword.Trim().Length < 8)
            return (null, ApiSecurityGuard.ProblemFromError(Error.Validation("Courier.PasswordRequired", "Informe uma senha com pelo menos 8 caracteres para criar o login do motoboy.")));

        var createRes = await userAuth.CreateEstablishmentUserAsync(
            actor,
            tenantId,
            string.IsNullOrWhiteSpace(courierFullName) ? cleanEmail : courierFullName.Trim(),
            cleanEmail,
            loginPassword,
            EstablishmentRole.Courier,
            http.Connection.RemoteIpAddress?.ToString(),
            ct);

        if (createRes.IsFailure)
            return (null, ApiSecurityGuard.ProblemFromError(createRes.Error));

        return (createRes.Value.Id, null);
    }

    public static void MapDeliveryFleetAndCourierEndpoints(RouteGroupBuilder delivery, RouteGroupBuilder v1, RouteGroupBuilder master)
    {
        // ─── Gestão Completa de Motoboys (Fase 4) ────────────────────────────────────
        delivery.MapPut("/couriers/{id:guid}", async (
            Guid id,
            UpdateCourierReq req,
            ApiSecurityGuard guard,
            CourierDispatchAndGpsService svc,
            Pitako.Modules.Security.Application.Services.UserAuthorizationService userAuth,
            IUserRepository userRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var (resolvedLinkedUserId, userErr) = await ResolveOrProvisionCourierUserAsync(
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

            var res = await svc.UpdateCourierAsync(
                user!,
                id,
                req.FullName,
                req.Phone,
                req.VehicleType,
                req.CommissionMode,
                req.FixedCommissionAmount,
                req.FreightCommissionPercentage,
                resolvedLinkedUserId,
                req.LicensePlate,
                req.DocumentNumber,
                req.PhotoUrl,
                req.DailyRateAmount,
                req.PerKmRateAmount,
                ct);

            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            var c = res.Value;
            return Results.Ok(new
            {
                c.Id,
                c.FullName,
                c.Phone,
                vehicleType = c.VehicleType.ToString(),
                vehicleTypeCode = (int)c.VehicleType,
                status = c.Availability.ToString(),
                c.IsActive,
                c.LicensePlate,
                c.DocumentNumber,
                c.PhotoUrl,
                commissionMode = (int)c.CommissionMode,
                fixedCommissionAmount = c.FixedCommission.Amount,
                c.FreightCommissionPercentage,
                dailyRateAmount = c.DailyRate.Amount,
                perKmRateAmount = c.PerKmRate.Amount,
                c.LinkedUserId
            });
        });

        delivery.MapPost("/couriers/{id:guid}/status", async (
            Guid id,
            CourierStatusReq req,
            ApiSecurityGuard guard,
            CourierDispatchAndGpsService svc,
            IOrderRealtimeNotifier realtimeNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var res = await svc.SetCourierOperationalStateAsync(user!, id, req.Action, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            var c = res.Value;
            await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(c.TenantId, c.Id, c.FullName, "CourierStatusUpdated", OrderStatus.Ready, clock.UtcNow), ct);
            return Results.Ok(new { c.Id, status = c.Availability.ToString(), c.IsActive });
        });

        delivery.MapGet("/couriers/{id:guid}/history", async (
            Guid id,
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            IDeliveryDispatchRunRepository runRepo,
            IDeliveryHubRepository hubRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.View, ct);
            if (err is not null) return err;

            var courier = await courierRepo.FindByIdAsync(id, ct);
            if (courier is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Courier.NotFound", "Entregador não encontrado."));

            if (user!.EstablishmentRole == EstablishmentRole.Courier && courier.LinkedUserId != user.Id)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Courier.CannotOperateAnotherCourier", "Entregador só pode consultar o próprio histórico."));

            var runs = await runRepo.ListByCourierPeriodAsync(id, clock.UtcNow.AddDays(-60), clock.UtcNow.AddDays(1), ct);
            var occurrences = (await hubRepo.ListOccurrencesAsync(100, ct)).Where(o => o.CourierId == id).ToList();
            var adjustments = await hubRepo.ListAdjustmentsAsync(id, null, null, ct);
            var settlements = await hubRepo.ListSettlementsAsync(id, 40, ct);

            return Results.Ok(new
            {
                courier = new
                {
                    courier.Id,
                    courier.FullName,
                    courier.Phone,
                    vehicleType = courier.VehicleType.ToString(),
                    courier.LicensePlate,
                    status = courier.Availability.ToString(),
                    courier.IsActive
                },
                totalRuns = runs.Count(r => r.Status != DispatchRunStatus.Cancelled),
                deliveredStops = runs.Where(r => r.Status != DispatchRunStatus.Cancelled).Sum(r => r.Stops.Count(s => s.Status == DeliveryStopStatus.Delivered)),
                failedStops = runs.Sum(r => r.Stops.Count(s => s.Status == DeliveryStopStatus.Failed)),
                totalCommission = runs.Where(r => r.Status != DispatchRunStatus.Cancelled).SelectMany(r => r.Stops).Where(s => s.Status == DeliveryStopStatus.Delivered).Sum(s => s.CourierCommission.Amount),
                runs = runs.Select(r => new
                {
                    r.Id,
                    r.RunCode,
                    status = r.Status.ToString(),
                    r.TotalEstimatedDistanceKm,
                    r.AssignedAtUtc,
                    r.CompletedAtUtc,
                    r.CancelledAtUtc,
                    r.CancellationReason,
                    stops = r.Stops.OrderBy(s => s.StopSequence).Select(s => new
                    {
                        s.Id,
                        s.StopSequence,
                        s.OrderId,
                        orderNumber = s.OrderNumberSnapshot,
                        customerName = s.CustomerNameSnapshot,
                        s.DestinationAddress,
                        commission = s.CourierCommission.Amount,
                        status = s.Status.ToString(),
                        s.ResolutionNotes
                    })
                }),
                occurrences = occurrences.Select(o => new { o.Id, o.OrderNumber, o.ReasonLabel, o.Details, status = o.ResolutionStatus.ToString(), o.OccurredAtUtc }),
                adjustments = adjustments.Select(a => new { a.Id, kind = a.Kind.ToString(), amount = a.Amount.Amount, a.Description, a.OccurredAtUtc }),
                settlements = settlements.Select(s => new { s.Id, s.PeriodStartUtc, s.PeriodEndUtc, s.DeliveriesCount, netPayable = s.NetPayable.Amount, status = s.Status.ToString(), s.PaidAtUtc })
            });
        });

        // ─── Cancelamento, Transferência e Reordenação de Rotas (Fases 2 e 5) ─────────
        delivery.MapPost("/dispatch-runs/{runId:guid}/cancel", async (
            Guid runId,
            CancelDispatchRunReq req,
            ApiSecurityGuard guard,
            CourierDispatchAndGpsService svc,
            IOrderRepository orderRepo,
            OrderManagementService orderSvc,
            IOrderRealtimeNotifier realtimeNotifier,
            ISecurityAuditRepository auditRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Cancel, ct);
            if (err is not null) return err;

            var res = await svc.CancelRunAsync(user!, runId, req.Reason, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            foreach (var stop in res.Value.Stops.Where(s => s.Status == DeliveryStopStatus.Cancelled))
            {
                var ord = await orderRepo.FindByIdAsync(stop.OrderId, ct);
                if (ord is not null && ord.Status == OrderStatus.Dispatched)
                    await orderSvc.ReturnDispatchedOrderToReadyAsync(user!, ord.Id, $"Rota {res.Value.RunCode} cancelada: {req.Reason}", ct);
            }

            await auditRepo.AddAsync(new SecurityAuditLog(
                Guid.NewGuid(),
                SecurityEventType.LogisticsOperation,
                UserScope.Establishment,
                user!.TenantId,
                user.Id,
                null,
                user.Email,
                http.Connection.RemoteIpAddress?.ToString(),
                true,
                $"Delivery.RunCancelled: Rota {res.Value.RunCode} cancelada ({req.Reason})",
                clock.UtcNow), ct);

            await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(
                res.Value.TenantId, res.Value.Id, res.Value.RunCode, "DispatchRunCancelled", OrderStatus.Cancelled, clock.UtcNow), ct);

            return Results.Ok(new { cancelled = true, runId, res.Value.RunCode });
        });

        delivery.MapPost("/dispatch-runs/{runId:guid}/stops/{stopId:guid}/transfer", async (
            Guid runId,
            Guid stopId,
            TransferDispatchStopReq req,
            ApiSecurityGuard guard,
            CourierDispatchAndGpsService svc,
            IDeliveryPolicyRepository policyRepo,
            IOrderRealtimeNotifier realtimeNotifier,
            ISecurityAuditRepository auditRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var policy = await policyRepo.FindEffectivePolicyAsync(null, ct);
            var originLat = req.OriginLatitude ?? policy?.OriginLatitude ?? -20.5386;
            var originLng = req.OriginLongitude ?? policy?.OriginLongitude ?? -47.4008;

            var res = await svc.TransferStopAsync(user!, runId, stopId, req.TargetCourierId, originLat, originLng, req.Reason, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            await auditRepo.AddAsync(new SecurityAuditLog(
                Guid.NewGuid(),
                SecurityEventType.LogisticsOperation,
                UserScope.Establishment,
                user!.TenantId,
                user.Id,
                null,
                user.Email,
                http.Connection.RemoteIpAddress?.ToString(),
                true,
                $"Delivery.StopTransferred: Pedido {res.Value.MovedStop.OrderNumberSnapshot} transferido de {res.Value.OriginRun.RunCode} para {res.Value.TargetRun.RunCode}",
                clock.UtcNow), ct);

            await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(
                res.Value.TargetRun.TenantId, res.Value.TargetRun.Id, res.Value.TargetRun.RunCode, "DispatchRunTransferred", OrderStatus.Dispatched, clock.UtcNow), ct);

            return Results.Ok(new
            {
                transferred = true,
                originRunId = res.Value.OriginRun.Id,
                originRunCode = res.Value.OriginRun.RunCode,
                originRunStatus = res.Value.OriginRun.Status.ToString(),
                targetRunId = res.Value.TargetRun.Id,
                targetRunCode = res.Value.TargetRun.RunCode,
                targetRunStatus = res.Value.TargetRun.Status.ToString(),
                movedOrderNumber = res.Value.MovedStop.OrderNumberSnapshot
            });
        });

        delivery.MapPost("/dispatch-runs/{runId:guid}/reorder", async (
            Guid runId,
            ReorderDispatchStopsReq req,
            ApiSecurityGuard guard,
            CourierDispatchAndGpsService svc,
            IDeliveryPolicyRepository policyRepo,
            IOrderRealtimeNotifier realtimeNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var policy = await policyRepo.FindEffectivePolicyAsync(null, ct);
            var originLat = req.OriginLatitude ?? policy?.OriginLatitude ?? -20.5386;
            var originLng = req.OriginLongitude ?? policy?.OriginLongitude ?? -47.4008;

            var res = await svc.ReorderRunStopsAsync(user!, runId, req.OrderedStopIds, originLat, originLng, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(
                res.Value.TenantId, res.Value.Id, res.Value.RunCode, "DispatchRunReordered", OrderStatus.Ready, clock.UtcNow), ct);

            return Results.Ok(new
            {
                reordered = true,
                runId = res.Value.Id,
                totalEstimatedDistanceKm = res.Value.TotalEstimatedDistanceKm,
                stops = res.Value.Stops.OrderBy(s => s.StopSequence).Select(s => new { s.Id, s.StopSequence, orderNumber = s.OrderNumberSnapshot, s.LegDistanceKm })
            });
        });

        // ─── Ocorrências e Devoluções (Fase 9) ────────────────────────────────────────
        delivery.MapGet("/occurrences", async (
            ApiSecurityGuard guard,
            IDeliveryHubRepository hubRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.View, ct);
            if (err is not null) return err;

            var list = await hubRepo.ListOccurrencesAsync(80, ct);
            return Results.Ok(list.Select(o => new
            {
                o.Id,
                o.OrderId,
                o.DispatchRunId,
                o.StopId,
                o.CourierId,
                o.OrderNumber,
                o.CourierName,
                reasonCode = (int)o.ReasonCode,
                o.ReasonLabel,
                o.Details,
                o.PhotoUrl,
                o.Latitude,
                o.Longitude,
                resolutionStatus = o.ResolutionStatus.ToString(),
                resolutionStatusCode = (int)o.ResolutionStatus,
                o.OccurredAtUtc,
                o.ResolvedAtUtc,
                o.ResolutionNotes
            }));
        });

        delivery.MapPost("/occurrences/{occurrenceId:guid}/resolve", async (
            Guid occurrenceId,
            ResolveOccurrenceReq req,
            ApiSecurityGuard guard,
            IDeliveryHubRepository hubRepo,
            OrderManagementService orderSvc,
            IOrderRepository orderRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var occ = await hubRepo.FindOccurrenceByIdAsync(occurrenceId, ct);
            if (occ is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Occurrence.NotFound", "Ocorrência não encontrada."));

            occ.Resolve(req.ResolutionStatus, req.Notes, clock.UtcNow);
            await hubRepo.SaveChangesAsync(ct);

            var ord = await orderRepo.FindByIdAsync(occ.OrderId, ct);
            if (ord is not null)
            {
                if (req.ResolutionStatus == DeliveryOccurrenceResolution.RetryQueued && ord.Status == OrderStatus.Dispatched)
                    await orderSvc.ReturnDispatchedOrderToReadyAsync(user!, ord.Id, $"Nova tentativa de entrega: {req.Notes ?? occ.ReasonLabel}", ct);
                else if (req.ResolutionStatus == DeliveryOccurrenceResolution.ReturnedCancelled && ord.Status < OrderStatus.Completed)
                    await orderSvc.TransitionKanbanStatusAsync(user!, ord.Id, OrderStatus.Cancelled, $"Devolvido após ocorrência: {req.Notes ?? occ.ReasonLabel}", ct);
            }

            return Results.Ok(new { resolved = true, occ.Id, resolutionStatus = occ.ResolutionStatus.ToString() });
        });

        // ─── Financeiro Unificado, Ajustes, Fechamentos e CSV (Fase 10) ────────────────
        delivery.MapGet("/settlements", async (
            Guid? courierId,
            DateTimeOffset? startDate,
            DateTimeOffset? endDate,
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            IDeliveryDispatchRunRepository runRepo,
            IDeliveryHubRepository hubRepo,
            IOrderRepository orderRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.View, ct);
            if (err is not null) return err;

            var from = startDate ?? clock.UtcNow.AddDays(-14);
            var to = endDate ?? clock.UtcNow.AddMinutes(5);
            var couriers = await courierRepo.ListAllAsync(ct);
            var summary = await DeliverySettlementCalculator.ComputeAsync(couriers, runRepo, hubRepo, orderRepo, from, to, courierId, null, ct);
            var adjustments = await hubRepo.ListAdjustmentsAsync(courierId, from, to, ct);
            var settlements = await hubRepo.ListSettlementsAsync(courierId, 60, ct);

            return Results.Ok(new
            {
                fromUtc = from,
                toUtc = to,
                summary.TotalDeliveredStops,
                summary.TotalDistanceKm,
                summary.TotalCommissions,
                summary.TotalShifts,
                summary.TotalBonuses,
                summary.TotalDeductions,
                summary.TotalAdvances,
                summary.TotalCashCollected,
                summary.TotalNetPayable,
                couriers = summary.CourierRows,
                adjustments = adjustments.Select(a => new
                {
                    a.Id,
                    a.CourierId,
                    courierName = couriers.FirstOrDefault(c => c.Id == a.CourierId)?.FullName ?? "Entregador",
                    kind = a.Kind.ToString(),
                    kindCode = (int)a.Kind,
                    amount = a.Amount.Amount,
                    a.Description,
                    a.OccurredAtUtc,
                    a.SettlementId
                }),
                settlements = settlements.Select(s => new
                {
                    s.Id,
                    s.CourierId,
                    s.CourierName,
                    s.PeriodStartUtc,
                    s.PeriodEndUtc,
                    s.DeliveriesCount,
                    s.TotalDistanceKm,
                    commissionTotal = s.CommissionTotal.Amount,
                    shiftsTotal = s.ShiftsTotal.Amount,
                    bonusesTotal = s.BonusesTotal.Amount,
                    deductionsTotal = s.DeductionsTotal.Amount,
                    advancesTotal = s.AdvancesTotal.Amount,
                    netPayable = s.NetPayable.Amount,
                    status = s.Status.ToString(),
                    s.PaidAtUtc,
                    s.Notes
                })
            });
        });

        delivery.MapPost("/settlements/adjustments", async (
            AddAdjustmentReq req,
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            IDeliveryHubRepository hubRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Create, ct);
            if (err is not null) return err;

            var courier = await courierRepo.FindByIdAsync(req.CourierId, ct);
            if (courier is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Courier.NotFound", "Entregador não encontrado."));

            var amountRes = Money.Create(req.Amount);
            if (amountRes.IsFailure) return ApiSecurityGuard.ProblemFromError(amountRes.Error);

            var adjRes = DeliveryFinancialAdjustment.Create(user!.TenantId!.Value, req.CourierId, req.Kind, amountRes.Value, req.Description, clock.UtcNow, user.Id);
            if (adjRes.IsFailure) return ApiSecurityGuard.ProblemFromError(adjRes.Error);

            await hubRepo.AddAdjustmentAsync(adjRes.Value, ct);
            await hubRepo.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/delivery/settlements/adjustments/{adjRes.Value.Id}", new { adjRes.Value.Id, kind = adjRes.Value.Kind.ToString(), amount = adjRes.Value.Amount.Amount });
        });

        delivery.MapPost("/settlements/close", async (
            CloseSettlementReq req,
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            IDeliveryDispatchRunRepository runRepo,
            IDeliveryHubRepository hubRepo,
            IOrderRepository orderRepo,
            ISecurityAuditRepository auditRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Create, ct);
            if (err is not null) return err;

            var courier = await courierRepo.FindByIdAsync(req.CourierId, ct);
            if (courier is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Courier.NotFound", "Entregador não encontrado."));

            var summary = await DeliverySettlementCalculator.ComputeAsync([courier], runRepo, hubRepo, orderRepo, req.PeriodStartUtc, req.PeriodEndUtc, courier.Id, null, ct);
            var row = summary.CourierRows.FirstOrDefault();
            if (row is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Delivery.SettlementEmpty", "Nenhum dado de repasse encontrado para este entregador."));
            var currency = courier.FixedCommission.Currency;
            Money SafeMoney(decimal val)
            {
                var r = Money.Create(Math.Max(0m, val), currency);
                return r.IsSuccess ? r.Value : Money.Zero(currency);
            }

            var settlement = new DeliveryCourierSettlement(
                Guid.NewGuid(),
                user!.TenantId!.Value,
                courier.Id,
                courier.FullName,
                req.PeriodStartUtc,
                req.PeriodEndUtc,
                row.DeliveredStopsCount,
                row.TotalDistanceKm,
                SafeMoney(row.CommissionTotal),
                SafeMoney(row.ShiftsTotal),
                SafeMoney(row.BonusesTotal),
                SafeMoney(row.DeductionsTotal),
                SafeMoney(row.AdvancesTotal),
                SafeMoney(row.NetPayable),
                req.Notes);

            await hubRepo.AddSettlementAsync(settlement, ct);
            await hubRepo.SaveChangesAsync(ct);

            await auditRepo.AddAsync(new SecurityAuditLog(
                Guid.NewGuid(), SecurityEventType.LogisticsOperation, UserScope.Establishment, user.TenantId, user.Id, null, user.Email, http.Connection.RemoteIpAddress?.ToString(), true, $"Delivery.SettlementClosed: Fechamento {courier.FullName} R$ {settlement.NetPayable.Amount:F2}", clock.UtcNow), ct);

            return Results.Created($"/api/v1/delivery/settlements/{settlement.Id}", new { settlement.Id, netPayable = settlement.NetPayable.Amount, status = settlement.Status.ToString() });
        });

        delivery.MapPost("/settlements/{id:guid}/mark-paid", async (
            Guid id,
            MarkSettlementPaidReq? req,
            ApiSecurityGuard guard,
            IDeliveryHubRepository hubRepo,
            ISecurityAuditRepository auditRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Approve, ct);
            if (err is not null) return err;

            var settlement = await hubRepo.FindSettlementByIdAsync(id, ct);
            if (settlement is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Settlement.NotFound", "Fechamento não encontrado."));

            var res = settlement.MarkPaid(user!.Id, req?.Notes, clock.UtcNow);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            await hubRepo.SaveChangesAsync(ct);
            await auditRepo.AddAsync(new SecurityAuditLog(
                Guid.NewGuid(), SecurityEventType.LogisticsOperation, UserScope.Establishment, user.TenantId, user.Id, null, user.Email, http.Connection.RemoteIpAddress?.ToString(), true, $"Delivery.SettlementPaid: Acerto pago para {settlement.CourierName} R$ {settlement.NetPayable.Amount:F2}", clock.UtcNow), ct);

            return Results.Ok(new { paid = true, settlement.Id, settlement.PaidAtUtc, status = settlement.Status.ToString() });
        });

        delivery.MapGet("/settlements/export", async (
            Guid? courierId,
            DateTimeOffset? startDate,
            DateTimeOffset? endDate,
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            IDeliveryDispatchRunRepository runRepo,
            IDeliveryHubRepository hubRepo,
            IOrderRepository orderRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Export, ct);
            if (err is not null) return err;

            var from = startDate ?? clock.UtcNow.AddDays(-14);
            var to = endDate ?? clock.UtcNow.AddMinutes(5);
            var couriers = await courierRepo.ListAllAsync(ct);
            var summary = await DeliverySettlementCalculator.ComputeAsync(couriers, runRepo, hubRepo, orderRepo, from, to, courierId, null, ct);

            var sb = new StringBuilder();
            sb.AppendLine("Motoboy;Telefone;Veiculo;Placa;Corridas;Entregas Concluidas;Falhas;Km Estimado;Comissao;Diarias;Adicionais;Descontos;Adiantamentos;Dinheiro Coletado;Saldo Liquido");
            foreach (var r in summary.CourierRows)
            {
                sb.AppendLine(string.Join(';',
                    r.CourierName.Replace(';', ','),
                    r.Phone,
                    r.VehicleType,
                    r.LicensePlate ?? "",
                    r.RunsCount,
                    r.DeliveredStopsCount,
                    r.FailedStopsCount,
                    r.TotalDistanceKm.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    r.CommissionTotal.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    r.ShiftsTotal.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    r.BonusesTotal.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    r.DeductionsTotal.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    r.AdvancesTotal.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    r.CashCollected.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    r.NetPayable.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)));
            }

            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return Results.File(bytes, "text/csv; charset=utf-8", $"acerto-motoboys-{clock.UtcNow:yyyyMMdd}.csv");
        });

        // ─── Geocodificação & Configuração de Mapas (Fase 5) ─────────────────────────
        delivery.MapGet("/maps-config", async (
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IDeliveryPolicyRepository policyRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.View, ct);
            if (err is not null) return err;

            var googleKey = await DeliveryGeocodingHelper.ResolveGoogleMapsKeyAsync(settingRepo, protector, configuration, ct);
            var provider = (await settingRepo.FindByKeyAsync(DeliveryGeocodingHelper.GlobalGoogleMapsProviderSetting, ct))?.Value ?? "GoogleWithOsmFallback";
            var policy = await policyRepo.FindEffectivePolicyAsync(null, ct);
            return Results.Ok(new
            {
                hasGoogleMapsKey = !string.IsNullOrWhiteSpace(googleKey),
                providerMode = provider,
                originLatitude = policy?.OriginLatitude ?? -20.5386,
                originLongitude = policy?.OriginLongitude ?? -47.4008
            });
        });

        delivery.MapPost("/geocode", async (
            GeocodeAddressReq req,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IOrderRepository orderRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.View, ct);
            if (err is not null) return err;

            var parts = new[] { req.Address, req.Neighborhood, req.City, req.ZipCode }
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s!.Trim());
            var query = string.Join(", ", parts);
            var result = await DeliveryGeocodingHelper.TryGeocodeAddressAsync(query, settingRepo, protector, configuration, ct);
            if (result is null)
                return Results.Ok(new { found = false, latitude = (double?)null, longitude = (double?)null, provider = "None" });

            if (req.OrderId.HasValue && req.OrderId.Value != Guid.Empty)
            {
                var ord = await orderRepo.FindByIdAsync(req.OrderId.Value, ct);
                if (ord is not null && ord.TenantId == user!.TenantId)
                {
                    ord.SetDestinationCoordinates(result.Value.Latitude, result.Value.Longitude);
                    await orderRepo.SaveChangesAsync(ct);
                }
            }

            return Results.Ok(new { found = true, latitude = result.Value.Latitude, longitude = result.Value.Longitude, provider = result.Value.Provider });
        });

        delivery.MapPost("/orders/{orderId:guid}/coordinates", async (
            Guid orderId,
            SetOrderCoordinatesReq req,
            ApiSecurityGuard guard,
            IOrderRepository orderRepo,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var coordRes = GeoCoordinate.Create(req.Latitude, req.Longitude);
            if (coordRes.IsFailure)
                return ApiSecurityGuard.ProblemFromError(coordRes.Error);

            var ord = await orderRepo.FindByIdAsync(orderId, ct);
            if (ord is null || ord.TenantId != user!.TenantId)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Order.NotFound", "Pedido de entrega não encontrado."));

            ord.SetDestinationCoordinates(coordRes.Value.Latitude, coordRes.Value.Longitude);
            await orderRepo.SaveChangesAsync(ct);

            return Results.Ok(new
            {
                orderId = ord.Id,
                orderNumber = ord.OrderNumber,
                latitude = ord.DestinationLatitude,
                longitude = ord.DestinationLongitude
            });
        });

        delivery.MapPost("/route-geometry", async (
            ComputeRouteGeometryReq req,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.View, ct);
            if (err is not null) return err;

            var waypoints = (req.Waypoints ?? [])
                .Take(20)
                .Select(w => (w.Latitude, w.Longitude))
                .ToList();
            var (points, provider) = await DeliveryGeocodingHelper.TryComputeStreetGeometryAsync(
                (req.OriginLatitude, req.OriginLongitude),
                waypoints,
                settingRepo,
                protector,
                configuration,
                ct);

            return Results.Ok(new
            {
                provider,
                points = points.Select(p => new { latitude = p.Latitude, longitude = p.Longitude })
            });
        });

        // ─── Painel Exclusivo do Motoboy (/api/v1/courier/me/* — Fases 6, 7, 8, 9) ─────
        var courierMe = v1.MapGroup("/courier/me");

        courierMe.MapGet("/dashboard", async (
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            IDeliveryDispatchRunRepository runRepo,
            IDeliveryHubRepository hubRepo,
            IOrderRepository orderRepo,
            IDeliveryPolicyRepository policyRepo,
            ITenantRepository tenantRepo,
            IStoreVisualIdentityRepository identityRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.View, ct);
            if (err is not null) return err;

            var courier = await ResolveCourierForUserAsync(user!, courierRepo, ct);
            if (courier is null)
                return BuildProfileNotLinkedError(user!);

            var tenantId = user!.TenantId ?? Guid.Empty;
            var tenant = tenantId != Guid.Empty ? await tenantRepo.FindByIdAsync(tenantId, ct) : null;
            var identity = tenantId != Guid.Empty ? await identityRepo.FindByTenantIdForPublicViewAsync(tenantId, ct) : null;
            var policy = await policyRepo.FindEffectivePolicyAsync(null, ct);
            var settings = await hubRepo.FindSettingsAsync(ct) ?? DeliveryHubSettings.CreateDefault(tenantId);
            var activeRun = await runRepo.FindActiveRunByCourierIdAsync(courier.Id, ct);
            var recentRuns = await runRepo.ListByCourierPeriodAsync(courier.Id, clock.UtcNow.AddDays(-30), clock.UtcNow.AddDays(1), ct);
            var chats = (await hubRepo.ListRecentChatMessagesAsync(60, ct))
                .Where(m => !m.CourierId.HasValue || m.CourierId == courier.Id || m.CourierName.Equals(courier.FullName, StringComparison.OrdinalIgnoreCase))
                .TakeLast(30)
                .ToList();
            var occurrences = (await hubRepo.ListOccurrencesAsync(40, ct)).Where(o => o.CourierId == courier.Id).ToList();

            var orderDetails = new Dictionary<Guid, Order>();
            if (activeRun is not null)
            {
                foreach (var s in activeRun.Stops)
                {
                    var ord = await orderRepo.FindByIdAsync(s.OrderId, ct);
                    if (ord is not null) orderDetails[ord.Id] = ord;
                }
            }

            return Results.Ok(new
            {
                storeName = tenant?.TradeName ?? "Loja",
                storeSlug = tenant?.Slug ?? string.Empty,
                storeCnpj = tenant?.Cnpj.Formatted ?? string.Empty,
                storeLogoUrl = identity?.PublishedLogoUrl,
                storeAddress = tenant?.Address ?? "Loja",
                originLatitude = policy?.OriginLatitude ?? -20.5386,
                originLongitude = policy?.OriginLongitude ?? -47.4008,
                requireDeliveryPin = settings.RequireDeliveryPin,
                requireDeliveryPhoto = settings.RequireDeliveryPhoto,
                courier = new
                {
                    courier.Id,
                    courier.FullName,
                    courier.Phone,
                    vehicleType = courier.VehicleType.ToString(),
                    courier.LicensePlate,
                    status = courier.Availability.ToString(),
                    courier.LastKnownLatitude,
                    courier.LastKnownLongitude,
                    courier.LastLocationAtUtc
                },
                activeRun = activeRun is null ? null : new
                {
                    activeRun.Id,
                    activeRun.RunCode,
                    status = activeRun.Status.ToString(),
                    activeRun.TotalEstimatedDistanceKm,
                    estimatedCommission = activeRun.TotalCommission.Amount,
                    activeRun.AssignedAtUtc,
                    activeRun.DispatchedAtUtc,
                    stops = activeRun.Stops.OrderBy(s => s.StopSequence).Select(s =>
                    {
                        orderDetails.TryGetValue(s.OrderId, out var ord);
                        return new
                        {
                            s.Id,
                            s.StopSequence,
                            s.OrderId,
                            orderNumber = s.OrderNumberSnapshot,
                            customerName = s.CustomerNameSnapshot,
                            customerPhone = ord?.CustomerPhone,
                            s.DestinationAddress,
                            s.DestinationLatitude,
                            s.DestinationLongitude,
                            s.LegDistanceKm,
                            commission = s.CourierCommission.Amount,
                            paymentMethod = ord?.PaymentMethod,
                            totalAmount = ord?.TotalAmount.Amount ?? 0m,
                            isPaymentConfirmed = ord?.IsPaymentConfirmed ?? false,
                            status = s.Status.ToString(),
                            s.CompletedAtUtc,
                            s.ResolutionNotes
                        };
                    })
                },
                recentRuns = recentRuns.Where(r => r.Id != activeRun?.Id).Take(15).Select(r => new
                {
                    r.Id,
                    r.RunCode,
                    status = r.Status.ToString(),
                    deliveredStops = r.Stops.Count(s => s.Status == DeliveryStopStatus.Delivered),
                    commission = r.Stops.Where(s => s.Status == DeliveryStopStatus.Delivered).Sum(s => s.CourierCommission.Amount),
                    r.TotalEstimatedDistanceKm,
                    r.AssignedAtUtc,
                    r.CompletedAtUtc
                }),
                chatMessages = chats.Select(m => new { m.Id, m.SenderRole, m.CourierName, m.OrderNumber, m.Message, m.SentAtUtc }),
                occurrences = occurrences.Select(o => new { o.Id, o.OrderNumber, o.ReasonLabel, o.Details, status = o.ResolutionStatus.ToString(), o.OccurredAtUtc })
            });
        });

        courierMe.MapGet("/history", async (
            string? from,
            string? to,
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            IDeliveryDispatchRunRepository runRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.View, ct);
            if (err is not null) return err;

            var courier = await ResolveCourierForUserAsync(user!, courierRepo, ct);
            if (courier is null)
                return BuildProfileNotLinkedError(user!);

            var brOffset = TimeSpan.FromHours(-3);
            var fromUtc = DateTimeOffset.TryParse(from, out var parsedFrom)
                ? new DateTimeOffset(parsedFrom.Date, brOffset).ToUniversalTime()
                : clock.UtcNow.AddDays(-30);
            var toUtc = DateTimeOffset.TryParse(to, out var parsedTo)
                ? new DateTimeOffset(parsedTo.Date.AddDays(1), brOffset).ToUniversalTime()
                : clock.UtcNow.AddDays(1);

            if (toUtc < fromUtc)
                (fromUtc, toUtc) = (toUtc.AddDays(-1), fromUtc.AddDays(1));

            var periodRuns = await runRepo.ListByCourierPeriodAsync(courier.Id, fromUtc, toUtc, ct);
            var ordered = periodRuns
                .OrderByDescending(r => r.AssignedAtUtc)
                .Select(r => new
                {
                    r.Id,
                    r.RunCode,
                    status = r.Status.ToString(),
                    deliveredStops = r.Stops.Count(s => s.Status == DeliveryStopStatus.Delivered),
                    totalStops = r.Stops.Count,
                    commission = r.Stops.Where(s => s.Status == DeliveryStopStatus.Delivered).Sum(s => s.CourierCommission.Amount),
                    r.TotalEstimatedDistanceKm,
                    r.AssignedAtUtc,
                    r.CompletedAtUtc
                })
                .ToList();

            return Results.Ok(new
            {
                fromUtc,
                toUtc,
                totalRuns = ordered.Count,
                totalDeliveredStops = ordered.Sum(x => x.deliveredStops),
                totalDistanceKm = Math.Round(ordered.Sum(x => x.TotalEstimatedDistanceKm), 2),
                totalCommission = ordered.Sum(x => x.commission),
                runs = ordered
            });
        });

        courierMe.MapPost("/status", async (
            CourierStatusReq req,
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            CourierDispatchAndGpsService svc,
            IOrderRealtimeNotifier realtimeNotifier,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var courier = await ResolveCourierForUserAsync(user!, courierRepo, ct);
            if (courier is null)
                return BuildProfileNotLinkedError(user!);

            var res = await svc.SetCourierOperationalStateAsync(user!, courier.Id, req.Action, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);
            var updated = res.Value;
            await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(updated.TenantId, updated.Id, updated.FullName, "CourierStatusUpdated", OrderStatus.Ready, clock.UtcNow), ct);
            return Results.Ok(new { courier.Id, status = updated.Availability.ToString() });
        });

        courierMe.MapPost("/start-run", async (
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            IDeliveryDispatchRunRepository runRepo,
            CourierDispatchAndGpsService svc,
            OrderManagementService orderSvc,
            IOrderRealtimeNotifier realtimeNotifier,
            ITenantRepository tenantRepo,
            IWhatsAppChannelConfigRepository channelRepo,
            IWhatsAppConversationRepository convRepo,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IInboxRealtimeNotifier inboxNotifier,
            IDeliveryHubRepository hubRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var courier = await ResolveCourierForUserAsync(user!, courierRepo, ct);
            if (courier is null)
                return BuildProfileNotLinkedError(user!);

            var activeRun = await runRepo.FindActiveRunByCourierIdAsync(courier.Id, ct);
            if (activeRun is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Dispatch.NotFound", "Nenhuma rota aguardando saída."));

            var startRes = await svc.StartRunAsync(user!, activeRun.Id, ct);
            if (startRes.IsFailure) return ApiSecurityGuard.ProblemFromError(startRes.Error);

            await realtimeNotifier.NotifyAsync(new OrderRealtimeEvent(activeRun.TenantId, activeRun.Id, activeRun.RunCode, "DispatchRunStarted", OrderStatus.Dispatched, clock.UtcNow), ct);

            var hubSettings = await hubRepo.FindSettingsAsync(ct);
            var tenant = user!.TenantId.HasValue ? await tenantRepo.FindByIdAsync(user.TenantId.Value, ct) : null;
            foreach (var stop in activeRun.Stops.Where(s => s.Status == DeliveryStopStatus.Pending))
            {
                var ordRes = await orderSvc.TransitionLogisticsOrderStatusAsync(user, stop.OrderId, OrderStatus.Dispatched, $"Saída iniciada por {courier.FullName}", false, ct);
                if (ordRes.IsSuccess && (hubSettings?.WhatsappNotifyOnDispatch ?? true) && tenant is not null)
                {
                    var ord = ordRes.Value;
                    var pinInfo = !string.IsNullOrWhiteSpace(ord.DeliveryPinCode) ? $" Código de confirmação (PIN): *{ord.DeliveryPinCode}*." : "";
                    await PitakoStoreSuiteEndpoints.TryNotifyCustomerOrderUpdateAsync(
                        tenant.Id,
                        ord,
                        $"Seu pedido #{ord.OrderNumber.TrimStart('#')} saiu para entrega com {courier.FullName.Split(' ')[0]}!{pinInfo}",
                        tenantRepo, channelRepo, convRepo, clock.UtcNow, ct, settingRepo, protector, configuration, inboxNotifier);
                }
            }

            return Results.Ok(new { started = true, runId = activeRun.Id, activeRun.RunCode });
        });

        courierMe.MapPost("/gps-ping", async (
            CourierGpsPingReq req,
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            CourierDispatchAndGpsService svc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var courier = await ResolveCourierForUserAsync(user!, courierRepo, ct);
            if (courier is null)
                return BuildProfileNotLinkedError(user!);

            var res = await svc.RecordGpsPingAsync(user!, courier.Id, req.Latitude, req.Longitude, req.ActiveDispatchRunId, req.SpeedKmh, ct);
            if (res.IsFailure) return ApiSecurityGuard.ProblemFromError(res.Error);

            return Results.Ok(new { recorded = true, res.Value.Latitude, res.Value.Longitude, res.Value.RecordedAtUtc });
        });

        courierMe.MapPost("/gps-pings/sync", async (
            CourierGpsBatchReq req,
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            CourierDispatchAndGpsService svc,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var courier = await ResolveCourierForUserAsync(user!, courierRepo, ct);
            if (courier is null)
                return BuildProfileNotLinkedError(user!);

            var synced = 0;
            foreach (var p in (req.Pings ?? []).OrderBy(x => x.RecordedAtUtc ?? DateTimeOffset.UtcNow).Take(50))
            {
                var res = await svc.RecordGpsPingAsync(user!, courier.Id, p.Latitude, p.Longitude, p.ActiveDispatchRunId, p.SpeedKmh, ct);
                if (res.IsSuccess) synced++;
            }

            return Results.Ok(new { synced });
        });

        courierMe.MapPost("/stops/{stopId:guid}/confirm", async (
            Guid stopId,
            CourierConfirmDeliveryReq req,
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            IDeliveryDispatchRunRepository runRepo,
            IDeliveryHubRepository hubRepo,
            CourierDispatchAndGpsService svc,
            OrderManagementService orderSvc,
            ISecurityAuditRepository auditRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var courier = await ResolveCourierForUserAsync(user!, courierRepo, ct);
            if (courier is null)
                return BuildProfileNotLinkedError(user!);

            var activeRun = await runRepo.FindActiveRunByCourierIdAsync(courier.Id, ct);
            if (activeRun is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Dispatch.NotFound", "Nenhuma rota ativa localizada."));

            var stop = activeRun.Stops.FirstOrDefault(s => s.Id == stopId);
            if (stop is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Dispatch.StopNotFound", "Parada não pertence à sua corrida atual."));

            var settings = await hubRepo.FindSettingsAsync(ct) ?? DeliveryHubSettings.CreateDefault(user!.TenantId!.Value);
            var pinVerified = false;
            if (settings.RequireDeliveryPin)
            {
                var pinRes = await orderSvc.VerifyDeliveryPinForOrderAsync(stop.OrderId, req.PinCode, ct);
                if (pinRes.IsFailure)
                    return ApiSecurityGuard.ProblemFromError(pinRes.Error);
                pinVerified = true;
            }

            if (settings.RequireDeliveryPhoto && string.IsNullOrWhiteSpace(req.PhotoUrl))
                return ApiSecurityGuard.ProblemFromError(Error.Validation("DeliveryPhoto.Required", "Esta loja exige foto comprovante para confirmar a entrega."));

            var resolveRes = await svc.ResolveStopAsync(user!, activeRun.Id, stop.Id, true, string.IsNullOrWhiteSpace(req.Notes) ? "Entregue via painel do motoboy" : req.Notes, ct);
            if (resolveRes.IsFailure) return ApiSecurityGuard.ProblemFromError(resolveRes.Error);

            var ordRes = await orderSvc.TransitionLogisticsOrderStatusAsync(user!, stop.OrderId, OrderStatus.Completed, "Entrega confirmada pelo motoboy", true, ct);
            if (ordRes.IsFailure) return ApiSecurityGuard.ProblemFromError(ordRes.Error);

            var confRes = DeliveryConfirmation.Create(
                user!.TenantId!.Value,
                stop.OrderId,
                activeRun.Id,
                courier.Id,
                stop.OrderNumberSnapshot,
                pinVerified ? (req.PinCode ?? "PIN-OK") : "SEM-PIN",
                pinVerified,
                req.PhotoUrl,
                req.Latitude ?? courier.LastKnownLatitude,
                req.Longitude ?? courier.LastKnownLongitude,
                req.Notes ?? "Confirmado pelo motoboy",
                clock.UtcNow);
            if (confRes.IsSuccess)
            {
                await hubRepo.AddConfirmationAsync(confRes.Value, ct);
                await hubRepo.SaveChangesAsync(ct);
            }

            await auditRepo.AddAsync(new SecurityAuditLog(
                Guid.NewGuid(), SecurityEventType.LogisticsOperation, UserScope.Establishment, user!.TenantId, user!.Id, null, user!.Email, http.Connection.RemoteIpAddress?.ToString(), true, $"Delivery.CourierConfirmed: Entrega {stop.OrderNumberSnapshot} confirmada por {courier.FullName} (PIN={pinVerified})", clock.UtcNow), ct);

            return Results.Ok(new { confirmed = true, stopId = stop.Id, orderNumber = stop.OrderNumberSnapshot, pinVerified, runStatus = resolveRes.Value.Status.ToString() });
        }).RequireRateLimiting("delivery-pin-verify");

        courierMe.MapPost("/stops/{stopId:guid}/occurrence", async (
            Guid stopId,
            CourierOccurrenceReq req,
            ApiSecurityGuard guard,
            IDeliveryCourierRepository courierRepo,
            IDeliveryDispatchRunRepository runRepo,
            IDeliveryHubRepository hubRepo,
            CourierDispatchAndGpsService svc,
            ISecurityAuditRepository auditRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Delivery, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var courier = await ResolveCourierForUserAsync(user!, courierRepo, ct);
            if (courier is null)
                return BuildProfileNotLinkedError(user!);

            var activeRun = await runRepo.FindActiveRunByCourierIdAsync(courier.Id, ct);
            if (activeRun is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Dispatch.NotFound", "Nenhuma rota ativa localizada."));

            var stop = activeRun.Stops.FirstOrDefault(s => s.Id == stopId);
            if (stop is null)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("Dispatch.StopNotFound", "Parada não pertence à sua corrida atual."));

            var occRes = DeliveryOccurrence.Create(
                user!.TenantId!.Value,
                stop.OrderId,
                activeRun.Id,
                stop.Id,
                courier.Id,
                stop.OrderNumberSnapshot,
                courier.FullName,
                req.ReasonCode,
                req.CustomLabel,
                req.Details,
                req.PhotoUrl,
                req.Latitude ?? courier.LastKnownLatitude,
                req.Longitude ?? courier.LastKnownLongitude,
                clock.UtcNow);
            if (occRes.IsFailure) return ApiSecurityGuard.ProblemFromError(occRes.Error);

            var failReason = string.IsNullOrWhiteSpace(req.Details) ? occRes.Value.ReasonLabel : $"{occRes.Value.ReasonLabel}: {req.Details.Trim()}";
            var resolveRes = await svc.ResolveStopAsync(user, activeRun.Id, stop.Id, false, failReason, ct);
            if (resolveRes.IsFailure) return ApiSecurityGuard.ProblemFromError(resolveRes.Error);

            await hubRepo.AddOccurrenceAsync(occRes.Value, ct);
            await hubRepo.SaveChangesAsync(ct);

            await auditRepo.AddAsync(new SecurityAuditLog(
                Guid.NewGuid(), SecurityEventType.LogisticsOperation, UserScope.Establishment, user.TenantId, user.Id, null, user.Email, http.Connection.RemoteIpAddress?.ToString(), true, $"Delivery.OccurrenceRecorded: Ocorrência {stop.OrderNumberSnapshot} - {failReason}", clock.UtcNow), ct);

            return Results.Ok(new { recorded = true, occurrenceId = occRes.Value.Id, reasonLabel = occRes.Value.ReasonLabel, runStatus = resolveRes.Value.Status.ToString() });
        });

        // ─── Master Panel: Google Maps & Geocoding API Key Global (Fase 5) ───────────
        master.MapGet("/maps-settings", async (
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IConfiguration configuration,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (_, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.View, ct);
            if (err is not null) return err;

            var masked = (await settingRepo.FindByKeyAsync(DeliveryGeocodingHelper.GlobalGoogleMapsMaskedSetting, ct))?.Value;
            var provider = (await settingRepo.FindByKeyAsync(DeliveryGeocodingHelper.GlobalGoogleMapsProviderSetting, ct))?.Value ?? "GoogleWithOsmFallback";
            var envKey = configuration["PITAKO_GOOGLE_MAPS_API_KEY"] ?? Environment.GetEnvironmentVariable("PITAKO_GOOGLE_MAPS_API_KEY");
            var hasDb = !string.IsNullOrWhiteSpace(masked);
            var hasEnv = !string.IsNullOrWhiteSpace(envKey);

            return Results.Ok(new
            {
                isConfigured = hasDb || hasEnv,
                providerMode = provider,
                maskedApiKey = hasDb ? masked : (hasEnv ? "Variável de Ambiente" : null),
                fromEnv = !hasDb && hasEnv
            });
        });

        master.MapPut("/maps-settings", async (
            SaveMasterMapsSettingsReq req,
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IWhatsAppSecretProtector protector,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Saas, SystemModules.MasterPanel, PermissionAction.Administer, ct);
            if (err is not null) return err;

            var actorGuard = MasterActorGuard.EnsureMasterPermission(user!, PermissionAction.Administer);
            if (actorGuard.IsFailure) return ApiSecurityGuard.ProblemFromError(actorGuard.Error);

            var now = clock.UtcNow;
            var provider = string.IsNullOrWhiteSpace(req.ProviderMode) ? "GoogleWithOsmFallback" : req.ProviderMode.Trim();
            await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, DeliveryGeocodingHelper.GlobalGoogleMapsProviderSetting, provider, "Provedor de Geocodificação/Mapas", now, ct);

            var cleanKey = (req.GoogleMapsApiKey ?? string.Empty).Trim();
            string? masked = (await settingRepo.FindByKeyAsync(DeliveryGeocodingHelper.GlobalGoogleMapsMaskedSetting, ct))?.Value;
            if (!string.IsNullOrWhiteSpace(cleanKey) && !cleanKey.Contains('*', StringComparison.Ordinal))
            {
                masked = cleanKey.Length <= 8 ? "****" : $"{cleanKey[..4]}****{cleanKey[^4..]}";
                await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, DeliveryGeocodingHelper.GlobalGoogleMapsKeySetting, protector.Protect(cleanKey), "Google Maps API Key Cifrada", now, ct);
                await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, DeliveryGeocodingHelper.GlobalGoogleMapsMaskedSetting, masked, "Google Maps API Key Mascarada", now, ct);
            }
            else if (req.GoogleMapsApiKey == string.Empty)
            {
                masked = null;
                await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, DeliveryGeocodingHelper.GlobalGoogleMapsKeySetting, string.Empty, "Google Maps API Key Cifrada", now, ct);
                await MasterAiSettingHelper.UpsertGlobalAsync(settingRepo, DeliveryGeocodingHelper.GlobalGoogleMapsMaskedSetting, string.Empty, "Google Maps API Key Mascarada", now, ct);
            }

            await settingRepo.SaveChangesAsync(ct);
            return Results.Ok(new { saved = true, isConfigured = !string.IsNullOrWhiteSpace(masked), providerMode = provider, maskedApiKey = masked });
        });
    }
}
