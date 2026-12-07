using Pitako.Api.Endpoints;
using Pitako.Api.Security;
using Pitako.Modules.MasterPanel.Application.Abstractions;

namespace Pitako.Api.Services;

/// <summary>
/// Pings the configured global Evolution API bridge periodically while Pitako.Api is running
/// to reduce Render free-tier sleep cold starts on WhatsApp webhooks and QR sessions.
/// </summary>
public sealed class PitakoBridgeKeepAliveService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    IHostEnvironment hostEnvironment,
    ILogger<PitakoBridgeKeepAliveService> logger) : BackgroundService
{
    private static readonly HttpClient KeepAliveHttp = PitakoUriSafetyValidator.CreateSsrfSafeHttpClient(
        TimeSpan.FromSeconds(20),
        allowLocalAddresses: true,
        allowPrivateDockerNetworks: true);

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

        if (string.IsNullOrWhiteSpace(url))
            return;

        var allowLocal = hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Testing");
        if (!PitakoUriSafetyValidator.TryValidateExternalHttpUri(url, allowLocal, out var safeUri, out var ssrfErr) || safeUri is null)
        {
            logger.LogWarning("Bridge keep-alive ignorou URL insegura: {Error}", ssrfErr);
            return;
        }

        var target = safeUri.GetLeftPart(UriPartial.Authority).TrimEnd('/') + "/";
        using var req = new HttpRequestMessage(HttpMethod.Get, target);
        using var resp = await KeepAliveHttp.SendAsync(req, ct);
        logger.LogInformation("Bridge keep-alive ping {Target} -> {StatusCode}", target, (int)resp.StatusCode);
    }
}
