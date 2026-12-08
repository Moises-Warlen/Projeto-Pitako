"use client";

import { useCallback, useEffect, useState } from "react";
import { BellRing, Mail, Send, ShieldCheck } from "lucide-react";
import { apiFetch } from "@/lib/api";

interface SecurityAlertRuleView {
  enabled: boolean;
  emailEnabled: boolean;
  alertEmailsCsv: string;
  telegramEnabled: boolean;
  hasTelegramBotToken: boolean;
  telegramBotTokenMasked?: string | null;
  telegramChatId: string;
  notifyFirewallEvents: boolean;
  notifyAdminChanges: boolean;
  notifyLogins: boolean;
  cooldownMinutes: number;
  includeTenantFirewallInMaster: boolean;
  includeTenantAdminInMaster: boolean;
}

interface TestSecurityAlertResult {
  emailAttempted: boolean;
  emailSent: boolean;
  emailDetail?: string | null;
  telegramAttempted: boolean;
  telegramSent: boolean;
  telegramDetail?: string | null;
}

export function SecurityAlertRulesCard({
  token,
  endpointPrefix,
  isMaster = false,
  theme = "light",
  onNotify,
}: {
  token: string;
  endpointPrefix: string;
  isMaster?: boolean;
  theme?: "light" | "dark";
  onNotify?: (msg: string, tone?: "success" | "error") => void;
}) {
  const dark = theme === "dark";
  const [loaded, setLoaded] = useState(false);
  const [saving, setSaving] = useState(false);
  const [testing, setTesting] = useState(false);

  const [enabled, setEnabled] = useState(false);
  const [emailEnabled, setEmailEnabled] = useState(false);
  const [alertEmailsCsv, setAlertEmailsCsv] = useState("");
  const [telegramEnabled, setTelegramEnabled] = useState(false);
  const [telegramBotToken, setTelegramBotToken] = useState("");
  const [telegramMasked, setTelegramMasked] = useState<string | null>(null);
  const [telegramChatId, setTelegramChatId] = useState("");
  const [notifyFirewallEvents, setNotifyFirewallEvents] = useState(true);
  const [notifyAdminChanges, setNotifyAdminChanges] = useState(true);
  const [notifyLogins, setNotifyLogins] = useState(false);
  const [cooldownMinutes, setCooldownMinutes] = useState("5");
  const [includeTenantFirewallInMaster, setIncludeTenantFirewallInMaster] = useState(true);
  const [includeTenantAdminInMaster, setIncludeTenantAdminInMaster] = useState(false);
  const [feedback, setFeedback] = useState<{ ok: boolean; text: string } | null>(null);

  const applyView = useCallback((v: SecurityAlertRuleView) => {
    setEnabled(Boolean(v.enabled));
    setEmailEnabled(Boolean(v.emailEnabled));
    setAlertEmailsCsv(v.alertEmailsCsv || "");
    setTelegramEnabled(Boolean(v.telegramEnabled));
    setTelegramMasked(v.telegramBotTokenMasked || null);
    setTelegramChatId(v.telegramChatId || "");
    setNotifyFirewallEvents(v.notifyFirewallEvents !== false);
    setNotifyAdminChanges(v.notifyAdminChanges !== false);
    setNotifyLogins(Boolean(v.notifyLogins));
    setCooldownMinutes(String(v.cooldownMinutes ?? 5));
    setIncludeTenantFirewallInMaster(v.includeTenantFirewallInMaster !== false);
    setIncludeTenantAdminInMaster(Boolean(v.includeTenantAdminInMaster));
  }, []);

  const loadRules = useCallback(async () => {
    if (!token) return;
    const res = await apiFetch<SecurityAlertRuleView>(endpointPrefix, {}, token);
    if (res.ok && res.data) {
      applyView(res.data);
    }
    setLoaded(true);
  }, [applyView, endpointPrefix, token]);

  useEffect(() => {
    void loadRules();
  }, [loadRules]);

  async function saveRules(clearTelegramBotToken = false) {
    if (!token) return;
    setSaving(true);
    setFeedback(null);
    const res = await apiFetch<SecurityAlertRuleView>(
      endpointPrefix,
      {
        method: "PUT",
        body: JSON.stringify({
          enabled,
          emailEnabled,
          alertEmailsCsv: alertEmailsCsv.trim(),
          telegramEnabled,
          telegramBotToken: clearTelegramBotToken ? "" : telegramBotToken.trim() || null,
          telegramChatId: telegramChatId.trim(),
          notifyFirewallEvents,
          notifyAdminChanges,
          notifyLogins,
          cooldownMinutes: Math.max(0, Math.min(120, Number(cooldownMinutes) || 5)),
          clearTelegramBotToken,
          includeTenantFirewallInMaster,
          includeTenantAdminInMaster,
        }),
      },
      token
    );
    setSaving(false);
    if (res.ok && res.data) {
      setTelegramBotToken("");
      applyView(res.data);
      const msg = clearTelegramBotToken
        ? "Token do Telegram removido e regras atualizadas."
        : "Regras de alerta de segurança salvas!";
      setFeedback({ ok: true, text: msg });
      onNotify?.(msg, "success");
    } else {
      const errMsg = res.errorMessage || "Erro ao salvar regras de alerta.";
      setFeedback({ ok: false, text: errMsg });
      onNotify?.(errMsg, "error");
    }
  }

  async function sendTest() {
    if (!token) return;
    setTesting(true);
    setFeedback(null);
    const res = await apiFetch<TestSecurityAlertResult>(`${endpointPrefix}/test`, { method: "POST" }, token);
    setTesting(false);
    if (res.ok && res.data) {
      const parts: string[] = [];
      if (res.data.emailAttempted) {
        parts.push(`E-mail: ${res.data.emailSent ? "OK" : "Falha"} (${res.data.emailDetail || ""})`);
      }
      if (res.data.telegramAttempted) {
        parts.push(`Telegram: ${res.data.telegramSent ? "OK" : "Falha"} (${res.data.telegramDetail || ""})`);
      }
      if (parts.length === 0) {
        parts.push("Nenhum canal habilitado ou salvo para testar. Marque E-mail/Telegram e salve antes de testar.");
      }
      const anyOk = res.data.emailSent || res.data.telegramSent;
      const msg = parts.join(" | ");
      setFeedback({ ok: anyOk, text: msg });
      onNotify?.(msg, anyOk ? "success" : "error");
    } else {
      const errMsg = res.errorMessage || "Erro ao disparar alerta de teste.";
      setFeedback({ ok: false, text: errMsg });
      onNotify?.(errMsg, "error");
    }
  }

  const cardCls = dark
    ? "rounded-xl border border-zinc-800 bg-zinc-900 p-5 text-xs text-zinc-200 space-y-4"
    : "rounded-2xl border border-slate-200 bg-white p-5 shadow-sm text-xs text-slate-700 space-y-4";
  const subBoxCls = dark
    ? "rounded-xl border border-zinc-800 bg-zinc-950 p-3.5 space-y-2.5"
    : "rounded-xl border border-slate-200 bg-slate-50/70 p-3.5 space-y-2.5";
  const inputCls = dark
    ? "w-full rounded-lg border border-zinc-700 bg-zinc-900 px-3 py-2 text-xs text-white placeholder:text-zinc-500"
    : "w-full rounded-xl border border-slate-200 bg-white px-3 py-2 text-xs text-slate-900";
  const titleCls = dark ? "text-sm font-bold text-white" : "text-sm font-extrabold text-slate-900";
  const mutedCls = dark ? "text-[11px] text-zinc-400" : "text-[11px] text-slate-500";

  return (
    <div className={cardCls}>
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h3 className={`flex items-center gap-2 ${titleCls}`}>
            <BellRing className={`h-4 w-4 ${dark ? "text-amber-400" : "text-indigo-600"}`} />
            Regras de Notificação (E-mail | Telegram) — Firewall | Auditoria Admin
          </h3>
          <p className={mutedCls}>
            Receba alertas em tempo real com quem alterou, IP, data/hora e o que mudou sempre que houver ocorrências no firewall ou ações críticas de administrador.
          </p>
        </div>
        <label
          className={`flex cursor-pointer items-center gap-2 rounded-xl border px-3 py-2 font-bold ${
            enabled
              ? dark
                ? "border-emerald-600/50 bg-emerald-950/50 text-emerald-300"
                : "border-emerald-300 bg-emerald-50 text-emerald-800"
              : dark
                ? "border-zinc-700 bg-zinc-950 text-zinc-400"
                : "border-slate-200 bg-slate-50 text-slate-600"
          }`}
        >
          <input type="checkbox" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} />
          {enabled ? "Alertas ATIVOS" : "Alertas Desativados"}
        </label>
      </div>

      {!loaded ? (
        <p className={mutedCls}>Carregando regras de alerta...</p>
      ) : (
        <>
          <div className="grid gap-4 md:grid-cols-2">
            <div className={subBoxCls}>
              <label className={`flex cursor-pointer items-center gap-2 font-bold ${dark ? "text-white" : "text-slate-900"}`}>
                <input type="checkbox" checked={emailEnabled} onChange={(e) => setEmailEnabled(e.target.checked)} />
                <Mail className="h-3.5 w-3.5 text-sky-500" /> Alertar por E-mail
              </label>
              <div>
                <label className={`mb-1 block font-semibold ${mutedCls}`}>
                  E-mail(s) de destino (separe com vírgula)
                </label>
                <input
                  value={alertEmailsCsv}
                  onChange={(e) => setAlertEmailsCsv(e.target.value)}
                  placeholder="dono@loja.com, seguranca@empresa.com"
                  className={inputCls}
                />
              </div>
              <p className={mutedCls}>
                Usa o provedor de e-mail global configurado no Painel Master (Google Apps Script / Brevo / Resend / SMTP).
              </p>
            </div>

            <div className={subBoxCls}>
              <label className={`flex cursor-pointer items-center gap-2 font-bold ${dark ? "text-white" : "text-slate-900"}`}>
                <input type="checkbox" checked={telegramEnabled} onChange={(e) => setTelegramEnabled(e.target.checked)} />
                <Send className="h-3.5 w-3.5 text-sky-400" /> Alertar no Telegram (Tempo Real)
              </label>
              <div className="grid gap-2 sm:grid-cols-2">
                <div>
                  <label className={`mb-1 block font-semibold ${mutedCls}`}>
                    Bot Token {telegramMasked ? `(${telegramMasked})` : ""}
                  </label>
                  <input
                    type="password"
                    autoComplete="off"
                    value={telegramBotToken}
                    onChange={(e) => setTelegramBotToken(e.target.value)}
                    placeholder={telegramMasked ? "Vazio mantém token salvo" : "123456789:AAH..."}
                    className={`${inputCls} font-mono`}
                  />
                </div>
                <div>
                  <label className={`mb-1 block font-semibold ${mutedCls}`}>Chat ID / Grupo</label>
                  <input
                    value={telegramChatId}
                    onChange={(e) => setTelegramChatId(e.target.value)}
                    placeholder="Ex: 123456789 ou -100..."
                    className={`${inputCls} font-mono`}
                  />
                </div>
              </div>
              <div className="flex flex-wrap items-center justify-between gap-2">
                <span className={mutedCls}>
                  Crie o bot no <code>@BotFather</code>, envie /start ao bot e pegue o ID no <code>@userinfobot</code>.
                </span>
                {telegramMasked && (
                  <button
                    type="button"
                    disabled={saving}
                    onClick={() => void saveRules(true)}
                    className="text-[11px] font-bold text-rose-500 underline hover:opacity-80"
                  >
                    Limpar Token
                  </button>
                )}
              </div>
            </div>
          </div>

          <div className={subBoxCls}>
            <p className={`flex items-center gap-1.5 font-bold ${dark ? "text-white" : "text-slate-900"}`}>
              <ShieldCheck className="h-3.5 w-3.5 text-emerald-500" /> O que deve gerar notificação:
            </p>
            <div className="grid gap-2 sm:grid-cols-2 lg:grid-cols-3">
              <label className="flex cursor-pointer items-start gap-2">
                <input
                  type="checkbox"
                  checked={notifyFirewallEvents}
                  onChange={(e) => setNotifyFirewallEvents(e.target.checked)}
                  className="mt-0.5"
                />
                <span>
                  <strong>Ocorrências de Firewall</strong>
                  <span className={`block ${mutedCls}`}>Bloqueio 429, acessos 401/403, cross-tenant e senhas erradas</span>
                </span>
              </label>

              <label className="flex cursor-pointer items-start gap-2">
                <input
                  type="checkbox"
                  checked={notifyAdminChanges}
                  onChange={(e) => setNotifyAdminChanges(e.target.checked)}
                  className="mt-0.5"
                />
                <span>
                  <strong>Alterações Críticas de Admin</strong>
                  <span className={`block ${mutedCls}`}>Quem alterou, data/hora, permissões, PIX, planos, SMTP e IA</span>
                </span>
              </label>

              <label className="flex cursor-pointer items-start gap-2">
                <input
                  type="checkbox"
                  checked={notifyLogins}
                  onChange={(e) => setNotifyLogins(e.target.checked)}
                  className="mt-0.5"
                />
                <span>
                  <strong>Logins Realizados</strong>
                  <span className={`block ${mutedCls}`}>Avisa também quando um operador entrar no painel</span>
                </span>
              </label>

              {isMaster && (
                <>
                  <label className="flex cursor-pointer items-start gap-2">
                    <input
                      type="checkbox"
                      checked={includeTenantFirewallInMaster}
                      onChange={(e) => setIncludeTenantFirewallInMaster(e.target.checked)}
                      className="mt-0.5"
                    />
                    <span>
                      <strong>Copiar Firewall das Lojas</strong>
                      <span className={`block ${mutedCls}`}>Receber ataques/bloqueios ocorridos nas lojas</span>
                    </span>
                  </label>
                  <label className="flex cursor-pointer items-start gap-2">
                    <input
                      type="checkbox"
                      checked={includeTenantAdminInMaster}
                      onChange={(e) => setIncludeTenantAdminInMaster(e.target.checked)}
                      className="mt-0.5"
                    />
                    <span>
                      <strong>Copiar Alterações Admin das Lojas</strong>
                      <span className={`block ${mutedCls}`}>Receber alterações feitas pelos donos/gerentes</span>
                    </span>
                  </label>
                </>
              )}

              <div className="flex items-center gap-2">
                <span className="font-semibold">Cooldown Firewall (min):</span>
                <input
                  type="number"
                  min="0"
                  max="120"
                  value={cooldownMinutes}
                  onChange={(e) => setCooldownMinutes(e.target.value)}
                  className={`${inputCls} w-20 font-mono`}
                />
              </div>
            </div>
            <p className={mutedCls}>
              Alterações administrativas são enviadas imediatamente sem cooldown; o cooldown evita excesso de alertas em ataques repetidos de força bruta.
            </p>
          </div>

          {feedback && (
            <div
              className={`rounded-xl border px-3 py-2 text-xs font-semibold ${
                feedback.ok
                  ? dark
                    ? "border-emerald-700 bg-emerald-950/60 text-emerald-200"
                    : "border-emerald-200 bg-emerald-50 text-emerald-800"
                  : dark
                    ? "border-rose-700 bg-rose-950/60 text-rose-200"
                    : "border-rose-200 bg-rose-50 text-rose-800"
              }`}
            >
              {feedback.text}
            </div>
          )}

          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              disabled={saving}
              onClick={() => void saveRules(false)}
              className={`rounded-xl px-4 py-2 text-xs font-extrabold text-white disabled:opacity-50 ${
                dark ? "bg-red-600 hover:bg-red-700" : "bg-slate-900 hover:bg-slate-800"
              }`}
            >
              {saving ? "Salvando..." : "Salvar Regras de Alerta"}
            </button>
            <button
              type="button"
              disabled={testing || saving}
              onClick={() => void sendTest()}
              className={`rounded-xl border px-4 py-2 text-xs font-bold disabled:opacity-50 ${
                dark
                  ? "border-zinc-700 bg-zinc-800 text-zinc-100 hover:bg-zinc-700"
                  : "border-slate-300 bg-white text-slate-800 hover:bg-slate-50"
              }`}
            >
              {testing ? "Enviando teste..." : "Testar Alerta (E-mail | Telegram)"}
            </button>
          </div>
        </>
      )}
    </div>
  );
}
