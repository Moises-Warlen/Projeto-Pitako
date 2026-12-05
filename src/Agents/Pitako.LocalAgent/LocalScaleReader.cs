using System.IO.Ports;
using System.Net.Sockets;
using System.Text;
using Pitako.Modules.Weighing.Domain;

namespace Pitako.LocalAgent;

public sealed record LocalScaleReadingDto(
    bool Connected,
    decimal? WeightGrams,
    bool IsStable,
    string ConnectionType,
    string EndpointOrPort,
    string Message,
    DateTimeOffset ReadAtUtc);

public static class LocalScaleReader
{
    public static string[] ListSerialPorts()
    {
        try
        {
            return SerialPort.GetPortNames().OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch
        {
            return [];
        }
    }

    public static async Task<LocalScaleReadingDto> ReadWeightAsync(
        string connectionType,
        string endpointOrPort,
        int baudRate = 9600,
        CancellationToken ct = default)
    {
        var type = (connectionType ?? string.Empty).Trim();
        var target = (endpointOrPort ?? string.Empty).Trim();
        var now = DateTimeOffset.UtcNow;

        if (string.IsNullOrWhiteSpace(target) || target.Equals("MANUAL", StringComparison.OrdinalIgnoreCase))
        {
            return new LocalScaleReadingDto(false, null, false, type, target, "Balança em modo manual ou sem porta configurada.", now);
        }

        if (type.Equals("TcpIp", StringComparison.OrdinalIgnoreCase) || target.Contains('.', StringComparison.Ordinal))
        {
            return await ReadTcpScaleAsync(target, now, ct);
        }

        return ReadSerialScale(target, baudRate > 0 ? baudRate : 9600, now);
    }

    private static async Task<LocalScaleReadingDto> ReadTcpScaleAsync(string target, DateTimeOffset now, CancellationToken ct)
    {
        var host = target;
        var port = 4001;
        var idx = target.LastIndexOf(':');
        if (idx > 0 && int.TryParse(target[(idx + 1)..], out var parsedPort) && parsedPort is >= 1 and <= 65535)
        {
            host = target[..idx].Trim();
            port = parsedPort;
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, timeoutCts.Token);
            using var stream = tcp.GetStream();
            await stream.WriteAsync(new byte[] { 0x05 }, timeoutCts.Token); // ENQ Toledo
            await stream.FlushAsync(timeoutCts.Token);

            var buf = new byte[128];
            var read = await stream.ReadAsync(buf, timeoutCts.Token);
            var raw = Encoding.ASCII.GetString(buf, 0, Math.Max(0, read));
            var parsed = ToledoScaleProtocolParser.ParseFrame(raw);
            if (parsed.IsFailure)
                return new LocalScaleReadingDto(true, null, false, "TcpIp", target, parsed.Error.Message, now);

            return new LocalScaleReadingDto(
                true,
                parsed.Value.GrossWeightGrams,
                parsed.Value.IsStable,
                "TcpIp",
                target,
                $"Peso lido via rede {target}: {(parsed.Value.GrossWeightGrams / 1000m):0.000} kg.",
                now);
        }
        catch (Exception ex)
        {
            return new LocalScaleReadingDto(false, null, false, "TcpIp", target, $"Balança TCP inacessível ({target}): {ex.Message}", now);
        }
    }

    private static LocalScaleReadingDto ReadSerialScale(string portName, int baudRate, DateTimeOffset now)
    {
        try
        {
            using var serial = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 1200,
                WriteTimeout = 1000
            };
            serial.Open();
            serial.DiscardInBuffer();
            serial.Write([0x05], 0, 1); // ENQ (Toledo Prt / Prix)
            Thread.Sleep(180);

            var buf = new char[128];
            var count = serial.BytesToRead > 0 ? serial.Read(buf, 0, Math.Min(buf.Length, serial.BytesToRead)) : 0;
            if (count <= 0)
            {
                var line = serial.ReadLine();
                buf = line.ToCharArray();
                count = buf.Length;
            }

            var raw = new string(buf, 0, count);
            var parsed = ToledoScaleProtocolParser.ParseFrame(raw);
            if (parsed.IsFailure)
                return new LocalScaleReadingDto(true, null, false, "SerialPort", portName, parsed.Error.Message, now);

            return new LocalScaleReadingDto(
                true,
                parsed.Value.GrossWeightGrams,
                parsed.Value.IsStable,
                "SerialPort",
                portName,
                $"Peso lido na porta {portName}: {(parsed.Value.GrossWeightGrams / 1000m):0.000} kg.",
                now);
        }
        catch (Exception ex)
        {
            return new LocalScaleReadingDto(false, null, false, "SerialPort", portName, $"Balança Serial ({portName}): {ex.Message}", now);
        }
    }
}
