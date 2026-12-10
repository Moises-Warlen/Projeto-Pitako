"use client";

import { useEffect, useState } from "react";
import {
  Bell,
  CheckCircle2,
  Copy,
  CreditCard,
  FilePlus2,
  HeadphonesIcon,
  QrCode,
  RefreshCw,
  Search,
  Settings,
  ShieldCheck,
  Webhook
} from "lucide-react";
import { apiFetch, loadSession, toLocalDateInputValue } from "@/lib/api";

export interface MasterCustomerOption {
  id: string;
  customerName: string;
  billingEmail: string;
  subscriptionId?: string;
  billingPaymentMode?: string;
  recurringCardLast4?: string | null;
  recurringCardBrand?: string | null;
  gatewayCustomerId?: string | null;
}

export interface MasterStoreOption {
  id: string;
  tradeName: string;
  customerAccountId?: string;
}

interface InvoiceItemDto {
  id: string;
  subscriptionId: string;
  customerAccountId: string;
  customerName: string;
  customerEmail: string;
  planName: string;
  referencePeriod: string;
  amount: number;
  currency: string;
  dueDateUtc: string;
  status: string;
  paidAtUtc?: string | null;
  paymentMethod?: string | null;
  paymentGatewayReference?: string | null;
  paymentGatewayProvider?: string | null;
  externalPaymentUrl?: string | null;
  pixCopyPaste?: string | null;
  boletoDigitableLine?: string | null;
  billingPaymentMode?: string | null;
  recurringCardLast4?: string | null;
}

interface NotificationDto {
  id: string;
  noticeKind: string;
  channel: string;
  recipient: string;
  subject: string;
  bodyText: string;
  deliveryStatus: string;
  isRead: boolean;
  sentAtUtc: string;
}

interface WebhookEventDto {
  id: string;
  provider: string;
  externalEventId: string;
  eventType: string;
  signatureValid: boolean;
  status: string;
  invoiceId?: string | null;
  errorMessage?: string | null;
  receivedAtUtc: string;
}

interface TicketDto {
  id: string;
  customerAccountId: string;
  customerName: string;
  tenantId?: string | null;
  subject: string;
  description: string;
  priority: string;
  status: string;
  resolutionNotes?: string | null;
  createdAtUtc: string;
  resolvedAtUtc?: string | null;
}

interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

export function MasterBillingTab({
  customers,
  initialStatusFilter,
  onNotify,
  onDataChanged
}: {
  customers: MasterCustomerOption[];
  initialStatusFilter?: string | null;
  onNotify: (message: string, kind?: "success" | "error") => void;
  onDataChanged: () => Promise<void>;
}) {
  const [invoices, setInvoices] = useState<InvoiceItemDto[]>([]);
  const [page, setPage] = useState(1);
  const [totalPages, setTotalPages] = useState(1);
  const [totalCount, setTotalCount] = useState(0);
  const [statusFilter, setStatusFilter] = useState(initialStatusFilter || "");
  const [search, setSearch] = useState("");
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    if (initialStatusFilter !== undefined) {
      setPage(1);
      setStatusFilter(initialStatusFilter || "");
    }
  }, [initialStatusFilter]);

  const [notifications, setNotifications] = useState<NotificationDto[]>([]);
  const [webhooks, setWebhooks] = useState<WebhookEventDto[]>([]);

  // Emissão manual
  const [issueCustomerId, setIssueCustomerId] = useState("");
  const [issuePeriod, setIssuePeriod] = useState(() => toLocalDateInputValue().slice(0, 7));
  const [issueDueDate, setIssueDueDate] = useState(() => toLocalDateInputValue(new Date(Date.now() + 10 * 86400000)));

  // Gateway config
  const [gwProvider, setGwProvider] = useState("ManualPix");
  const [gwEnabled, setGwEnabled] = useState(true);
  const [gwSandbox, setGwSandbox] = useState(true);
  const [gwPixKey, setGwPixKey] = useState("financeiro@pitako.com.br");
  const [gwApiKey, setGwApiKey] = useState("");
  const [gwWebhookSecret, setGwWebhookSecret] = useState("");
  const [gwMaskedApiKey, setGwMaskedApiKey] = useState<string | null>(null);
  const [gwMaskedSecret, setGwMaskedSecret] = useState<string | null>(null);
  const [activeChargePreview, setActiveChargePreview] = useState<InvoiceItemDto | null>(null);

  // Recorrência por cliente (PIX/Boleto D-10 vs Cartão Tokenizado)
  const [recCustomerId, setRecCustomerId] = useState("");
  const [recMode, setRecMode] = useState("PixOrBoleto");
  const [recGwCustomerId, setRecGwCustomerId] = useState("");
  const [recCardToken, setRecCardToken] = useState("");
  const [recCardBrand, setRecCardBrand] = useState("Visa");
  const [recCardLast4, setRecCardLast4] = useState("");

  useEffect(() => {
    if (!issueCustomerId && customers.length > 0) {
      const withSub = customers.find((c) => Boolean(c.subscriptionId));
      if (withSub) setIssueCustomerId(withSub.id);
    }
    if (!recCustomerId && customers.length > 0) {
      const firstCust = customers.find((c) => Boolean(c.subscriptionId)) ?? customers[0];
      if (firstCust) {
        setRecCustomerId(firstCust.id);
        setRecMode(firstCust.billingPaymentMode || "PixOrBoleto");
        setRecGwCustomerId(firstCust.gatewayCustomerId || "");
        setRecCardBrand(firstCust.recurringCardBrand || "Visa");
        setRecCardLast4(firstCust.recurringCardLast4 || "");
      }
    }
  }, [customers, issueCustomerId, recCustomerId]);

  async function loadInvoices(p = page) {
    const session = loadSession();
    if (!session) return;
    setLoading(true);
    try {
      const qs = new URLSearchParams({ page: String(p), pageSize: "10" });
      if (statusFilter) qs.set("status", statusFilter);
      if (search.trim()) qs.set("search", search.trim());
      const res = await apiFetch<PagedResult<InvoiceItemDto>>(`/api/v1/master/invoices?${qs.toString()}`, {}, session.accessToken);
      if (res.ok && res.data) {
        setInvoices(res.data.items);
        setTotalPages(res.data.totalPages);
        setTotalCount(res.data.totalCount);
      }
    } finally {
      setLoading(false);
    }
  }

  async function loadAuxiliary() {
    const session = loadSession();
    if (!session) return;
    const [notifRes, whRes, gwRes] = await Promise.all([
      apiFetch<PagedResult<NotificationDto>>("/api/v1/master/notifications?channel=InApp&page=1&pageSize=12", {}, session.accessToken),
      apiFetch<WebhookEventDto[]>("/api/v1/master/billing/webhooks", {}, session.accessToken),
      apiFetch<{
        provider: string;
        enabled: boolean;
        sandboxMode: boolean;
        pixKeyFallback?: string | null;
        maskedApiKey?: string | null;
        maskedWebhookSecret?: string | null;
      }>("/api/v1/master/billing-gateway-settings", {}, session.accessToken)
    ]);

    if (notifRes.ok && notifRes.data) setNotifications(notifRes.data.items);
    if (whRes.ok && Array.isArray(whRes.data)) setWebhooks(whRes.data);
    if (gwRes.ok && gwRes.data) {
      setGwProvider(gwRes.data.provider || "ManualPix");
      setGwEnabled(Boolean(gwRes.data.enabled));
      setGwSandbox(Boolean(gwRes.data.sandboxMode));
      setGwPixKey(gwRes.data.pixKeyFallback || "financeiro@pitako.com.br");
      setGwMaskedApiKey(gwRes.data.maskedApiKey || null);
      setGwMaskedSecret(gwRes.data.maskedWebhookSecret || null);
    }
  }

  useEffect(() => {
    void loadAuxiliary();
  }, []);

  useEffect(() => {
    const timer = setTimeout(() => void loadInvoices(page), 200);
    return () => clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [page, statusFilter, search]);

  async function handleIssueInvoice(e: React.FormEvent) {
    e.preventDefault();
    const session = loadSession();
    if (!session) return;
    const cust = customers.find((c) => c.id === issueCustomerId);
    if (!cust?.subscriptionId) {
      onNotify("Selecione um cliente com assinatura ativa/vinculada.", "error");
      return;
    }

    const res = await apiFetch(
      `/api/v1/master/subscriptions/${cust.subscriptionId}/issue-invoice`,
      {
        method: "POST",
        body: JSON.stringify({
          referencePeriod: issuePeriod,
          dueDateUtc: `${issueDueDate}T12:00:00Z`
        })
      },
      session.accessToken
    );
    if (!res.ok) {
      onNotify(res.errorMessage || "Erro ao emitir fatura.", "error");
      return;
    }
    onNotify(`Fatura ${issuePeriod} emitida para ${cust.customerName}!`);
    await Promise.all([loadInvoices(1), onDataChanged()]);
  }

  async function handleGenerateCharge(inv: InvoiceItemDto) {
    const session = loadSession();
    if (!session) return;
    const res = await apiFetch<{
      provider: string;
      externalChargeId: string;
      paymentUrl?: string | null;
      pixCopyPaste?: string | null;
      boletoDigitableLine?: string | null;
      chargedImmediately?: boolean;
      paymentMethod?: string | null;
    }>(`/api/v1/master/invoices/${inv.id}/checkout`, { method: "POST" }, session.accessToken);
    if (!res.ok || !res.data) {
      onNotify(res.errorMessage || "Erro ao gerar cobrança no gateway.", "error");
      return;
    }
    if (res.data.chargedImmediately) {
      onNotify(`Fatura ${inv.referencePeriod} cobrada automaticamente via ${res.data.paymentMethod ?? res.data.provider}!`);
      await Promise.all([loadInvoices(page), onDataChanged()]);
      return;
    }
    setActiveChargePreview({
      ...inv,
      paymentGatewayProvider: res.data.provider,
      paymentGatewayReference: res.data.externalChargeId,
      externalPaymentUrl: res.data.paymentUrl,
      pixCopyPaste: res.data.pixCopyPaste,
      boletoDigitableLine: res.data.boletoDigitableLine
    });
    onNotify(`Cobrança gerada via ${res.data.provider} (${res.data.externalChargeId})!`);
    await loadInvoices(page);
  }

  async function handleSaveRecurringPayment(e: React.FormEvent) {
    e.preventDefault();
    const session = loadSession();
    if (!session || !recCustomerId) return;
    const res = await apiFetch(
      `/api/v1/master/customers/${recCustomerId}/recurring-payment`,
      {
        method: "PUT",
        body: JSON.stringify({
          paymentMode: recMode,
          gatewayCustomerId: recGwCustomerId.trim() || null,
          cardTokenId: recMode === "RecurringCreditCard" ? recCardToken.trim() : null,
          cardLast4: recMode === "RecurringCreditCard" ? recCardLast4.trim() : null,
          cardBrand: recMode === "RecurringCreditCard" ? recCardBrand.trim() : null
        })
      },
      session.accessToken
    );
    if (!res.ok) {
      onNotify(res.errorMessage || "Erro ao configurar cobrança recorrente.", "error");
      return;
    }
    setRecCardToken("");
    onNotify(
      recMode === "RecurringCreditCard"
        ? "Cartão tokenizado vinculado à recorrência da assinatura!"
        : "Assinatura configurada para envio automático PIX / Boleto D-10!"
    );
    await Promise.all([loadInvoices(page), onDataChanged()]);
  }

  async function handleMarkPaid(inv: InvoiceItemDto) {
    const session = loadSession();
    if (!session) return;
    const res = await apiFetch(
      `/api/v1/master/invoices/${inv.id}/mark-paid`,
      { method: "POST", body: JSON.stringify({ paymentMethod: "PIX / Baixa Master" }) },
      session.accessToken
    );
    if (!res.ok) {
      onNotify(res.errorMessage || "Erro ao baixar fatura.", "error");
      return;
    }
    onNotify(`Fatura ${inv.referencePeriod} quitada e conciliada no Financeiro SaaS!`);
    await Promise.all([loadInvoices(page), onDataChanged()]);
  }

  async function handleSaveGateway(e: React.FormEvent) {
    e.preventDefault();
    const session = loadSession();
    if (!session) return;
    const res = await apiFetch(
      "/api/v1/master/billing-gateway-settings",
      {
        method: "PUT",
        body: JSON.stringify({
          provider: gwProvider,
          enabled: gwEnabled,
          apiKey: gwApiKey,
          webhookSecret: gwWebhookSecret,
          sandboxMode: gwSandbox,
          pixKeyFallback: gwPixKey
        })
      },
      session.accessToken
    );
    if (!res.ok) {
      onNotify(res.errorMessage || "Erro ao salvar gateway SaaS.", "error");
      return;
    }
    setGwApiKey("");
    setGwWebhookSecret("");
    onNotify("Configuração do Gateway de Pagamentos SaaS salva com criptografia!");
    await loadAuxiliary();
  }

  async function handleMarkNotificationRead(id: string) {
    const session = loadSession();
    if (!session) return;
    await apiFetch(`/api/v1/master/notifications/${id}/read`, { method: "POST" }, session.accessToken);
    await loadAuxiliary();
  }

  return (
    <div className="space-y-6">
      <div className="grid gap-6 lg:grid-cols-3">
        <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5 lg:col-span-2">
          <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
            <h2 className="inline-flex items-center gap-2 text-lg font-semibold text-white">
              <CreditCard className="h-5 w-5 text-red-400" />
              <span>Faturas | Cobranças SaaS ({totalCount})</span>
            </h2>
            <button
              type="button"
              onClick={() => void Promise.all([loadInvoices(page), loadAuxiliary()])}
              className="inline-flex items-center gap-1 rounded-lg border border-zinc-700 px-3 py-1.5 text-xs font-semibold text-zinc-200 hover:bg-zinc-800"
            >
              <RefreshCw className="h-3.5 w-3.5" />
              <span>Atualizar</span>
            </button>
          </div>

          <div className="mb-4 grid gap-2 sm:grid-cols-3">
            <div className="relative sm:col-span-2">
              <Search className="pointer-events-none absolute left-3 top-2.5 h-4 w-4 text-zinc-500" />
              <input
                value={search}
                onChange={(e) => {
                  setPage(1);
                  setSearch(e.target.value);
                }}
                placeholder="Buscar cliente, período (ex: 2026-12) ou referência..."
                className="w-full rounded-lg border border-zinc-700 bg-zinc-950 py-2 pl-9 pr-3 text-xs text-white"
              />
            </div>
            <select
              value={statusFilter}
              onChange={(e) => {
                setPage(1);
                setStatusFilter(e.target.value);
              }}
              className="rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-xs text-white"
            >
              <option value="">Todos os status</option>
              <option value="Pending">Pendente</option>
              <option value="Overdue">Vencida</option>
              <option value="Paid">Paga</option>
              <option value="Voided">Cancelada</option>
            </select>
          </div>

          {activeChargePreview && (
            <div className="mb-4 rounded-xl border border-emerald-500/40 bg-emerald-950/30 p-3 text-xs">
              <div className="flex items-center justify-between gap-2">
                <p className="inline-flex items-center gap-1.5 font-bold text-emerald-300">
                  <QrCode className="h-4 w-4" />
                  <span>
                    Cobrança {activeChargePreview.paymentGatewayProvider} · Ref:{" "}
                    {activeChargePreview.paymentGatewayReference}
                  </span>
                </p>
                <button
                  type="button"
                  onClick={() => setActiveChargePreview(null)}
                  className="text-zinc-400 underline"
                >
                  Fechar
                </button>
              </div>
              {activeChargePreview.pixCopyPaste && (
                <div className="mt-2 flex items-center gap-2">
                  <code className="flex-1 truncate rounded bg-zinc-950 px-2 py-1 text-[11px] text-zinc-200">
                    {activeChargePreview.pixCopyPaste}
                  </code>
                  <button
                    type="button"
                    onClick={() => {
                      navigator.clipboard?.writeText(activeChargePreview.pixCopyPaste || "");
                      onNotify("Código PIX Copia-e-Cola copiado!");
                    }}
                    className="inline-flex items-center gap-1 rounded bg-emerald-600 px-2.5 py-1 font-semibold text-white"
                  >
                    <Copy className="h-3 w-3" />
                    <span>Copiar PIX</span>
                  </button>
                </div>
              )}
              {activeChargePreview.externalPaymentUrl && (
                <p className="mt-1 text-sky-300">Link de pagamento: {activeChargePreview.externalPaymentUrl}</p>
              )}
            </div>
          )}

          <div className="space-y-2.5">
            {invoices.length === 0 ? (
              <p className="rounded-lg border border-dashed border-zinc-800 bg-zinc-950 p-5 text-center text-xs text-zinc-400">
                {loading ? "Carregando faturas..." : "Nenhuma fatura encontrada."}
              </p>
            ) : (
              invoices.map((inv) => {
                const statusBadge =
                  inv.status === "Paid"
                    ? "bg-emerald-500/20 text-emerald-300"
                    : inv.status === "Overdue"
                      ? "bg-rose-500/20 text-rose-300"
                      : "bg-amber-500/20 text-amber-300";
                return (
                  <div key={inv.id} className="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-zinc-800 bg-zinc-950 p-3.5 text-xs">
                    <div>
                      <div className="flex flex-wrap items-center gap-2">
                        <span className="font-bold text-white">{inv.customerName}</span>
                        <span className="rounded bg-zinc-800 px-2 py-0.5 font-mono text-[10px] text-zinc-300">{inv.referencePeriod}</span>
                        <span className={`rounded-full px-2 py-0.5 text-[10px] font-bold ${statusBadge}`}>{inv.status}</span>
                        {inv.billingPaymentMode === "RecurringCreditCard" && inv.recurringCardLast4 ? (
                          <span className="rounded-full bg-indigo-500/20 px-2 py-0.5 text-[10px] font-bold text-indigo-300">
                            Cartão •••• {inv.recurringCardLast4}
                          </span>
                        ) : (
                          <span className="rounded-full bg-zinc-800 px-2 py-0.5 text-[10px] font-semibold text-zinc-300">
                            PIX / Boleto Auto
                          </span>
                        )}
                      </div>
                      <p className="mt-1 text-zinc-400">
                        Plano: <strong className="text-red-400">{inv.planName}</strong> · Valor:{" "}
                        <strong className="text-white">R$ {inv.amount.toFixed(2)}</strong> · Vencimento:{" "}
                        {new Date(inv.dueDateUtc).toLocaleDateString("pt-BR")}
                        {inv.paymentMethod ? ` · Método: ${inv.paymentMethod}` : ""}
                      </p>
                    </div>
                    <div className="flex flex-wrap gap-2">
                      {inv.status !== "Paid" && inv.status !== "Voided" && (
                        <>
                          {(inv.pixCopyPaste || inv.externalPaymentUrl) && (
                            <button
                              type="button"
                              onClick={() => setActiveChargePreview(inv)}
                              className="inline-flex items-center gap-1 rounded-lg border border-emerald-500/50 px-2.5 py-1.5 font-semibold text-emerald-300 hover:bg-emerald-950"
                            >
                              <QrCode className="h-3.5 w-3.5" />
                              <span>Ver PIX/Link</span>
                            </button>
                          )}
                          <button
                            type="button"
                            onClick={() => void handleGenerateCharge(inv)}
                            className="inline-flex items-center gap-1 rounded-lg border border-sky-500/50 px-2.5 py-1.5 font-semibold text-sky-300 hover:bg-sky-950"
                          >
                            <QrCode className="h-3.5 w-3.5" />
                            <span>{inv.billingPaymentMode === "RecurringCreditCard" ? "Cobrar Cartão" : "Gerar PIX/Link"}</span>
                          </button>
                          <button
                            type="button"
                            onClick={() => void handleMarkPaid(inv)}
                            className="inline-flex items-center gap-1 rounded-lg bg-emerald-600 px-2.5 py-1.5 font-semibold text-white hover:bg-emerald-700"
                          >
                            <CheckCircle2 className="h-3.5 w-3.5" />
                            <span>Confirmar Baixa</span>
                          </button>
                        </>
                      )}
                    </div>
                  </div>
                );
              })
            )}
          </div>

          <div className="mt-4 flex items-center justify-between border-t border-zinc-800 pt-3 text-xs text-zinc-400">
            <span>Página {page} de {totalPages}</span>
            <div className="flex gap-2">
              <button type="button" disabled={page <= 1} onClick={() => setPage((p) => p - 1)} className="rounded border border-zinc-700 px-2.5 py-1 text-white disabled:opacity-40">Anterior</button>
              <button type="button" disabled={page >= totalPages} onClick={() => setPage((p) => p + 1)} className="rounded border border-zinc-700 px-2.5 py-1 text-white disabled:opacity-40">Próxima</button>
            </div>
          </div>
        </section>

        <div className="space-y-6">
          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
            <h3 className="mb-3 inline-flex items-center gap-2 text-base font-semibold text-white">
              <FilePlus2 className="h-4 w-4 text-red-400" />
              <span>Emitir Fatura Manual</span>
            </h3>
            <form onSubmit={handleIssueInvoice} className="space-y-2.5 text-xs">
              <select
                value={issueCustomerId}
                onChange={(e) => setIssueCustomerId(e.target.value)}
                required
                className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
              >
                {customers.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.customerName}
                  </option>
                ))}
              </select>
              <input value={issuePeriod} onChange={(e) => setIssuePeriod(e.target.value)} required placeholder="Referência (ex: 2026-12)" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <input type="date" value={issueDueDate} onChange={(e) => setIssueDueDate(e.target.value)} required className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <button type="submit" className="w-full rounded-lg bg-red-600 py-2 font-semibold text-white hover:bg-red-700">
                Emitir Fatura SaaS
              </button>
            </form>
          </section>

          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
            <h3 className="mb-3 inline-flex items-center gap-2 text-base font-semibold text-white">
              <Settings className="h-4 w-4 text-red-400" />
              <span>Gateway de Pagamento SaaS</span>
            </h3>
            <form onSubmit={handleSaveGateway} className="space-y-2.5 text-xs">
              <select value={gwProvider} onChange={(e) => setGwProvider(e.target.value)} className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white">
                <option value="ManualPix">PIX Direto / Cobrança Interna PITAKO</option>
                <option value="Asaas">Asaas (PIX / Boleto / Link)</option>
                <option value="MercadoPago">Mercado Pago (PIX / Checkout)</option>
              </select>
              <input value={gwPixKey} onChange={(e) => setGwPixKey(e.target.value)} placeholder="Chave PIX recebedora PITAKO" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <input type="password" value={gwApiKey} onChange={(e) => setGwApiKey(e.target.value)} placeholder={gwMaskedApiKey ? `API Key salva (${gwMaskedApiKey})` : "API Key / Access Token do gateway"} className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <input type="password" value={gwWebhookSecret} onChange={(e) => setGwWebhookSecret(e.target.value)} placeholder={gwMaskedSecret ? `Webhook Secret (${gwMaskedSecret})` : "Segredo HMAC Webhook (obrigatório p/ callbacks)"} className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <div className="flex items-center gap-4 text-zinc-300">
                <label className="flex items-center gap-1.5"><input type="checkbox" checked={gwEnabled} onChange={(e) => setGwEnabled(e.target.checked)} /> Ativo</label>
                <label className="flex items-center gap-1.5"><input type="checkbox" checked={gwSandbox} onChange={(e) => setGwSandbox(e.target.checked)} /> Sandbox</label>
              </div>
              <button type="submit" className="inline-flex w-full items-center justify-center gap-1.5 rounded-lg bg-zinc-800 py-2 font-semibold text-white hover:bg-zinc-700">
                <ShieldCheck className="h-3.5 w-3.5 text-emerald-400" />
                <span>Salvar Gateway Criptografado</span>
              </button>
            </form>
          </section>

          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
            <h3 className="mb-3 inline-flex items-center gap-2 text-base font-semibold text-white">
              <CreditCard className="h-4 w-4 text-indigo-400" />
              <span>Recorrência (PIX D-10 / Cartão Token)</span>
            </h3>
            <form onSubmit={handleSaveRecurringPayment} className="space-y-2.5 text-xs">
              <select
                value={recCustomerId}
                onChange={(e) => {
                  const id = e.target.value;
                  setRecCustomerId(id);
                  const found = customers.find((c) => c.id === id);
                  setRecMode(found?.billingPaymentMode || "PixOrBoleto");
                  setRecGwCustomerId(found?.gatewayCustomerId || "");
                  setRecCardBrand(found?.recurringCardBrand || "Visa");
                  setRecCardLast4(found?.recurringCardLast4 || "");
                }}
                className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
              >
                {customers.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.customerName} {c.recurringCardLast4 ? `(Cartão •••• ${c.recurringCardLast4})` : "(PIX/Boleto D-10)"}
                  </option>
                ))}
              </select>
              <select
                value={recMode}
                onChange={(e) => setRecMode(e.target.value)}
                className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
              >
                <option value="PixOrBoleto">PIX / Boleto Automático (D-10 + E-mail)</option>
                <option value="RecurringCreditCard">Cartão de Crédito Recorrente (Token Gateway)</option>
              </select>
              <input
                value={recGwCustomerId}
                onChange={(e) => setRecGwCustomerId(e.target.value)}
                placeholder="ID Cliente no Gateway (ex: cus_0001)"
                className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
              />
              {recMode === "RecurringCreditCard" && (
                <>
                  <input
                    type="password"
                    value={recCardToken}
                    onChange={(e) => setRecCardToken(e.target.value)}
                    required
                    placeholder="Token seguro do cartão (Asaas / Mercado Pago)"
                    className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                  />
                  <div className="grid grid-cols-2 gap-2">
                    <input
                      value={recCardBrand}
                      onChange={(e) => setRecCardBrand(e.target.value)}
                      placeholder="Bandeira (Visa/Master)"
                      className="rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                    />
                    <input
                      value={recCardLast4}
                      onChange={(e) => setRecCardLast4(e.target.value)}
                      maxLength={4}
                      placeholder="4 últimos dígitos"
                      className="rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                    />
                  </div>
                </>
              )}
              <button type="submit" className="w-full rounded-lg bg-indigo-600 py-2 font-semibold text-white hover:bg-indigo-700">
                Salvar Modo Recorrente
              </button>
            </form>
          </section>
        </div>
      </div>

      <div className="grid gap-6 lg:grid-cols-2">
        <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
          <h3 className="mb-3 inline-flex items-center gap-2 text-base font-semibold text-white">
            <Bell className="h-4 w-4 text-amber-400" />
            <span>Notificações In-App da Régua Diária ({notifications.length})</span>
          </h3>
          <div className="max-h-64 space-y-2 overflow-y-auto text-xs">
            {notifications.length === 0 ? (
              <p className="text-zinc-500">Nenhuma notificação registrada pela régua automática ainda.</p>
            ) : (
              notifications.map((n) => (
                <div key={n.id} className="flex items-start justify-between gap-2 rounded-lg border border-zinc-800 bg-zinc-950 p-3">
                  <div>
                    <p className="font-semibold text-white">{n.subject}</p>
                    <p className="mt-0.5 text-[11px] text-zinc-400">
                      {n.noticeKind} · {new Date(n.sentAtUtc).toLocaleString("pt-BR")} · {n.isRead ? "Lida" : "Não lida"}
                    </p>
                  </div>
                  {!n.isRead && (
                    <button type="button" onClick={() => void handleMarkNotificationRead(n.id)} className="shrink-0 rounded border border-zinc-700 px-2 py-1 text-[11px] text-zinc-200 hover:bg-zinc-800">
                      Marcar lida
                    </button>
                  )}
                </div>
              ))
            )}
          </div>
        </section>

        <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
          <h3 className="mb-3 inline-flex items-center gap-2 text-base font-semibold text-white">
            <Webhook className="h-4 w-4 text-sky-400" />
            <span>Webhooks Recebidos do Gateway ({webhooks.length})</span>
          </h3>
          <div className="max-h-64 space-y-2 overflow-y-auto text-xs">
            {webhooks.length === 0 ? (
              <p className="text-zinc-500">Nenhum callback recebido em /api/v1/webhooks/saas-billing/{"{provider}"}.</p>
            ) : (
              webhooks.map((w) => (
                <div key={w.id} className="rounded-lg border border-zinc-800 bg-zinc-950 p-3">
                  <div className="flex items-center justify-between gap-2">
                    <span className="font-bold uppercase text-white">{w.provider} · {w.eventType}</span>
                    <span className={`rounded-full px-2 py-0.5 text-[10px] font-bold ${w.signatureValid ? "bg-emerald-500/20 text-emerald-300" : "bg-rose-500/20 text-rose-300"}`}>
                      {w.status}
                    </span>
                  </div>
                  <p className="mt-1 font-mono text-[11px] text-zinc-400">EventId: {w.externalEventId} · {new Date(w.receivedAtUtc).toLocaleString("pt-BR")}</p>
                  {w.errorMessage && <p className="mt-0.5 text-[11px] text-rose-400">{w.errorMessage}</p>}
                </div>
              ))
            )}
          </div>
        </section>
      </div>
    </div>
  );
}

export function MasterTicketsTab({
  customers,
  establishments,
  initialStatusFilter,
  onNotify,
  onDataChanged
}: {
  customers: MasterCustomerOption[];
  establishments: MasterStoreOption[];
  initialStatusFilter?: string | null;
  onNotify: (message: string, kind?: "success" | "error") => void;
  onDataChanged: () => Promise<void>;
}) {
  const [tickets, setTickets] = useState<TicketDto[]>([]);
  const [statusFilter, setStatusFilter] = useState(initialStatusFilter || "");
  const [search, setSearch] = useState("");
  const [page, setPage] = useState(1);
  const [totalPages, setTotalPages] = useState(1);

  useEffect(() => {
    if (initialStatusFilter !== undefined) {
      setPage(1);
      setStatusFilter(initialStatusFilter || "");
    }
  }, [initialStatusFilter]);

  const [customerId, setCustomerId] = useState("");
  const [tenantId, setTenantId] = useState("");
  const [subject, setSubject] = useState("");
  const [description, setDescription] = useState("");
  const [priority, setPriority] = useState("2");
  const [resolvingId, setResolvingId] = useState<string | null>(null);
  const [resolutionNotes, setResolutionNotes] = useState("");

  useEffect(() => {
    if (!customerId && customers.length > 0) setCustomerId(customers[0].id);
  }, [customers, customerId]);

  async function loadTickets(p = page) {
    const session = loadSession();
    if (!session) return;
    const qs = new URLSearchParams({ page: String(p), pageSize: "10" });
    if (statusFilter) qs.set("status", statusFilter);
    if (search.trim()) qs.set("search", search.trim());
    const res = await apiFetch<PagedResult<TicketDto>>(`/api/v1/master/tickets?${qs.toString()}`, {}, session.accessToken);
    if (res.ok && res.data) {
      setTickets(res.data.items);
      setTotalPages(res.data.totalPages);
    }
  }

  useEffect(() => {
    const timer = setTimeout(() => void loadTickets(page), 200);
    return () => clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [page, statusFilter, search]);

  async function handleOpenTicket(e: React.FormEvent) {
    e.preventDefault();
    const session = loadSession();
    if (!session) return;
    const res = await apiFetch(
      "/api/v1/master/tickets",
      {
        method: "POST",
        body: JSON.stringify({
          customerAccountId: customerId,
          tenantId: tenantId || null,
          subject,
          description,
          priority: Number(priority)
        })
      },
      session.accessToken
    );
    if (!res.ok) {
      onNotify(res.errorMessage || "Erro ao abrir chamado.", "error");
      return;
    }
    setSubject("");
    setDescription("");
    onNotify("Chamado de suporte registrado!");
    await Promise.all([loadTickets(1), onDataChanged()]);
  }

  async function handleResolve(ticketId: string) {
    const session = loadSession();
    if (!session) return;
    const res = await apiFetch(
      `/api/v1/master/tickets/${ticketId}/resolve`,
      { method: "POST", body: JSON.stringify({ resolutionNotes: resolutionNotes || "Resolvido pela equipe Master PITAKO." }) },
      session.accessToken
    );
    if (!res.ok) {
      onNotify(res.errorMessage || "Erro ao resolver chamado.", "error");
      return;
    }
    setResolvingId(null);
    setResolutionNotes("");
    onNotify("Chamado resolvido com sucesso!");
    await Promise.all([loadTickets(page), onDataChanged()]);
  }

  return (
    <div className="grid gap-6 lg:grid-cols-3">
      <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5 lg:col-span-2">
        <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
          <h2 className="inline-flex items-center gap-2 text-lg font-semibold text-white">
            <HeadphonesIcon className="h-5 w-5 text-red-400" />
            <span>Central de Chamados SaaS</span>
          </h2>
          <div className="flex gap-2">
            <input
              value={search}
              onChange={(e) => {
                setPage(1);
                setSearch(e.target.value);
              }}
              placeholder="Buscar assunto..."
              className="rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-1.5 text-xs text-white"
            />
            <select
              value={statusFilter}
              onChange={(e) => {
                setPage(1);
                setStatusFilter(e.target.value);
              }}
              className="rounded-lg border border-zinc-700 bg-zinc-950 px-2.5 py-1.5 text-xs text-white"
            >
              <option value="">Todos</option>
              <option value="Open">Abertos</option>
              <option value="Resolved">Resolvidos</option>
            </select>
          </div>
        </div>

        <div className="space-y-3">
          {tickets.length === 0 ? (
            <p className="rounded-lg border border-dashed border-zinc-800 bg-zinc-950 p-5 text-center text-xs text-zinc-400">
              Nenhum chamado encontrado.
            </p>
          ) : (
            tickets.map((t) => (
              <div key={t.id} className="rounded-lg border border-zinc-800 bg-zinc-950 p-4 text-xs">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div>
                    <p className="text-sm font-bold text-white">{t.subject}</p>
                    <p className="text-zinc-400">
                      Cliente: <strong className="text-zinc-200">{t.customerName}</strong> · Prioridade: {t.priority} · Status:{" "}
                      <strong className={t.status === "Resolved" ? "text-emerald-400" : "text-amber-400"}>{t.status}</strong>
                    </p>
                    <p className="mt-1 text-zinc-300">{t.description}</p>
                    {t.resolutionNotes && <p className="mt-1 text-emerald-300">Resolução: {t.resolutionNotes}</p>}
                  </div>
                  {t.status !== "Resolved" && t.status !== "Closed" && (
                    <button
                      type="button"
                      onClick={() => setResolvingId(resolvingId === t.id ? null : t.id)}
                      className="rounded-lg bg-emerald-600 px-3 py-1.5 font-semibold text-white hover:bg-emerald-700"
                    >
                      Resolver
                    </button>
                  )}
                </div>
                {resolvingId === t.id && (
                  <div className="mt-3 flex gap-2 border-t border-zinc-800 pt-2">
                    <input value={resolutionNotes} onChange={(e) => setResolutionNotes(e.target.value)} placeholder="Descreva a solução aplicada..." className="flex-1 rounded border border-zinc-700 bg-zinc-900 px-2.5 py-1.5 text-white" />
                    <button type="button" onClick={() => void handleResolve(t.id)} className="rounded bg-emerald-600 px-3 py-1.5 font-bold text-white">Confirmar</button>
                  </div>
                )}
              </div>
            ))
          )}
        </div>
        <div className="mt-4 flex items-center justify-between border-t border-zinc-800 pt-3 text-xs text-zinc-400">
          <span>Página {page} de {totalPages}</span>
          <div className="flex gap-2">
            <button type="button" disabled={page <= 1} onClick={() => setPage((p) => p - 1)} className="rounded border border-zinc-700 px-2.5 py-1 text-white disabled:opacity-40">Anterior</button>
            <button type="button" disabled={page >= totalPages} onClick={() => setPage((p) => p + 1)} className="rounded border border-zinc-700 px-2.5 py-1 text-white disabled:opacity-40">Próxima</button>
          </div>
        </div>
      </section>

      <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
        <h3 className="mb-3 text-base font-semibold text-white">Abrir Novo Chamado</h3>
        <form onSubmit={handleOpenTicket} className="space-y-3 text-xs">
          <select value={customerId} onChange={(e) => setCustomerId(e.target.value)} required className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white">
            {customers.map((c) => <option key={c.id} value={c.id}>{c.customerName}</option>)}
          </select>
          <select value={tenantId} onChange={(e) => setTenantId(e.target.value)} className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white">
            <option value="">Loja vinculada (opcional)</option>
            {establishments.map((s) => <option key={s.id} value={s.id}>{s.tradeName}</option>)}
          </select>
          <select value={priority} onChange={(e) => setPriority(e.target.value)} className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white">
            <option value="1">Baixa</option>
            <option value="2">Normal</option>
            <option value="3">Alta</option>
            <option value="4">Crítica</option>
          </select>
          <input value={subject} onChange={(e) => setSubject(e.target.value)} required placeholder="Assunto do atendimento" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
          <textarea value={description} onChange={(e) => setDescription(e.target.value)} required rows={4} placeholder="Detalhes do chamado..." className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
          <button type="submit" className="w-full rounded-lg bg-red-600 py-2 font-semibold text-white hover:bg-red-700">Registrar Chamado</button>
        </form>
      </section>
    </div>
  );
}
