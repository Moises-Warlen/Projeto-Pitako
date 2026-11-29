using Pitako.Api.Endpoints;
using Pitako.Modules.MasterPanel.Application.Abstractions;

namespace Pitako.Api.Services;

/// <summary>
/// Pings the configured global Evolution API bridge periodically while Pitako.Api is running
/// to reduce Render free-tier sleep cold starts on WhatsApp webhooks and QR sessions.
/// </summary>
public sealed class PitakoBridgeKeepAliveService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<PitakoBridgeKeepAliveService> logger) : BackgroundService
{
    private static readonly HttpClient KeepAliveHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PingConfiguredBridgeAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Bridge keep-alive ping skipped.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(9), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task PingConfiguredBridgeAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var settingRepo = scope.ServiceProvider.GetService<IGlobalSettingRepository>();
        var url = settingRepo is not null
            ? (await settingRepo.FindByKeyAsync(PitakoBotTrainingHelper.GlobalWaBridgeUrlKey, ct))?.Value
            : null;

        url = string.IsNullOrWhiteSpace(url)
            ? (configuration["PITAKO_WA_BRIDGE_URL"] ?? Environment.GetEnvironmentVariable("PITAKO_WA_BRIDGE_URL"))
            : url;

        if (string.IsNullOrWhiteSpace(url) ||
            (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var target = url.Trim().TrimEnd('/') + "/";
        using var req = new HttpRequestMessage(HttpMethod.Get, target);
        using var resp = await KeepAliveHttp.SendAsync(req, ct);
        logger.LogInformation("Bridge keep-alive ping {Target} -> {StatusCode}", target, (int)resp.StatusCode);
    }
}
