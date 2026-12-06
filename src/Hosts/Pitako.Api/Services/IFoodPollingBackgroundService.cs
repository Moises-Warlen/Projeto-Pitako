namespace Pitako.Api.Services;

/// <summary>
/// Worker em segundo plano para polling automático de eventos iFood (/events:polling) a cada 25 segundos.
/// Mantém presença/heartbeat ativo no iFood e garante ingestão de pedidos mesmo sem webhook externo.
/// Só dispara requisições HTTP quando existem lojas vinculadas com ClientId e MerchantId em formato UUID oficial.
/// </summary>
public sealed class IFoodPollingBackgroundService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<IFoodPollingBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (configuration.GetValue<bool>("IFood:DisableBackgroundPolling"))
            return;

        // Aguarda inicialização do host/migrações antes do primeiro ciclo
        await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var coordinator = scope.ServiceProvider.GetRequiredService<IFoodIntegrationCoordinator>();
                var res = await coordinator.PollAndIngestForTenantAsync(tenantId: null, stoppingToken);
                if (res.IsSuccess && res.Value.ProcessedOrdersCount > 0)
                {
                    logger.LogInformation(
                        "Polling iFood importou {Count} novo(s) pedido(s): {Orders}",
                        res.Value.ProcessedOrdersCount,
                        string.Join(", ", res.Value.CreatedOrderNumbers));
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Ciclo de polling iFood concluído com aviso.");
            }

            await Task.Delay(TimeSpan.FromSeconds(25), stoppingToken);
        }
    }
}
