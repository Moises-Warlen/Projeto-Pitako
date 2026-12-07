using System.Net;
using System.Net.Sockets;

namespace Pitako.Api.Security;

/// <summary>
/// Validador central anti-SSRF e de redirecionamento seguro para URLs configuráveis por loja ou plataforma.
/// </summary>
public static class PitakoUriSafetyValidator
{
    public static bool TryValidateExternalHttpUri(
        string? rawUrl,
        bool allowLocalAddresses,
        out Uri? validatedUri,
        out string? errorMessage)
    {
        validatedUri = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            errorMessage = "URL vazia ou inválida.";
            return false;
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
        {
            errorMessage = "Formato de URL inválido.";
            return false;
        }

        if (allowLocalAddresses)
        {
            if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                !uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "Apenas URLs HTTP/HTTPS são permitidas.";
                return false;
            }
        }
        else if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "Em produção apenas URLs HTTPS são permitidas.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            errorMessage = "Credenciais inline na URL não são permitidas.";
            return false;
        }

        var host = uri.DnsSafeHost.Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host))
        {
            errorMessage = "Host da URL inválido.";
            return false;
        }

        if (!allowLocalAddresses)
        {
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "Endereços locais ou internos não são permitidos.";
                return false;
            }

            if (IPAddress.TryParse(host, out var directIp))
            {
                if (IsBlockedIpAddress(directIp))
                {
                    errorMessage = "IP privado, loopback ou metadata bloqueado por segurança (anti-SSRF).";
                    return false;
                }
            }
            else
            {
                try
                {
                    var addresses = Dns.GetHostAddresses(host);
                    if (addresses.Length == 0 || addresses.Any(IsBlockedIpAddress))
                    {
                        errorMessage = "Host resolve para faixa de IP privada/interna bloqueada (anti-SSRF).";
                        return false;
                    }
                }
                catch
                {
                    errorMessage = "Não foi possível resolver o DNS do host informado com segurança (anti-SSRF).";
                    return false;
                }
            }
        }

        validatedUri = uri;
        return true;
    }

    /// <summary>
    /// Cria um HttpClient endurecido contra SSRF por redirect HTTP ou DNS rebinding.
    /// Mesmo quando endereços locais/docker são permitidos, bloqueia sempre faixas link-local/metadata (169.254.0.0/16).
    /// </summary>
    public static HttpClient CreateSsrfSafeHttpClient(
        TimeSpan timeout,
        bool allowLocalAddresses = false,
        bool allowPrivateDockerNetworks = false)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = async (context, cancellationToken) =>
            {
                var host = context.DnsEndPoint.Host.Trim().TrimEnd('.');
                IPAddress[] resolved;
                if (IPAddress.TryParse(host, out var literalIp))
                {
                    resolved = [literalIp];
                }
                else
                {
                    resolved = await Dns.GetHostAddressesAsync(host, cancellationToken);
                }

                foreach (var ip in resolved)
                {
                    if (IsMetadataLinkLocalIp(ip))
                        throw new HttpRequestException($"Conexão bloqueada por anti-SSRF (metadata/link-local): {host}");

                    if (!allowLocalAddresses && !allowPrivateDockerNetworks && IsBlockedIpAddress(ip))
                        throw new HttpRequestException($"Conexão bloqueada por anti-SSRF (IP privado/interno): {host}");
                }

                var targetIp = resolved.FirstOrDefault()
                    ?? throw new HttpRequestException($"DNS sem endereços válidos para {host}.");

                var socket = new Socket(targetIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(targetIp, context.DnsEndPoint.Port), cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };

        return new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
    }

    public static string? ValidateAllowedWebOriginOrNull(
        string? candidateUrl,
        IConfiguration configuration,
        string? fallbackConfiguredBaseUrl,
        bool allowLocalhostFallback = false)
    {
        if (string.IsNullOrWhiteSpace(candidateUrl))
            return null;

        if (!Uri.TryCreate(candidateUrl.Trim(), UriKind.Absolute, out var candidate))
            return null;

        if (!candidate.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !candidate.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return null;

        var candidateOrigin = $"{candidate.Scheme}://{candidate.Authority}".ToLowerInvariant();
        var allowed = GetAllowedWebOrigins(configuration, fallbackConfiguredBaseUrl, allowLocalhostFallback);
        return allowed.Contains(candidateOrigin) ? candidateOrigin : null;
    }

    private static HashSet<string> GetAllowedWebOrigins(
        IConfiguration configuration,
        string? fallbackConfiguredBaseUrl,
        bool allowLocalhostFallback)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddOrigin(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            if (Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var u))
                set.Add($"{u.Scheme}://{u.Authority}".ToLowerInvariant());
        }

        var envCors = (Environment.GetEnvironmentVariable("CORS_ALLOWED_ORIGINS") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var item in envCors) AddOrigin(item);

        var cfgCors = configuration.GetSection("Security:AllowedCorsOrigins").Get<string[]>() ?? [];
        foreach (var item in cfgCors) AddOrigin(item);

        AddOrigin(fallbackConfiguredBaseUrl);
        AddOrigin(configuration["Smtp:PublicWebBaseUrl"]);
        if (allowLocalhostFallback)
            AddOrigin("http://localhost:3000");

        return set;
    }

    private static bool IsMetadataLinkLocalIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
            return bytes[0] == 169 && bytes[1] == 254;

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal;

        return false;
    }

    private static bool IsBlockedIpAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6None.Equals(ip))
            return true;

        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
        {
            var b0 = bytes[0];
            var b1 = bytes[1];
            return b0 == 0 ||                          // 0.0.0.0/8
                   b0 == 10 ||                         // 10.0.0.0/8
                   b0 == 127 ||                        // 127.0.0.0/8
                   (b0 == 169 && b1 == 254) ||         // 169.254.0.0/16 (cloud metadata)
                   (b0 == 172 && b1 >= 16 && b1 <= 31) || // 172.16.0.0/12
                   (b0 == 192 && b1 == 168) ||         // 192.168.0.0/16
                   (b0 == 100 && b1 >= 64 && b1 <= 127); // 100.64.0.0/10 CGNAT
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast)
                return true;
            // fc00::/7 Unique Local Address
            if ((bytes[0] & 0xFE) == 0xFC)
                return true;
        }

        return false;
    }
}
