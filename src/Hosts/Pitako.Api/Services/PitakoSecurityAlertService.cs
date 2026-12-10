using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Domain;
using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Security.Infrastructure.Persistence;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.SharedKernel.Time;

namespace Pitako.Api.Services;

public sealed record SecurityAlertRuleSettingsDto(
    bool Enabled,
    bool EmailEnabled,
    string AlertEmailsCsv,
    bool TelegramEnabled,
    string TelegramBotToken,
    string TelegramChatId,
    bool NotifyFirewallEvents,
    bool NotifyAdminChanges,
    bool NotifyLogins,
    int CooldownMinutes,
    bool IncludeTenantFirewallInMaster = true,
    bool IncludeTenantAdminInMaster = false);

public sealed record SecurityAlertRuleViewDto(
    bool Enabled,
    bool EmailEnabled,
    string AlertEmailsCsv,
    bool TelegramEnabled,
    bool HasTelegramBotToken,
    string? TelegramBotTokenMasked,
    string TelegramChatId,
    bool NotifyFirewallEvents,
    bool NotifyAdminChanges,
    bool NotifyLogins,
    int CooldownMinutes,
    bool IncludeTenantFirewallInMaster,
    bool IncludeTenantAdminInMaster);

public sealed record SaveSecurityAlertRulesReq(
    bool Enabled,
    bool EmailEnabled,
    string? AlertEmailsCsv,
    bool TelegramEnabled,
    string? TelegramBotToken,
    string? TelegramChatId,
    bool NotifyFirewallEvents,
    bool NotifyAdminChanges,
    bool NotifyLogins = false,
    int CooldownMinutes = 5,
    bool ClearTelegramBotToken = false,
    bool IncludeTenantFirewallInMaster = true,
    bool IncludeTenantAdminInMaster = false);

public sealed record TestSecurityAlertResultDto(
    bool EmailAttempted,
    bool EmailSent,
    string? EmailDetail,
    bool TelegramAttempted,
    bool TelegramSent,
    string? TelegramDetail);

public sealed partial class PitakoSecurityAlertService(
    IServiceScopeFactory scopeFactory,
    IWhatsAppSecretProtector secretProtector,
    IHostEnvironment hostEnvironment,
    IHostApplicationLifetime appLifetime,
    IClock clock,
    ILogger<PitakoSecurityAlertService> logger) : ISecurityAuditNotificationSink
{
    private const string EncryptedPrefix = "pitako-enc:";
    private const string SaasSettingsKey = "security_alerts:saas";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient TelegramHttp = new() { Timeout = TimeSpan.FromSeconds(8) };

    private readonly ConcurrentDictionary<string, DateTimeOffset> _cooldownTracker = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SecurityAlertRuleSettingsDto> _rulesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, string> _tenantLabelCache = new();
    private volatile bool _cacheWarmed;
    private volatile bool _hasAnyActiveRule;

    public async Task WarmCacheAsync(IServiceProvider sp, CancellationToken ct = default)
    {
        try
        {
            var repo = sp.GetService<IGlobalSettingRepository>();
            if (repo is not null)
            {
                var settings = await repo.ListByPrefixAsync("security_alerts:", ct);
                foreach (var s in settings)
                {
                    if (string.IsNullOrWhiteSpace(s.Value)) continue;
                    try
                    {
                        var parsed = JsonSerializer.Deserialize<SecurityAlertRuleSettingsDto>(s.Value, JsonOpts);
                        if (parsed is not null)
                            _rulesCache[s.Key] = parsed;
                    }
                    catch
                    {
                    }
                }
            }

            var tenantRepo = sp.GetService<ITenantRepository>();
            if (tenantRepo is not null)
            {
                var tenants = await tenantRepo.ListAllAsync(ct);
                foreach (var t in tenants)
                {
                    _tenantLabelCache[t.Id] = $"{t.TradeName} ({t.Slug})";
                }
            }
        }
        catch
        {
        }
        finally
        {
            RefreshActiveFlag();
            _cacheWarmed = true;
        }
    }

    private void RefreshActiveFlag()
    {
        _hasAnyActiveRule = _rulesCache.Values.Any(v => v.Enabled && (v.EmailEnabled || v.TelegramEnabled));
    }

    public static string TenantSettingsKey(Guid tenantId) => $"security_alerts:tenant:{tenantId:N}";

    [GeneratedRegex(@"^\d{6,14}:[A-Za-z0-9_-]{20,90}$")]
    private static partial Regex TelegramTokenRegex();

    [GeneratedRegex(@"^-?\d{5,20}$")]
    private static partial Regex TelegramChatIdRegex();

    public async Task<SecurityAlertRuleViewDto> GetRulesViewAsync(bool isSaas, Guid? tenantId, CancellationToken ct = default)
    {
        using var scope = scopeFactory.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IGlobalSettingRepository>();
        var cfg = await LoadSettingsInternalAsync(repo, isSaas ? SaasSettingsKey : TenantSettingsKey(tenantId ?? Guid.Empty), ct);
        return ToViewDto(cfg);
    }

    public async Task<(bool Ok, string? ErrorMessage, SecurityAlertRuleViewDto? View)> SaveRulesAsync(
        bool isSaas,
        Guid? tenantId,
        SaveSecurityAlertRulesReq req,
        User actor,
        string? ipAddress,
        CancellationToken ct = default)
    {
        var key = isSaas ? SaasSettingsKey : TenantSettingsKey(tenantId ?? Guid.Empty);
        using var scope = scopeFactory.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IGlobalSettingRepository>();
        var current = await LoadSettingsInternalAsync(repo, key, ct);

        var nextTokenRaw = current.TelegramBotToken;
        if (req.ClearTelegramBotToken)
        {
            nextTokenRaw = string.Empty;
        }
        else if (!string.IsNullOrWhiteSpace(req.TelegramBotToken) && !req.TelegramBotToken.Contains('*', StringComparison.Ordinal))
        {
            var trimmedToken = req.TelegramBotToken.Trim();
            if (!TelegramTokenRegex().IsMatch(trimmedToken))
            {
                return (false, "Token do Bot Telegram inválido. Formato esperado: 123456789:AAH...", null);
            }
            nextTokenRaw = ProtectIfNonEmpty(trimmedToken);
        }

        var chatId = (req.TelegramChatId ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(chatId) && !TelegramChatIdRegex().IsMatch(chatId))
        {
            return (false, "Chat ID do Telegram inválido. Use apenas números (ex: 123456789 ou -1001234567890).", null);
        }

        var emailsClean = NormalizeEmailsCsv(req.AlertEmailsCsv);
        if (req.Enabled && req.EmailEnabled && emailsClean.Length == 0)
        {
            return (false, "Informe ao menos um e-mail válido para receber alertas.", null);
        }

        var nextCfg = new SecurityAlertRuleSettingsDto(
            Enabled: req.Enabled,
            EmailEnabled: req.EmailEnabled,
            AlertEmailsCsv: emailsClean,
            TelegramEnabled: req.TelegramEnabled,
            TelegramBotToken: nextTokenRaw,
            TelegramChatId: chatId,
            NotifyFirewallEvents: req.NotifyFirewallEvents,
            NotifyAdminChanges: req.NotifyAdminChanges,
            NotifyLogins: req.NotifyLogins,
            CooldownMinutes: Math.Clamp(req.CooldownMinutes, 0, 120),
            IncludeTenantFirewallInMaster: isSaas && req.IncludeTenantFirewallInMaster,
            IncludeTenantAdminInMaster: isSaas && req.IncludeTenantAdminInMaster);

        var json = JsonSerializer.Serialize(nextCfg, JsonOpts);
        var existing = await repo.FindByKeyAsync(key, ct);
        var now = clock.UtcNow;
        if (existing is null)
        {
            var created = new GlobalPlatformSetting(
                Guid.NewGuid(),
                key,
                json,
                isSaas ? "Regras de alerta de segurança Master SaaS" : $"Regras de alerta de segurança tenant {tenantId:N}",
                true);
            created.SetCreatedAudit(now);
            await repo.AddAsync(created, ct);
        }
        else
        {
            existing.UpdateValue(json);
        }
        await repo.SaveChangesAsync(ct);
        _rulesCache[key] = nextCfg;
        RefreshActiveFlag();
        _cacheWarmed = true;
        if (!isSaas && tenantId.HasValue && tenantId.Value != Guid.Empty && !_tenantLabelCache.ContainsKey(tenantId.Value))
        {
            await ResolveScopeLabelAsync(scope.ServiceProvider, tenantId, ct);
        }

        // Registrar na auditoria sem disparar loops recursivos caso falhe — alterações de regra de segurança são auditadas!
        var auditRepo = scope.ServiceProvider.GetRequiredService<ISecurityAuditRepository>();
        var secDb = scope.ServiceProvider.GetRequiredService<SecurityDbContext>();
        var channels = new List<string>();
        if (nextCfg.EmailEnabled) channels.Add($"E-mail ({nextCfg.AlertEmailsCsv})");
        if (nextCfg.TelegramEnabled) channels.Add($"Telegram ({nextCfg.TelegramChatId})");
        var desc = $"Security.AlertRulesUpdated: Regras de alerta {(nextCfg.Enabled ? "ATIVADAS" : "DESATIVADAS")} por {actor.FullName} ({actor.Email}). Canais: {(channels.Count > 0 ? string.Join(", ", channels) : "Nenhum")}.";
        await auditRepo.AddAsync(new SecurityAuditLog(
            Guid.NewGuid(),
            SecurityEventType.AdminConfigurationChanged,
            isSaas ? UserScope.Saas : UserScope.Establishment,
            isSaas ? null : tenantId,
            actor.Id,
            null,
            actor.Email,
            ipAddress,
            true,
            desc,
            now), ct);
        await secDb.SaveChangesAsync(ct);

        return (true, null, ToViewDto(nextCfg));
    }

    public async Task<TestSecurityAlertResultDto> SendTestAlertAsync(
        bool isSaas,
        Guid? tenantId,
        User actor,
        string? ipAddress,
        CancellationToken ct = default)
    {
        var key = isSaas ? SaasSettingsKey : TenantSettingsKey(tenantId ?? Guid.Empty);
        using var scope = scopeFactory.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IGlobalSettingRepository>();
        var cfg = await LoadSettingsInternalAsync(repo, key, ct);
        var scopeLabel = await ResolveScopeLabelAsync(scope.ServiceProvider, isSaas ? null : tenantId, ct);
        var whenBr = FormatBrasiliaTime(clock.UtcNow);

        var subject = $"[PITAKO Segurança] Teste de Alerta — {scopeLabel}";
        var plainBody =
            $"🔔 TESTE DE ALERTA DE SEGURANÇA PITAKO\n" +
            $"Escopo: {scopeLabel}\n" +
            $"Solicitado por: {actor.FullName} ({actor.Email})\n" +
            $"IP: {ipAddress ?? "N/D"}\n" +
            $"Data/Hora (Brasília): {whenBr}\n" +
            $"Detalhes: Configuração de notificações de Firewall e Alterações Administrativas validada com sucesso.";

        var tgHtml =
            $"🔔 <b>TESTE DE ALERTA — PITAKO</b>\n" +
            $"<b>Escopo:</b> {WebUtility.HtmlEncode(scopeLabel)}\n" +
            $"<b>Solicitado por:</b> {WebUtility.HtmlEncode($"{actor.FullName} ({actor.Email})")}\n" +
            $"<b>IP:</b> <code>{WebUtility.HtmlEncode(ipAddress ?? "N/D")}</code>\n" +
            $"<b>Data/Hora:</b> {WebUtility.HtmlEncode(whenBr)}\n" +
            $"<b>Status:</b> Regras de Firewall e Auditoria Admin prontas para notificar.";

        var emailAttempted = false;
        var emailSent = false;
        string? emailDetail = null;
        if (cfg.EmailEnabled)
        {
            var emails = ParseEmails(cfg.AlertEmailsCsv);
            if (emails.Count > 0)
            {
                emailAttempted = true;
                var emailSvc = scope.ServiceProvider.GetRequiredService<PitakoEmailService>();
                var details = new List<string>();
                foreach (var to in emails)
                {
                    var sentEntry = await emailSvc.SendAsync(to, subject, plainBody, kind: "SecurityAlertTest", ct: ct);
                    if (PitakoEmailService.IsSentStatus(sentEntry.DeliveryStatus) || sentEntry.DeliveryStatus == "DeliveredToOutbox")
                    {
                        emailSent = true;
                        details.Add($"{to}: {sentEntry.DeliveryStatus}");
                    }
                    else
                    {
                        details.Add($"{to}: {sentEntry.ErrorDetail ?? sentEntry.DeliveryStatus}");
                    }
                }
                emailDetail = string.Join(" | ", details);
            }
            else
            {
                emailDetail = "Nenhum e-mail de destino configurado.";
            }
        }

        var tgAttempted = false;
        var tgSent = false;
        string? tgDetail = null;
        if (cfg.TelegramEnabled)
        {
            var token = UnprotectIfEncrypted(cfg.TelegramBotToken);
            if (!string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(cfg.TelegramChatId))
            {
                tgAttempted = true;
                (tgSent, tgDetail) = await SendTelegramMessageAsync(token, cfg.TelegramChatId, tgHtml, ct);
            }
            else
            {
                tgDetail = "Token do Bot ou Chat ID não configurado.";
            }
        }

        return new TestSecurityAlertResultDto(emailAttempted, emailSent, emailDetail, tgAttempted, tgSent, tgDetail);
    }

    public static async Task RecordAdminChangeAsync(
        ISecurityAuditRepository auditRepo,
        SecurityDbContext secDb,
        User actor,
        Guid? tenantId,
        HttpContext? http,
        string description,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        try
        {
            await auditRepo.AddAsync(new SecurityAuditLog(
                Guid.NewGuid(),
                SecurityEventType.AdminConfigurationChanged,
                actor.Scope,
                tenantId ?? actor.TenantId,
                actor.Id,
                null,
                $"{actor.FullName} ({actor.Email})",
                http?.Connection.RemoteIpAddress?.ToString(),
                true,
                description,
                utcNow), ct);
            await secDb.SaveChangesAsync(ct);
        }
        catch
        {
            // Auditoria secundária nunca deve quebrar o fluxo principal se já validado
        }
    }

    public void NotifyAuditRecorded(SecurityAuditLog auditLog)
    {
        if (!IsAlertCandidate(auditLog.EventType))
            return;

        if (_cacheWarmed && !_hasAnyActiveRule)
            return;

        if (_cacheWarmed && !HasAnyMatchingCachedTarget(auditLog))
            return;

        if (appLifetime.ApplicationStopping.IsCancellationRequested)
            return;

        _ = Task.Run(async () =>
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(appLifetime.ApplicationStopping);
            linkedCts.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                // Aguarda a transação EF Core do chamador concluir (evita concorrência em Sqlite :memory:).
                await Task.Delay(350, linkedCts.Token);
                await DispatchAuditLogAsync(auditLog, linkedCts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha não-crítica ao despachar alerta de segurança {EventType}.", auditLog.EventType);
            }
        });
    }

    private async Task DispatchAuditLogAsync(SecurityAuditLog log, CancellationToken ct)
    {
        var category = ClassifyEvent(log.EventType);
        if (category == AlertCategory.Ignore)
            return;

        using var scope = scopeFactory.CreateScope();
        var settingRepo = scope.ServiceProvider.GetRequiredService<IGlobalSettingRepository>();
        var scopeLabel = await ResolveScopeLabelAsync(scope.ServiceProvider, log.TenantId, ct);

        var targets = new List<(string Key, SecurityAlertRuleSettingsDto Cfg, bool IsMasterCopy)>();

        if (log.TenantId.HasValue && log.TenantId.Value != Guid.Empty)
        {
            var tenantKey = TenantSettingsKey(log.TenantId.Value);
            var tenantCfg = await LoadSettingsInternalAsync(settingRepo, tenantKey, ct);
            if (ShouldTriggerForConfig(tenantCfg, category, isMasterCopy: false))
                targets.Add((tenantKey, tenantCfg, false));

            var masterCfg = await LoadSettingsInternalAsync(settingRepo, SaasSettingsKey, ct);
            if (ShouldTriggerForConfig(masterCfg, category, isMasterCopy: true))
                targets.Add((SaasSettingsKey, masterCfg, true));
        }
        else
        {
            var masterCfg = await LoadSettingsInternalAsync(settingRepo, SaasSettingsKey, ct);
            if (ShouldTriggerForConfig(masterCfg, category, isMasterCopy: false))
                targets.Add((SaasSettingsKey, masterCfg, false));
        }

        if (targets.Count == 0)
            return;

        var whenBr = FormatBrasiliaTime(log.OccurredAtUtc);
        var eventTitle = ResolveEventTitle(log);
        var isFirewall = category == AlertCategory.Firewall;
        var headerIcon = isFirewall ? "🛡️ ALERTA DE FIREWALL" : category == AlertCategory.AdminChange ? "⚙️ ALTERAÇÃO ADMIN" : "🔐 LOGIN NO SISTEMA";
        var actorText = string.IsNullOrWhiteSpace(log.Email) ? "Visitante / Não autenticado" : log.Email;
        var ipText = string.IsNullOrWhiteSpace(log.IpAddress) ? "N/D" : log.IpAddress;

        var subject = $"[PITAKO] {eventTitle} — {scopeLabel}";
        var plainBody =
            $"{headerIcon}\n" +
            $"Evento: {eventTitle}\n" +
            $"Escopo / Loja: {scopeLabel}\n" +
            $"Responsável / Usuário: {actorText}\n" +
            $"IP de Origem: {ipText}\n" +
            $"Data / Hora (Brasília): {whenBr}\n" +
            $"Detalhes: {log.ActionDescription}";

        var tgHtml =
            $"{headerIcon}\n" +
            $"<b>Evento:</b> {WebUtility.HtmlEncode(eventTitle)}\n" +
            $"<b>Loja / Escopo:</b> {WebUtility.HtmlEncode(scopeLabel)}\n" +
            $"<b>Quem:</b> {WebUtility.HtmlEncode(actorText)}\n" +
            $"<b>IP:</b> <code>{WebUtility.HtmlEncode(ipText)}</code>\n" +
            $"<b>Hora (BRT):</b> {WebUtility.HtmlEncode(whenBr)}\n" +
            $"<b>O que houve:</b> {WebUtility.HtmlEncode(log.ActionDescription)}";

        var emailSvc = scope.ServiceProvider.GetRequiredService<PitakoEmailService>();

        foreach (var (targetKey, cfg, _) in targets)
        {
            // Cooldown anti-spam apenas para Firewall / Logins repetidos; alterações Admin sempre disparam na hora.
            if (category != AlertCategory.AdminChange && cfg.CooldownMinutes > 0)
            {
                var cdKey = $"{targetKey}|{(int)log.EventType}|{ipText}";
                var now = clock.UtcNow;
                if (_cooldownTracker.TryGetValue(cdKey, out var lastSent) &&
                    now - lastSent < TimeSpan.FromMinutes(cfg.CooldownMinutes))
                {
                    continue;
                }
                if (_cooldownTracker.Count > 2000)
                {
                    var cutoff = now.AddHours(-2);
                    foreach (var kv in _cooldownTracker)
                    {
                        if (kv.Value < cutoff || _cooldownTracker.Count > 2500)
                            _cooldownTracker.TryRemove(kv.Key, out _);
                        if (_cooldownTracker.Count <= 1000)
                            break;
                    }
                }
                _cooldownTracker[cdKey] = now;
            }

            if (cfg.EmailEnabled)
            {
                foreach (var to in ParseEmails(cfg.AlertEmailsCsv))
                {
                    try
                    {
                        await emailSvc.SendAsync(to, subject, plainBody, kind: "SecurityAlert", ct: ct);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Falha ao enviar alerta por e-mail para {Email}.", to);
                    }
                }
            }

            if (cfg.TelegramEnabled)
            {
                var token = UnprotectIfEncrypted(cfg.TelegramBotToken);
                if (!string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(cfg.TelegramChatId))
                {
                    await SendTelegramMessageAsync(token, cfg.TelegramChatId, tgHtml, ct);
                }
            }
        }
    }

    private async Task<(bool Sent, string Detail)> SendTelegramMessageAsync(
        string botToken,
        string chatId,
        string htmlMessage,
        CancellationToken ct)
    {
        if (hostEnvironment.IsEnvironment("Testing"))
            return (true, "Simulado em ambiente Testing");

        if (!TelegramTokenRegex().IsMatch(botToken) || !TelegramChatIdRegex().IsMatch(chatId))
            return (false, "Token ou Chat ID inválido.");

        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                chat_id = chatId,
                text = htmlMessage,
                parse_mode = "HTML",
                disable_web_page_preview = true
            }, JsonOpts);

            using var req = new HttpRequestMessage(HttpMethod.Post, $"https://api.telegram.org/bot{botToken}/sendMessage")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            using var resp = await TelegramHttp.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
                return (true, "Enviado via Telegram Bot API");

            var body = await resp.Content.ReadAsStringAsync(ct);
            return (false, $"Telegram HTTP {(int)resp.StatusCode}: {(body.Length > 180 ? body[..180] : body)}");
        }
        catch (Exception ex)
        {
            var safeMsg = ex.Message.Replace(botToken, "***BOT_TOKEN***", StringComparison.Ordinal);
            logger.LogWarning("Erro ao enviar alerta no Telegram para chat {ChatId}: {Message}", chatId, safeMsg);
            return (false, safeMsg);
        }
    }

    private async Task<SecurityAlertRuleSettingsDto> LoadSettingsInternalAsync(
        IGlobalSettingRepository repo,
        string key,
        CancellationToken ct)
    {
        if (_rulesCache.TryGetValue(key, out var cached))
            return cached;

        var item = await repo.FindByKeyAsync(key, ct);
        if (item is not null && !string.IsNullOrWhiteSpace(item.Value))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<SecurityAlertRuleSettingsDto>(item.Value, JsonOpts);
                if (parsed is not null)
                {
                    _rulesCache[key] = parsed;
                    return parsed;
                }
            }
            catch
            {
            }
        }

        var defaults = new SecurityAlertRuleSettingsDto(
            Enabled: false,
            EmailEnabled: false,
            AlertEmailsCsv: string.Empty,
            TelegramEnabled: false,
            TelegramBotToken: string.Empty,
            TelegramChatId: string.Empty,
            NotifyFirewallEvents: true,
            NotifyAdminChanges: true,
            NotifyLogins: false,
            CooldownMinutes: 5,
            IncludeTenantFirewallInMaster: true,
            IncludeTenantAdminInMaster: false);
        _rulesCache[key] = defaults;
        return defaults;
    }

    private SecurityAlertRuleViewDto ToViewDto(SecurityAlertRuleSettingsDto cfg)
    {
        var rawToken = UnprotectIfEncrypted(cfg.TelegramBotToken);
        var masked = string.IsNullOrWhiteSpace(rawToken)
            ? null
            : rawToken.Length <= 12
                ? "********"
                : $"{rawToken[..6]}****{rawToken[^4..]}";

        return new SecurityAlertRuleViewDto(
            Enabled: cfg.Enabled,
            EmailEnabled: cfg.EmailEnabled,
            AlertEmailsCsv: cfg.AlertEmailsCsv,
            TelegramEnabled: cfg.TelegramEnabled,
            HasTelegramBotToken: !string.IsNullOrWhiteSpace(rawToken),
            TelegramBotTokenMasked: masked,
            TelegramChatId: cfg.TelegramChatId,
            NotifyFirewallEvents: cfg.NotifyFirewallEvents,
            NotifyAdminChanges: cfg.NotifyAdminChanges,
            NotifyLogins: cfg.NotifyLogins,
            CooldownMinutes: cfg.CooldownMinutes,
            IncludeTenantFirewallInMaster: cfg.IncludeTenantFirewallInMaster,
            IncludeTenantAdminInMaster: cfg.IncludeTenantAdminInMaster);
    }

    private bool HasAnyMatchingCachedTarget(SecurityAuditLog log)
    {
        var category = ClassifyEvent(log.EventType);
        if (category == AlertCategory.Ignore) return false;

        if (log.TenantId.HasValue && log.TenantId.Value != Guid.Empty)
        {
            if (_rulesCache.TryGetValue(TenantSettingsKey(log.TenantId.Value), out var tenantCfg) &&
                ShouldTriggerForConfig(tenantCfg, category, isMasterCopy: false))
                return true;

            if (_rulesCache.TryGetValue(SaasSettingsKey, out var masterCfg) &&
                ShouldTriggerForConfig(masterCfg, category, isMasterCopy: true))
                return true;

            return false;
        }

        return _rulesCache.TryGetValue(SaasSettingsKey, out var saasCfg) &&
               ShouldTriggerForConfig(saasCfg, category, isMasterCopy: false);
    }

    private async Task<string> ResolveScopeLabelAsync(IServiceProvider sp, Guid? tenantId, CancellationToken ct)
    {
        if (!tenantId.HasValue || tenantId.Value == Guid.Empty)
            return "Plataforma Master SaaS";

        if (_tenantLabelCache.TryGetValue(tenantId.Value, out var cachedLabel))
            return cachedLabel;

        try
        {
            var tenantRepo = sp.GetRequiredService<ITenantRepository>();
            var tenant = await tenantRepo.FindByIdAsync(tenantId.Value, ct);
            if (tenant is not null)
            {
                var label = $"{tenant.TradeName} ({tenant.Slug})";
                _tenantLabelCache[tenant.Id] = label;
                return label;
            }
        }
        catch
        {
        }

        return $"Loja {tenantId.Value.ToString("N")[..8]}";
    }

    private enum AlertCategory { Ignore, Firewall, AdminChange, Login }

    private static bool IsAlertCandidate(SecurityEventType type) => ClassifyEvent(type) != AlertCategory.Ignore;

    private static AlertCategory ClassifyEvent(SecurityEventType type) => type switch
    {
        SecurityEventType.LoginLockedOut or
        SecurityEventType.LoginRateLimited or
        SecurityEventType.LoginFailed or
        SecurityEventType.PasswordResetRejected or
        SecurityEventType.CrossTenantAttemptBlocked or
        SecurityEventType.UnauthorizedMasterAccessAttempt => AlertCategory.Firewall,

        SecurityEventType.UserCreated or
        SecurityEventType.PermissionsUpdated or
        SecurityEventType.AllSessionsRevoked or
        SecurityEventType.DataExported or
        SecurityEventType.DataAnonymized or
        SecurityEventType.AdminConfigurationChanged => AlertCategory.AdminChange,

        SecurityEventType.LoginSucceeded => AlertCategory.Login,
        _ => AlertCategory.Ignore
    };

    private static bool ShouldTriggerForConfig(SecurityAlertRuleSettingsDto cfg, AlertCategory cat, bool isMasterCopy)
    {
        if (!cfg.Enabled)
            return false;
        if (!cfg.EmailEnabled && !cfg.TelegramEnabled)
            return false;

        if (isMasterCopy)
        {
            if (cat == AlertCategory.Firewall)
                return cfg.NotifyFirewallEvents && cfg.IncludeTenantFirewallInMaster;
            if (cat == AlertCategory.AdminChange)
                return cfg.NotifyAdminChanges && cfg.IncludeTenantAdminInMaster;
            return false;
        }

        return cat switch
        {
            AlertCategory.Firewall => cfg.NotifyFirewallEvents,
            AlertCategory.AdminChange => cfg.NotifyAdminChanges,
            AlertCategory.Login => cfg.NotifyLogins,
            _ => false
        };
    }

    private static string ResolveEventTitle(SecurityAuditLog log) => log.EventType switch
    {
        SecurityEventType.LoginRateLimited or SecurityEventType.LoginLockedOut => "Bloqueio Força Bruta (429)",
        SecurityEventType.LoginFailed => "Tentativa de Login / Senha Inválida",
        SecurityEventType.CrossTenantAttemptBlocked => "Tentativa Cross-Tenant Bloqueada (403)",
        SecurityEventType.UnauthorizedMasterAccessAttempt => log.ActionDescription.Contains("ofensiv", StringComparison.OrdinalIgnoreCase)
            ? "Linguagem Ofensiva Barrada"
            : "Acesso Não Autorizado (401/403)",
        SecurityEventType.PasswordResetRejected => "Recuperação de Senha Rejeitada",
        SecurityEventType.UserCreated => "Novo Usuário Criado pelo Admin",
        SecurityEventType.PermissionsUpdated => "Permissões / Perfil Atualizados",
        SecurityEventType.AllSessionsRevoked => "Sessões Revogadas pelo Admin",
        SecurityEventType.DataExported => "Exportação de Dados (LGPD/Relatórios)",
        SecurityEventType.DataAnonymized => "Limpeza / Anonimização de Dados",
        SecurityEventType.AdminConfigurationChanged => "Configuração Alterada pelo Admin",
        SecurityEventType.LoginSucceeded => "Login Realizado",
        _ => log.EventType.ToString()
    };

    private static string FormatBrasiliaTime(DateTimeOffset utc)
    {
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time");
            return TimeZoneInfo.ConvertTime(utc, tz).ToString("dd/MM/yyyy HH:mm:ss");
        }
        catch
        {
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
                return TimeZoneInfo.ConvertTime(utc, tz).ToString("dd/MM/yyyy HH:mm:ss");
            }
            catch
            {
                return utc.ToOffset(TimeSpan.FromHours(-3)).ToString("dd/MM/yyyy HH:mm:ss");
            }
        }
    }

    private static string NormalizeEmailsCsv(string? raw)
    {
        var list = ParseEmails(raw);
        return string.Join(", ", list);
    }

    private static List<string> ParseEmails(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        return raw
            .Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(e => e.Contains('@') && e.Contains('.'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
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
