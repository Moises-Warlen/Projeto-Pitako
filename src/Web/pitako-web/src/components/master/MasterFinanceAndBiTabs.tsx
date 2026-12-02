"use client";

import { useEffect, useState } from "react";
import {
  Activity,
  BarChart3,
  CheckCircle2,
  Download,
  FileSpreadsheet,
  FileText,
  Lock,
  PlusCircle,
  Search,
  ShieldAlert,
  TrendingUp,
  UserX,
  Wallet
} from "lucide-react";
import { API_BASE_URL, apiFetch, loadSession } from "@/lib/api";
import { ConfirmActionModal } from "@/components/ConfirmActionModal";
import type { MasterCustomerOption } from "./MasterBillingAndTicketsTabs";

interface MonthlyFinancialPointDto {
  monthKey: string;
  label: string;
  realizedInflow: number;
  realizedOutflow: number;
  netCashFlow: number;
}

interface CashFlowOverviewDto {
  realizedInflow: number;
  realizedOutflow: number;
  netCashFlow: number;
  openReceivablesTotal: number;
  overdueReceivablesTotal: number;
  openPayablesTotal: number;
  overduePayablesTotal: number;
  projectedBalance: number;
  dre: {
    grossSubscriptionRevenue: number;
    otherRevenue: number;
    totalRevenue: number;
    taxesTotal: number;
    gatewayFeesTotal: number;
    cloudInfraTotal: number;
    payrollTotal: number;
    marketingTotal: number;
    operationalExpensesTotal: number;
    totalExpenses: number;
    netProfit: number;
  };
  monthlySeries: MonthlyFinancialPointDto[];
}

interface SaasFinancialEntryDto {
  id: string;
  kind: string;
  category: string;
  description: string;
  counterpartyName: string;
  documentReference?: string | null;
  amount: number;
  currency: string;
  dueDateUtc: string;
  status: string;
  settledAtUtc?: string | null;
  paymentMethod?: string | null;
  sourceInvoiceId?: string | null;
}

interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

const FINANCE_CATEGORIES = [
  { value: "1", label: "Assinaturas / MRR" },
  { value: "2", label: "Taxa de Implantação / Setup" },
  { value: "9", label: "Outras Receitas" },
  { value: "4", label: "Infraestrutura Cloud / Servidores" },
  { value: "3", label: "Taxas de Gateway" },
  { value: "5", label: "Impostos e Tributos" },
  { value: "6", label: "Folha e Pró-labore" },
  { value: "7", label: "Marketing e Aquisição" },
  { value: "8", label: "Suporte e Operações" },
  { value: "10", label: "Outras Despesas" }
];

async function downloadMasterExportFile(
  endpoint: string,
  method: "GET" | "POST",
  body: object | undefined,
  fallbackFilename: string,
  onNotify: (msg: string, kind?: "success" | "error") => void
) {
  const session = loadSession();
  if (!session) return;

  const res = await fetch(`${API_BASE_URL}${endpoint}`, {
    method,
    headers: {
      Authorization: `Bearer ${session.accessToken}`,
      ...(body ? { "Content-Type": "application/json" } : {})
    },
    body: body ? JSON.stringify(body) : undefined,
    credentials: "include"
  });

  if (!res.ok) {
    onNotify(`Falha na exportação (HTTP ${res.status}).`, "error");
    return;
  }

  const blob = await res.blob();
  const cd = res.headers.get("content-disposition") || "";
  const match = cd.match(/filename="?([^";]+)"?/i);
  const filename = match?.[1] || fallbackFilename;
  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  a.href = url;
  a.download = filename;
  document.body.appendChild(a);
  a.click();
  a.remove();
  URL.revokeObjectURL(url);
  onNotify(`Arquivo '${filename}' exportado com trilha auditada!`);
}

export function MasterSaasFinanceTab({
  onNotify
}: {
  onNotify: (message: string, kind?: "success" | "error") => void;
}) {
  const [overview, setOverview] = useState<CashFlowOverviewDto | null>(null);
  const [entries, setEntries] = useState<SaasFinancialEntryDto[]>([]);
  const [page, setPage] = useState(1);
  const [totalPages, setTotalPages] = useState(1);
  const [kindFilter, setKindFilter] = useState("");
  const [statusFilter, setStatusFilter] = useState("");
  const [search, setSearch] = useState("");

  // Form CR/CP SaaS
  const [kind, setKind] = useState("2");
  const [category, setCategory] = useState("4");
  const [description, setDescription] = useState("");
  const [counterpartyName, setCounterpartyName] = useState("");
  const [amount, setAmount] = useState("");
  const [dueDate, setDueDate] = useState(() => new Date().toISOString().slice(0, 10));
  const [settleImmediately, setSettleImmediately] = useState(true);
  const [paymentMethod, setPaymentMethod] = useState("PIX Empresarial");

  async function loadOverview() {
    const session = loadSession();
    if (!session) return;
    const res = await apiFetch<CashFlowOverviewDto>("/api/v1/master/finance/overview?months=6", {}, session.accessToken);
    if (res.ok && res.data) setOverview(res.data);
  }

  async function loadEntries(p = page) {
    const session = loadSession();
    if (!session) return;
    const qs = new URLSearchParams({ page: String(p), pageSize: "10" });
    if (kindFilter) qs.set("kind", kindFilter);
    if (statusFilter) qs.set("status", statusFilter);
    if (search.trim()) qs.set("search", search.trim());
    const res = await apiFetch<PagedResult<SaasFinancialEntryDto>>(`/api/v1/master/finance/entries?${qs.toString()}`, {}, session.accessToken);
    if (res.ok && res.data) {
      setEntries(res.data.items);
      setTotalPages(res.data.totalPages);
    }
  }

  useEffect(() => {
    void loadOverview();
  }, []);

  useEffect(() => {
    const timer = setTimeout(() => void loadEntries(page), 200);
    return () => clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [page, kindFilter, statusFilter, search]);

  async function handleCreateEntry(e: React.FormEvent) {
    e.preventDefault();
    const session = loadSession();
    if (!session) return;
    const numeric = Number(amount.replace(",", "."));
    if (!Number.isFinite(numeric) || numeric <= 0) {
      onNotify("Informe um valor positivo válido.", "error");
      return;
    }

    const res = await apiFetch(
      "/api/v1/master/finance/entries",
      {
        method: "POST",
        body: JSON.stringify({
          kind: Number(kind),
          category: Number(category),
          description,
          counterpartyName,
          amount: numeric,
          currency: "BRL",
          dueDateUtc: `${dueDate}T12:00:00Z`,
          settleImmediately,
          paymentMethod: settleImmediately ? paymentMethod : null
        })
      },
      session.accessToken
    );
    if (!res.ok) {
      onNotify(res.errorMessage || "Erro ao registrar lançamento SaaS.", "error");
      return;
    }
    setDescription("");
    setCounterpartyName("");
    setAmount("");
    onNotify("Lançamento financeiro da empresa PITAKO registrado!");
    await Promise.all([loadOverview(), loadEntries(1)]);
  }

  async function handleSettle(entryId: string) {
    const session = loadSession();
    if (!session) return;
    const res = await apiFetch(
      `/api/v1/master/finance/entries/${entryId}/settle`,
      { method: "POST", body: JSON.stringify({ paymentMethod: "PIX / Conciliado Master" }) },
      session.accessToken
    );
    if (!res.ok) {
      onNotify(res.errorMessage || "Erro ao baixar título.", "error");
      return;
    }
    onNotify("Título liquidado e lançado no Fluxo de Caixa SaaS!");
    await Promise.all([loadOverview(), loadEntries(page)]);
  }

  return (
    <div className="space-y-6">
      {overview && (
        <>
          <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
            <div className="rounded-xl border border-zinc-800 bg-zinc-900 p-4">
              <p className="text-[11px] font-semibold uppercase text-zinc-400">Entradas Realizadas (Mês)</p>
              <p className="mt-1 font-mono text-xl font-extrabold text-emerald-400">R$ {overview.realizedInflow.toFixed(2)}</p>
            </div>
            <div className="rounded-xl border border-zinc-800 bg-zinc-900 p-4">
              <p className="text-[11px] font-semibold uppercase text-zinc-400">Saídas Realizadas (Mês)</p>
              <p className="mt-1 font-mono text-xl font-extrabold text-rose-400">R$ {overview.realizedOutflow.toFixed(2)}</p>
            </div>
            <div className="rounded-xl border border-zinc-800 bg-zinc-900 p-4">
              <p className="text-[11px] font-semibold uppercase text-zinc-400">Lucro Líquido (DRE Mês)</p>
              <p className={`mt-1 font-mono text-xl font-extrabold ${overview.dre.netProfit >= 0 ? "text-white" : "text-rose-400"}`}>
                R$ {overview.dre.netProfit.toFixed(2)}
              </p>
            </div>
            <div className="rounded-xl border border-zinc-800 bg-zinc-900 p-4">
              <p className="text-[11px] font-semibold uppercase text-zinc-400">Saldo Projetado (CR - CP)</p>
              <p className="mt-1 font-mono text-xl font-extrabold text-sky-400">R$ {overview.projectedBalance.toFixed(2)}</p>
              <p className="text-[11px] text-zinc-400">CR aberto: R$ {overview.openReceivablesTotal.toFixed(2)} · CP: R$ {overview.openPayablesTotal.toFixed(2)}</p>
            </div>
          </div>

          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
            <h3 className="mb-3 inline-flex items-center gap-2 text-base font-semibold text-white">
              <Wallet className="h-4 w-4 text-red-400" />
              <span>DRE Operacional Exclusiva da Operadora PITAKO SaaS</span>
            </h3>
            <div className="grid gap-2 text-xs sm:grid-cols-2 lg:grid-cols-4">
              <div className="rounded-lg bg-zinc-950 p-3"><span className="text-zinc-400">Assinaturas / MRR:</span> <strong className="block font-mono text-emerald-300">R$ {overview.dre.grossSubscriptionRevenue.toFixed(2)}</strong></div>
              <div className="rounded-lg bg-zinc-950 p-3"><span className="text-zinc-400">Impostos &amp; Gateway:</span> <strong className="block font-mono text-rose-300">R$ {(overview.dre.taxesTotal + overview.dre.gatewayFeesTotal).toFixed(2)}</strong></div>
              <div className="rounded-lg bg-zinc-950 p-3"><span className="text-zinc-400">Cloud, Folha &amp; Marketing:</span> <strong className="block font-mono text-rose-300">R$ {(overview.dre.cloudInfraTotal + overview.dre.payrollTotal + overview.dre.marketingTotal).toFixed(2)}</strong></div>
              <div className="rounded-lg bg-zinc-950 p-3"><span className="text-zinc-400">Resultado Líquido:</span> <strong className="block font-mono text-white">R$ {overview.dre.netProfit.toFixed(2)}</strong></div>
            </div>
          </section>
        </>
      )}

      <div className="grid gap-6 lg:grid-cols-3">
        <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5 lg:col-span-2">
          <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
            <h3 className="text-base font-semibold text-white">Contas a Receber &amp; Pagar do SaaS</h3>
            <div className="flex flex-wrap gap-2">
              <div className="relative">
                <Search className="pointer-events-none absolute left-2.5 top-2 h-3.5 w-3.5 text-zinc-500" />
                <input value={search} onChange={(e) => { setPage(1); setSearch(e.target.value); }} placeholder="Buscar..." className="rounded-lg border border-zinc-700 bg-zinc-950 py-1.5 pl-8 pr-2.5 text-xs text-white" />
              </div>
              <select value={kindFilter} onChange={(e) => { setPage(1); setKindFilter(e.target.value); }} className="rounded-lg border border-zinc-700 bg-zinc-950 px-2 py-1.5 text-xs text-white">
                <option value="">Receitas + Despesas</option>
                <option value="Receivable">Receitas (CR)</option>
                <option value="Payable">Despesas (CP)</option>
              </select>
              <select value={statusFilter} onChange={(e) => { setPage(1); setStatusFilter(e.target.value); }} className="rounded-lg border border-zinc-700 bg-zinc-950 px-2 py-1.5 text-xs text-white">
                <option value="">Todos</option>
                <option value="Open">Em aberto</option>
                <option value="Settled">Liquidados</option>
                <option value="Overdue">Vencidos</option>
              </select>
            </div>
          </div>

          <div className="space-y-2.5">
            {entries.length === 0 ? (
              <p className="rounded-lg border border-dashed border-zinc-800 bg-zinc-950 p-5 text-center text-xs text-zinc-400">Nenhum título financeiro registrado ainda.</p>
            ) : (
              entries.map((e) => (
                <div key={e.id} className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-zinc-800 bg-zinc-950 p-3 text-xs">
                  <div>
                    <div className="flex flex-wrap items-center gap-2">
                      <span className={`rounded px-2 py-0.5 text-[10px] font-bold ${e.kind === "Receivable" ? "bg-emerald-500/20 text-emerald-300" : "bg-rose-500/20 text-rose-300"}`}>
                        {e.kind === "Receivable" ? "CR" : "CP"}
                      </span>
                      <strong className="text-white">{e.description}</strong>
                      <span className="text-zinc-400">({e.category})</span>
                    </div>
                    <p className="mt-1 text-zinc-400">
                      {e.counterpartyName} · Venc.: {new Date(e.dueDateUtc).toLocaleDateString("pt-BR")} · Status: <strong className="text-zinc-200">{e.status}</strong> ·{" "}
                      <strong className="font-mono text-white">R$ {e.amount.toFixed(2)}</strong>
                    </p>
                  </div>
                  {e.status !== "Settled" && e.status !== "Cancelled" && (
                    <button type="button" onClick={() => void handleSettle(e.id)} className="inline-flex items-center gap-1 rounded-lg bg-emerald-600 px-2.5 py-1.5 font-semibold text-white hover:bg-emerald-700">
                      <CheckCircle2 className="h-3.5 w-3.5" />
                      <span>Baixar</span>
                    </button>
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
          <h3 className="mb-3 inline-flex items-center gap-2 text-base font-semibold text-white">
            <PlusCircle className="h-4 w-4 text-red-500" />
            <span>Novo Lançamento SaaS</span>
          </h3>
          <form onSubmit={handleCreateEntry} className="space-y-2.5 text-xs">
            <select value={kind} onChange={(e) => setKind(e.target.value)} className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white">
              <option value="2">Despesa (Contas a Pagar)</option>
              <option value="1">Receita (Contas a Receber)</option>
            </select>
            <select value={category} onChange={(e) => setCategory(e.target.value)} className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white">
              {FINANCE_CATEGORIES.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
            </select>
            <input value={description} onChange={(e) => setDescription(e.target.value)} required placeholder="Descrição (ex: Servidor AWS / Impostos)" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
            <input value={counterpartyName} onChange={(e) => setCounterpartyName(e.target.value)} required placeholder="Fornecedor / Pagador" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
            <input value={amount} onChange={(e) => setAmount(e.target.value)} required placeholder="Valor R$ (ex: 350.00)" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
            <input type="date" value={dueDate} onChange={(e) => setDueDate(e.target.value)} required className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
            <label className="flex items-center gap-2 text-zinc-200">
              <input type="checkbox" checked={settleImmediately} onChange={(e) => setSettleImmediately(e.target.checked)} />
              Já liquidado no caixa hoje
            </label>
            {settleImmediately && (
              <input value={paymentMethod} onChange={(e) => setPaymentMethod(e.target.value)} placeholder="Forma pagamento" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
            )}
            <button type="submit" className="w-full rounded-lg bg-red-600 py-2 font-semibold text-white hover:bg-red-700">Lançar no Financeiro SaaS</button>
          </form>
        </section>
      </div>
    </div>
  );
}

export function MasterBiAndReportsTab({
  onNotify
}: {
  onNotify: (message: string, kind?: "success" | "error") => void;
}) {
  const [analytics, setAnalytics] = useState<{
    summary: {
      mrr: number;
      arr: number;
      arpu: number;
      churnRatePercent: number;
      delinquencyRatePercent: number;
      trialToPaidConversionPercent: number;
      totalCustomers: number;
      payingCustomers: number;
      trialingCustomers: number;
      planBreakdown: Array<{ planName: string; activeOrPastDueCount: number; trialCount: number; monthlyMrrContribution: number }>;
      financialSeries: MonthlyFinancialPointDto[];
    };
    segmentDistribution: Array<{ segmentCode: string; count: number; activeCount: number }>;
    storeUsageMetrics: Array<{ tenantId: string; tradeName: string; slug: string; segmentCode: string; status: string; ordersCount: number; grossOrdersVolume: number }>;
  } | null>(null);
  const [hoveredMonth, setHoveredMonth] = useState<MonthlyFinancialPointDto | null>(null);
  const [datasetType, setDatasetType] = useState("finance_dre");

  useEffect(() => {
    const session = loadSession();
    if (!session) return;
    apiFetch<typeof analytics>("/api/v1/master/analytics?months=6", {}, session.accessToken).then((res) => {
      if (res.ok && res.data) setAnalytics(res.data);
    });
  }, []);

  if (!analytics) {
    return <p className="rounded-xl border border-zinc-800 bg-zinc-900 p-6 text-center text-xs text-zinc-400">Carregando indicadores de Inteligência de Negócio (BI)...</p>;
  }

  const { summary, segmentDistribution, storeUsageMetrics } = analytics;
  const maxChartVal = Math.max(
    1,
    ...summary.financialSeries.map((p) => Math.max(p.realizedInflow, p.realizedOutflow, Math.abs(p.netCashFlow)))
  );

  return (
    <div className="space-y-6">
      <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-6">
        <div className="rounded-xl border border-zinc-800 bg-zinc-900 p-4"><p className="text-[11px] text-zinc-400">MRR Contratado</p><p className="mt-1 font-mono text-lg font-extrabold text-white">R$ {summary.mrr.toFixed(2)}</p></div>
        <div className="rounded-xl border border-zinc-800 bg-zinc-900 p-4"><p className="text-[11px] text-zinc-400">ARR Projetado</p><p className="mt-1 font-mono text-lg font-extrabold text-emerald-400">R$ {summary.arr.toFixed(2)}</p></div>
        <div className="rounded-xl border border-zinc-800 bg-zinc-900 p-4"><p className="text-[11px] text-zinc-400">ARPU Médio</p><p className="mt-1 font-mono text-lg font-extrabold text-white">R$ {summary.arpu.toFixed(2)}</p></div>
        <div className="rounded-xl border border-zinc-800 bg-zinc-900 p-4"><p className="text-[11px] text-zinc-400">Churn (%)</p><p className="mt-1 text-lg font-extrabold text-amber-400">{summary.churnRatePercent.toFixed(1)}%</p></div>
        <div className="rounded-xl border border-zinc-800 bg-zinc-900 p-4"><p className="text-[11px] text-zinc-400">Inadimplência (%)</p><p className="mt-1 text-lg font-extrabold text-rose-400">{summary.delinquencyRatePercent.toFixed(1)}%</p></div>
        <div className="rounded-xl border border-zinc-800 bg-zinc-900 p-4"><p className="text-[11px] text-zinc-400">Conversão Trial</p><p className="mt-1 text-lg font-extrabold text-sky-400">{summary.trialToPaidConversionPercent.toFixed(1)}%</p></div>
      </div>

      <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
        <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
          <h3 className="inline-flex items-center gap-2 text-base font-semibold text-white">
            <TrendingUp className="h-4 w-4 text-red-400" />
            <span>Receitas x Despesas x Resultado Mensal (Últimos 6 Meses)</span>
          </h3>
          {hoveredMonth && (
            <span className="rounded-lg bg-zinc-950 px-3 py-1 font-mono text-xs text-zinc-200">
              {hoveredMonth.label} · Entrada: R$ {hoveredMonth.realizedInflow.toFixed(2)} · Saída: R$ {hoveredMonth.realizedOutflow.toFixed(2)} · Líq.: R$ {hoveredMonth.netCashFlow.toFixed(2)}
            </span>
          )}
        </div>
        <div className="overflow-x-auto">
          <svg viewBox="0 0 600 190" className="h-52 w-full min-w-[420px]">
            <line x1="30" y1="155" x2="585" y2="155" stroke="#27272a" strokeWidth="1" />
            {summary.financialSeries.map((pt, idx) => {
              const xBase = 48 + idx * 88;
              const inH = Math.max(4, Math.round((pt.realizedInflow / maxChartVal) * 125));
              const outH = Math.max(4, Math.round((pt.realizedOutflow / maxChartVal) * 125));
              return (
                <g key={pt.monthKey} onMouseEnter={() => setHoveredMonth(pt)} className="cursor-pointer">
                  <rect x={xBase} y={155 - inH} width="24" height={inH} rx="4" fill="#10b981" />
                  <rect x={xBase + 28} y={155 - outH} width="24" height={outH} rx="4" fill="#ef4444" />
                  <text x={xBase + 26} y="175" textAnchor="middle" fill="#a1a1aa" fontSize="11">{pt.label}</text>
                </g>
              );
            })}
          </svg>
        </div>
      </section>

      <div className="grid gap-6 lg:grid-cols-2">
        <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
          <h3 className="mb-3 inline-flex items-center gap-2 text-base font-semibold text-white">
            <BarChart3 className="h-4 w-4 text-red-400" />
            <span>Receita MRR por Plano &amp; Segmentos</span>
          </h3>
          <div className="space-y-2.5 text-xs">
            {summary.planBreakdown.map((p) => {
              const pct = summary.mrr > 0 ? Math.min(100, Math.round((p.monthlyMrrContribution / summary.mrr) * 100)) : 0;
              return (
                <div key={p.planName}>
                  <div className="flex justify-between text-zinc-200">
                    <span>{p.planName} ({p.activeOrPastDueCount} ativas · {p.trialCount} trial)</span>
                    <span className="font-mono">R$ {p.monthlyMrrContribution.toFixed(2)}</span>
                  </div>
                  <div className="mt-1 h-2 rounded-full bg-zinc-800">
                    <div className="h-2 rounded-full bg-red-600" style={{ width: `${pct}%` }} />
                  </div>
                </div>
              );
            })}
          </div>
          <div className="mt-4 flex flex-wrap gap-2 border-t border-zinc-800 pt-3 text-[11px]">
            {segmentDistribution.map((s) => (
              <span key={s.segmentCode} className="rounded-full border border-zinc-700 bg-zinc-950 px-2.5 py-1 text-zinc-200">
                <strong className="uppercase text-red-400">{s.segmentCode}</strong>: {s.count} ({s.activeCount} ativas)
              </span>
            ))}
          </div>
        </section>

        <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
          <h3 className="mb-3 inline-flex items-center gap-2 text-base font-semibold text-white">
            <Download className="h-4 w-4 text-emerald-400" />
            <span>Exportação Auditada de Relatórios Master</span>
          </h3>
          <div className="space-y-3 text-xs">
            <select value={datasetType} onChange={(e) => setDatasetType(e.target.value)} className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white">
              <option value="finance_dre">DRE Executivo SaaS</option>
              <option value="cash_flow">Fluxo de Caixa SaaS</option>
              <option value="invoices">Faturas e Mensalidades</option>
              <option value="customers_portfolio">Carteira de Clientes &amp; Planos</option>
              <option value="analytics_summary">Indicadores BI (MRR / Churn)</option>
            </select>
            <div className="grid grid-cols-3 gap-2">
              <button
                type="button"
                onClick={() => void downloadMasterExportFile("/api/v1/master/reports/export", "POST", { datasetType, format: 3 }, `pitako-${datasetType}.pdf`, onNotify)}
                className="inline-flex items-center justify-center gap-1.5 rounded-lg bg-red-600 py-2 font-semibold text-white hover:bg-red-700"
              >
                <FileText className="h-3.5 w-3.5" />
                <span>PDF</span>
              </button>
              <button
                type="button"
                onClick={() => void downloadMasterExportFile("/api/v1/master/reports/export", "POST", { datasetType, format: 2 }, `pitako-${datasetType}.xlsx`, onNotify)}
                className="inline-flex items-center justify-center gap-1.5 rounded-lg bg-emerald-600 py-2 font-semibold text-white hover:bg-emerald-700"
              >
                <FileSpreadsheet className="h-3.5 w-3.5" />
                <span>Excel</span>
              </button>
              <button
                type="button"
                onClick={() => void downloadMasterExportFile("/api/v1/master/reports/export", "POST", { datasetType, format: 1 }, `pitako-${datasetType}.csv`, onNotify)}
                className="inline-flex items-center justify-center gap-1.5 rounded-lg border border-zinc-600 py-2 font-semibold text-white hover:bg-zinc-800"
              >
                <Download className="h-3.5 w-3.5" />
                <span>CSV</span>
              </button>
            </div>
          </div>

          <h4 className="mb-2 mt-5 text-xs font-semibold uppercase text-zinc-400">Uso Agregado por Loja (Sem PII)</h4>
          <div className="max-h-44 space-y-1.5 overflow-y-auto text-xs">
            {storeUsageMetrics.map((m) => (
              <div key={m.tenantId} className="flex items-center justify-between rounded bg-zinc-950 px-3 py-1.5">
                <span className="truncate text-zinc-200">{m.tradeName} <span className="text-zinc-500">({m.segmentCode})</span></span>
                <span className="font-mono text-zinc-300">{m.ordersCount} pedidos · R$ {m.grossOrdersVolume.toFixed(2)}</span>
              </div>
            ))}
          </div>
        </section>
      </div>
    </div>
  );
}

export function MasterAuditAndLgpdTab({
  customers,
  onNotify,
  onDataChanged
}: {
  customers: MasterCustomerOption[];
  onNotify: (message: string, kind?: "success" | "error") => void;
  onDataChanged: () => Promise<void>;
}) {
  const [securityLogs, setSecurityLogs] = useState<Array<{ id: string; eventType: string; email?: string | null; actionDescription: string; succeeded: boolean; occurredAtUtc: string }>>([]);
  const [financeLogs, setFinanceLogs] = useState<Array<{ id: string; entityType: string; action: string; reason: string; occurredAtUtc: string }>>([]);
  const [lgpdCustomerId, setLgpdCustomerId] = useState("");
  const [confirmAnon, setConfirmAnon] = useState(false);

  useEffect(() => {
    if (!lgpdCustomerId && customers.length > 0) setLgpdCustomerId(customers[0].id);
  }, [customers, lgpdCustomerId]);

  async function loadAudit() {
    const session = loadSession();
    if (!session) return;
    const [secRes, finRes] = await Promise.all([
      apiFetch<PagedResult<{ id: string; eventType: string; email?: string | null; actionDescription: string; succeeded: boolean; occurredAtUtc: string }>>(
        "/api/v1/master/security-audit-logs?page=1&pageSize=20",
        {},
        session.accessToken
      ),
      apiFetch<PagedResult<{ id: string; entityType: string; action: string; reason: string; occurredAtUtc: string }>>(
        "/api/v1/master/finance/audit-logs?page=1&pageSize=20",
        {},
        session.accessToken
      )
    ]);
    if (secRes.ok && secRes.data) setSecurityLogs(secRes.data.items);
    if (finRes.ok && finRes.data) setFinanceLogs(finRes.data.items);
  }

  useEffect(() => {
    void loadAudit();
  }, []);

  async function executeAnonymize() {
    const session = loadSession();
    if (!session || !lgpdCustomerId) return;
    const res = await apiFetch(`/api/v1/master/lgpd/customers/${lgpdCustomerId}/anonymize`, { method: "POST" }, session.accessToken);
    if (!res.ok) {
      onNotify(res.errorMessage || "Erro ao aplicar anonimização LGPD.", "error");
      return;
    }
    onNotify("Titular anonimizado via LGPD e acessos vinculados revogados preservando histórico contábil!");
    await Promise.all([loadAudit(), onDataChanged()]);
  }

  return (
    <div className="space-y-6">
      <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
        <h3 className="mb-2 inline-flex items-center gap-2 text-base font-semibold text-white">
          <Lock className="h-4 w-4 text-amber-400" />
          <span>Central LGPD do Titular Contratante SaaS</span>
        </h3>
        <p className="mb-3 text-xs text-zinc-400">
          Exporte dados pessoais do titular (portabilidade JSON) ou execute anonimização irreversível mantendo registros fiscais e contábeis.
        </p>
        <div className="flex flex-wrap items-center gap-2 text-xs">
          <select value={lgpdCustomerId} onChange={(e) => setLgpdCustomerId(e.target.value)} className="min-w-[240px] rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white">
            {customers.map((c) => <option key={c.id} value={c.id}>{c.customerName} ({c.billingEmail})</option>)}
          </select>
          <button
            type="button"
            disabled={!lgpdCustomerId}
            onClick={() => void downloadMasterExportFile(`/api/v1/master/lgpd/customers/${lgpdCustomerId}/export`, "GET", undefined, `lgpd-titular-${lgpdCustomerId}.json`, onNotify)}
            className="inline-flex items-center gap-1.5 rounded-lg bg-sky-600 px-3 py-2 font-semibold text-white hover:bg-sky-700 disabled:opacity-40"
          >
            <Download className="h-3.5 w-3.5" />
            <span>Exportar Dados LGPD</span>
          </button>
          <button
            type="button"
            disabled={!lgpdCustomerId}
            onClick={() => setConfirmAnon(true)}
            className="inline-flex items-center gap-1.5 rounded-lg bg-rose-700 px-3 py-2 font-semibold text-white hover:bg-rose-800 disabled:opacity-40"
          >
            <UserX className="h-3.5 w-3.5" />
            <span>Anonimizar Titular</span>
          </button>
        </div>
      </section>

      <div className="grid gap-6 lg:grid-cols-2">
        <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
          <h3 className="mb-3 inline-flex items-center gap-2 text-base font-semibold text-white">
            <ShieldAlert className="h-4 w-4 text-red-400" />
            <span>Auditoria de Segurança ({securityLogs.length})</span>
          </h3>
          <div className="max-h-80 space-y-2 overflow-y-auto text-xs">
            {securityLogs.map((l) => (
              <div key={l.id} className="rounded-lg border border-zinc-800 bg-zinc-950 p-3">
                <div className="flex justify-between">
                  <strong className="text-white">{l.eventType}</strong>
                  <span className={l.succeeded ? "text-emerald-400" : "text-rose-400"}>{l.succeeded ? "OK" : "Bloqueado"}</span>
                </div>
                <p className="mt-0.5 text-zinc-300">{l.actionDescription}</p>
                <p className="mt-0.5 text-[11px] text-zinc-500">{l.email || "Sistema"} · {new Date(l.occurredAtUtc).toLocaleString("pt-BR")}</p>
              </div>
            ))}
          </div>
        </section>

        <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
          <h3 className="mb-3 inline-flex items-center gap-2 text-base font-semibold text-white">
            <Activity className="h-4 w-4 text-emerald-400" />
            <span>Auditoria Financeira &amp; Exportações ({financeLogs.length})</span>
          </h3>
          <div className="max-h-80 space-y-2 overflow-y-auto text-xs">
            {financeLogs.length === 0 ? (
              <p className="text-zinc-500">Nenhuma operação financeira auditada ainda.</p>
            ) : (
              financeLogs.map((l) => (
                <div key={l.id} className="rounded-lg border border-zinc-800 bg-zinc-950 p-3">
                  <div className="flex justify-between">
                    <strong className="text-white">{l.entityType} · {l.action}</strong>
                    <span className="text-[11px] text-zinc-500">{new Date(l.occurredAtUtc).toLocaleString("pt-BR")}</span>
                  </div>
                  <p className="mt-0.5 text-zinc-300">{l.reason}</p>
                </div>
              ))
            )}
          </div>
        </section>
      </div>

      {confirmAnon && (
        <ConfirmActionModal
          open={confirmAnon}
          title="Confirmar Anonimização LGPD"
          message="Esta ação substitui permanentemente nome, e-mail, CPF/CNPJ e telefone do titular, cancela assinaturas e desativa acessos das lojas vinculadas. Deseja prosseguir?"
          confirmLabel="Anonimizar Agora"
          onCancel={() => setConfirmAnon(false)}
          onConfirm={async () => {
            setConfirmAnon(false);
            await executeAnonymize();
          }}
        />
      )}
    </div>
  );
}
