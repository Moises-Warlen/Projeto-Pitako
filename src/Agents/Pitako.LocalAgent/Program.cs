using Pitako.LocalAgent;

var cfg = LocalAgentConfigStore.LoadOrPromptInteractive();
var runtimeState = new AgentRuntimeState();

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
            origin.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase) ||
            origin.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            origin.EndsWith(".vercel.app", StringComparison.OrdinalIgnoreCase) ||
            origin.Contains("pitako", StringComparison.OrdinalIgnoreCase))
        .AllowAnyHeader()
        .AllowAnyMethod());
});

var app = builder.Build();
app.UseCors();

app.MapGet("/health", () => Results.Ok(runtimeState.Snapshot(cfg)));

app.MapGet("/printers", () => Results.Ok(new
{
    installedPrinters = EscPosPrinterDispatcher.ListInstalledPrinters(),
    serialPorts = LocalScaleReader.ListSerialPorts()
}));

app.MapPost("/print", async (LocalDirectPrintReq req, CancellationToken ct) =>
{
    var connKind = req.ConnectionKind ?? cfg.DefaultPrinterConnectionKind ?? "UsbSpooler";
    var endpoint = req.EndpointOrPort ?? cfg.DefaultPrinterEndpointOrPort
        ?? EscPosPrinterDispatcher.ListInstalledPrinters().FirstOrDefault()
        ?? "USB001";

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
        ct);

    runtimeState.RecordJobOutcome(res.Ok);
    return res.Ok
        ? Results.Ok(new { printed = true, message = res.Message })
        : Results.UnprocessableEntity(new { printed = false, message = res.Message });
});

app.MapGet("/scale/weight", async (string? connectionType, string? endpointOrPort, int? baudRate, CancellationToken ct) =>
{
    var snap = runtimeState.CloudDefaultScale;
    var conn = connectionType ?? snap?.ConnectionType ?? cfg.DefaultScaleConnectionType ?? "SerialPort";
    var target = endpointOrPort ?? snap?.EndpointOrPort ?? cfg.DefaultScaleEndpointOrPort ?? "";
    var baud = baudRate ?? snap?.BaudRate ?? cfg.DefaultScaleBaudRate;

    var reading = await LocalScaleReader.ReadWeightAsync(conn, target, baud, ct);
    return Results.Ok(reading);
});

Console.WriteLine("============================================================");
Console.WriteLine($"  PITAKO LOCAL AGENT ativo em http://127.0.0.1:{cfg.LocalBridgePort}");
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
    int? Copies = 1);
