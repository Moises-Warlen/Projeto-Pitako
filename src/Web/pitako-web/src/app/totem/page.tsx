"use client";

import { CheckCircle2, CreditCard, Menu, QrCode, RefreshCw, ShoppingBag, Trash2, UtensilsCrossed, X } from "lucide-react";
import { useCallback, useEffect, useState } from "react";
import { QrCodeMatrix } from "@/components/QrCodeMatrix";
import { StoreBrandShell, StoreBrandTheme } from "@/components/StoreBrandShell";
import { ModifierSelectionPayload, ProductCustomizationModal } from "@/components/storefront/ProductCustomizationModal";
import { formatBrl, ProductMediaFrame } from "@/components/storefront/ProductMediaFrame";
import { apiFetch, loadSession } from "@/lib/api";
import { buildInstallmentOptions } from "@/lib/onlinePayment";
import { MenuProduct, PublicMenuResponse } from "@/types/menu";

const TOTEM_IDLE_SECONDS = 128;

interface TotemSessionDto {
  id: string;
  sessionToken: string;
  fulfillmentChoice: string;
  status: string;
  itemsSubtotal: number;
  lines: Array<{
    id: string;
    productId?: string | null;
    itemTitle: string;
    customizationSummary: string;
    unitPrice: number;
    quantity: number;
    lineSubtotal: number;
    customerNotes?: string | null;
  }>;
}

interface TotemReceiptDto {
  orderId?: string | null;
  pickupCallCode: string;
  dispatchedOrderNumber: string;
  fulfillmentChoice?: string | null;
  itemsSubtotal: number;
  paymentChoice?: string | null;
  isPaymentConfirmed?: boolean;
  awaitingPayment?: boolean;
  isTestOrder?: boolean;
  installments?: number;
  pixBrCode?: string | null;
  pixQrCodeBase64?: string | null;
  mpPaymentId?: string | null;
  hasMercadoPagoPoint?: boolean;
  hasMercadoPagoOnline?: boolean;
  mercadoPagoPublicKey?: string | null;
}

function formatTotemFulfillmentLabel(choice?: string | number | null): string {
  if (choice === 1 || choice === "DineIn") return "Consumir Aqui";
  return "Viagem";
}

function formatTotemPaymentLabel(paymentChoice?: string | null): string {
  switch (paymentChoice) {
    case "CardTapOnTotem":
    case "OnlineCreditCard":
      return "Crédito";
    case "DebitTapOnTotem":
    case "OnlineDebitCard":
      return "Débito";
    case "PixOnTotem":
      return "Pix QR Code";
    default:
      return paymentChoice || "Totem";
  }
}

export default function SelfServiceTotemPage() {
  const [slug, setSlug] = useState("acai-demo");
  const [testModeToken, setTestModeToken] = useState<string | null>(null);
  const [theme, setTheme] = useState<StoreBrandTheme>({
    tradeName: "Totem de Autoatendimento",
    primaryColorHex: "#4C1D95",
    secondaryColorHex: "#FAF5FF",
    accentColorHex: "#F59E0B"
  });
  const [menu, setMenu] = useState<PublicMenuResponse | null>(null);
  const [totemSession, setTotemSession] = useState<TotemSessionDto | null>(null);
  const [lastSessionToken, setLastSessionToken] = useState<string | null>(null);
  const [receipt, setReceipt] = useState<TotemReceiptDto | null>(null);
  const [totemPointIntentId, setTotemPointIntentId] = useState<string | null>(null);
  const [totemPointStatus, setTotemPointStatus] = useState<string | null>(null);
  const [customerName, setCustomerName] = useState("");
  const [fulfillmentChoice, setFulfillmentChoice] = useState<1 | 2>(1);
  const [activeCatId, setActiveCatId] = useState("all");
  const [catDrawerOpen, setCatDrawerOpen] = useState(false);
  const [modalProduct, setModalProduct] = useState<MenuProduct | null>(null);
  const [paymentChoice, setPaymentChoice] = useState<1 | 2 | 6>(2);
  const [installments, setInstallments] = useState(1);
  const [idleSeconds, setIdleSeconds] = useState(TOTEM_IDLE_SECONDS);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!errorMsg) return;
    const t = setTimeout(() => setErrorMsg(null), 2600);
    return () => clearTimeout(t);
  }, [errorMsg]);

  const loadStoreCatalog = useCallback(async (targetSlug: string) => {
    const [storeRes, menuRes] = await Promise.all([
      apiFetch<{
        tradeName: string;
        formattedCnpj: string;
        branding: { logoUrl?: string; primaryColorHex: string; secondaryColorHex: string; accentColorHex: string };
      }>(`/api/v1/public/store/${targetSlug}`),
      apiFetch<PublicMenuResponse>(`/api/v1/public/store/${targetSlug}/menu`)
    ]);

    if (storeRes.status === 403 || menuRes.status === 403) {
      setErrorMsg(storeRes.errorMessage || menuRes.errorMessage || "Estabelecimento suspenso ou inativo no momento.");
    }

    if (storeRes.ok && storeRes.data) {
      if (typeof document !== "undefined") document.title = `${storeRes.data.tradeName} | Totem`;
      setTheme({
        tradeName: storeRes.data.tradeName,
        formattedCnpj: storeRes.data.formattedCnpj,
        logoUrl: storeRes.data.branding.logoUrl,
        primaryColorHex: storeRes.data.branding.primaryColorHex,
        secondaryColorHex: storeRes.data.branding.secondaryColorHex,
        accentColorHex: storeRes.data.branding.accentColorHex
      });
    }
    if (menuRes.ok && menuRes.data) setMenu(menuRes.data);
  }, []);

  useEffect(() => {
    const search = typeof window !== "undefined" ? new URLSearchParams(window.location.search) : null;
    const querySlug = search?.get("slug") || search?.get("loja");
    const rawTest = search?.get("testeToken")?.trim();
    if (rawTest) setTestModeToken(rawTest);
    const sessionSlug = loadSession()?.storeSlug;
    const target = (querySlug || sessionSlug || "acai-demo").trim().toLowerCase();
    setSlug(target);
    void loadStoreCatalog(target);
  }, [loadStoreCatalog]);

  useEffect(() => {
    const timer = setInterval(() => {
      setIdleSeconds((s) => {
        if (s <= 1) {
          setTotemSession(null);
          setReceipt(null);
          setTotemPointIntentId(null);
          setTotemPointStatus(null);
          setCustomerName("");
          setModalProduct(null);
          return TOTEM_IDLE_SECONDS;
        }
        return s - 1;
      });
    }, 1000);
    return () => clearInterval(timer);
  }, []);

  async function selectFulfillmentChoice(nextChoice: 1 | 2) {
    setFulfillmentChoice(nextChoice);
    setIdleSeconds(TOTEM_IDLE_SECONDS);
    if (!totemSession) {
      await ensureSession(nextChoice);
      return;
    }
    const res = await apiFetch<TotemSessionDto>(
      `/api/v1/public/totem/${slug}/sessions/${totemSession.sessionToken}/fulfillment`,
      {
        method: "PUT",
        body: JSON.stringify({ choice: nextChoice })
      }
    );
    if (res.ok && res.data) {
      setTotemSession(res.data);
    }
  }

  async function ensureSession(choiceOverride?: 1 | 2): Promise<TotemSessionDto | null> {
    if (totemSession) return totemSession;
    const chosen = choiceOverride ?? fulfillmentChoice;
    const res = await apiFetch<{ sessionToken: string; fulfillmentChoice: string }>(`/api/v1/public/totem/${slug}/start`, {
      method: "POST",
      body: JSON.stringify({ choice: chosen, customerName: customerName.trim() || "Cliente Totem" })
    });
    if (res.ok && res.data) {
      const created: TotemSessionDto = {
        id: res.data.sessionToken,
        sessionToken: res.data.sessionToken,
        fulfillmentChoice: res.data.fulfillmentChoice,
        status: "Draft",
        itemsSubtotal: 0,
        lines: []
      };
      setTotemSession(created);
      return created;
    }
    setErrorMsg(res.errorMessage || "Não foi possível iniciar atendimento no totem.");
    return null;
  }

  async function handleAddProduct(payload: {
    productId: string;
    variationId?: string;
    modifiers: ModifierSelectionPayload[];
    quantity: number;
    notes?: string;
  }) {
    setErrorMsg(null);
    setIdleSeconds(TOTEM_IDLE_SECONDS);
    const activeSess = await ensureSession();
    if (!activeSess) throw new Error("Sessão do totem indisponível.");

    const res = await apiFetch<TotemSessionDto>(`/api/v1/public/totem/${slug}/sessions/${activeSess.sessionToken}/items`, {
      method: "POST",
      body: JSON.stringify({
        kind: "catalog",
        productId: payload.productId,
        variationId: payload.variationId || null,
        modifiers: payload.modifiers,
        quantity: payload.quantity,
        notes: payload.notes
      })
    });
    if (!res.ok || !res.data) throw new Error(res.errorMessage || "Erro ao adicionar item no totem.");
    setTotemSession(res.data);
    setModalProduct(null);
  }

  async function handleRemoveLine(lineId: string) {
    if (!totemSession) return;
    const res = await apiFetch<TotemSessionDto>(`/api/v1/public/totem/${slug}/sessions/${totemSession.sessionToken}/lines/${lineId}`, {
      method: "DELETE"
    });
    if (res.ok && res.data) setTotemSession(res.data);
  }

  const isCreditSplitChoice = paymentChoice === 1;
  const totemInstallmentOptions = buildInstallmentOptions(totemSession?.itemsSubtotal ?? 0, formatBrl);

  async function handleConfirmOrder() {
    if (!totemSession || totemSession.lines.length === 0) return;

    const currentToken = totemSession.sessionToken;
    setBusy(true);
    setErrorMsg(null);
    setTotemPointIntentId(null);
    setTotemPointStatus(null);
    const res = await apiFetch<TotemReceiptDto>(`/api/v1/public/totem/${slug}/sessions/${currentToken}/checkout`, {
      method: "POST",
      body: JSON.stringify({
        paymentChoice,
        fulfillmentChoice,
        installments: isCreditSplitChoice ? installments : 1,
        testModeToken: testModeToken || undefined,
        isTestOrder: Boolean(testModeToken),
        idempotencyKey: `totem-${currentToken}`
      })
    });
    setBusy(false);
    if (res.ok && res.data) {
      setLastSessionToken(currentToken);
      setReceipt(res.data);
      setTotemSession(null);
      if (
        !res.data.isPaymentConfirmed &&
        res.data.hasMercadoPagoPoint &&
        (res.data.paymentChoice === "CardTapOnTotem" || res.data.paymentChoice === "DebitTapOnTotem")
      ) {
        const pt = res.data.paymentChoice === "DebitTapOnTotem" ? "debit_card" : "credit_card";
        void triggerTotemPointCharge(currentToken, pt);
      }
    } else {
      setErrorMsg(res.errorMessage || "Erro ao finalizar pedido no totem.");
    }
  }

  async function triggerTotemPointCharge(sessionTokenForPoint: string, paymentType: string) {
    setTotemPointStatus("Enviando valor direto para a maquininha Point...");
    const res = await apiFetch<{ ok: boolean; intentId?: string; errorMessage?: string }>(
      `/api/v1/public/totem/${slug}/sessions/${sessionTokenForPoint}/point/intent`,
      {
        method: "POST",
        body: JSON.stringify({ paymentType })
      }
    );
    if (res.ok && res.data?.intentId) {
      setTotemPointIntentId(res.data.intentId);
      setTotemPointStatus("Valor enviado! Insira ou aproxime seu cartão na maquininha Point abaixo.");
    } else {
      setTotemPointStatus(res.errorMessage || "Não foi possível conectar à maquininha Point.");
    }
  }

  useEffect(() => {
    if (!receipt || receipt.isPaymentConfirmed || receipt.isTestOrder || !receipt.awaitingPayment) return;
    let active = true;
    const timer = window.setInterval(async () => {
      if (totemPointIntentId) {
        const ptRes = await apiFetch<{ state: string; isApproved: boolean; isTerminalFailure: boolean }>(
          `/api/v1/public/totem/${slug}/point/intent/${encodeURIComponent(totemPointIntentId)}`
        );
        if (!active || !ptRes.ok || !ptRes.data) return;
        if (ptRes.data.isApproved) {
          setTotemPointIntentId(null);
          setTotemPointStatus(null);
          setReceipt((prev) => (prev ? { ...prev, isPaymentConfirmed: true, awaitingPayment: false } : prev));
        } else if (ptRes.data.isTerminalFailure) {
          setTotemPointIntentId(null);
          setTotemPointStatus(`Transação Point cancelada (${ptRes.data.state}). Toque abaixo para tentar novamente.`);
        }
        return;
      }

      const stRes = await apiFetch<{ isPaymentConfirmed: boolean }>(
        `/api/v1/public/totem/${slug}/orders/${encodeURIComponent(receipt.dispatchedOrderNumber)}/payment-status`
      );
      if (!active || !stRes.ok || !stRes.data) return;
      if (stRes.data.isPaymentConfirmed) {
        setReceipt((prev) => (prev ? { ...prev, isPaymentConfirmed: true, awaitingPayment: false } : prev));
      }
    }, 2500);
    return () => {
      active = false;
      window.clearInterval(timer);
    };
  }, [receipt, totemPointIntentId, slug]);

  const visibleProducts = (menu?.products ?? []).filter((p) => activeCatId === "all" || p.categoryId === activeCatId);
  const activeCatLabel =
    activeCatId === "all"
      ? `Tudo (${menu?.products.length ?? 0})`
      : menu?.categories.find((c) => c.id === activeCatId)?.name || "Categorias";

  return (
    <StoreBrandShell theme={theme} hideOpsNav hideCnpjInHeader wideLayout>
      <div
        onClick={() => setIdleSeconds(TOTEM_IDLE_SECONDS)}
        onTouchStart={() => setIdleSeconds(TOTEM_IDLE_SECONDS)}
        className="relative mx-auto w-full max-w-7xl space-y-5 overflow-x-hidden 2xl:max-w-[1640px] min-[1920px]:max-w-[94vw]"
      >
        {testModeToken && (
          <>
            <div className="pointer-events-none fixed inset-0 z-30 flex items-center justify-center">
              <span className="-rotate-12 select-none rounded-2xl border-4 border-amber-500/35 px-8 py-3 text-4xl font-black tracking-widest text-amber-600/25">
                MODO TESTE · ADMIN
              </span>
            </div>
            <div className="flex flex-wrap items-center justify-between gap-2 rounded-2xl border-2 border-amber-400 bg-amber-50 px-4 py-2.5 text-xs font-extrabold text-amber-950 shadow-sm">
              <span>MODO PEDIDO TESTE (ADMIN): Sem baixa de estoque e sem cobrança real.</span>
              <button
                type="button"
                onClick={() => setTestModeToken(null)}
                className="rounded-lg border border-amber-400 bg-white px-2.5 py-1 text-[11px] font-bold text-amber-950"
              >
                Sair do Modo Teste
              </button>
            </div>
          </>
        )}
        <div className="flex flex-wrap items-center justify-between gap-2 rounded-2xl border border-slate-200 bg-white px-4 py-3 shadow-sm text-xs">
          <div className="flex items-center gap-2 font-bold text-slate-700">
            <UtensilsCrossed className="h-4 w-4 shrink-0" />
            <span>Autoatendimento Touch · Loja: <code>{slug}</code></span>
          </div>
          <span className="font-mono font-bold text-slate-600">Reinício por inatividade: {idleSeconds}s</span>
        </div>

        {errorMsg && (
          <div className="rounded-2xl border border-rose-200 bg-rose-50 px-4 py-3 text-sm font-bold text-rose-800">{errorMsg}</div>
        )}

        {receipt ? (
          <section className={`mx-auto max-w-xl rounded-3xl border bg-white p-8 text-center shadow-lg ${
            !receipt.isPaymentConfirmed && receipt.awaitingPayment && !receipt.isTestOrder
              ? "border-amber-300"
              : "border-emerald-200"
          }`}>
            <CheckCircle2 className={`mx-auto h-14 w-14 ${
              !receipt.isPaymentConfirmed && receipt.awaitingPayment && !receipt.isTestOrder
                ? "text-amber-500"
                : "text-emerald-600"
            }`} />
            <h1 className="mt-3 text-2xl font-extrabold text-slate-900">
              {!receipt.isPaymentConfirmed && receipt.awaitingPayment && !receipt.isTestOrder
                ? "Efetue o Pagamento para Liberar na Cozinha"
                : "Pedido Enviado para a Cozinha!"}
            </h1>
            <p className="mt-1 text-sm text-slate-600">Pedido <strong>{receipt.dispatchedOrderNumber}</strong> · Total <strong>{formatBrl(receipt.itemsSubtotal)}</strong></p>
            <div className="mt-2.5 flex flex-wrap items-center justify-center gap-2">
              <span
                data-testid="totem-receipt-fulfillment-badge"
                className="rounded-full bg-violet-100 px-3 py-1 text-xs font-extrabold text-violet-900"
              >
                {formatTotemFulfillmentLabel(receipt.fulfillmentChoice || fulfillmentChoice)}
              </span>
              <span className="rounded-full bg-slate-100 px-3 py-1 text-xs font-bold text-slate-800">
                Pagamento: {formatTotemPaymentLabel(receipt.paymentChoice)}
              </span>
            </div>

            {(!receipt.isPaymentConfirmed && receipt.awaitingPayment && !receipt.isTestOrder) ? (
              <div className="mt-5 rounded-2xl border border-amber-300 bg-amber-50 p-4 text-amber-950">
                <p className="text-sm font-extrabold">⏳ Aguardando confirmação do pagamento</p>
                <p className="mt-1 text-xs">
                  Sua senha de retirada e o envio automático para a cozinha serão liberados assim que constar PAGO.
                </p>
                {totemPointStatus && (
                  <p className="mt-2 rounded-xl bg-white px-3 py-2 text-xs font-bold text-sky-900">
                    {totemPointStatus}
                  </p>
                )}
                {receipt.hasMercadoPagoPoint && lastSessionToken && (
                  <button
                    type="button"
                    disabled={Boolean(totemPointIntentId)}
                    onClick={() =>
                      void triggerTotemPointCharge(
                        lastSessionToken,
                        receipt.paymentChoice === "DebitTapOnTotem"
                          ? "debit_card"
                          : receipt.paymentChoice === "PixOnTotem"
                            ? "qr"
                            : "credit_card"
                      )
                    }
                    className="mt-3 w-full rounded-xl bg-sky-600 px-4 py-2.5 text-xs font-extrabold text-white hover:bg-sky-700 disabled:opacity-50"
                  >
                    {totemPointIntentId ? "Aguardando Maquininha Point..." : "Enviar Valor Direto p/ Maquininha Point"}
                  </button>
                )}
              </div>
            ) : (
              <div className="mt-5 rounded-2xl bg-slate-900 py-5 text-white">
                <p className="text-xs uppercase tracking-widest text-slate-300">Sua Senha no Painel</p>
                <p className="mt-1 font-mono text-4xl font-black tracking-wider">{receipt.pickupCallCode}</p>
              </div>
            )}

            {receipt.isTestOrder && (
              <div className="mt-4 rounded-2xl border-2 border-amber-400 bg-amber-50 p-3 text-xs font-black uppercase tracking-wider text-amber-950">
                MARCA D&apos;ÁGUA TESTE · SEM ESTOQUE · SEM COBRANÇA
              </div>
            )}

            {receipt.isPaymentConfirmed && !receipt.isTestOrder && (
              <div className="mt-5 rounded-2xl border border-emerald-200 bg-emerald-50 p-4 text-emerald-900">
                <p className="text-sm font-extrabold">Pagamento Aprovado ✓</p>
                <p className="mt-0.5 text-xs font-semibold">
                  {formatTotemPaymentLabel(receipt.paymentChoice)}
                  {receipt.installments && receipt.installments > 1 ? ` · Parcelado em ${receipt.installments}x` : ""}
                </p>
              </div>
            )}

            {!receipt.isPaymentConfirmed && receipt.installments && receipt.installments > 1 && (
              <div className="mt-4 rounded-xl bg-slate-100 px-3 py-2 text-xs font-bold text-slate-700">
                Parcelamento no crédito escolhido: {receipt.installments}x de {formatBrl(receipt.itemsSubtotal / receipt.installments)}
              </div>
            )}

            {receipt.pixBrCode && !receipt.isPaymentConfirmed && (
              <div className="mt-6 rounded-2xl border border-slate-200 bg-slate-50 p-5">
                <p className="mb-3 flex items-center justify-center gap-1.5 text-sm font-extrabold text-slate-900">
                  <QrCode className="h-4 w-4" /> Escaneie o Pix QR Code para Pagar Agora
                </p>
                <div className="flex justify-center">
                  {receipt.pixQrCodeBase64 ? (
                    <img
                      src={`data:image/png;base64,${receipt.pixQrCodeBase64}`}
                      alt="QR Code PIX Mercado Pago Totem"
                      className="h-48 w-48 rounded-xl border border-slate-200 bg-white p-2"
                    />
                  ) : (
                    <QrCodeMatrix value={receipt.pixBrCode} size={190} alt="QR Code PIX Totem" />
                  )}
                </div>
              </div>
            )}

            <button
              type="button"
              onClick={() => {
                setReceipt(null);
                setTotemPointIntentId(null);
                setTotemPointStatus(null);
                setCustomerName("");
              }}
              style={{ backgroundColor: "var(--store-primary)" }}
              className="mt-6 inline-flex items-center gap-2 rounded-2xl px-8 py-4 text-base font-bold text-white shadow"
            >
              <RefreshCw className="h-5 w-5" /> Iniciar Novo Atendimento
            </button>
          </section>
        ) : (
          <div className="space-y-5">
            {/* Barra superior Consumir Aqui / Viagem + Nome do Cliente */}
            <section className="flex flex-wrap items-center justify-between gap-3 rounded-2xl border border-slate-200 bg-white p-4 shadow-sm">
              <div className="flex flex-wrap items-center gap-2">
                <button
                  type="button"
                  data-testid="totem-fulfillment-consume-btn"
                  onClick={() => void selectFulfillmentChoice(1)}
                  style={fulfillmentChoice === 1 ? { backgroundColor: "var(--store-primary)", color: "#fff" } : undefined}
                  className={`rounded-xl border px-5 py-2.5 text-sm font-extrabold transition ${fulfillmentChoice === 1 ? "border-transparent shadow" : "border-slate-300 text-slate-700"}`}
                >
                  🍽️ Consumir Aqui
                </button>
                <button
                  type="button"
                  data-testid="totem-fulfillment-takeaway-btn"
                  onClick={() => void selectFulfillmentChoice(2)}
                  style={fulfillmentChoice === 2 ? { backgroundColor: "var(--store-accent)", color: "#fff" } : undefined}
                  className={`rounded-xl border px-5 py-2.5 text-sm font-extrabold transition ${fulfillmentChoice === 2 ? "border-transparent shadow" : "border-slate-300 text-slate-700"}`}
                >
                  🛍️ Viagem
                </button>
              </div>
              <input
                value={customerName}
                onChange={(e) => setCustomerName(e.target.value)}
                placeholder="Seu primeiro nome (opcional)"
                className="w-full max-w-xs rounded-xl border border-slate-300 px-3.5 py-2 text-sm"
              />
            </section>

            {/* Catálogo Direto + Sacola do Totem */}
            <div className="grid gap-6 lg:grid-cols-3">
              <div className="min-w-0 space-y-4 lg:col-span-2">
                <div className="relative rounded-2xl border border-slate-200 bg-white p-3 shadow-sm">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <button
                      type="button"
                      onClick={() => setCatDrawerOpen((prev) => !prev)}
                      aria-expanded={catDrawerOpen}
                      aria-label="Abrir menu de categorias"
                      style={{ backgroundColor: "var(--store-primary)" }}
                      className="inline-flex items-center gap-2 rounded-xl px-4 py-2.5 text-xs font-extrabold text-white shadow-sm"
                    >
                      {catDrawerOpen ? <X className="h-4 w-4" /> : <Menu className="h-4 w-4" />}
                      <span>Categorias</span>
                    </button>
                    <span className="rounded-full bg-slate-100 px-3 py-1.5 text-xs font-bold text-slate-800">
                      Exibindo: {activeCatLabel}
                    </span>
                  </div>

                  {catDrawerOpen && (
                    <div className="mt-3 grid grid-cols-1 gap-2 border-t border-slate-100 pt-3 sm:grid-cols-2 md:grid-cols-3">
                      <button
                        type="button"
                        onClick={() => {
                          setActiveCatId("all");
                          setCatDrawerOpen(false);
                        }}
                        style={activeCatId === "all" ? { backgroundColor: "var(--store-primary)", color: "#fff" } : undefined}
                        className={`rounded-xl border px-3.5 py-2.5 text-left text-xs font-bold transition ${
                          activeCatId === "all" ? "border-transparent shadow-sm" : "border-slate-200 bg-slate-50 text-slate-800 hover:bg-slate-100"
                        }`}
                      >
                        Tudo ({menu?.products.length ?? 0})
                      </button>
                      {(menu?.categories ?? []).map((c) => {
                        const count = (menu?.products ?? []).filter((p) => p.categoryId === c.id).length;
                        return (
                          <button
                            key={c.id}
                            type="button"
                            onClick={() => {
                              setActiveCatId(c.id);
                              setCatDrawerOpen(false);
                            }}
                            style={activeCatId === c.id ? { backgroundColor: "var(--store-primary)", color: "#fff" } : undefined}
                            className={`rounded-xl border px-3.5 py-2.5 text-left text-xs font-bold transition ${
                              activeCatId === c.id ? "border-transparent shadow-sm" : "border-slate-200 bg-slate-50 text-slate-800 hover:bg-slate-100"
                            }`}
                          >
                            {c.name} ({count})
                          </button>
                        );
                      })}
                    </div>
                  )}
                </div>

                <div className="grid gap-3.5 sm:grid-cols-2">
                  {visibleProducts.map((p) => {
                    const soldOut = p.isInStock === false;
                    return (
                      <button
                        key={p.id}
                        type="button"
                        disabled={soldOut}
                        onClick={() => {
                          if (!soldOut) setModalProduct(p);
                        }}
                        className={`flex items-center justify-between gap-3 rounded-2xl border p-4 text-left shadow-sm transition ${
                          soldOut
                            ? "cursor-not-allowed border-slate-200 bg-slate-100/80 opacity-65"
                            : "border-slate-200 bg-white hover:border-slate-400 hover:shadow-md"
                        }`}
                      >
                        <div className="min-w-0 flex-1">
                          <div className="flex flex-wrap items-center gap-2">
                            <h3 className="text-base font-extrabold text-slate-900">{p.name}</h3>
                            {soldOut && (
                              <span className="rounded-full bg-rose-100 px-2 py-0.5 text-[10px] font-extrabold text-rose-800">
                                Esgotado
                              </span>
                            )}
                          </div>
                          {p.description && <p className="mt-0.5 line-clamp-2 text-xs text-slate-500">{p.description}</p>}
                          <p className="mt-2 font-mono text-sm font-extrabold text-emerald-700">{formatBrl(p.effectivePrice)}</p>
                          <span className="mt-1 inline-block text-[11px] font-bold text-slate-600">
                            {soldOut ? "Indisponível no momento" : "+ Toque para montar"}
                          </span>
                        </div>
                        <ProductMediaFrame src={p.primaryImageUrl} alt={p.name} className="h-20 w-20 shrink-0 rounded-xl" iconSize={24} />
                      </button>
                    );
                  })}
                </div>
              </div>

              <aside className="flex flex-col justify-between rounded-3xl border border-slate-200 bg-white p-5 shadow-sm">
                <div>
                  <div className="flex items-center justify-between gap-2">
                    <h2 className="flex items-center gap-2 text-lg font-extrabold text-slate-900">
                      <ShoppingBag className="h-5 w-5" /> Seu Pedido ({totemSession?.lines.length ?? 0})
                    </h2>
                    <span
                      data-testid="totem-cart-fulfillment-badge"
                      className="rounded-full bg-slate-100 px-2.5 py-1 text-[11px] font-extrabold text-slate-700"
                    >
                      {formatTotemFulfillmentLabel(fulfillmentChoice)}
                    </span>
                  </div>
                  {(totemSession?.lines ?? []).length === 0 ? (
                    <p className="mt-4 rounded-xl border border-dashed border-slate-200 p-5 text-center text-xs text-slate-500">
                      Toque em qualquer item ao lado para montar seu pedido e pagar no Crédito, Débito ou Pix QR Code!
                    </p>
                  ) : (
                    <div className="mt-3 space-y-2.5 text-xs">
                      {totemSession!.lines.map((l) => (
                        <div key={l.id} className="flex items-start justify-between gap-2 rounded-xl bg-slate-50 p-3">
                          <div className="min-w-0 flex-1">
                            <p className="font-bold text-slate-900">{l.quantity}x {l.itemTitle}</p>
                            {l.customizationSummary && <p className="text-slate-500">{l.customizationSummary}</p>}
                            <p className="mt-1 font-mono font-bold text-slate-900">{formatBrl(l.lineSubtotal)}</p>
                          </div>
                          <button type="button" onClick={() => handleRemoveLine(l.id)} className="text-rose-600"><Trash2 className="h-4 w-4" /></button>
                        </div>
                      ))}
                    </div>
                  )}
                </div>

                <div className="mt-6 space-y-4 border-t pt-4">
                  <div className="flex justify-between text-lg font-extrabold text-slate-900">
                    <span>Total</span>
                    <span className="font-mono">{formatBrl(totemSession?.itemsSubtotal ?? 0)}</span>
                  </div>

                  <div>
                    <p className="mb-2 flex items-center gap-1.5 text-xs font-bold text-slate-700">
                      <CreditCard className="h-3.5 w-3.5" /> Forma de Pagamento
                    </p>
                    <div className="grid grid-cols-3 gap-2 text-xs font-bold" data-testid="totem-payment-options">
                      {[
                        { code: 1 as const, label: "Crédito" },
                        { code: 6 as const, label: "Débito" },
                        { code: 2 as const, label: "Pix QR Code" }
                      ].map((opt) => (
                        <button
                          key={opt.code}
                          type="button"
                          data-testid={`totem-pay-opt-${opt.code}`}
                          onClick={() => {
                            setPaymentChoice(opt.code);
                            setErrorMsg(null);
                          }}
                          className={`rounded-xl border px-2 py-2.5 text-center transition ${
                            paymentChoice === opt.code
                              ? "border-slate-900 bg-slate-900 text-white shadow-sm"
                              : "border-slate-200 text-slate-700 hover:border-slate-300"
                          }`}
                        >
                          {opt.label}
                        </button>
                      ))}
                    </div>

                    {isCreditSplitChoice ? (
                      <div className="mt-2.5 rounded-xl border border-slate-200 bg-slate-50 p-2.5">
                        <label htmlFor="totem-installments" className="mb-1 block text-[11px] font-bold text-slate-700">
                          Parcelar Crédito
                        </label>
                        <select
                          id="totem-installments"
                          value={installments}
                          onChange={(e) => setInstallments(Number(e.target.value))}
                          className="w-full rounded-lg border border-slate-200 bg-white px-2.5 py-1.5 text-xs font-semibold text-slate-900"
                        >
                          {totemInstallmentOptions.map((opt) => (
                            <option key={opt.count} value={opt.count}>
                              {opt.label}
                            </option>
                          ))}
                        </select>
                      </div>
                    ) : (
                      <p className="mt-2 rounded-xl bg-slate-50 px-3 py-2 text-[11px] font-medium text-slate-600">
                        {paymentChoice === 2
                          ? "O Pix QR Code será gerado na tela ao finalizar o pedido."
                          : "Insira ou aproxime o cartão de débito na maquininha após finalizar."}
                      </p>
                    )}
                  </div>

                  <button
                    type="button"
                    disabled={busy || !totemSession || totemSession.lines.length === 0}
                    onClick={handleConfirmOrder}
                    style={{ backgroundColor: "var(--store-primary)" }}
                    className="w-full rounded-2xl py-4 text-base font-extrabold text-white shadow disabled:opacity-40"
                  >
                    {busy ? "Emitindo Senha..." : "Finalizar | Pagar / Senha"}
                  </button>
                </div>
              </aside>
            </div>
          </div>
        )}
      </div>

      <ProductCustomizationModal
        product={modalProduct}
        allModifierGroups={menu?.modifierGroups ?? []}
        onClose={() => setModalProduct(null)}
        onConfirm={handleAddProduct}
      />
    </StoreBrandShell>
  );
}
