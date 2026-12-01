using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pitako.Api.Security;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.SharedKernel.Time;

namespace Pitako.Api.Services;

public sealed record EmailSmtpSettingsDto(
    string Host,
    int Port,
    bool UseSsl,
    string Username,
    string Password,
    string FromEmail,
    string FromName,
    string PublicWebBaseUrl,
    string? ProviderMode = null,
    string? HttpApiKeyOrUrl = null);

public sealed record EmailOutboxEntry(
    Guid Id,
    DateTimeOffset SentAtUtc,
    string ToEmail,
    string Subject,
    string BodyText,
    string Kind,
    string DeliveryStatus,
    string? ErrorDetail = null);

public sealed class PitakoEmailService(
    IGlobalSettingRepository settingRepo,
    IConfiguration configuration,
    IWhatsAppSecretProtector secretProtector,
    IHostEnvironment hostEnvironment,
    IClock clock,
    ILogger<PitakoEmailService> logger)
{
    private const string EncryptedPrefix = "pitako-enc:";
    public const string SmtpSettingKey = "email:smtp";
    public const string OutboxSettingKey = "email:outbox";

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static bool IsSentStatus(string? status) =>
        !string.IsNullOrWhiteSpace(status) && status.StartsWith("Sent", StringComparison.OrdinalIgnoreCase);

    public static string ResolveEffectiveProviderMode(EmailSmtpSettingsDto cfg)
    {
        var rawMode = (cfg.ProviderMode ?? string.Empty).Trim();
        var secret = (cfg.HttpApiKeyOrUrl ?? string.Empty).Trim();
        if (rawMode.Equals("Webhook", StringComparison.OrdinalIgnoreCase) ||
            secret.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            secret.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return "Webhook";
        if (rawMode.Equals("Brevo", StringComparison.OrdinalIgnoreCase) ||
            secret.StartsWith("xkeysib-", StringComparison.OrdinalIgnoreCase))
            return "Brevo";
        if (rawMode.Equals("Resend", StringComparison.OrdinalIgnoreCase) ||
            secret.StartsWith("re_", StringComparison.OrdinalIgnoreCase))
            return "Resend";
        return string.IsNullOrWhiteSpace(rawMode) ? "Smtp" : rawMode;
    }

    public async Task<EmailSmtpSettingsDto> GetSettingsAsync(CancellationToken ct = default)
    {
        var saved = await settingRepo.FindByKeyAsync(SmtpSettingKey, ct);
        if (saved is not null && !string.IsNullOrWhiteSpace(saved.Value))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<EmailSmtpSettingsDto>(saved.Value, JsonOpts);
                if (parsed is not null)
                {
                    return parsed with
                    {
                        Password = UnprotectIfEncrypted(parsed.Password),
                        HttpApiKeyOrUrl = UnprotectIfEncrypted(parsed.HttpApiKeyOrUrl ?? string.Empty)
                    };
                }
            }
            catch
            {
                // fallback to config
            }
        }

        return new EmailSmtpSettingsDto(
            Host: configuration["Smtp:Host"] ?? string.Empty,
            Port: int.TryParse(configuration["Smtp:Port"], out var p) ? p : 587,
            UseSsl: !bool.TryParse(configuration["Smtp:UseSsl"], out var ssl) || ssl,
            Username: configuration["Smtp:Username"] ?? string.Empty,
            Password: configuration["Smtp:Password"] ?? string.Empty,
            FromEmail: configuration["Smtp:FromEmail"] ?? "noreply@pitako.com.br",
            FromName: configuration["Smtp:FromName"] ?? "Plataforma PITAKO",
            PublicWebBaseUrl: configuration["Smtp:PublicWebBaseUrl"] ?? "http://localhost:3000");
    }

    public static string NormalizeSmtpPassword(string? host, string? password)
    {
        var raw = (password ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        var isGmail = (host ?? string.Empty).Contains("gmail", StringComparison.OrdinalIgnoreCase);
        var noSpaces = raw.Replace(" ", string.Empty, StringComparison.Ordinal);
        // Google App Passwords are 16 letters shown in 4x4 space-separated groups (e.g. "abcd efgh ijkl mnop")
        if (isGmail || (raw.Contains(' ') && noSpaces.Length == 16 && noSpaces.All(char.IsLetterOrDigit)))
            return noSpaces;

        return raw;
    }

    public static string ResolveEffectiveFromEmail(EmailSmtpSettingsDto cfg)
    {
        var from = (cfg.FromEmail ?? string.Empty).Trim();
        var user = (cfg.Username ?? string.Empty).Trim();
        var isGmail = (cfg.Host ?? string.Empty).Contains("gmail", StringComparison.OrdinalIgnoreCase);
        if (isGmail && !string.IsNullOrWhiteSpace(user) &&
            (string.IsNullOrWhiteSpace(from) ||
             from.Equals("noreply@pitako.com.br", StringComparison.OrdinalIgnoreCase)))
        {
            return user;
        }
        return string.IsNullOrWhiteSpace(from) ? (string.IsNullOrWhiteSpace(user) ? "noreply@pitako.com.br" : user) : from;
    }

    public async Task SaveSettingsAsync(EmailSmtpSettingsDto settings, Guid? updatedByUserId, CancellationToken ct = default)
    {
        var cleanHost = (settings.Host ?? string.Empty).Trim();
        var cleanPass = NormalizeSmtpPassword(cleanHost, settings.Password);
        var cleanHttp = (settings.HttpApiKeyOrUrl ?? string.Empty).Trim();
        var normalized = settings with
        {
            Host = cleanHost,
            Port = settings.Port > 0 ? settings.Port : 587,
            Username = (settings.Username ?? string.Empty).Trim(),
            Password = ProtectIfNonEmpty(cleanPass),
            FromEmail = string.IsNullOrWhiteSpace(settings.FromEmail) ? "noreply@pitako.com.br" : settings.FromEmail.Trim(),
            FromName = string.IsNullOrWhiteSpace(settings.FromName) ? "Plataforma PITAKO" : settings.FromName.Trim(),
            PublicWebBaseUrl = string.IsNullOrWhiteSpace(settings.PublicWebBaseUrl)
                ? "http://localhost:3000"
                : settings.PublicWebBaseUrl.Trim().TrimEnd('/'),
            ProviderMode = string.IsNullOrWhiteSpace(settings.ProviderMode) ? "Smtp" : settings.ProviderMode.Trim(),
            HttpApiKeyOrUrl = ProtectIfNonEmpty(cleanHttp)
        };

        var json = JsonSerializer.Serialize(normalized, JsonOpts);
        await UpsertSettingAsync(SmtpSettingKey, json, "Configuração SMTP da Plataforma", clock.UtcNow, ct);
    }

    private async Task UpsertSettingAsync(string key, string value, string description, DateTimeOffset utcNow, CancellationToken ct)
    {
        var existing = await settingRepo.FindByKeyAsync(key, ct);
        if (existing is null)
        {
            var item = new GlobalPlatformSetting(Guid.NewGuid(), key, value, description, false);
            item.SetCreatedAudit(utcNow);
            await settingRepo.AddAsync(item, ct);
        }
        else
        {
            existing.UpdateValue(value);
        }
        await settingRepo.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<EmailOutboxEntry>> ListOutboxAsync(CancellationToken ct = default)
    {
        var saved = await settingRepo.FindByKeyAsync(OutboxSettingKey, ct);
        if (saved is null || string.IsNullOrWhiteSpace(saved.Value))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<EmailOutboxEntry>>(saved.Value, JsonOpts) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public async Task<EmailOutboxEntry> SendAsync(
        string toEmail,
        string subject,
        string bodyText,
        string? bodyHtml = null,
        string kind = "Transactional",
        CancellationToken ct = default)
    {
        var cleanTo = (toEmail ?? string.Empty).Trim();
        var cfg = await GetSettingsAsync(ct);
        var now = clock.UtcNow;

        string status;
        string? errorDetail = null;

        var mode = ResolveEffectiveProviderMode(cfg);
        var httpCred = (cfg.HttpApiKeyOrUrl ?? string.Empty).Trim();
        var effectiveFrom = ResolveEffectiveFromEmail(cfg);
        var fromName = string.IsNullOrWhiteSpace(cfg.FromName) ? "Plataforma PITAKO" : cfg.FromName.Trim();

        if (!string.IsNullOrWhiteSpace(cleanTo) && !string.IsNullOrWhiteSpace(httpCred) && mode is "Webhook" or "Brevo" or "Resend")
        {
            try
            {
                if (mode == "Webhook")
                {
                    var allowLocal = hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Testing");
                    if (!PitakoUriSafetyValidator.TryValidateExternalHttpUri(httpCred, allowLocal, out var safeWebhookUri, out var ssrfErr) || safeWebhookUri is null)
                        throw new InvalidOperationException(ssrfErr ?? "Webhook HTTP inválido.");

                    using var req = new HttpRequestMessage(HttpMethod.Post, safeWebhookUri);
                    req.Content = new StringContent(
                        JsonSerializer.Serialize(new
                        {
                            to = cleanTo,
                            fromEmail = effectiveFrom,
                            fromName,
                            subject,
                            text = bodyText,
                            html = string.IsNullOrWhiteSpace(bodyHtml) ? null : bodyHtml
                        }, JsonOpts),
                        Encoding.UTF8,
                        "application/json");
                    using var resp = await SharedHttp.SendAsync(req, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        status = "SentWebhookHttps";
                    }
                    else
                    {
                        var body = await resp.Content.ReadAsStringAsync(ct);
                        status = "QueuedOutboxFallback";
                        errorDetail = $"Webhook HTTP {(int)resp.StatusCode}: {(body.Length > 140 ? body[..140] : body)}";
                    }
                }
                else if (mode == "Brevo")
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email");
                    req.Headers.TryAddWithoutValidation("api-key", httpCred);
                    req.Content = new StringContent(
                        JsonSerializer.Serialize(new
                        {
                            sender = new { name = fromName, email = effectiveFrom },
                            to = new[] { new { email = cleanTo } },
                            subject,
                            textContent = bodyText,
                            htmlContent = string.IsNullOrWhiteSpace(bodyHtml) ? null : bodyHtml
                        }, JsonOpts),
                        Encoding.UTF8,
                        "application/json");
                    using var resp = await SharedHttp.SendAsync(req, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        status = "SentBrevoHttps";
                    }
                    else
                    {
                        var body = await resp.Content.ReadAsStringAsync(ct);
                        status = "QueuedOutboxFallback";
                        errorDetail = $"Brevo HTTP {(int)resp.StatusCode}: {(body.Length > 140 ? body[..140] : body)}";
                    }
                }
                else
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails");
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {httpCred}");
                    var fromFormatted = string.IsNullOrWhiteSpace(fromName) ? effectiveFrom : $"{fromName} <{effectiveFrom}>";
                    req.Content = new StringContent(
                        JsonSerializer.Serialize(new
                        {
                            from = fromFormatted,
                            to = new[] { cleanTo },
                            subject,
                            text = bodyText,
                            html = string.IsNullOrWhiteSpace(bodyHtml) ? null : bodyHtml
                        }, JsonOpts),
                        Encoding.UTF8,
                        "application/json");
                    using var resp = await SharedHttp.SendAsync(req, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        status = "SentResendHttps";
                    }
                    else
                    {
                        var body = await resp.Content.ReadAsStringAsync(ct);
                        status = "QueuedOutboxFallback";
                        errorDetail = $"Resend HTTP {(int)resp.StatusCode}: {(body.Length > 140 ? body[..140] : body)}";
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha HTTP {Mode} ao enviar e-mail para {Email}", mode, cleanTo);
                status = "QueuedOutboxFallback";
                errorDetail = ex.Message;
            }
        }
        else if (!string.IsNullOrWhiteSpace(cfg.Host) && !string.IsNullOrWhiteSpace(cleanTo))
        {
            try
            {
                var cleanPassword = NormalizeSmtpPassword(cfg.Host, cfg.Password);
                using var message = new MailMessage
                {
                    From = new MailAddress(effectiveFrom, fromName),
                    Subject = subject,
                    Body = string.IsNullOrWhiteSpace(bodyHtml) ? bodyText : bodyHtml,
                    IsBodyHtml = !string.IsNullOrWhiteSpace(bodyHtml)
                };
                if (!string.IsNullOrWhiteSpace(cfg.FromEmail) &&
                    !cfg.FromEmail.Equals(effectiveFrom, StringComparison.OrdinalIgnoreCase) &&
                    !cfg.FromEmail.Equals("noreply@pitako.com.br", StringComparison.OrdinalIgnoreCase))
                {
                    try { message.ReplyToList.Add(new MailAddress(cfg.FromEmail.Trim())); } catch { }
                }
                message.To.Add(cleanTo);

                using var client = new SmtpClient(cfg.Host.Trim(), cfg.Port > 0 ? cfg.Port : 587)
                {
                    EnableSsl = cfg.UseSsl,
                    DeliveryMethod = SmtpDeliveryMethod.Network,
                    Timeout = 15_000
                };

                if (!string.IsNullOrWhiteSpace(cfg.Username))
                {
                    client.UseDefaultCredentials = false;
                    client.Credentials = new NetworkCredential(cfg.Username.Trim(), cleanPassword);
                }

                using var smtpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                smtpCts.CancelAfter(TimeSpan.FromSeconds(15));
                await client.SendMailAsync(message, smtpCts.Token);
                status = "SentSmtp";
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Timeout SMTP ao conectar em {Host}:{Port} (Render Free bloqueia portas 587/465).", cfg.Host, cfg.Port);
                status = "QueuedOutboxFallback";
                errorDetail = $"Timeout na porta {cfg.Port}. O plano Free do Render bloqueia portas SMTP 587/465; selecione envio via HTTPS (Google Apps Script, Brevo ou Resend).";
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha SMTP ao enviar e-mail para {Email}; gravado na caixa de saída.", cleanTo);
                status = "QueuedOutboxFallback";
                errorDetail = ex.InnerException?.Message is { Length: > 0 } inner ? $"{ex.Message} ({inner})" : ex.Message;
            }
        }
        else
        {
            status = "DeliveredToOutbox";
            logger.LogInformation("E-mail [{Kind}] para {Email}: {Subject}", kind, cleanTo, subject);
        }

        // GlobalPlatformSetting.Value has MaxLength(2000) in PostgreSQL: compact outbox so persistence NEVER overflows
        var sanitizedBody = Regex.Replace(bodyText ?? string.Empty, @"([?&]token=)[^&\s]+", "$1[REDACTED]", RegexOptions.IgnoreCase);
        var compactBody = sanitizedBody.Trim();
        if (compactBody.Length > 260) compactBody = compactBody[..257] + "...";
        var compactErr = string.IsNullOrWhiteSpace(errorDetail)
            ? null
            : (errorDetail.Length > 180 ? errorDetail[..177] + "..." : errorDetail);

        var entry = new EmailOutboxEntry(Guid.NewGuid(), now, cleanTo, subject, compactBody, kind, status, compactErr);
        try
        {
            var current = (await ListOutboxAsync(ct)).ToList();
            current.Insert(0, entry);
            if (current.Count > 25)
                current = current.Take(25).ToList();

            var serialized = JsonSerializer.Serialize(current, JsonOpts);
            while (serialized.Length > 1900 && current.Count > 1)
            {
                current.RemoveAt(current.Count - 1);
                serialized = JsonSerializer.Serialize(current, JsonOpts);
            }
            if (serialized.Length > 1900)
            {
                var ultraShort = entry with
                {
                    BodyText = compactBody.Length > 120 ? compactBody[..117] + "..." : compactBody,
                    ErrorDetail = compactErr is { Length: > 100 } ? compactErr[..97] + "..." : compactErr
                };
                serialized = JsonSerializer.Serialize(new List<EmailOutboxEntry> { ultraShort }, JsonOpts);
            }

            await UpsertSettingAsync(
                OutboxSettingKey,
                serialized,
                "Histórico de e-mails enviados",
                now,
                ct);
        }
        catch (Exception persistEx)
        {
            logger.LogWarning(persistEx, "Falha não-crítica ao gravar histórico de caixa de saída.");
        }
        return entry;
    }

    public string ResolveWebBaseUrl(EmailSmtpSettingsDto cfg, HttpRequest? req = null)
    {
        if (req is not null)
        {
            var origin = req.Headers.Origin.ToString();
            var safeOrigin = PitakoUriSafetyValidator.ValidateAllowedWebOriginOrNull(origin, configuration, cfg.PublicWebBaseUrl);
            if (!string.IsNullOrWhiteSpace(safeOrigin))
                return safeOrigin;
        }
        return string.IsNullOrWhiteSpace(cfg.PublicWebBaseUrl) ? "http://localhost:3000" : cfg.PublicWebBaseUrl.TrimEnd('/');
    }

    private string ProtectIfNonEmpty(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        if (value.StartsWith(EncryptedPrefix, StringComparison.Ordinal)) return value;
        return EncryptedPrefix + secretProtector.Protect(value);
    }

    private string UnprotectIfEncrypted(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        if (!value.StartsWith(EncryptedPrefix, StringComparison.Ordinal)) return value;
        try
        {
            return secretProtector.Unprotect(value[EncryptedPrefix.Length..]);
        }
        catch
        {
            return string.Empty;
        }
    }
}
