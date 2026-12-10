using System.Net.Http.Json;
using System.Text.Json;

namespace Pitako.LocalAgent;

public sealed class AgentRuntimeState
{
    private readonly object _gate = new();
    public string? StoreTradeName { get; private set; }
    public DateTimeOffset? LastCloudSyncUtc { get; private set; }
    public string? LastCloudError { get; private set; }
    public CloudScaleDto? CloudDefaultScale { get; private set; }
    public HashSet<string> AllowedHardwareEndpoints { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int JobsPrintedTotal { get; private set; }
    public int JobsFailedTotal { get; private set; }

    public void UpdateFromPoll(string? tradeName, CloudScaleDto? scale, IEnumerable<string>? hardwareEndpoints, DateTimeOffset utcNow)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(tradeName))
                StoreTradeName = tradeName;
            CloudDefaultScale = scale;
            if (hardwareEndpoints is not null)
            {
                AllowedHardwareEndpoints.Clear();
                foreach (var ep in hardwareEndpoints)
                {
                    if (!string.IsNullOrWhiteSpace(ep))
                        AllowedHardwareEndpoints.Add(ep.Trim());
                }
            }
            if (scale is not null && !string.IsNullOrWhiteSpace(scale.EndpointOrPort))
                AllowedHardwareEndpoints.Add(scale.EndpointOrPort.Trim());
            LastCloudSyncUtc = utcNow;
            LastCloudError = null;
        }
    }

    public bool IsHardwareEndpointAllowed(string? candidate, LocalAgentConfig cfg, IEnumerable<string> localPrinters, IEnumerable<string> localSerialPorts)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return true;

        var trimmed = candidate.Trim();
        if (trimmed.Equals("USB001", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(cfg.DefaultPrinterEndpointOrPort) &&
            trimmed.Equals(cfg.DefaultPrinterEndpointOrPort.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(cfg.DefaultScaleEndpointOrPort) &&
            trimmed.Equals(cfg.DefaultScaleEndpointOrPort.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        if (localPrinters.Any(p => p.Equals(trimmed, StringComparison.OrdinalIgnoreCase)) ||
            localSerialPorts.Any(s => s.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
            return true;

        lock (_gate)
        {
            return AllowedHardwareEndpoints.Contains(trimmed);
        }
    }

    public void RecordPollError(string err)
    {
        lock (_gate)
        {
            LastCloudError = err;
        }
    }

    public void RecordJobOutcome(bool ok)
    {
        lock (_gate)
        {
            if (ok) JobsPrintedTotal++;
            else JobsFailedTotal++;
        }
    }

    public object Snapshot(LocalAgentConfig cfg)
    {
        lock (_gate)
        {
            return new
            {
                online = true,
                machineName = Environment.MachineName,
                storeTradeName = StoreTradeName,
                storeSlug = cfg.StoreSlug,
                cloudConnected = !string.IsNullOrWhiteSpace(cfg.AgentToken) && LastCloudSyncUtc.HasValue && LastCloudError is null,
                lastCloudSyncUtc = LastCloudSyncUtc,
                lastCloudError = LastCloudError,
                installedPrinters = EscPosPrinterDispatcher.ListInstalledPrinters(),
                serialPorts = LocalScaleReader.ListSerialPorts(),
                defaultScale = CloudDefaultScale is not null
                    ? new
                    {
                        CloudDefaultScale.ConnectionType,
                        CloudDefaultScale.EndpointOrPort,
                        CloudDefaultScale.BaudRate
                    }
                    : (!string.IsNullOrWhiteSpace(cfg.DefaultScaleEndpointOrPort)
                        ? new
                        {
                            ConnectionType = cfg.DefaultScaleConnectionType ?? "SerialPort",
                            EndpointOrPort = cfg.DefaultScaleEndpointOrPort,
                            BaudRate = cfg.DefaultScaleBaudRate
                        }
                        : null),
                jobsPrintedTotal = JobsPrintedTotal,
                jobsFailedTotal = JobsFailedTotal
            };
        }
    }
}

public sealed record CloudScaleDto(
    string Name,
    string ConnectionType,
    string EndpointOrPort,
    int BaudRate);

public sealed record PendingAgentPrintJobDto(
    Guid JobId,
    string OrderOrTabReference,
    string PrinterDisplayName,
    string ConnectionKind,
    string EndpointOrPort,
    string EscPosPayloadBase64,
    string? RenderedPlainText,
    int CopiesCount);

public sealed record CloudPollResponse(
    string StoreTradeName,
    List<PendingAgentPrintJobDto> PendingJobs,
    CloudScaleDto? DefaultScale,
    List<string>? AllowedHardwareEndpoints = null);

public sealed class CloudSyncWorker(
    LocalAgentConfig config,
    AgentRuntimeState runtimeState,
    IHttpClientFactory httpFactory) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(config.AgentToken) || string.IsNullOrWhiteSpace(config.ApiUrl))
        {
            Console.WriteLine("[INFO] Sem AgentToken configurado: operando somente em modo Bridge Local (http://127.0.0.1:" + config.LocalBridgePort + ").");
            return;
        }

        Console.WriteLine($"[SYNC] Conectando ao servidor Pitako: {config.ApiUrl} (poll a cada {config.PollIntervalMs}ms)...");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                runtimeState.RecordPollError(ex.Message);
                Console.WriteLine($"[WARN] Falha ao consultar fila na nuvem: {ex.Message}");
            }

            await Task.Delay(config.PollIntervalMs, stoppingToken);
        }
    }

    private async Task PollOnceAsync(CancellationToken ct)
    {
        var client = httpFactory.CreateClient("pitako-cloud");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{config.ApiUrl}/api/v1/printing/agent/poll");
        req.Headers.TryAddWithoutValidation("X-Pitako-Agent-Token", config.AgentToken);
        req.Content = JsonContent.Create(new
        {
            agentVersion = "1.0.0",
            machineName = Environment.MachineName,
            localBridgePort = config.LocalBridgePort,
            installedPrinters = EscPosPrinterDispatcher.ListInstalledPrinters(),
            serialPorts = LocalScaleReader.ListSerialPorts()
        });

        using var resp = await client.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var errMsg = $"HTTP {(int)resp.StatusCode}";
            runtimeState.RecordPollError(errMsg);
            return;
        }

        var poll = await resp.Content.ReadFromJsonAsync<CloudPollResponse>(JsonOpts, ct);
        if (poll is null) return;

        var endpoints = (poll.AllowedHardwareEndpoints ?? [])
            .Concat((poll.PendingJobs ?? []).Select(j => j.EndpointOrPort));
        runtimeState.UpdateFromPoll(poll.StoreTradeName, poll.DefaultScale, endpoints, DateTimeOffset.UtcNow);

        foreach (var job in poll.PendingJobs ?? [])
        {
            byte[]? raw = null;
            if (!string.IsNullOrWhiteSpace(job.EscPosPayloadBase64))
            {
                try { raw = Convert.FromBase64String(job.EscPosPayloadBase64); }
                catch { raw = null; }
            }

            var dispatch = await EscPosPrinterDispatcher.DispatchAsync(
                job.ConnectionKind,
                job.EndpointOrPort,
                raw,
                job.RenderedPlainText,
                job.CopiesCount,
                openDrawer: false,
                ct: ct);

            runtimeState.RecordJobOutcome(dispatch.Ok);
            Console.WriteLine(dispatch.Ok
                ? $"[PRINT OK] {job.OrderOrTabReference} -> {job.PrinterDisplayName}: {dispatch.Message}"
                : $"[PRINT ERR] {job.OrderOrTabReference} -> {job.PrinterDisplayName}: {dispatch.Message}");

            using var ackReq = new HttpRequestMessage(HttpMethod.Post, $"{config.ApiUrl}/api/v1/printing/agent/jobs/{job.JobId}/ack");
            ackReq.Headers.TryAddWithoutValidation("X-Pitako-Agent-Token", config.AgentToken);
            ackReq.Content = JsonContent.Create(new
            {
                printed = dispatch.Ok,
                errorMessage = dispatch.Ok ? null : dispatch.Message
            });
            using var ackResp = await client.SendAsync(ackReq, ct);
            _ = ackResp.StatusCode;
        }
    }
}
