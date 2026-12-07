using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pitako.Api.Security;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Printing.Application.Abstractions;
using Pitako.Modules.Printing.Domain;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Domain;
using Pitako.Modules.Weighing.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;

namespace Pitako.Api.Endpoints;

internal static class PitakoLocalAgentEndpoints
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public sealed class LocalAgentMetadataState
    {
        public bool HasToken { get; set; }
        public string? TokenHash { get; set; }
        public string? TokenMasked { get; set; }
        public string? EncryptedBridgeSecret { get; set; }
        public DateTimeOffset? LastSeenUtc { get; set; }
        public string? MachineName { get; set; }
        public string? AgentVersion { get; set; }
        public int LocalBridgePort { get; set; } = 18450;
        public List<string> InstalledPrinters { get; set; } = [];
        public List<string> SerialPorts { get; set; } = [];
    }

    public static void MapLocalAgentEndpoints(RouteGroupBuilder printing)
    {
        var agent = printing.MapGroup("/agent");

        agent.MapGet("/status", async (
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IPrintJobRepository jobRepo,
            ITenantRepository tenantRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Printing, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var meta = await LoadMetaAsync(settingRepo, tenantId, ct);
            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            var recent = await jobRepo.ListRecentAsync(20, ct);
            var pendingCount = recent.Count(j => j.Status == PrintJobStatus.Pending);
            var printedCount = recent.Count(j => j.Status is PrintJobStatus.Printed or PrintJobStatus.PrintedWithFallback);
            var isOnline = meta.HasToken &&
                meta.LastSeenUtc.HasValue &&
                (clock.UtcNow - meta.LastSeenUtc.Value).TotalSeconds <= 20;

            string? localBridgeSecret = null;
            if (!string.IsNullOrWhiteSpace(meta.EncryptedBridgeSecret))
            {
                try { localBridgeSecret = protector.Unprotect(meta.EncryptedBridgeSecret); }
                catch { localBridgeSecret = null; }
            }

            return Results.Ok(new
            {
                hasToken = meta.HasToken,
                tokenMasked = meta.TokenMasked,
                localBridgeSecret,
                isOnline,
                lastSeenUtc = meta.LastSeenUtc,
                machineName = meta.MachineName,
                agentVersion = meta.AgentVersion,
                localBridgePort = meta.LocalBridgePort,
                installedPrinters = meta.InstalledPrinters,
                serialPorts = meta.SerialPorts,
                pendingJobsCount = pendingCount,
                printedRecentCount = printedCount,
                suggestedApiUrl = ResolvePublicApiUrl(configuration, http),
                storeSlug = tenant?.Slug ?? string.Empty
            });
        });

        agent.MapPost("/token", async (
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            ITenantRepository tenantRepo,
            IWhatsAppSecretProtector protector,
            IConfiguration configuration,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Printing, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var prevMeta = await LoadMetaAsync(settingRepo, tenantId, ct);
            if (!string.IsNullOrWhiteSpace(prevMeta.TokenHash))
            {
                await UpsertSettingAsync(settingRepo, $"local_agent_idx:{prevMeta.TokenHash}", string.Empty, "Token antigo revogado", clock.UtcNow, ct);
            }

            var rawToken = $"pitako_ag_{Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant()}";
            var tokenHash = ComputeSha256Hex(rawToken);
            var masked = $"{rawToken[..14]}****{rawToken[^4..]}";
            var localBridgeSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

            var nextMeta = new LocalAgentMetadataState
            {
                HasToken = true,
                TokenHash = tokenHash,
                TokenMasked = masked,
                EncryptedBridgeSecret = protector.Protect(localBridgeSecret),
                LastSeenUtc = prevMeta.LastSeenUtc,
                MachineName = prevMeta.MachineName,
                AgentVersion = prevMeta.AgentVersion,
                LocalBridgePort = prevMeta.LocalBridgePort > 0 ? prevMeta.LocalBridgePort : 18450,
                InstalledPrinters = prevMeta.InstalledPrinters,
                SerialPorts = prevMeta.SerialPorts
            };

            await UpsertSettingAsync(settingRepo, $"local_agent_idx:{tokenHash}", tenantId.ToString("N"), $"Indice Agente Local {tenantId:N}", clock.UtcNow, ct);
            await SaveMetaAsync(settingRepo, tenantId, nextMeta, clock.UtcNow, ct);
            await settingRepo.SaveChangesAsync(ct);

            var tenant = await tenantRepo.FindByIdAsync(tenantId, ct);
            var apiUrl = ResolvePublicApiUrl(configuration, http);
            var configJson = JsonSerializer.Serialize(new
            {
                apiUrl,
                storeSlug = tenant?.Slug ?? string.Empty,
                agentToken = rawToken,
                localBridgeSecret,
                localBridgePort = 18450,
                pollIntervalMs = 2000
            }, new JsonSerializerOptions { WriteIndented = true });

            return Results.Ok(new
            {
                agentToken = rawToken,
                tokenMasked = masked,
                localBridgeSecret,
                configJson,
                apiUrl,
                storeSlug = tenant?.Slug ?? string.Empty
            });
        });

        agent.MapDelete("/token", async (
            ApiSecurityGuard guard,
            IGlobalSettingRepository settingRepo,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (user, err) = await guard.RequireAuthenticatedUserAsync(http, UserScope.Establishment, SystemModules.Printing, PermissionAction.Edit, ct);
            if (err is not null) return err;

            var tenantId = user!.TenantId!.Value;
            var prevMeta = await LoadMetaAsync(settingRepo, tenantId, ct);
            if (!string.IsNullOrWhiteSpace(prevMeta.TokenHash))
            {
                await UpsertSettingAsync(settingRepo, $"local_agent_idx:{prevMeta.TokenHash}", string.Empty, "Token revogado", clock.UtcNow, ct);
            }

            await SaveMetaAsync(settingRepo, tenantId, new LocalAgentMetadataState(), clock.UtcNow, ct);
            await settingRepo.SaveChangesAsync(ct);
            return Results.Ok(new { revoked = true });
        });

        agent.MapPost("/poll", async (
            AgentPollReq? req,
            IGlobalSettingRepository settingRepo,
            ITenantRepository tenantRepo,
            IPrinterProfileRepository printerRepo,
            IPrintJobRepository jobRepo,
            IScaleDeviceRepository scaleRepo,
            ITenantContextSetter tenantSetter,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var tenantId = await ResolveAgentTenantAsync(http, settingRepo, ct);
            if (!tenantId.HasValue)
                return Results.Unauthorized();

            var tenant = await tenantRepo.FindByIdAsync(tenantId.Value, ct);
            if (tenant is null || tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou cancelado."));

            tenantSetter.SetTenant(tenantId.Value, TenantResolutionSource.PublicStoreSlug);

            var meta = await LoadMetaAsync(settingRepo, tenantId.Value, ct);
            meta.LastSeenUtc = clock.UtcNow;
            if (!string.IsNullOrWhiteSpace(req?.MachineName))
                meta.MachineName = req.MachineName.Trim();
            if (!string.IsNullOrWhiteSpace(req?.AgentVersion))
                meta.AgentVersion = req.AgentVersion.Trim();
            if (req?.LocalBridgePort is >= 1024 and <= 65535)
                meta.LocalBridgePort = req.LocalBridgePort.Value;
            if (req?.InstalledPrinters is not null)
                meta.InstalledPrinters = req.InstalledPrinters.Where(x => !string.IsNullOrWhiteSpace(x)).Take(40).ToList();
            if (req?.SerialPorts is not null)
                meta.SerialPorts = req.SerialPorts.Where(x => !string.IsNullOrWhiteSpace(x)).Take(20).ToList();

            await SaveMetaAsync(settingRepo, tenantId.Value, meta, clock.UtcNow, ct);
            await settingRepo.SaveChangesAsync(ct);

            var printers = (await printerRepo.ListAllAsync(ct)).ToDictionary(p => p.Id);
            var pendingJobs = await jobRepo.ListPendingAsync(20, ct);
            var scales = await scaleRepo.ListActiveAsync(ct);
            var defaultScale = scales.FirstOrDefault(s => s.IsDefault) ?? scales.FirstOrDefault();

            return Results.Ok(new
            {
                storeTradeName = tenant.TradeName ?? "PITAKO",
                pendingJobs = pendingJobs.Select(j =>
                {
                    printers.TryGetValue(j.TargetPrinterId, out var target);
                    return new
                    {
                        jobId = j.Id,
                        j.OrderOrTabReference,
                        printerDisplayName = target?.DisplayName ?? j.SectorType.ToString(),
                        connectionKind = target?.ConnectionKind.ToString() ?? "UsbSpooler",
                        endpointOrPort = target?.EndpointOrPort ?? "USB001",
                        j.EscPosPayloadBase64,
                        j.RenderedPlainText,
                        j.CopiesCount
                    };
                }),
                defaultScale = defaultScale is null
                    ? null
                    : new
                    {
                        name = defaultScale.Name,
                        connectionType = defaultScale.ConnectionType.ToString(),
                        endpointOrPort = defaultScale.EndpointOrPort,
                        baudRate = defaultScale.BaudRate
                    },
                allowedHardwareEndpoints = printers.Values.Select(p => p.EndpointOrPort)
                    .Concat(scales.Select(s => s.EndpointOrPort))
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList()
            });
        }).RequireRateLimiting("agent-poll");

        agent.MapPost("/jobs/{jobId:guid}/ack", async (
            Guid jobId,
            AgentJobAckReq req,
            IGlobalSettingRepository settingRepo,
            ITenantRepository tenantRepo,
            IPrintJobRepository jobRepo,
            ITenantContextSetter tenantSetter,
            IClock clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            var tenantId = await ResolveAgentTenantAsync(http, settingRepo, ct);
            if (!tenantId.HasValue)
                return Results.Unauthorized();

            var tenant = await tenantRepo.FindByIdAsync(tenantId.Value, ct);
            if (tenant is null || tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
                return ApiSecurityGuard.ProblemFromError(Error.Forbidden("Store.Inactive", "Estabelecimento suspenso ou cancelado."));

            tenantSetter.SetTenant(tenantId.Value, TenantResolutionSource.PublicStoreSlug);

            var job = await jobRepo.FindByIdAsync(jobId, ct);
            if (job is null || job.TenantId != tenantId.Value)
                return ApiSecurityGuard.ProblemFromError(Error.NotFound("PrintJob.NotFound", "Trabalho de impressão não encontrado."));

            if (req.Printed)
            {
                job.MarkPrinted(job.TargetPrinterId, usedFallback: false, fallbackReason: null, clock.UtcNow);
            }
            else
            {
                job.MarkFailed(req.ErrorMessage ?? "Impressora física indisponível no Agente Local.");
            }

            await jobRepo.SaveChangesAsync(ct);
            return Results.Ok(new { updated = true, status = job.Status.ToString() });
        }).RequireRateLimiting("agent-poll");
    }

    public static async Task<bool> HasActiveAgentTokenAsync(
        IGlobalSettingRepository settingRepo,
        Guid tenantId,
        CancellationToken ct)
    {
        var meta = await LoadMetaAsync(settingRepo, tenantId, ct);
        return meta.HasToken && !string.IsNullOrWhiteSpace(meta.TokenHash);
    }

    public static async Task<bool> TryEnqueuePendingJobForAgentAsync(
        IGlobalSettingRepository settingRepo,
        IPrintJobRepository jobRepo,
        Guid tenantId,
        PrintableStoreIdentity storeIdentity,
        PrinterProfile targetPrinter,
        ProductionSectorType sectorType,
        PrintDocumentKind documentKind,
        string orderOrTabReference,
        string renderedPlainText,
        string escPosPayloadBase64,
        int copiesCount,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        if (!await HasActiveAgentTokenAsync(settingRepo, tenantId, ct))
            return false;

        var res = PrintJob.CreatePendingRaw(
            tenantId,
            storeIdentity,
            targetPrinter,
            sectorType,
            documentKind,
            orderOrTabReference,
            renderedPlainText,
            escPosPayloadBase64,
            copiesCount,
            utcNow);

        if (res.IsFailure)
            return false;

        await jobRepo.AddAsync(res.Value, ct);
        await jobRepo.SaveChangesAsync(ct);
        return true;
    }

    private static async Task<Guid?> ResolveAgentTenantAsync(
        HttpContext http,
        IGlobalSettingRepository settingRepo,
        CancellationToken ct)
    {
        var rawToken = http.Request.Headers["X-Pitako-Agent-Token"].FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(rawToken))
            return null;

        var hash = ComputeSha256Hex(rawToken);
        var idx = await settingRepo.FindByKeyAsync($"local_agent_idx:{hash}", ct);
        if (idx is null || string.IsNullOrWhiteSpace(idx.Value))
            return null;

        return Guid.TryParseExact(idx.Value.Trim(), "N", out var tenantId) ? tenantId : null;
    }

    private static async Task<LocalAgentMetadataState> LoadMetaAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        CancellationToken ct)
    {
        var item = await repo.FindByKeyAsync($"local_agent_meta:{tenantId:N}", ct);
        if (item is null || string.IsNullOrWhiteSpace(item.Value))
            return new LocalAgentMetadataState();

        try
        {
            return JsonSerializer.Deserialize<LocalAgentMetadataState>(item.Value, JsonOpts) ?? new LocalAgentMetadataState();
        }
        catch
        {
            return new LocalAgentMetadataState();
        }
    }

    private static Task SaveMetaAsync(
        IGlobalSettingRepository repo,
        Guid tenantId,
        LocalAgentMetadataState state,
        DateTimeOffset utcNow,
        CancellationToken ct) =>
        UpsertSettingAsync(
            repo,
            $"local_agent_meta:{tenantId:N}",
            JsonSerializer.Serialize(state, JsonOpts),
            $"Config Agente Local loja {tenantId:N}",
            utcNow,
            ct);

    private static async Task UpsertSettingAsync(
        IGlobalSettingRepository repo,
        string key,
        string value,
        string description,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var existing = await repo.FindByKeyAsync(key, ct);
        if (existing is null)
        {
            var isSensitive = key.Contains("_token_", StringComparison.Ordinal);
            await repo.AddAsync(new GlobalPlatformSetting(Guid.NewGuid(), key, value, description, isSensitive), ct);
        }
        else
        {
            existing.UpdateValue(value);
        }
    }

    private static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string ResolvePublicApiUrl(IConfiguration configuration, HttpContext http)
    {
        var configured = configuration["PublicApiBaseUrl"] ?? configuration["API_PUBLIC_URL"];
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.Trim().TrimEnd('/');

        return $"{http.Request.Scheme}://{http.Request.Host}";
    }

    public sealed record AgentPollReq(
        string? AgentVersion,
        string? MachineName,
        int? LocalBridgePort,
        List<string>? InstalledPrinters,
        List<string>? SerialPorts);

    public sealed record AgentJobAckReq(bool Printed, string? ErrorMessage = null);
}
