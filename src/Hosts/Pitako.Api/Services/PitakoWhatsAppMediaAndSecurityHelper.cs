using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Pitako.Api.Security;
using Pitako.Modules.Catalog.Domain;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;

namespace Pitako.Api.Services;

internal sealed record ResolvedProductMedia(
    string Base64OrUrl,
    string MimeType,
    string FileName,
    string SourceKind);

internal sealed record EvolutionAudioPayload(
    string? Base64Audio,
    string MimeType,
    int? DurationSeconds);

internal sealed class TenantAiMonthlyUsageState
{
    public int RequestsCount { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public int TotalTokens { get; set; }
    public string? LastProvider { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>
/// Helpers modulares para segurança de webhooks Evolution API, envio real de mídia (fotos de produtos),
/// download e transcrição de áudios recebidos via IA (Gemini/OpenAI) e controle de consumo por empresa.
/// </summary>
public static class PitakoWhatsAppMediaAndSecurityHelper
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly string EphemeralProcessWebhookKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private static readonly HttpClient DefaultSharedHttp = PitakoUriSafetyValidator.CreateSsrfSafeHttpClient(TimeSpan.FromSeconds(30), allowLocalAddresses: false);
    private static readonly HttpClient DefaultBridgeHttp = PitakoUriSafetyValidator.CreateSsrfSafeHttpClient(TimeSpan.FromSeconds(75), allowLocalAddresses: true, allowPrivateDockerNetworks: true);

    private static HttpClient? _overrideSharedHttp;
    private static HttpClient? _overrideBridgeHttp;

    private static readonly ConcurrentDictionary<Guid, Queue<DateTimeOffset>> AiRateWindows = new();

    /// <summary>
    /// Permite injeção determinística de handlers HTTP em testes automatizados sem alterar código de produção.
    /// </summary>
    public static void SetHttpClientsForTesting(HttpClient? sharedHttp, HttpClient? bridgeHttp)
    {
        _overrideSharedHttp = sharedHttp;
        _overrideBridgeHttp = bridgeHttp;
    }

    internal static HttpClient GetSharedHttp() => _overrideSharedHttp ?? DefaultSharedHttp;
    internal static HttpClient GetBridgeHttp() => _overrideBridgeHttp ?? DefaultBridgeHttp;

    public static string ComputeEvolutionWebhookSecret(IConfiguration? configuration, Guid tenantId, string? slug)
    {
        var candidates = new[]
        {
            configuration?["Security:DataEncryptionPassphrase"],
            configuration?["DATA_ENCRYPTION_PASSPHRASE"],
            Environment.GetEnvironmentVariable("DATA_ENCRYPTION_PASSPHRASE"),
            EphemeralProcessWebhookKey
        };
        var passphrase = candidates.First(c => !string.IsNullOrWhiteSpace(c))!.Trim();

        var keyBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"pitako-wa-wh:{passphrase}"));
        var message = $"{tenantId:N}:{(slug ?? string.Empty).Trim().ToLowerInvariant()}";
        using var hmac = new HMACSHA256(keyBytes);
        var mac = hmac.ComputeHash(Encoding.UTF8.GetBytes(message));
        return Convert.ToHexString(mac[..16]).ToLowerInvariant();
    }

    internal static bool VerifyEvolutionWebhookSecret(
        HttpContext http,
        IConfiguration? configuration,
        Guid tenantId,
        string? slug,
        string? configuredBridgeApiKey,
        bool isSharedGlobalBridge = false)
    {
        var expectedSecret = ComputeEvolutionWebhookSecret(configuration, tenantId, slug);

        var headerSecret = http.Request.Headers["X-Webhook-Secret"].FirstOrDefault()?.Trim();
        if (!string.IsNullOrEmpty(headerSecret) && FixedTimeEqualsAscii(headerSecret, expectedSecret))
            return true;

        // Nunca aceita a apikey compartilhada da bridge global como autenticação de um tenant específico.
        if (!isSharedGlobalBridge)
        {
            var apiKeyHeader = http.Request.Headers["apikey"].FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(configuredBridgeApiKey) &&
                !string.IsNullOrEmpty(apiKeyHeader) &&
                FixedTimeEqualsAscii(apiKeyHeader, configuredBridgeApiKey.Trim()))
            {
                return true;
            }
        }

        return false;
    }

    private static bool FixedTimeEqualsAscii(string a, string b)
    {
        var aBytes = Encoding.UTF8.GetBytes(a);
        var bBytes = Encoding.UTF8.GetBytes(b);
        return aBytes.Length == bBytes.Length && CryptographicOperations.FixedTimeEquals(aBytes, bBytes);
    }

    internal static bool TryConsumeAiRateSlot(Guid tenantId, DateTimeOffset utcNow, int maxPerMinute = 60)
    {
        var q = AiRateWindows.GetOrAdd(tenantId, _ => new Queue<DateTimeOffset>());
        var cutoff = utcNow.AddMinutes(-1);
        lock (q)
        {
            while (q.Count > 0 && q.Peek() < cutoff)
                q.Dequeue();

            if (q.Count >= maxPerMinute)
                return false;

            q.Enqueue(utcNow);
            return true;
        }
    }

    internal static async Task RecordAiUsageAsync(
        IGlobalSettingRepository? repo,
        Guid tenantId,
        int promptTokens,
        int completionTokens,
        string providerLabel,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        if (repo is null || tenantId == Guid.Empty)
            return;

        try
        {
            var key = $"wa_ai_usage:{tenantId:N}:{utcNow:yyyyMM}";
            var existing = await repo.FindByKeyAsync(key, ct);
            var state = new TenantAiMonthlyUsageState();
            if (existing is not null && !string.IsNullOrWhiteSpace(existing.Value))
            {
                try { state = JsonSerializer.Deserialize<TenantAiMonthlyUsageState>(existing.Value, JsonOpts) ?? new(); }
                catch { state = new(); }
            }

            state.RequestsCount += 1;
            state.PromptTokens += Math.Max(0, promptTokens);
            state.CompletionTokens += Math.Max(0, completionTokens);
            state.TotalTokens += Math.Max(0, promptTokens + completionTokens);
            state.LastProvider = providerLabel;
            state.UpdatedAtUtc = utcNow;

            var json = JsonSerializer.Serialize(state, JsonOpts);
            if (existing is null)
            {
                var created = new GlobalPlatformSetting(Guid.NewGuid(), key, json, $"Consumo IA WhatsApp {tenantId:N} ({utcNow:yyyy-MM})", true);
                created.SetCreatedAudit(utcNow);
                await repo.AddAsync(created, ct);
            }
            else
            {
                existing.UpdateValue(json);
            }
            await repo.SaveChangesAsync(ct);
        }
        catch
        {
            // telemetria não-bloqueante
        }
    }

    internal static async Task<ResolvedProductMedia?> ResolveRealProductImageAsync(
        Product product,
        Guid tenantId,
        IGlobalSettingRepository settingRepo,
        CancellationToken ct)
    {
        var orderedUrls = product.Images
            .OrderByDescending(i => i.IsPrimary)
            .ThenBy(i => i.DisplayOrder)
            .Select(i => i.ImageUrl)
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .ToList();

        foreach (var rawUrl in orderedUrls)
        {
            var resolved = await ResolveRealImageUrlAsync(rawUrl.Trim(), product.Name, tenantId, settingRepo, ct);
            if (resolved is not null)
                return resolved;
        }
        return null;
    }

    internal static async Task<ResolvedProductMedia?> ResolveRealImageUrlAsync(
        string imageUrl,
        string displayName,
        Guid tenantId,
        IGlobalSettingRepository settingRepo,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
            return null;

        var safeFileBase = SlugifyFilePart(displayName);

        // 1. Uploaded image stored in GlobalSettings chunks (/api/v1/public/media/{mediaId})
        const string mediaMarker = "/api/v1/public/media/";
        var mediaIdx = imageUrl.IndexOf(mediaMarker, StringComparison.OrdinalIgnoreCase);
        if (mediaIdx >= 0)
        {
            var mediaId = imageUrl[(mediaIdx + mediaMarker.Length)..].Split('?', '#')[0].Trim();
            if (mediaId.StartsWith($"m{tenantId:N}"[..9], StringComparison.OrdinalIgnoreCase))
            {
                var meta = await settingRepo.FindByKeyAsync($"media:{mediaId}:meta", ct);
                if (meta is not null && !string.IsNullOrWhiteSpace(meta.Value))
                {
                    var parts = meta.Value.Split('|');
                    if (parts.Length == 2 && int.TryParse(parts[1], out var chunkCount) && chunkCount > 0)
                    {
                        var contentType = parts[0].Trim();
                        if (contentType.Contains("svg", StringComparison.OrdinalIgnoreCase))
                            return null; // SVG sintético não deve ser enviado como foto de produto no WhatsApp

                        var sb = new StringBuilder();
                        for (var i = 0; i < chunkCount; i++)
                        {
                            var chunk = await settingRepo.FindByKeyAsync($"media:{mediaId}:c{i}", ct);
                            if (chunk is null) return null;
                            sb.Append(chunk.Value);
                        }
                        var ext = ExtensionForMime(contentType);
                        return new ResolvedProductMedia(sb.ToString(), contentType, $"{safeFileBase}.{ext}", "DatabaseMediaChunk");
                    }
                }
            }
            return null;
        }

        // 2. Direct base64 data URI (non-SVG)
        if (imageUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            var commaIdx = imageUrl.IndexOf(',');
            if (commaIdx > 11)
            {
                var header = imageUrl[5..commaIdx];
                var mime = header.Split(';')[0].Trim().ToLowerInvariant();
                if (!mime.Contains("svg", StringComparison.Ordinal) && header.Contains("base64", StringComparison.OrdinalIgnoreCase))
                {
                    var b64 = imageUrl[(commaIdx + 1)..].Trim();
                    if (!string.IsNullOrWhiteSpace(b64))
                        return new ResolvedProductMedia(b64, mime, $"{safeFileBase}.{ExtensionForMime(mime)}", "DataUri");
                }
            }
            return null;
        }

        // 3. Static local asset inside web/public or api/wwwroot (png/jpg/webp only)
        if (imageUrl.StartsWith("/store-assets/", StringComparison.OrdinalIgnoreCase) ||
            imageUrl.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase))
        {
            var localPath = TryLocateStaticAssetPath(imageUrl);
            if (localPath is not null)
            {
                var ext = Path.GetExtension(localPath).ToLowerInvariant();
                var mime = ext switch
                {
                    ".png" => "image/png",
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".webp" => "image/webp",
                    _ => null
                };
                if (mime is not null)
                {
                    var bytes = await File.ReadAllBytesAsync(localPath, ct);
                    if (bytes.Length > 0)
                        return new ResolvedProductMedia(Convert.ToBase64String(bytes), mime, $"{safeFileBase}{ext}", "LocalAsset");
                }
            }
            return null;
        }

        // 4. External HTTPS/HTTP real URL (skipping dynamic /api/v1/public/media/.../asset SVG route)
        if ((imageUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
             imageUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) &&
            !imageUrl.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) &&
            !imageUrl.Contains("/asset", StringComparison.OrdinalIgnoreCase))
        {
            var lowerPath = imageUrl.Split('?')[0].ToLowerInvariant();
            var mime = lowerPath.EndsWith(".png") ? "image/png"
                : lowerPath.EndsWith(".webp") ? "image/webp"
                : "image/jpeg";
            var ext = ExtensionForMime(mime);
            return new ResolvedProductMedia(imageUrl, mime, $"{safeFileBase}.{ext}", "ExternalUrl");
        }

        return null;
    }

    public static async Task<(bool Sent, string? Detail)> SendEvolutionMediaAsync(
        string bridgeUrl,
        string apiKey,
        string instanceName,
        string phoneOrJid,
        string mediaBase64OrUrl,
        string mimeType,
        string fileName,
        string? caption,
        CancellationToken ct)
    {
        try
        {
            if (mediaBase64OrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                mediaBase64OrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (!PitakoUriSafetyValidator.TryValidateExternalHttpUri(mediaBase64OrUrl, allowLocalAddresses: false, out _, out var ssrfErr))
                    return (false, ssrfErr ?? "URL de mídia externa bloqueada por política anti-SSRF.");
            }

            var targetNumber = NormalizeEvolutionTarget(phoneOrJid);
            using var req = new HttpRequestMessage(
                HttpMethod.Post,
                $"{bridgeUrl.TrimEnd('/')}/message/sendMedia/{Uri.EscapeDataString(instanceName)}");
            req.Headers.TryAddWithoutValidation("apikey", apiKey);
            var payload = new
            {
                number = targetNumber,
                mediatype = "image",
                mimetype = mimeType,
                caption = caption ?? string.Empty,
                media = mediaBase64OrUrl,
                fileName
            };
            req.Content = new StringContent(JsonSerializer.Serialize(payload, JsonOpts), Encoding.UTF8, "application/json");
            using var resp = await GetBridgeHttp().SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
                return (true, "Mídia enviada via Bridge WhatsApp");

            var err = await resp.Content.ReadAsStringAsync(ct);
            return (false, $"Bridge Media HTTP {(int)resp.StatusCode}: {(err.Length > 150 ? err[..150] : err)}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    internal static EvolutionAudioPayload? TryExtractAudioMetadata(JsonElement dataEl)
    {
        if (!dataEl.TryGetProperty("message", out var msgEl) || msgEl.ValueKind != JsonValueKind.Object)
            return null;

        if (msgEl.TryGetProperty("ephemeralMessage", out var ep) && ep.TryGetProperty("message", out var epInner) && epInner.ValueKind == JsonValueKind.Object)
            msgEl = epInner;
        else if (msgEl.TryGetProperty("viewOnceMessage", out var vo) && vo.TryGetProperty("message", out var voInner) && voInner.ValueKind == JsonValueKind.Object)
            msgEl = voInner;

        if (!msgEl.TryGetProperty("audioMessage", out var audioEl) || audioEl.ValueKind != JsonValueKind.Object)
            return null;

        var rawMime = audioEl.TryGetProperty("mimetype", out var mEl) ? (mEl.GetString() ?? "audio/ogg") : "audio/ogg";
        var baseMime = rawMime.Split(';')[0].Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(baseMime))
            baseMime = "audio/ogg";

        int? seconds = audioEl.TryGetProperty("seconds", out var secEl) && secEl.ValueKind == JsonValueKind.Number && secEl.TryGetInt32(out var sVal)
            ? sVal
            : null;

        string? inlineB64 = null;
        if (msgEl.TryGetProperty("base64", out var b64Msg) && b64Msg.ValueKind == JsonValueKind.String)
            inlineB64 = b64Msg.GetString();
        else if (dataEl.TryGetProperty("base64", out var b64Data) && b64Data.ValueKind == JsonValueKind.String)
            inlineB64 = b64Data.GetString();

        return new EvolutionAudioPayload(inlineB64, baseMime, seconds);
    }

    internal static async Task<(bool Ok, string? Base64Audio, string MimeType, string? Error)> DownloadEvolutionAudioBase64Async(
        string? bridgeUrl,
        string? bridgeApiKey,
        string? instanceName,
        JsonElement dataEl,
        EvolutionAudioPayload audioMeta,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(audioMeta.Base64Audio))
            return (true, StripDataUriPrefix(audioMeta.Base64Audio), audioMeta.MimeType, null);

        if (string.IsNullOrWhiteSpace(bridgeUrl) || string.IsNullOrWhiteSpace(bridgeApiKey) || string.IsNullOrWhiteSpace(instanceName))
            return (false, null, audioMeta.MimeType, "Bridge WhatsApp não configurada para baixar mídia de áudio.");

        try
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Post,
                $"{bridgeUrl.TrimEnd('/')}/chat/getBase64FromMediaMessage/{Uri.EscapeDataString(instanceName)}");
            req.Headers.TryAddWithoutValidation("apikey", bridgeApiKey);

            var bodyObj = new { message = dataEl, convertToMp4 = false };
            req.Content = new StringContent(JsonSerializer.Serialize(bodyObj, JsonOpts), Encoding.UTF8, "application/json");
            using var resp = await GetBridgeHttp().SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return (false, null, audioMeta.MimeType, $"Falha ao baixar áudio da Bridge (HTTP {(int)resp.StatusCode}).");

            var rawBody = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(rawBody);
            string? b64 = null;
            if (doc.RootElement.TryGetProperty("base64", out var bEl)) b64 = bEl.GetString();
            else if (doc.RootElement.TryGetProperty("data", out var dEl) && dEl.TryGetProperty("base64", out var dbEl)) b64 = dbEl.GetString();

            if (string.IsNullOrWhiteSpace(b64))
                return (false, null, audioMeta.MimeType, "Resposta da Bridge não retornou conteúdo base64 de áudio.");

            var mime = doc.RootElement.TryGetProperty("mimetype", out var rmEl)
                ? (rmEl.GetString()?.Split(';')[0].Trim().ToLowerInvariant() ?? audioMeta.MimeType)
                : audioMeta.MimeType;

            return (true, StripDataUriPrefix(b64), mime, null);
        }
        catch (Exception ex)
        {
            return (false, null, audioMeta.MimeType, ex.Message);
        }
    }

    internal static async Task<(bool Ok, string? Transcript, string? Error)> TranscribeAudioWithAiAsync(
        string? apiKey,
        string base64Audio,
        string mimeType,
        IGlobalSettingRepository? settingRepo,
        Guid tenantId,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return (false, null, "Chave de IA não configurada para transcrição de áudio.");
        if (string.IsNullOrWhiteSpace(base64Audio))
            return (false, null, "Conteúdo de áudio vazio.");
        if (!TryConsumeAiRateSlot(tenantId, utcNow))
            return (false, null, "Limite momentâneo de requisições de IA atingido.");

        var cleanKey = apiKey.Trim();
        var cleanMime = string.IsNullOrWhiteSpace(mimeType) ? "audio/ogg" : mimeType.Split(';')[0].Trim().ToLowerInvariant();
        var primaryProvider = ResolveExternalAiProviderCandidates(cleanKey)[0];

        try
        {
            if (primaryProvider.Kind is ExternalAiProviderKind.OpenAi or ExternalAiProviderKind.Groq)
            {
                byte[] audioBytes;
                try { audioBytes = Convert.FromBase64String(StripDataUriPrefix(base64Audio)); }
                catch { return (false, null, "Áudio base64 inválido."); }

                using var form = new MultipartFormDataContent();
                var fileContent = new ByteArrayContent(audioBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue(cleanMime);
                var ext = cleanMime.Contains("mpeg") || cleanMime.Contains("mp3") ? "mp3"
                    : cleanMime.Contains("mp4") || cleanMime.Contains("m4a") ? "m4a"
                    : cleanMime.Contains("wav") ? "wav"
                    : "ogg";
                form.Add(fileContent, "file", $"audio.{ext}");
                var isGroq = primaryProvider.Kind == ExternalAiProviderKind.Groq;
                form.Add(new StringContent(isGroq ? "whisper-large-v3-turbo" : "whisper-1"), "model");
                form.Add(new StringContent("pt"), "language");

                var whisperUrl = isGroq
                    ? "https://api.groq.com/openai/v1/audio/transcriptions"
                    : "https://api.openai.com/v1/audio/transcriptions";
                using var req = new HttpRequestMessage(HttpMethod.Post, whisperUrl);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cleanKey);
                req.Content = form;

                using var resp = await GetSharedHttp().SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode)
                    return (false, null, $"{primaryProvider.DisplayName} Whisper HTTP {(int)resp.StatusCode}");

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var transcript = doc.RootElement.TryGetProperty("text", out var tEl) ? tEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(transcript))
                    return (false, null, "Transcrição retornou vazia.");

                await RecordAiUsageAsync(settingRepo, tenantId, 0, Math.Max(1, transcript.Length / 4), $"{primaryProvider.DisplayName} Whisper", utcNow, ct);
                return (true, transcript.Trim(), null);
            }
            else if (primaryProvider.Kind != ExternalAiProviderKind.Gemini)
            {
                return (false, null, $"Transcrição de áudio automática suportada com Gemini, OpenAI ou Groq (chave atual: {primaryProvider.DisplayName}).");
            }
            else
            {
                var payloadWithThink = JsonSerializer.Serialize(new
                {
                    contents = new[]
                    {
                        new
                        {
                            role = "user",
                            parts = new object[]
                            {
                                new { text = "Transcreva fielmente em português do Brasil o que o cliente disse neste áudio de WhatsApp. Retorne somente o texto transcrito, sem comentários extras ou invenções." },
                                new { inlineData = new { mimeType = cleanMime, data = StripDataUriPrefix(base64Audio) } }
                            }
                        }
                    },
                    generationConfig = new { temperature = 0.0, maxOutputTokens = 512, thinkingConfig = new { thinkingBudget = 0 } }
                });
                var payloadPlain = JsonSerializer.Serialize(new
                {
                    contents = new[]
                    {
                        new
                        {
                            role = "user",
                            parts = new object[]
                            {
                                new { text = "Transcreva fielmente em português do Brasil o que o cliente disse neste áudio de WhatsApp. Retorne somente o texto transcrito, sem comentários extras ou invenções." },
                                new { inlineData = new { mimeType = cleanMime, data = StripDataUriPrefix(base64Audio) } }
                            }
                        }
                    },
                    generationConfig = new { temperature = 0.0, maxOutputTokens = 512 }
                });

                string? lastErr = null;
                foreach (var modelId in GetGeminiCandidateModels(cleanKey))
                {
                    var preferThinkingZero = ShouldUseThinkingBudgetZero(modelId);
                    foreach (var url in BuildGeminiGenerateContentUrls(cleanKey, modelId))
                    {
                        using var req = CreateGeminiPostRequest(url, cleanKey, preferThinkingZero ? payloadWithThink : payloadPlain);

                        using var resp = await GetSharedHttp().SendAsync(req, ct);
                        var activeResp = resp;
                        HttpResponseMessage? retryResp = null;

                        if (preferThinkingZero && resp.StatusCode == System.Net.HttpStatusCode.BadRequest)
                        {
                            using var reqRetry = CreateGeminiPostRequest(url, cleanKey, payloadPlain);
                            retryResp = await GetSharedHttp().SendAsync(reqRetry, ct);
                            activeResp = retryResp;
                        }

                        try
                        {
                            if (!activeResp.IsSuccessStatusCode)
                            {
                                lastErr = $"Gemini Audio HTTP {(int)activeResp.StatusCode}";
                                if (ShouldFallbackGeminiStatus(activeResp.StatusCode))
                                    continue;

                                return (false, null, lastErr);
                            }

                            using var doc = JsonDocument.Parse(await activeResp.Content.ReadAsStringAsync(ct));
                            if (doc.RootElement.TryGetProperty("candidates", out var cands) &&
                                cands.ValueKind == JsonValueKind.Array &&
                                cands.GetArrayLength() > 0 &&
                                cands[0].TryGetProperty("content", out var contentEl) &&
                                contentEl.TryGetProperty("parts", out var partsEl) &&
                                partsEl.ValueKind == JsonValueKind.Array &&
                                partsEl.GetArrayLength() > 0 &&
                                partsEl[0].TryGetProperty("text", out var textEl))
                            {
                                var transcript = textEl.GetString();
                                if (!string.IsNullOrWhiteSpace(transcript))
                                {
                                    var (pt, ctok) = ExtractGeminiUsageTokens(doc.RootElement);
                                    await RecordAiUsageAsync(settingRepo, tenantId, pt, ctok, $"Gemini Audio ({modelId})", utcNow, ct);
                                    return (true, transcript.Trim(), null);
                                }
                            }
                        }
                        finally
                        {
                            retryResp?.Dispose();
                        }
                    }
                }
                return (false, null, lastErr ?? "Gemini não retornou transcrição para o áudio.");
            }
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    internal enum ExternalAiProviderKind
    {
        Gemini,
        OpenAi,
        Groq,
        OpenRouter,
        AnthropicClaude,
        XAiGrok,
        DeepSeek
    }

    internal sealed record ExternalAiEndpointSpec(
        ExternalAiProviderKind Kind,
        string DisplayName,
        string ChatCompletionsUrl,
        string[] CandidateModels);

    internal static ExternalAiEndpointSpec[] ResolveExternalAiProviderCandidates(string? apiKey)
    {
        var clean = (apiKey ?? string.Empty).Trim();
        if (clean.StartsWith("sk-ant-", StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                new(ExternalAiProviderKind.AnthropicClaude, "Anthropic Claude", "https://api.anthropic.com/v1/messages",
                    ["claude-haiku-4-5", "claude-3-5-haiku-latest", "claude-3-5-sonnet-latest"])
            ];
        }
        if (clean.StartsWith("sk-or-", StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                new(ExternalAiProviderKind.OpenRouter, "OpenRouter", "https://openrouter.ai/api/v1/chat/completions",
                    ["openai/gpt-4o-mini", "google/gemini-2.5-flash", "meta-llama/llama-3.3-70b-instruct:free"])
            ];
        }
        if (clean.StartsWith("gsk_", StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                new(ExternalAiProviderKind.Groq, "Groq", "https://api.groq.com/openai/v1/chat/completions",
                    ["llama-3.3-70b-versatile", "openai/gpt-oss-120b", "llama-3.1-8b-instant"])
            ];
        }
        if (clean.StartsWith("xai-", StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                new(ExternalAiProviderKind.XAiGrok, "xAI Grok", "https://api.x.ai/v1/chat/completions",
                    ["grok-3-mini", "grok-2-latest"])
            ];
        }
        if (clean.StartsWith("sk-", StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                new(ExternalAiProviderKind.OpenAi, "OpenAI ChatGPT", "https://api.openai.com/v1/chat/completions",
                    ["gpt-4o-mini", "gpt-4.1-mini"]),
                new(ExternalAiProviderKind.DeepSeek, "DeepSeek", "https://api.deepseek.com/chat/completions",
                    ["deepseek-chat"])
            ];
        }
        return
        [
            new(ExternalAiProviderKind.Gemini, "Google Gemini", string.Empty, GetGeminiCandidateModels(clean))
        ];
    }

    internal static HttpRequestMessage CreateOpenAiCompatibleChatRequest(
        ExternalAiEndpointSpec spec,
        string apiKey,
        string jsonPayload)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, spec.ChatCompletionsUrl);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        if (spec.Kind == ExternalAiProviderKind.OpenRouter)
        {
            req.Headers.TryAddWithoutValidation("HTTP-Referer", "https://projeto-pitako.vercel.app");
            req.Headers.TryAddWithoutValidation("X-Title", "PITAKO");
        }
        req.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
        return req;
    }

    internal static bool IsVertexExpressKey(string? apiKey) =>
        !string.IsNullOrWhiteSpace(apiKey) && apiKey.Trim().StartsWith("AQ.", StringComparison.OrdinalIgnoreCase);

    internal static string BuildGeminiGenerateContentUrl(string apiKey, string modelId)
    {
        var cleanKey = apiKey.Trim();
        return IsVertexExpressKey(cleanKey)
            ? $"https://aiplatform.googleapis.com/v1/publishers/google/models/{modelId}:generateContent?key={Uri.EscapeDataString(cleanKey)}"
            : $"https://generativelanguage.googleapis.com/v1beta/models/{modelId}:generateContent";
    }

    internal static string[] BuildGeminiGenerateContentUrls(string apiKey, string modelId)
    {
        var cleanKey = apiKey.Trim();
        var aiStudioHeaderUrl = $"https://generativelanguage.googleapis.com/v1beta/models/{modelId}:generateContent";
        if (IsVertexExpressKey(cleanKey))
        {
            var aiStudioFallbackUrl = $"https://generativelanguage.googleapis.com/v1beta/models/{modelId}:generateContent?key={Uri.EscapeDataString(cleanKey)}";
            var vertexExpressUrl = $"https://aiplatform.googleapis.com/v1/publishers/google/models/{modelId}:generateContent?key={Uri.EscapeDataString(cleanKey)}";
            return [vertexExpressUrl, aiStudioFallbackUrl];
        }
        return [aiStudioHeaderUrl];
    }

    internal static HttpRequestMessage CreateGeminiPostRequest(string url, string apiKey, string jsonPayload)
    {
        var cleanKey = apiKey.Trim();
        var req = new HttpRequestMessage(HttpMethod.Post, url);
        // Google AI Studio rejeita chaves AQ.* no header x-goog-api-key (HTTP 401 ACCESS_TOKEN_TYPE_UNSUPPORTED);
        // nesses casos a chave segue apenas via query parameter ?key=...
        if (!IsVertexExpressKey(cleanKey) || url.Contains("aiplatform.googleapis.com", StringComparison.OrdinalIgnoreCase))
            req.Headers.TryAddWithoutValidation("x-goog-api-key", cleanKey);
        req.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
        return req;
    }

    internal static bool ShouldUseThinkingBudgetZero(string modelId) =>
        !string.IsNullOrWhiteSpace(modelId) &&
        !modelId.StartsWith("gemini-3", StringComparison.OrdinalIgnoreCase);

    internal static bool ShouldFallbackGeminiStatus(System.Net.HttpStatusCode statusCode) =>
        statusCode is System.Net.HttpStatusCode.Unauthorized
            or System.Net.HttpStatusCode.Forbidden
            or System.Net.HttpStatusCode.NotFound
            or System.Net.HttpStatusCode.BadRequest
            or System.Net.HttpStatusCode.TooManyRequests
            or System.Net.HttpStatusCode.ServiceUnavailable;

    internal static string ExtractGeminiErrorReason(string? errBody)
    {
        if (string.IsNullOrWhiteSpace(errBody))
            return string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(errBody);
            if (doc.RootElement.TryGetProperty("error", out var errEl))
            {
                if (errEl.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
                {
                    foreach (var d in details.EnumerateArray())
                    {
                        if (d.TryGetProperty("reason", out var r) && !string.IsNullOrWhiteSpace(r.GetString()))
                            return r.GetString()!;
                    }
                }
                if (errEl.TryGetProperty("status", out var st) && !string.IsNullOrWhiteSpace(st.GetString()))
                    return st.GetString()!;
            }
        }
        catch { }
        return string.Empty;
    }

    internal static string[] GetGeminiCandidateModels(string apiKey) =>
        IsVertexExpressKey(apiKey)
            ? ["gemini-3.5-flash-lite", "gemini-2.5-flash", "gemini-2.5-flash-lite", "gemini-3-flash-preview", "gemini-3.1-flash-lite-preview"]
            : ["gemini-3.5-flash-lite", "gemini-2.5-flash", "gemini-3-flash-preview", "gemini-3.1-flash-lite-preview", "gemini-flash-latest"];

    internal static (int PromptTokens, int CompletionTokens) ExtractGeminiUsageTokens(JsonElement root)
    {
        if (!root.TryGetProperty("usageMetadata", out var meta))
            return (0, 0);
        var pt = meta.TryGetProperty("promptTokenCount", out var pEl) && pEl.TryGetInt32(out var pVal) ? pVal : 0;
        var ct = meta.TryGetProperty("candidatesTokenCount", out var cEl) && cEl.TryGetInt32(out var cVal) ? cVal : 0;
        return (pt, ct);
    }

    internal static (int PromptTokens, int CompletionTokens) ExtractOpenAiUsageTokens(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage))
            return (0, 0);
        var pt = usage.TryGetProperty("prompt_tokens", out var pEl) && pEl.TryGetInt32(out var pVal) ? pVal : 0;
        var ct = usage.TryGetProperty("completion_tokens", out var cEl) && cEl.TryGetInt32(out var cVal) ? cVal : 0;
        return (pt, ct);
    }

    private static string NormalizeEvolutionTarget(string phoneOrJid)
    {
        var rawTarget = (phoneOrJid ?? string.Empty).Trim();
        if (rawTarget.Contains('@', StringComparison.Ordinal))
            return rawTarget;
        var digits = new string(rawTarget.Where(char.IsDigit).ToArray());
        if (!digits.StartsWith("55", StringComparison.Ordinal) && digits.Length <= 11)
            digits = "55" + digits;
        return digits;
    }

    private static string StripDataUriPrefix(string value)
    {
        var idx = value.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
        return idx >= 0 ? value[(idx + 7)..].Trim() : value.Trim();
    }

    private static string ExtensionForMime(string mime) => mime.ToLowerInvariant() switch
    {
        "image/png" => "png",
        "image/webp" => "webp",
        _ => "jpg"
    };

    private static string SlugifyFilePart(string input)
    {
        var clean = new string((input ?? "produto").Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        return string.IsNullOrWhiteSpace(clean) ? "produto" : (clean.Length > 40 ? clean[..40] : clean);
    }

    private static string? TryLocateStaticAssetPath(string urlPath)
    {
        var relative = urlPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        if (relative.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            return null;

        static string? SafeCombine(string rootDir, string rel)
        {
            var fullRoot = Path.GetFullPath(rootDir);
            if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
                fullRoot += Path.DirectorySeparatorChar;
            var candidate = Path.GetFullPath(Path.Combine(fullRoot, rel));
            return candidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate)
                ? candidate
                : null;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            var webPublic = SafeCombine(Path.Combine(dir.FullName, "src", "Web", "pitako-web", "public"), relative);
            if (webPublic is not null)
                return webPublic;

            var apiWww = SafeCombine(Path.Combine(dir.FullName, "wwwroot"), relative);
            if (apiWww is not null)
                return apiWww;
        }

        var cwdPublicDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "Web", "pitako-web", "public"));
        return SafeCombine(cwdPublicDir, relative);
    }
}
