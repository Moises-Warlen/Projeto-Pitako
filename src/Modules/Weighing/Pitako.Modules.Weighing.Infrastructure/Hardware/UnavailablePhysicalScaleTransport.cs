using System.Net.Sockets;
using System.Text;
using Pitako.Modules.Weighing.Application.Abstractions;
using Pitako.Modules.Weighing.Domain;
using Pitako.SharedKernel.Results;

namespace Pitako.Modules.Weighing.Infrastructure.Hardware;

/// <summary>
/// Transporte de leitura de balanças: realiza leitura real TCP/IP quando configurada em rede (host:porta)
/// e retorna falha explícita quando serial/USB/manual não estiver conectado neste servidor.
/// Nunca simula leitura falsa.
/// </summary>
public sealed class UnavailablePhysicalScaleTransport : IScaleTransport
{
    public async Task<Result<string>> ReadRawFrameAsync(ScaleDeviceConfig scale, CancellationToken cancellationToken = default)
    {
        if (scale.ConnectionType == ScaleConnectionType.TcpIp)
        {
            return await ReadFromTcpEndpointAsync(scale, cancellationToken);
        }

        return Result.Failure<string>(Error.Conflict(
            "Scale.PhysicalHardwareNotConnected",
            $"Balança física '{scale.Name}' ({scale.EndpointOrPort}) não detectada neste servidor; use conexão TCP/IP na rede local ou Web Serial no caixa."));
    }

    private static async Task<Result<string>> ReadFromTcpEndpointAsync(ScaleDeviceConfig scale, CancellationToken ct)
    {
        var raw = (scale.EndpointOrPort ?? string.Empty).Trim();
        var host = raw;
        var port = 4001;

        var colonIdx = raw.LastIndexOf(':');
        if (colonIdx > 0 && int.TryParse(raw[(colonIdx + 1)..], out var parsedPort) && parsedPort is >= 1 and <= 65535)
        {
            host = raw[..colonIdx].Trim();
            port = parsedPort;
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            return Result.Failure<string>(Error.Validation("Scale.InvalidEndpoint", "Informe IP/Host e porta válidos para balança TCP/IP (ex: 192.168.1.50:4001)."));
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1200));

            using var client = new TcpClient();
            await client.ConnectAsync(host, port, timeoutCts.Token);

            var stream = client.GetStream();
            // Envia ENQ (0x05) padrão Toledo/Filizola solicitando leitura contínua/estabilizada.
            var enq = new byte[] { 0x05 };
            await stream.WriteAsync(enq, timeoutCts.Token);
            await stream.FlushAsync(timeoutCts.Token);

            var buffer = new byte[128];
            var readTask = stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token).AsTask();
            var bytesRead = await readTask;
            if (bytesRead <= 0)
            {
                return Result.Failure<string>(Error.Conflict(
                    "Scale.EmptyResponse",
                    $"Conexão TCP aberta em {host}:{port}, porém a balança não retornou dados."));
            }

            var frame = Encoding.ASCII.GetString(buffer, 0, bytesRead);
            return Result.Success(frame);
        }
        catch (OperationCanceledException)
        {
            return Result.Failure<string>(Error.Conflict(
                "Scale.ConnectionTimeout",
                $"Tempo esgotado ao conectar na balança TCP/IP '{host}:{port}'."));
        }
        catch (Exception ex)
        {
            return Result.Failure<string>(Error.Conflict(
                "Scale.PhysicalHardwareNotConnected",
                $"Balança '{scale.Name}' ({host}:{port}) desconectada: {ex.Message}"));
        }
    }
}
