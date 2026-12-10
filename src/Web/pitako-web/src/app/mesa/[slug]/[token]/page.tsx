"use client";

import { Bell, CheckCircle2, ChevronLeft, ChevronRight, CreditCard, Menu, Plus, QrCode, Receipt, Utensils, X } from "lucide-react";
import { useCallback, useEffect, useState } from "react";
import { QrCodeMatrix } from "@/components/QrCodeMatrix";
import { StoreBrandShell, StoreBrandTheme } from "@/components/StoreBrandShell";
import { ModifierSelectionPayload, ProductCustomizationModal } from "@/components/storefront/ProductCustomizationModal";
import { formatBrl, ProductMediaFrame } from "@/components/storefront/ProductMediaFrame";
import { apiFetch, loadSession, resolveMediaUrl } from "@/lib/api";
import { MenuProduct, PublicMenuResponse } from "@/types/menu";

interface QrSummaryDto {
  sessionToken: string;
  tableCode: string;
  storeBranding?: {
    storeName?: string;
    logoUrl?: string | null;
    primaryColorHex?: string;
    secondaryColorHex?: string;
    accentColorHex?: string;
  } | null;
  waiterCallConfig?: {
    enabled: boolean;
    staffLabel: string;
  };
  serviceChargeConfig?: {
    enabled: boolean;
    percent: number;
  };
  tab?: {
    id: string;
    tabCode: string;
    serviceChargePercent?: number;
    itemsSubtotal: number;
    serviceChargeAmount: number;
    totalAmount: number;
    remainingBalance: number;
    items: Array<{ id: string; itemTitle: string; customizationSummary: string; quantity: number; lineSubtotal: number }>;
  } | null;
}

const MESA_ITEMS_PER_PAGE = 6;

export default function QrTableSelfServicePage({ params }: { params: { slug: string; token: string } }) {
  const [theme, setTheme] = useState<StoreBrandTheme>({
    tradeName: `Mesa · ${params.slug}`,
    primaryColorHex: "#4C1D95",
    secondaryColorHex: "#FAF5FF",
    accentColorHex: "#F59E0B"
  });
  const [menu, setMenu] = useState<PublicMenuResponse | null>(null);
  const [summary, setSummary] = useState<QrSummaryDto | null>(null);
  const [activeCatId, setActiveCatId] = useState("all");
  const [menuOpen, setMenuOpen] = useState(false);
  const [page, setPage] = useState(1);
  const [modalProduct, setModalProduct] = useState<MenuProduct | null>(null);
  const [feedback, setFeedback] = useState<string | null>(null);
  const [splitCount, setSplitCount] = useState(1);
  const [pixData, setPixData] = useState<{ pixBrCode?: string | null; amountToPay?: number; pixKeyDisplay?: string; alreadyPaid?: boolean; hasMercadoPagoPoint?: boolean } | null>(null);
  const [hasMercadoPagoPoint, setHasMercadoPagoPoint] = useState(false);
  const [mesaPointIntentId, setMesaPointIntentId] = useState<string | null>(null);
  const [mesaPointStatus, setMesaPointStatus] = useState<string | null>(null);
  const [requestBillOpen, setRequestBillOpen] = useState(false);
  const [billPayMethod, setBillPayMethod] = useState<"PIX" | "Cartão Crédito" | "Cartão Débito" | "Dinheiro">("PIX");
  const [billNeedChange, setBillNeedChange] = useState(false);
  const [billChangeFor, setBillChangeFor] = useState("");
  const [isOperatorSession] = useState<boolean>(() => {
    const s = loadSession();
    return Boolean(s && s.scope === "Establishment" && (!s.storeSlug || s.storeSlug.toLowerCase() === params.slug.toLowerCase()));
  });

  const loadTableData = useCallback(async () => {
    const [storeRes, sumRes, menuRes, payCfgRes] = await Promise.all([
      apiFetch<{
        tradeName: string;
        formattedCnpj: string;
        branding: { logoUrl?: string; primaryColorHex: string; secondaryColorHex: string; accentColorHex: string };
      }>(`/api/v1/public/store/${params.slug}/`),
      apiFetch<QrSummaryDto>(`/api/v1/public/qr/${params.slug}/${params.token}/summary`),
      apiFetch<PublicMenuResponse>(`/api/v1/public/store/${params.slug}/menu`),
      apiFetch<{ hasMercadoPagoPoint?: boolean }>(`/api/v1/public/store/${params.slug}/payment-config`)
    ]);
    if (payCfgRes.ok && payCfgRes.data) {
      setHasMercadoPagoPoint(Boolean(payCfgRes.data.hasMercadoPagoPoint));
    }

    const storeData = storeRes.ok && storeRes.data ? storeRes.data : null;
    const sumData = sumRes.ok && sumRes.data ? sumRes.data : null;
    const sumBrand = sumData?.storeBranding;
    const resolvedTradeName = storeData?.tradeName || sumBrand?.storeName || `Mesa · ${params.slug}`;
    const resolvedLogoUrl = storeData?.branding?.logoUrl || sumBrand?.logoUrl || null;

    if (storeData || sumBrand) {
      setTheme({
        tradeName: resolvedTradeName,
        formattedCnpj: storeData?.formattedCnpj || "",
        logoUrl: resolvedLogoUrl,
        primaryColorHex: storeData?.branding?.primaryColorHex || sumBrand?.primaryColorHex || "#4C1D95",
        secondaryColorHex: storeData?.branding?.secondaryColorHex || sumBrand?.secondaryColorHex || "#FAF5FF",
        accentColorHex: storeData?.branding?.accentColorHex || sumBrand?.accentColorHex || "#F59E0B"
      });

      if (typeof document !== "undefined") {
        const tableLabel = sumData?.tableCode ? `Mesa ${sumData.tableCode}` : "Mesa";
        document.title = `${resolvedTradeName} · ${tableLabel}`;
        const iconHref = resolveMediaUrl(resolvedLogoUrl);
        if (iconHref) {
          document.querySelectorAll('link[rel="icon"], link[rel="shortcut icon"], link[rel="apple-touch-icon"]').forEach((el) => {
            el.setAttribute("href", iconHref);
          });
        }
      }
    }
    if (sumData) setSummary(sumData);
    if (menuRes.ok && menuRes.data) setMenu(menuRes.data);
  }, [params.slug, params.token]);

  useEffect(() => {
    void loadTableData();
  }, [loadTableData]);

  useEffect(() => {
    const hasOpenBalance = (summary?.tab?.remainingBalance ?? 0) > 0;
    const hasPendingPix = Boolean(pixData?.pixBrCode && !pixData.alreadyPaid);
    if (!hasOpenBalance && !hasPendingPix) return;
    const poll = window.setInterval(() => {
      void loadTableData();
    }, 3000);
    return () => window.clearInterval(poll);
  }, [summary?.tab?.remainingBalance, pixData?.pixBrCode, pixData?.alreadyPaid, loadTableData]);

  useEffect(() => {
    if (!feedback) return;
    const t = setTimeout(() => setFeedback(null), 2600);
    return () => clearTimeout(t);
  }, [feedback]);

  async function callWaiter(callType: number, label: string) {
    const targetToken = summary?.sessionToken || params.token;
    const res = await apiFetch(`/api/v1/public/qr/${params.slug}/${targetToken}/waiter-call`, {
      method: "POST",
      body: JSON.stringify({ callType, notes: label })
    });
    if (!res.ok && res.status === 409) {
      await loadTableData();
      return;
    }
    setFeedback(res.ok ? `Chamado enviado ao salão: ${label}.` : res.errorMessage || "Erro ao chamar garçom.");
  }

  async function addProductToTable(payload: {
    productId: string;
    variationId?: string;
    modifiers: ModifierSelectionPayload[];
    quantity: number;
    notes?: string;
  }) {
    const res = await apiFetch<QrSummaryDto>(`/api/v1/public/qr/${params.slug}/${params.token}/items`, {
      method: "POST",
      body: JSON.stringify({
        productId: payload.productId,
        variationId: payload.variationId || null,
        modifiers: payload.modifiers,
        quantity: payload.quantity,
        notes: payload.notes
      })
    });
    if (!res.ok || !res.data) throw new Error(res.errorMessage || "Não foi possível lançar na mesa.");
    setSummary((prev) =>
      res.data
        ? {
            ...res.data,
            waiterCallConfig: res.data.waiterCallConfig ?? prev?.waiterCallConfig,
            serviceChargeConfig: res.data.serviceChargeConfig ?? prev?.serviceChargeConfig
          }
        : prev
    );
    setModalProduct(null);
    setFeedback("Pedido enviado direto para sua mesa e cozinha!");
  }

  async function handleTablePointPay(paymentType: "credit_card" | "debit_card" | "qr") {
    setMesaPointStatus("Enviando valor da comanda para a maquininha Point...");
    const res = await apiFetch<{ ok: boolean; intentId?: string; amount?: number; errorMessage?: string }>(
      `/api/v1/public/qr/${params.slug}/${params.token}/point/intent`,
      {
        method: "POST",
        body: JSON.stringify({ paymentType, splitCount })
      }
    );
    if (res.ok && res.data?.intentId) {
      setMesaPointIntentId(res.data.intentId);
      setMesaPointStatus(`Valor enviado (${formatBrl(res.data.amount ?? 0)})! Passe/aproxime o cartão ou PIX na maquininha Point.`);
    } else {
      setMesaPointStatus(res.errorMessage || "Não foi possível acionar a maquininha Point.");
    }
  }

  useEffect(() => {
    if (!mesaPointIntentId) return;
    let active = true;
    const timer = window.setInterval(async () => {
      const res = await apiFetch<{ state: string; isApproved: boolean; isTerminalFailure: boolean; amount: number }>(
        `/api/v1/public/qr/${params.slug}/${params.token}/point/intent/${encodeURIComponent(mesaPointIntentId)}`
      );
      if (!active || !res.ok || !res.data) return;
      if (res.data.isApproved) {
        window.clearInterval(timer);
        setMesaPointIntentId(null);
        setMesaPointStatus(null);
        setFeedback(`Pagamento de ${formatBrl(res.data.amount)} aprovado na maquininha Point! Comanda atualizada.`);
        await loadTableData();
      } else if (res.data.isTerminalFailure) {
        window.clearInterval(timer);
        setMesaPointIntentId(null);
        setMesaPointStatus(`Transação cancelada na maquininha (${res.data.state}).`);
      }
    }, 2500);
    return () => {
      active = false;
      window.clearInterval(timer);
    };
  }, [mesaPointIntentId, params.slug, params.token, loadTableData]);

  async function handleTablePay(method: string, confirmImmediatePayment: boolean) {
    const res = await apiFetch<{
      alreadyPaid?: boolean;
      amountToPay?: number;
      remainingBalance?: number;
      pixBrCode?: string | null;
      pixKeyDisplay?: string;
      message?: string;
    }>(`/api/v1/public/qr/${params.slug}/${params.token}/pay`, {
      method: "POST",
      body: JSON.stringify({ paymentMethod: method, splitCount, confirmImmediatePayment })
    });
    if (res.ok && res.data) {
      setPixData(res.data);
      if (res.data.message) setFeedback(res.data.message);
      await loadTableData();
    } else {
      setFeedback(res.errorMessage || "Erro ao processar pagamento na mesa.");
    }
  }

  const visibleProducts = (menu?.products ?? []).filter((p) => activeCatId === "all" || p.categoryId === activeCatId);
  const totalPages = Math.max(1, Math.ceil(visibleProducts.length / MESA_ITEMS_PER_PAGE));
  const safePage = Math.min(page, totalPages);
  const paginatedProducts = visibleProducts.slice((safePage - 1) * MESA_ITEMS_PER_PAGE, safePage * MESA_ITEMS_PER_PAGE);
  const activeCatLabel =
    activeCatId === "all"
      ? `Tudo (${menu?.products.length ?? 0})`
      : menu?.categories.find((c) => c.id === activeCatId)?.name || "Cardápio";

  return (
    <StoreBrandShell theme={theme} hideOpsNav hideCnpjInHeader>
      <div className="mx-auto w-full max-w-5xl space-y-4 overflow-x-hidden sm:space-y-6">
        <section className="rounded-3xl border border-slate-200 bg-white p-4 shadow-sm sm:p-6">
          <div className="flex flex-col gap-3 sm:flex-row sm:flex-wrap sm:items-center sm:justify-between">
            <div className="flex min-w-0 items-center gap-3">
              {resolveMediaUrl(theme.logoUrl) && (
                <img
                  src={resolveMediaUrl(theme.logoUrl)!}
                  alt={`Logo ${theme.tradeName}`}
                  data-testid="mesa-store-logo"
                  className="h-12 w-12 shrink-0 rounded-2xl border border-slate-200 bg-white object-contain p-1 shadow-xs"
                />
              )}
              <div className="min-w-0">
                <span className="inline-block rounded-full bg-indigo-100 px-3 py-1 text-xs font-extrabold text-indigo-800">
                  {theme.tradeName} · Mesa {summary?.tableCode || params.token} · {summary?.tab?.tabCode ? `Comanda ${summary.tab.tabCode}` : "Sem pedido aberto"}
                </span>
                <h1 className="mt-1.5 text-lg font-extrabold text-slate-900 sm:text-xl">Cardápio Digital | Pagamento na Mesa</h1>
              </div>
            </div>
            <div className="grid grid-cols-2 gap-2 sm:flex sm:flex-wrap">
              {summary?.waiterCallConfig?.enabled === true && (
                <button
                  type="button"
                  data-testid="mesa-call-waiter-btn"
                  onClick={() => callWaiter(1, `Chamar ${summary?.waiterCallConfig?.staffLabel || "Garçom"}`)}
                  style={{ backgroundColor: "var(--store-primary)" }}
                  className="inline-flex items-center justify-center gap-1.5 rounded-xl px-3 py-2.5 text-xs font-bold text-white sm:px-4"
                >
                  <Bell className="h-4 w-4 shrink-0" /> Chamar {summary?.waiterCallConfig?.staffLabel || "Garçom"}
                </button>
              )}
              <button
                type="button"
                data-testid="mesa-request-bill-btn"
                onClick={() => setRequestBillOpen(true)}
                style={{ backgroundColor: "var(--store-accent)" }}
                className={`inline-flex items-center justify-center gap-1.5 rounded-xl px-3 py-2.5 text-xs font-bold text-white sm:px-4 ${summary?.waiterCallConfig?.enabled === true ? "" : "col-span-2"}`}
              >
                <Receipt className="h-4 w-4 shrink-0" /> Pedir a Conta
              </button>
            </div>
          </div>

          {feedback && <p className="mt-4 rounded-xl bg-emerald-50 p-3 text-xs font-bold text-emerald-800">{feedback}</p>}
        </section>

        <div className="grid gap-5 lg:grid-cols-3 lg:gap-6">
          <section className="min-w-0 space-y-4 lg:col-span-2">
            <div className="rounded-2xl border border-slate-200 bg-white p-3 shadow-sm">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <button
                  type="button"
                  onClick={() => setMenuOpen((prev) => !prev)}
                  aria-expanded={menuOpen}
                  aria-label="Abrir menu de categorias da mesa"
                  style={{ backgroundColor: "var(--store-primary)" }}
                  className="inline-flex items-center gap-2 rounded-xl px-3.5 py-2 text-xs font-extrabold text-white shadow-sm"
                >
                  {menuOpen ? <X className="h-4 w-4" /> : <Menu className="h-4 w-4" />}
                  <span>Menu / Categorias</span>
                </button>
                <div className="flex items-center gap-2 text-xs">
                  <span className="max-w-[175px] truncate rounded-full bg-slate-100 px-3 py-1 font-bold text-slate-800 sm:max-w-none">
                    {activeCatLabel}
                  </span>
                </div>
              </div>

              {menuOpen && (
                <div className="mt-3 grid grid-cols-1 gap-2 border-t border-slate-100 pt-3 sm:grid-cols-2">
                  <button
                    type="button"
                    onClick={() => {
                      setActiveCatId("all");
                      setPage(1);
                      setMenuOpen(false);
                    }}
                    style={activeCatId === "all" ? { backgroundColor: "var(--store-primary)", color: "#fff" } : undefined}
                    className={`rounded-xl border px-3 py-2.5 text-left text-xs font-bold ${
                      activeCatId === "all" ? "border-transparent shadow-sm" : "border-slate-200 bg-slate-50 text-slate-800"
                    }`}
                  >
                    Tudo ({menu?.products.length ?? 0})
                  </button>
                  {(menu?.categories ?? []).map((c) => (
                    <button
                      key={c.id}
                      type="button"
                      onClick={() => {
                        setActiveCatId(c.id);
                        setPage(1);
                        setMenuOpen(false);
                      }}
                      style={activeCatId === c.id ? { backgroundColor: "var(--store-primary)", color: "#fff" } : undefined}
                      className={`rounded-xl border px-3 py-2.5 text-left text-xs font-bold ${
                        activeCatId === c.id ? "border-transparent shadow-sm" : "border-slate-200 bg-slate-50 text-slate-800"
                      }`}
                    >
                      {c.name}
                    </button>
                  ))}
                  <a
                    href="#conta-mesa"
                    onClick={() => setMenuOpen(false)}
                    className="rounded-xl border border-indigo-200 bg-indigo-50 px-3 py-2.5 text-left text-xs font-extrabold text-indigo-800 sm:col-span-2"
                  >
                    Ir para Conta da Mesa | Pagamento ↓
                  </a>
                </div>
              )}
            </div>

            <div className="flex items-center justify-between px-1">
              <h2 className="flex items-center gap-2 text-base font-extrabold text-slate-900">
                <Utensils className="h-4 w-4" /> Cardápio da Mesa ({visibleProducts.length})
              </h2>
              {totalPages > 1 && (
                <span className="text-xs font-bold text-slate-500">
                  Página {safePage} de {totalPages}
                </span>
              )}
            </div>

            <div className="grid gap-3 sm:grid-cols-2">
              {paginatedProducts.map((p) => {
                const soldOut = p.isInStock === false;
                return (
                  <button
                    key={p.id}
                    type="button"
                    disabled={soldOut}
                    onClick={() => {
                      if (!soldOut) setModalProduct(p);
                    }}
                    className={`flex w-full min-w-0 items-center justify-between gap-3 rounded-2xl border p-3.5 text-left shadow-sm ${
                      soldOut
                        ? "cursor-not-allowed border-slate-200 bg-slate-100/80 opacity-65"
                        : "border-slate-200 bg-white hover:border-slate-300"
                    }`}
                  >
                    <div className="min-w-0 flex-1">
                      <div className="flex flex-wrap items-center gap-1.5">
                        <p className="truncate text-sm font-extrabold text-slate-900">{p.name}</p>
                        {soldOut && (
                          <span className="rounded-full bg-rose-100 px-2 py-0.5 text-[10px] font-extrabold text-rose-800">
                            Esgotado
                          </span>
                        )}
                      </div>
                      {p.description && <p className="mt-0.5 line-clamp-2 text-[11px] text-slate-500">{p.description}</p>}
                      <p className="mt-1 font-mono text-xs font-bold text-emerald-700">{formatBrl(p.effectivePrice)}</p>
                      <span className="mt-1.5 inline-flex items-center gap-1 text-[11px] font-bold text-indigo-700">
                        <Plus className="h-3 w-3" /> {soldOut ? "Indisponível" : "Pedir agora"}
                      </span>
                    </div>
                    <ProductMediaFrame src={p.primaryImageUrl} alt={p.name} className="h-16 w-16 shrink-0 rounded-xl" iconSize={20} />
                  </button>
                );
              })}
            </div>

            {totalPages > 1 && (
              <div className="flex items-center justify-between gap-2 rounded-2xl border border-slate-200 bg-white px-4 py-2.5 text-xs shadow-sm">
                <button
                  type="button"
                  disabled={safePage <= 1}
                  onClick={() => setPage((prev) => Math.max(1, prev - 1))}
                  className="inline-flex items-center gap-1 rounded-xl border border-slate-200 px-3 py-1.5 font-bold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
                >
                  <ChevronLeft className="h-3.5 w-3.5" /> Anterior
                </button>
                <span className="font-bold text-slate-600">
                  {safePage} / {totalPages}
                </span>
                <button
                  type="button"
                  disabled={safePage >= totalPages}
                  onClick={() => setPage((prev) => Math.min(totalPages, prev + 1))}
                  className="inline-flex items-center gap-1 rounded-xl border border-slate-200 px-3 py-1.5 font-bold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
                >
                  Próxima <ChevronRight className="h-3.5 w-3.5" />
                </button>
              </div>
            )}
          </section>

          <aside id="conta-mesa" className="min-w-0 space-y-4 rounded-3xl border border-slate-200 bg-white p-4 shadow-sm sm:p-5">
            <h3 className="text-base font-extrabold text-slate-900">Conta da Mesa</h3>
            <div className="space-y-2 text-xs">
              {(summary?.tab?.items ?? []).length === 0 ? (
                <p className="text-slate-500">Nenhum item lançado ainda nesta mesa. Escolha algo no cardápio para abrir sua comanda.</p>
              ) : (
                (summary?.tab?.items ?? []).map((it) => (
                  <div key={it.id} className="flex justify-between gap-2 border-b border-slate-100 pb-2">
                    <span>{it.quantity}x {it.itemTitle}</span>
                    <span className="font-mono font-bold">{formatBrl(it.lineSubtotal)}</span>
                  </div>
                ))
              )}
            </div>
            {summary && (
              <div className="space-y-1.5 border-t pt-3 text-xs">
                <div className="flex justify-between text-slate-600"><span>Consumo</span><span className="font-mono">{formatBrl(summary.tab?.itemsSubtotal ?? 0)}</span></div>
                {((summary.tab?.serviceChargePercent ?? 0) > 0 || (summary.tab?.serviceChargeAmount ?? 0) > 0) && (
                  <div className="flex justify-between text-slate-600">
                    <span>Gorjeta / Serviço ({summary.tab?.serviceChargePercent ?? summary.serviceChargeConfig?.percent ?? 10}%)</span>
                    <span className="font-mono">{formatBrl(summary.tab?.serviceChargeAmount ?? 0)}</span>
                  </div>
                )}
                <div className="flex justify-between text-base font-extrabold text-slate-900"><span>Saldo Atual</span><span className="font-mono">{formatBrl(summary.tab?.remainingBalance ?? 0)}</span></div>
              </div>
            )}

            {summary && (summary.tab?.remainingBalance ?? 0) > 0 && (
              <div className="space-y-3 border-t border-slate-200 pt-4 text-xs">
                <div className="flex items-center justify-between">
                  <span className="font-bold text-slate-700">Dividir conta:</span>
                  <select
                    value={splitCount}
                    onChange={(e) => setSplitCount(Number(e.target.value))}
                    className="rounded-lg border border-slate-200 px-2 py-1 font-bold"
                  >
                    {[1, 2, 3, 4, 5, 6].map((n) => (
                      <option key={n} value={n}>{n}x ({formatBrl((summary.tab?.remainingBalance ?? 0) / n)} cada)</option>
                    ))}
                  </select>
                </div>

                <div className="grid grid-cols-2 gap-2">
                  <button
                    type="button"
                    onClick={() => void handleTablePay("PIX", false)}
                    className={`inline-flex items-center justify-center gap-1 rounded-xl bg-emerald-600 py-2.5 font-extrabold text-white hover:bg-emerald-700 ${isOperatorSession ? "" : "col-span-2"}`}
                  >
                    <QrCode className="h-3.5 w-3.5" /> Pagar PIX QR
                  </button>
                  {isOperatorSession && (
                    <button
                      type="button"
                      onClick={() => void handleTablePay("Cartao", true)}
                      style={{ backgroundColor: "var(--store-primary)" }}
                      className="inline-flex items-center justify-center gap-1 rounded-xl py-2.5 font-extrabold text-white hover:opacity-90"
                    >
                      <CreditCard className="h-3.5 w-3.5" /> Quitar Cartão
                    </button>
                  )}
                </div>
                {hasMercadoPagoPoint && (
                  <div className="grid grid-cols-2 gap-2">
                    <button
                      type="button"
                      disabled={Boolean(mesaPointIntentId)}
                      onClick={() => void handleTablePointPay("credit_card")}
                      className="inline-flex items-center justify-center gap-1 rounded-xl bg-sky-600 py-2 font-extrabold text-white hover:bg-sky-700 disabled:opacity-50"
                    >
                      <CreditCard className="h-3.5 w-3.5" /> Crédito na Point
                    </button>
                    <button
                      type="button"
                      disabled={Boolean(mesaPointIntentId)}
                      onClick={() => void handleTablePointPay("debit_card")}
                      className="inline-flex items-center justify-center gap-1 rounded-xl bg-sky-700 py-2 font-extrabold text-white hover:bg-sky-800 disabled:opacity-50"
                    >
                      <CreditCard className="h-3.5 w-3.5" /> Débito na Point
                    </button>
                  </div>
                )}
                {mesaPointStatus && (
                  <p className="rounded-xl border border-sky-200 bg-sky-50 px-3 py-2 text-[11px] font-bold text-sky-900">
                    {mesaPointStatus}
                  </p>
                )}
              </div>
            )}

            {pixData?.pixBrCode && !pixData.alreadyPaid && (
              <div className="rounded-2xl border border-emerald-200 bg-emerald-50/70 p-4 text-center text-xs space-y-2.5">
                <p className="font-extrabold text-emerald-900">
                  PIX Gerado: {formatBrl(pixData.amountToPay ?? 0)}
                </p>
                <div className="flex justify-center">
                  <QrCodeMatrix value={pixData.pixBrCode} size={150} alt="QR Code PIX Mesa" />
                </div>
                {isOperatorSession ? (
                  <button
                    type="button"
                    onClick={() => void handleTablePay("PIX", true)}
                    className="inline-flex w-full items-center justify-center gap-1.5 rounded-xl bg-emerald-600 py-2 font-extrabold text-white hover:bg-emerald-700"
                  >
                    <CheckCircle2 className="h-4 w-4" /> Confirmar PIX Pago
                  </button>
                ) : (
                  <button
                    type="button"
                    onClick={() => void callWaiter(2, "PIX pago na mesa · Conferir comprovante")}
                    className="inline-flex w-full items-center justify-center gap-1.5 rounded-xl bg-emerald-600 py-2 font-extrabold text-white hover:bg-emerald-700"
                  >
                    <CheckCircle2 className="h-4 w-4" /> Já Paguei · Avisar Atendente
                  </button>
                )}
              </div>
            )}
          </aside>
        </div>
      </div>

      <ProductCustomizationModal
        product={modalProduct}
        allModifierGroups={menu?.modifierGroups ?? []}
        onClose={() => setModalProduct(null)}
        onConfirm={addProductToTable}
      />

      {requestBillOpen && (
        <div
          role="dialog"
          aria-modal="true"
          data-testid="mesa-request-bill-modal"
          className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4 backdrop-blur-xs"
        >
          <div className="w-full max-w-md rounded-3xl bg-white p-5 shadow-2xl">
            <div className="mb-3 flex items-center justify-between">
              <h3 className="text-base font-extrabold text-slate-900">
                Pedir a Conta · Mesa {summary?.tableCode || params.token}
              </h3>
              <button
                type="button"
                onClick={() => setRequestBillOpen(false)}
                className="rounded-lg p-1 text-slate-400 hover:bg-slate-100 hover:text-slate-700"
              >
                <X className="h-4 w-4" />
              </button>
            </div>

            {summary && (
              <div className="mb-4 rounded-2xl border border-slate-200 bg-slate-50 p-3 text-xs">
                <div className="flex justify-between text-slate-600">
                  <span>Consumo</span>
                  <span className="font-mono font-bold">{formatBrl(summary.tab?.itemsSubtotal ?? 0)}</span>
                </div>
                {((summary.tab?.serviceChargePercent ?? 0) > 0 || (summary.tab?.serviceChargeAmount ?? 0) > 0) && (
                  <div className="mt-1 flex justify-between text-slate-600">
                    <span>Gorjeta / Serviço ({summary.tab?.serviceChargePercent ?? 0}%)</span>
                    <span className="font-mono font-bold">{formatBrl(summary.tab?.serviceChargeAmount ?? 0)}</span>
                  </div>
                )}
                <div className="mt-1.5 flex justify-between border-t border-slate-200 pt-1.5 text-sm font-extrabold text-slate-900">
                  <span>Total a Pagar</span>
                  <span className="font-mono text-emerald-700">{formatBrl(summary.tab?.remainingBalance ?? 0)}</span>
                </div>
              </div>
            )}

            <div className="space-y-3 text-xs">
              <div>
                <p className="mb-1.5 font-bold text-slate-800">Como deseja pagar na mesa?</p>
                <div className="grid grid-cols-2 gap-2">
                  {(["PIX", "Cartão Crédito", "Cartão Débito", "Dinheiro"] as const).map((m) => (
                    <button
                      key={m}
                      type="button"
                      data-testid={`mesa-bill-method-${m.toLowerCase().replace(/[^a-z]/g, "")}`}
                      onClick={() => {
                        setBillPayMethod(m);
                        if (m !== "Dinheiro") {
                          setBillNeedChange(false);
                          setBillChangeFor("");
                        }
                      }}
                      className={`rounded-xl border px-3 py-2.5 font-bold transition ${
                        billPayMethod === m
                          ? "border-violet-600 bg-violet-50 text-violet-950 shadow-xs"
                          : "border-slate-200 bg-white text-slate-700 hover:bg-slate-50"
                      }`}
                    >
                      {m}
                    </button>
                  ))}
                </div>
              </div>

              {billPayMethod === "Dinheiro" && (
                <div className="space-y-2 rounded-2xl border border-emerald-200 bg-emerald-50/70 p-3">
                  <p className="font-bold text-emerald-950">Vai precisar de troco?</p>
                  <div className="grid grid-cols-2 gap-2">
                    <button
                      type="button"
                      onClick={() => {
                        setBillNeedChange(false);
                        setBillChangeFor("");
                      }}
                      className={`rounded-xl border px-2.5 py-2 font-bold ${
                        !billNeedChange ? "border-emerald-600 bg-white text-emerald-900" : "border-slate-200 bg-white/70 text-slate-600"
                      }`}
                    >
                      Não (Valor exato)
                    </button>
                    <button
                      type="button"
                      data-testid="mesa-bill-need-change-btn"
                      onClick={() => setBillNeedChange(true)}
                      className={`rounded-xl border px-2.5 py-2 font-bold ${
                        billNeedChange ? "border-emerald-600 bg-white text-emerald-900" : "border-slate-200 bg-white/70 text-slate-600"
                      }`}
                    >
                      Sim, preciso de troco
                    </button>
                  </div>

                  {billNeedChange && (
                    <div className="space-y-2 pt-1">
                      <div className="flex flex-wrap gap-1.5">
                        {["20", "50", "100", "200"].map((val) => (
                          <button
                            key={val}
                            type="button"
                            onClick={() => setBillChangeFor(`${val}.00`)}
                            className="rounded-lg border border-emerald-300 bg-white px-2.5 py-1 font-mono font-bold text-emerald-800 hover:bg-emerald-100"
                          >
                            R$ {val}
                          </button>
                        ))}
                      </div>
                      <label className="block">
                        <span className="mb-1 block font-semibold text-emerald-950">Troco para quanto? (R$)</span>
                        <input
                          data-testid="mesa-bill-change-input"
                          value={billChangeFor}
                          onChange={(e) => setBillChangeFor(e.target.value)}
                          placeholder="Ex: 100.00"
                          className="w-full rounded-xl border border-emerald-300 bg-white px-3 py-2 font-mono text-xs font-bold"
                        />
                      </label>
                    </div>
                  )}
                </div>
              )}
            </div>

            <div className="mt-4 flex gap-2">
              <button
                type="button"
                onClick={() => setRequestBillOpen(false)}
                className="rounded-xl border border-slate-300 px-4 py-2.5 text-xs font-bold text-slate-700"
              >
                Cancelar
              </button>
              <button
                type="button"
                data-testid="mesa-confirm-bill-btn"
                onClick={async () => {
                  const changeVal = Number(billChangeFor.replace(",", "."));
                  const changeNote =
                    billPayMethod === "Dinheiro"
                      ? billNeedChange && Number.isFinite(changeVal) && changeVal > 0
                        ? ` · Troco para R$ ${changeVal.toFixed(2)}`
                        : " · Sem troco"
                      : "";
                  await callWaiter(2, `Pedir a Conta · Pagamento: ${billPayMethod}${changeNote}`);
                  setRequestBillOpen(false);
                }}
                style={{ backgroundColor: "var(--store-primary)" }}
                className="flex-1 rounded-xl py-2.5 text-xs font-extrabold text-white shadow-sm"
              >
                Enviar Pedido de Conta ao {summary?.waiterCallConfig?.staffLabel || "Garçom"}
              </button>
            </div>
          </div>
        </div>
      )}
    </StoreBrandShell>
  );
}
