using System.Globalization;
using System.IO.Ports;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Pitako.LocalAgent;

public sealed record DispatchPrintResult(bool Ok, string Message);

/// <summary>
/// Despachante real de impressão térmica ESC/POS no PC da loja:
/// - NetworkTcpEscPos: TCP/IP direto (porta padrão 9100)
/// - UsbSpooler: Spooler RAW nativo do Windows (winspool.Drv) por nome da impressora instalada
/// - SerialEscPos: Porta Serial COM (9600 bps padrão)
/// </summary>
public static class EscPosPrinterDispatcher
{
    public static List<string> ListInstalledPrinters()
    {
        if (!OperatingSystem.IsWindows())
            return [];

        try
        {
            const uint flags = 0x00000002 | 0x00000004; // PRINTER_ENUM_LOCAL | PRINTER_ENUM_CONNECTIONS
            uint cbNeeded = 0;
            uint cReturned = 0;
            WinSpool.EnumPrinters(flags, null, 4, IntPtr.Zero, 0, out cbNeeded, out cReturned);
            if (cbNeeded == 0)
                return [];

            var buffer = Marshal.AllocHGlobal((int)cbNeeded);
            try
            {
                if (!WinSpool.EnumPrinters(flags, null, 4, buffer, cbNeeded, out _, out cReturned))
                    return [];

                var result = new List<string>((int)cReturned);
                var structSize = Marshal.SizeOf<WinSpool.PRINTER_INFO_4>();
                for (var i = 0; i < cReturned; i++)
                {
                    var ptr = IntPtr.Add(buffer, i * structSize);
                    var info = Marshal.PtrToStructure<WinSpool.PRINTER_INFO_4>(ptr);
                    if (!string.IsNullOrWhiteSpace(info.pPrinterName))
                        result.Add(info.pPrinterName.Trim());
                }
                return result.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return [];
        }
    }

    public static byte[] DrawerKickCommand => [0x1B, 0x70, 0x00, 0x19, 0xFA];

    public static async Task<DispatchPrintResult> DispatchAsync(
        string connectionKind,
        string endpointOrPort,
        byte[]? escPosBytes,
        string? plainTextFallback,
        int copies = 1,
        bool openDrawer = false,
        CancellationToken ct = default)
    {
        var payload = BuildThermalPayload(escPosBytes, plainTextFallback, openDrawer && copies <= 1);
        if (payload.Length == 0)
            return new DispatchPrintResult(false, "Conteúdo de impressão vazio.");

        var safeCopies = Math.Clamp(copies, 1, 5);
        var res = await SendPayloadInternalAsync(connectionKind, endpointOrPort, payload, safeCopies, ct);
        if (res.Ok && openDrawer && safeCopies > 1)
        {
            await SendPayloadInternalAsync(connectionKind, endpointOrPort, DrawerKickCommand, 1, ct);
        }
        return res;
    }

    public static Task<DispatchPrintResult> OpenCashDrawerAsync(
        string connectionKind,
        string endpointOrPort,
        CancellationToken ct = default)
    {
        byte[] kickPayload = [0x1B, 0x40, 0x1B, 0x70, 0x00, 0x19, 0xFA];
        return SendPayloadInternalAsync(connectionKind, endpointOrPort, kickPayload, 1, ct);
    }

    private static async Task<DispatchPrintResult> SendPayloadInternalAsync(
        string connectionKind,
        string endpointOrPort,
        byte[] payload,
        int copies,
        CancellationToken ct)
    {
        var safeCopies = Math.Clamp(copies, 1, 5);
        var kind = (connectionKind ?? string.Empty).Trim();
        var target = (endpointOrPort ?? string.Empty).Trim();

        if (kind.Equals("NetworkTcpEscPos", StringComparison.OrdinalIgnoreCase) ||
            (string.IsNullOrWhiteSpace(kind) && LooksLikeIpEndpoint(target)))
        {
            return await SendTcpAsync(target, payload, safeCopies, ct);
        }

        if (kind.Equals("SerialEscPos", StringComparison.OrdinalIgnoreCase) ||
            (string.IsNullOrWhiteSpace(kind) && target.StartsWith("COM", StringComparison.OrdinalIgnoreCase)))
        {
            return SendSerial(target, payload, safeCopies);
        }

        return SendWindowsRawSpooler(target, payload, safeCopies);
    }

    public static byte[] BuildThermalPayload(byte[]? rawBytes, string? plainTextFallback, bool openDrawer = false)
    {
        if (!string.IsNullOrWhiteSpace(plainTextFallback))
        {
            var asciiSafe = StripAccentsForThermal(plainTextFallback);
            var textBytes = Encoding.ASCII.GetBytes(asciiSafe);
            using var ms = new MemoryStream(textBytes.Length + 24);
            ms.Write([0x1B, 0x40]);       // ESC @
            ms.Write([0x1B, 0x61, 0x00]); // Left align
            ms.Write(textBytes);
            ms.Write([0x0A, 0x0A, 0x0A, 0x0A]);
            ms.Write([0x1D, 0x56, 0x01]); // Partial cut
            if (openDrawer)
                ms.Write(DrawerKickCommand);
            return ms.ToArray();
        }

        if (rawBytes is { Length: > 0 })
        {
            if (!openDrawer)
                return rawBytes;
            var combined = new byte[rawBytes.Length + DrawerKickCommand.Length];
            Buffer.BlockCopy(rawBytes, 0, combined, 0, rawBytes.Length);
            Buffer.BlockCopy(DrawerKickCommand, 0, combined, rawBytes.Length, DrawerKickCommand.Length);
            return combined;
        }

        return [];
    }

    private static string StripAccentsForThermal(string input)
    {
        var normalized = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c <= 127 ? c : '?');
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static bool LooksLikeIpEndpoint(string target) =>
        target.Contains('.', StringComparison.Ordinal) && target.Any(char.IsDigit);

    private static async Task<DispatchPrintResult> SendTcpAsync(string target, byte[] payload, int copies, CancellationToken ct)
    {
        var host = target;
        var port = 9100;
        var idx = target.LastIndexOf(':');
        if (idx > 0 && int.TryParse(target[(idx + 1)..], out var parsedPort) && parsedPort is >= 1 and <= 65535)
        {
            host = target[..idx].Trim();
            port = parsedPort;
        }

        if (string.IsNullOrWhiteSpace(host))
            return new DispatchPrintResult(false, "IP/Host da impressora de rede inválido.");

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, timeoutCts.Token);
            using var stream = tcp.GetStream();
            for (var i = 0; i < copies; i++)
            {
                await stream.WriteAsync(payload, timeoutCts.Token);
            }
            await stream.FlushAsync(timeoutCts.Token);
            return new DispatchPrintResult(true, $"Enviado para impressora de rede {host}:{port} ({copies} via(s)).");
        }
        catch (Exception ex)
        {
            return new DispatchPrintResult(false, $"Falha TCP {host}:{port}: {ex.Message}");
        }
    }

    private static DispatchPrintResult SendSerial(string portName, byte[] payload, int copies)
    {
        if (string.IsNullOrWhiteSpace(portName))
            return new DispatchPrintResult(false, "Porta serial COM não informada.");

        try
        {
            using var serial = new SerialPort(portName, 9600, Parity.None, 8, StopBits.One)
            {
                WriteTimeout = 3000
            };
            serial.Open();
            for (var i = 0; i < copies; i++)
                serial.Write(payload, 0, payload.Length);
            return new DispatchPrintResult(true, $"Enviado na porta serial {portName} ({copies} via(s)).");
        }
        catch (Exception ex)
        {
            return new DispatchPrintResult(false, $"Falha Serial {portName}: {ex.Message}");
        }
    }

    private static DispatchPrintResult SendWindowsRawSpooler(string printerNameOrAlias, byte[] payload, int copies)
    {
        if (!OperatingSystem.IsWindows())
            return new DispatchPrintResult(false, "Spooler USB RAW nativo requer Windows.");

        var installed = ListInstalledPrinters();
        if (installed.Count == 0)
            return new DispatchPrintResult(false, "Nenhuma impressora instalada encontrada no Windows.");

        var target = (printerNameOrAlias ?? string.Empty).Trim();
        var resolvedName = string.IsNullOrWhiteSpace(target)
            ? (installed.Count == 1 ? installed[0] : null)
            : installed.FirstOrDefault(p => p.Equals(target, StringComparison.OrdinalIgnoreCase))
              ?? installed.FirstOrDefault(p => p.StartsWith(target, StringComparison.OrdinalIgnoreCase))
              ?? installed.FirstOrDefault(p => p.Contains(target, StringComparison.OrdinalIgnoreCase))
              ?? (target.StartsWith("USB", StringComparison.OrdinalIgnoreCase) && installed.Count == 1 ? installed[0] : null);

        if (string.IsNullOrWhiteSpace(resolvedName))
        {
            return new DispatchPrintResult(
                false,
                $"Impressora '{printerNameOrAlias}' não encontrada no Windows. Instaladas: {string.Join(", ", installed)}");
        }

        if (!WinSpool.OpenPrinter(resolvedName, out var hPrinter, IntPtr.Zero))
            return new DispatchPrintResult(false, $"Não foi possível abrir impressora '{resolvedName}' (Win32={Marshal.GetLastWin32Error()}).");

        try
        {
            var docInfo = new WinSpool.DOC_INFO_1
            {
                pDocName = "PITAKO ESC/POS",
                pDataType = "RAW"
            };
            if (!WinSpool.StartDocPrinter(hPrinter, 1, docInfo))
                return new DispatchPrintResult(false, $"StartDocPrinter falhou em '{resolvedName}' (Win32={Marshal.GetLastWin32Error()}).");

            try
            {
                for (var i = 0; i < copies; i++)
                {
                    if (!WinSpool.StartPagePrinter(hPrinter))
                        return new DispatchPrintResult(false, $"StartPagePrinter falhou em '{resolvedName}'.");

                    var unmanagedBytes = Marshal.AllocCoTaskMem(payload.Length);
                    try
                    {
                        Marshal.Copy(payload, 0, unmanagedBytes, payload.Length);
                        if (!WinSpool.WritePrinter(hPrinter, unmanagedBytes, payload.Length, out var written) || written != payload.Length)
                            return new DispatchPrintResult(false, $"WritePrinter incompleto em '{resolvedName}'.");
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(unmanagedBytes);
                        WinSpool.EndPagePrinter(hPrinter);
                    }
                }
            }
            finally
            {
                WinSpool.EndDocPrinter(hPrinter);
            }

            return new DispatchPrintResult(true, $"Impresso via Windows RAW em '{resolvedName}' ({copies} via(s)).");
        }
        finally
        {
            WinSpool.ClosePrinter(hPrinter);
        }
    }

    private static class WinSpool
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PRINTER_INFO_4
        {
            public string pPrinterName;
            public string pServerName;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public sealed class DOC_INFO_1
        {
            public string? pDocName;
            public string? pOutputFile;
            public string? pDataType;
        }

        [DllImport("winspool.Drv", EntryPoint = "EnumPrintersW", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool EnumPrinters(
            uint Flags,
            string? Name,
            uint Level,
            IntPtr pPrinterEnum,
            uint cbBuf,
            out uint pcbNeeded,
            out uint pcReturned);

        [DllImport("winspool.Drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool OpenPrinter(string szPrinter, out IntPtr hPrinter, IntPtr pd);

        [DllImport("winspool.Drv", EntryPoint = "ClosePrinter", SetLastError = true)]
        public static extern bool ClosePrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool StartDocPrinter(IntPtr hPrinter, int level, [In] DOC_INFO_1 di);

        [DllImport("winspool.Drv", EntryPoint = "EndDocPrinter", SetLastError = true)]
        public static extern bool EndDocPrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "StartPagePrinter", SetLastError = true)]
        public static extern bool StartPagePrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "EndPagePrinter", SetLastError = true)]
        public static extern bool EndPagePrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "WritePrinter", SetLastError = true)]
        public static extern bool WritePrinter(IntPtr hPrinter, IntPtr pBytes, int dwCount, out int dwWritten);
    }
}
