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

        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !(allowLocalAddresses && uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
        {
            if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "Apenas URLs HTTP/HTTPS são permitidas.";
                return false;
            }
            // Em produção, aceita http apenas para hosts não-loopback quando explicitamente necessário?
            // Bloqueia sempre IPs privados/loopback/link-local abaixo independentemente do esquema.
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
                    if (addresses.Any(IsBlockedIpAddress))
                    {
                        errorMessage = "Host resolve para faixa de IP privada/interna bloqueada (anti-SSRF).";
                        return false;
                    }
                }
                catch
                {
                    // Se o DNS falhar transitoriamente ou offline, o HttpClient também falhará ao conectar,
                    // mas não deixamos passar IPs literais bloqueados acima.
                }
            }
        }

        validatedUri = uri;
        return true;
    }

    public static string? ValidateAllowedWebOriginOrNull(
        string? candidateUrl,
        IConfiguration configuration,
        string? fallbackConfiguredBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(candidateUrl))
            return null;

        if (!Uri.TryCreate(candidateUrl.Trim(), UriKind.Absolute, out var candidate))
            return null;

        if (!candidate.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !candidate.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return null;

        var candidateOrigin = $"{candidate.Scheme}://{candidate.Authority}".ToLowerInvariant();
        var allowed = GetAllowedWebOrigins(configuration, fallbackConfiguredBaseUrl);
        return allowed.Contains(candidateOrigin) ? candidateOrigin : null;
    }

    private static HashSet<string> GetAllowedWebOrigins(IConfiguration configuration, string? fallbackConfiguredBaseUrl)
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
        AddOrigin("http://localhost:3000");

        return set;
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
