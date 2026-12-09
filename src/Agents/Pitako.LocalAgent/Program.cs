using System.Security.Cryptography;
using System.Text;
using Pitako.LocalAgent;

var cfg = LocalAgentConfigStore.LoadOrPromptInteractive();
var runtimeState = new AgentRuntimeState();

var allowedOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "https://projeto-pitako.vercel.app",
    "http://localhost:3000",
    "http://127.0.0.1:3000"
};
foreach (var rawOrigin in cfg.AllowedCorsOrigins ?? [])
{
    if (Uri.TryCreate(rawOrigin?.Trim(), UriKind.Absolute, out var u))
        allowedOrigins.Add($"{u.Scheme}://{u.Authority}".TrimEnd('/'));
}
if (Uri.TryCreate(cfg.ApiUrl, UriKind.Absolute, out var apiUri))
    allowedOrigins.Add($"{apiUri.Scheme}://{apiUri.Authority}".TrimEnd('/'));

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls($"http://127.0.0.1:{cfg.LocalBridgePort}");
builder.Services.AddSingleton(cfg);
builder.Services.AddSingleton(runtimeState);
builder.Services.AddHttpClient("pitako-cloud", client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHostedService<CloudSyncWorker>();
builder.Services.AddCors(opts =>
{
    opts.AddDefaultPolicy(p => p
        .SetIsOriginAllowed(origin =>
        {
            if (string.IsNullOrWhiteSpace(origin) || !Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var uri))
                return false;
            var norm = $"{uri.Scheme}://{uri.Authority}".TrimEnd('/');
            return allowedOrigins.Contains(norm);
        })
        .AllowAnyHeader()
        .AllowAnyMethod());
});

var app = builder.Build();
app.UseCors();

static bool HasValidLocalSecret(HttpContext http, string expectedSecret)
{
    if (string.IsNullOrWhiteSpace(expectedSecret))
        return false;
    var provided = http.Request.Headers["X-Pitako-Local-Secret"].FirstOrDefault()?.Trim() ?? string.Empty;
    var a = Encoding.UTF8.GetBytes(provided);
    var b = Encoding.UTF8.GetBytes(expectedSecret.Trim());
    return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
}

app.MapGet("/health", (HttpContext http) =>
    HasValidLocalSecret(http, cfg.LocalBridgeSecret)
        ? Results.Ok(runtimeState.Snapshot(cfg))
        : Results.Unauthorized());

app.MapGet("/printers", (HttpContext http) =>
{
    if (!HasValidLocalSecret(http, cfg.LocalBridgeSecret))
        return Results.Unauthorized();

    return Results.Ok(new
    {
        installedPrinters = EscPosPrinterDispatcher.ListInstalledPrinters(),
        serialPorts = LocalScaleReader.ListSerialPorts()
    });
});

app.MapPost("/print", async (LocalDirectPrintReq req, HttpContext http, CancellationToken ct) =>
{
    if (!HasValidLocalSecret(http, cfg.LocalBridgeSecret))
        return Results.Unauthorized();

    var localPrinters = EscPosPrinterDispatcher.ListInstalledPrinters();
    var localSerial = LocalScaleReader.ListSerialPorts();
    var connKind = req.ConnectionKind ?? cfg.DefaultPrinterConnectionKind ?? "UsbSpooler";
    var endpoint = req.EndpointOrPort ?? cfg.DefaultPrinterEndpointOrPort
        ?? localPrinters.FirstOrDefault()
        ?? "USB001";

    if (!runtimeState.IsHardwareEndpointAllowed(endpoint, cfg, localPrinters, localSerial))
    {
        return Results.Json(
            new { printed = false, message = "Destino de impressão não autorizado pela configuração local do agente." },
            statusCode: StatusCodes.Status403Forbidden);
    }

    byte[]? raw = null;
    if (!string.IsNullOrWhiteSpace(req.EscPosBase64))
    {
        try { raw = Convert.FromBase64String(req.EscPosBase64); }
        catch { raw = null; }
    }

    var res = await EscPosPrinterDispatcher.DispatchAsync(
        connKind,
        endpoint,
        raw,
        req.PlainText,
        req.Copies ?? 1,
        req.OpenDrawer == true,
        ct);

    runtimeState.RecordJobOutcome(res.Ok);
    return res.Ok
        ? Results.Ok(new { printed = true, message = res.Message })
        : Results.UnprocessableEntity(new { printed = false, message = res.Message });
});

app.MapPost("/drawer/open", async (LocalDrawerOpenReq? req, HttpContext http, CancellationToken ct) =>
{
    if (!HasValidLocalSecret(http, cfg.LocalBridgeSecret))
        return Results.Unauthorized();

    var localPrinters = EscPosPrinterDispatcher.ListInstalledPrinters();
    var localSerial = LocalScaleReader.ListSerialPorts();
    var connKind = req?.ConnectionKind ?? cfg.DefaultPrinterConnectionKind ?? "UsbSpooler";
    var endpoint = req?.EndpointOrPort ?? cfg.DefaultPrinterEndpointOrPort
        ?? localPrinters.FirstOrDefault()
        ?? "USB001";

    if (!runtimeState.IsHardwareEndpointAllowed(endpoint, cfg, localPrinters, localSerial))
    {
        return Results.Json(
            new { opened = false, message = "Destino da gaveta não autorizado pela configuração local do agente." },
            statusCode: StatusCodes.Status403Forbidden);
    }

    var res = await EscPosPrinterDispatcher.OpenCashDrawerAsync(connKind, endpoint, ct);
    return res.Ok
        ? Results.Ok(new { opened = true, message = "Pulso ESC/POS enviado para abertura da gaveta." })
        : Results.UnprocessableEntity(new { opened = false, message = res.Message });
});

app.MapGet("/scale/weight", async (string? connectionType, string? endpointOrPort, int? baudRate, HttpContext http, CancellationToken ct) =>
{
    if (!HasValidLocalSecret(http, cfg.LocalBridgeSecret))
        return Results.Unauthorized();

    var localPrinters = EscPosPrinterDispatcher.ListInstalledPrinters();
    var localSerial = LocalScaleReader.ListSerialPorts();
    var snap = runtimeState.CloudDefaultScale;
    var conn = connectionType ?? snap?.ConnectionType ?? cfg.DefaultScaleConnectionType ?? "SerialPort";
    var target = endpointOrPort ?? snap?.EndpointOrPort ?? cfg.DefaultScaleEndpointOrPort ?? "";
    var baud = baudRate ?? snap?.BaudRate ?? cfg.DefaultScaleBaudRate;

    if (!runtimeState.IsHardwareEndpointAllowed(target, cfg, localPrinters, localSerial))
    {
        return Results.Json(
            new { connected = false, message = "Porta/endpoint de balança não autorizado pela configuração local." },
            statusCode: StatusCodes.Status403Forbidden);
    }

    var reading = await LocalScaleReader.ReadWeightAsync(conn, target, baud, ct);
    return Results.Ok(reading);
});

Console.WriteLine("============================================================");
Console.WriteLine($"  PITAKO LOCAL AGENT (Protegido) em http://127.0.0.1:{cfg.LocalBridgePort}");
Console.WriteLine($"  Chave LocalBridgeSecret: {cfg.LocalBridgeSecret[..6]}****{cfg.LocalBridgeSecret[^4..]}");
Console.WriteLine("  Impressoras Windows detectadas: " +
    (EscPosPrinterDispatcher.ListInstalledPrinters().Count > 0
        ? string.Join(", ", EscPosPrinterDispatcher.ListInstalledPrinters())
        : "(nenhuma impressora Windows detectada ou SO nao Windows)"));
Console.WriteLine("  Portas Seriais (COM) detectadas: " +
    (LocalScaleReader.ListSerialPorts().Length > 0
        ? string.Join(", ", LocalScaleReader.ListSerialPorts())
        : "(nenhuma)"));
Console.WriteLine("  Mantenha esta janela aberta enquanto o PDV/Cozinha operar.");
Console.WriteLine("============================================================");

await app.RunAsync();

public sealed record LocalDirectPrintReq(
    string? ConnectionKind,
    string? EndpointOrPort,
    string? EscPosBase64,
    string? PlainText,
    int? Copies = 1,
    bool? OpenDrawer = false);

public sealed record LocalDrawerOpenReq(
    string? ConnectionKind = null,
    string? EndpointOrPort = null);
