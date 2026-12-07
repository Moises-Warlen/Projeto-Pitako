using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pitako.LocalAgent;

public sealed class LocalAgentConfig
{
    public string ApiUrl { get; set; } = "https://projeto-pitako-api.onrender.com";
    public string StoreSlug { get; set; } = "";
    public string AgentToken { get; set; } = "";
    public string LocalBridgeSecret { get; set; } = "";
    public List<string> AllowedCorsOrigins { get; set; } = [];
    public int LocalBridgePort { get; set; } = 18450;
    public int PollIntervalMs { get; set; } = 2000;
    public string? DefaultPrinterConnectionKind { get; set; }
    public string? DefaultPrinterEndpointOrPort { get; set; }
    public string? DefaultScaleConnectionType { get; set; }
    public string? DefaultScaleEndpointOrPort { get; set; }
    public int DefaultScaleBaudRate { get; set; } = 9600;
}

public static class LocalAgentConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string ResolveConfigPath()
    {
        var basePath = Path.Combine(AppContext.BaseDirectory, "pitako-agent.json");
        if (File.Exists(basePath))
            return basePath;

        var cwdPath = Path.Combine(Directory.GetCurrentDirectory(), "pitako-agent.json");
        if (File.Exists(cwdPath))
            return cwdPath;

        return basePath;
    }

    public static LocalAgentConfig LoadOrPromptInteractive()
    {
        var path = ResolveConfigPath();
        if (File.Exists(path))
        {
            try
            {
                var raw = File.ReadAllText(path);
                var cfg = JsonSerializer.Deserialize<LocalAgentConfig>(raw, JsonOpts);
                if (cfg is not null)
                {
                    var changed = NormalizeConfig(cfg);
                    if (changed)
                    {
                        try { Save(cfg, path); } catch { }
                    }
                    return cfg;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[AVISO] Falha ao ler {path}: {ex.Message}");
            }
        }

        Console.WriteLine("============================================================");
        Console.WriteLine("  PITAKO LOCAL AGENT - Primeira Configuracao");
        Console.WriteLine("  (Dica: voce pode baixar o arquivo pronto pitako-agent.json");
        Console.WriteLine("   em /admin -> Impressoras e colocar nesta mesma pasta.)");
        Console.WriteLine("============================================================");

        var cfgNew = new LocalAgentConfig();
        if (!Console.IsInputRedirected)
        {
            Console.Write($"URL da API do Pitako [{cfgNew.ApiUrl}]: ");
            var apiInput = Console.ReadLine()?.Trim();
            if (!string.IsNullOrWhiteSpace(apiInput))
                cfgNew.ApiUrl = apiInput;

            Console.Write("Cole o Token do Agente gerado no /admin (ou Enter para usar só Bridge Offline): ");
            var tokenInput = Console.ReadLine()?.Trim();
            if (!string.IsNullOrWhiteSpace(tokenInput))
                cfgNew.AgentToken = tokenInput;

            Save(cfgNew, path);
            Console.WriteLine($"[OK] Configuracao salva em: {path}");
        }

        NormalizeConfig(cfgNew);
        return cfgNew;
    }

    public static void Save(LocalAgentConfig cfg, string? explicitPath = null)
    {
        NormalizeConfig(cfg);
        var path = explicitPath ?? ResolveConfigPath();
        File.WriteAllText(path, JsonSerializer.Serialize(cfg, JsonOpts));
    }

    private static bool NormalizeConfig(LocalAgentConfig cfg)
    {
        var updated = false;
        cfg.ApiUrl = (cfg.ApiUrl ?? string.Empty).Trim().TrimEnd('/');
        cfg.AgentToken = (cfg.AgentToken ?? string.Empty).Trim();
        cfg.LocalBridgeSecret = (cfg.LocalBridgeSecret ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cfg.LocalBridgeSecret))
        {
            cfg.LocalBridgeSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            updated = true;
        }
        cfg.AllowedCorsOrigins ??= [];
        if (cfg.LocalBridgePort is < 1024 or > 65535)
            cfg.LocalBridgePort = 18450;
        if (cfg.PollIntervalMs is < 800 or > 30000)
            cfg.PollIntervalMs = 2000;
        if (cfg.DefaultScaleBaudRate <= 0)
            cfg.DefaultScaleBaudRate = 9600;
        return updated;
    }
}
