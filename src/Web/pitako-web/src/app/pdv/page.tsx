"use client";

import Link from "next/link";
import {
  Ban,
  BarChart3,
  Calendar,
  ChevronLeft,
  ChevronRight,
  ChevronsLeft,
  ChevronsRight,
  CloudUpload,
  CreditCard,
  DollarSign,
  Eye,
  History,
  IdCard,
  List,
  Monitor,
  MoreVertical,
  Package,
  Pencil,
  Plus,
  Printer,
  QrCode,
  ReceiptText,
  RefreshCw,
  RotateCcw,
  Search,
  Settings,
  ShoppingCart,
  User as UserIcon,
  Wallet,
  WifiOff,
  X,
} from "lucide-react";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { StoreBrandShell } from "@/components/StoreBrandShell";
import { StorePageHeader } from "@/components/StorePageHeader";
import { DailySalesPoint, SalesHistoryChart } from "@/components/pdv/SalesHistoryChart";
import { apiFetch as rawApiFetch, loadSession, resolveMediaUrl } from "@/lib/api";
import {
  OfflinePdvSaleRecord,
  createOfflineId,
  enqueueOfflinePdvSale,
  isOfflineOrNetworkFailure,
  listQueuedPdvSales,
  loadOfflineSnapshot,
  removeQueuedPdvSale,
  saveOfflineSnapshot,
} from "@/lib/offlineStore";
import { openCashDrawerViaLocalAgent, printViaLocalAgent, probeLocalAgent, readScaleViaLocalAgent } from "@/lib/localAgentBridge";

async function authedApi<T>(path: string, options: RequestInit = {}): Promise<T> {
  const token = loadSession()?.accessToken;
  const res = await rawApiFetch<T>(path, options, token);
  if (!res.ok) {
    throw new Error(res.errorMessage || `Erro HTTP ${res.status}`);
  }
  return res.data as T;
}

interface CashMovementItemDto {
  id: string;
  movementType: string;
  typeLabel: string;
  paymentMethod: string;
  amount: number;
  signedAmount: number;
  reason: string;
  actorName: string;
  occurredAtUtc: string;
}

interface PdvSessionDto {
  id: string;
  terminalCode: string;
  openedAtUtc: string;
  openingBalance: number;
  expectedCashBalance: number;
  movementsCount: number;
  totalSupply?: number;
  totalCashSales?: number;
  totalInflows?: number;
  totalWithdrawals?: number;
  totalReversals?: number;
  movements?: CashMovementItemDto[];
}

interface PdvSaleSummaryDto {
  id: string;
  receiptNumber: string;
  grossAmount: number;
  discountAmount: number;
  netAmount: number;
  status: string;
  settledAtUtc: string;
  customerName?: string;
  customerCpf?: string | null;
  operatorName?: string;
  payments: { method: string; amount: number; change: number }[];
}

interface CatalogProductQuick {
  id: string;
  name: string;
  description?: string | null;
  sku?: string | null;
  code: string;
  barcode?: string | null;
  basePrice: number;
  promotionalPrice?: number | null;
  effectivePrice: number;
  primaryImageUrl?: string | null;
  trackInventory?: boolean;
  stockQuantity?: number;
  salesCount: number;
  status: string;
  variations?: {
    id: string;
    variationName: string;
    price: number;
    sku?: string | null;
    isActive: boolean;
    trackInventory?: boolean;
    stockQuantity?: number;
  }[];
}

interface StoreBrandingInfo {
  legalName?: string;
  tradeName?: string;
  cnpj?: string;
  address?: string;
  draft?: { logoUrl?: string | null; slogan?: string | null };
}

interface ScaleAutoReadDto {
  hasScale: boolean;
  connected: boolean;
  connectionStatus: string;
  deviceId?: string | null;
  deviceName?: string | null;
  connectionType?: string | null;
  weightGrams?: number | null;
  defaultTareGrams: number;
  message: string;
}

interface BasketLine {
  id: string;
  productId?: string;
  variationId?: string;
  maxStock?: number | null;
  imgSrc?: string | null;
  title: string;
  detail: string;
  note?: string;
  quantity: number;
  unitPrice: number;
  total: number;
}

interface PaymentAllocationDraft {
  id: string;
  method: number;
  amount: string;
  tenderedAmount?: string;
}

interface ReceiptData {
  receiptNumber: string;
  settledAtUtc: string;
  lines: BasketLine[];
  grossAmount: number;
  discountAmount: number;
  netTotalAmount: number;
  fulfillmentMode?: 2 | 3;
  customerName?: string | null;
  customerCpf?: string | null;
  operatorName?: string | null;
  payments: { methodLabel: string; allocated: number; tendered: number; change: number }[];
  totalChangeGiven: number;
}

interface PdvHistorySummaryDto {
  totalSales: number;
  totalRevenue: number;
  averageTicket: number;
  cancelledCount: number;
  previousTotalSales?: number | null;
  previousTotalRevenue?: number | null;
  previousAverageTicket?: number | null;
  previousCancelledCount?: number | null;
  periodLabel: string;
  resolvedStartDate: string;
  resolvedEndDate: string;
}

interface PdvHistoryItemDto {
  id: string;
  receiptNumber: string;
  cashRegisterSessionId: string;
  orderId?: string | null;
  settledAtUtc: string;
  cancelledAtUtc?: string | null;
  cancellationReason?: string | null;
  status: string;
  grossAmount: number;
  discountAmount: number;
  netAmount: number;
  customerName: string;
  customerCpf?: string | null;
  operatorName: string;
  operatorUserId: string;
  itemsSnapshotJson?: string | null;
  payments: { method: string; amount: number; tendered: number; change: number }[];
  sourceKind?: string | null;
  channelLabel?: string | null;
}

interface PdvHistoryResponseDto {
  summary: PdvHistorySummaryDto;
  items: PdvHistoryItemDto[];
  operators: string[];
  customers?: string[];
  dailySeries?: DailySalesPoint[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

const PAYMENT_METHODS = [
  { id: 2, enumName: "Pix", label: "PIX" },
  { id: 4, enumName: "CreditCard", label: "Cartão Crédito" },
  { id: 3, enumName: "DebitCard", label: "Cartão Débito" },
  { id: 1, enumName: "Cash", label: "Dinheiro" },
  { id: 5, enumName: "MealVoucher", label: "Vale Refeição" },
];

function brl(val: number): string {
  return val.toLocaleString("pt-BR", { style: "currency", currency: "BRL" });
}

function readMoney(value: unknown): number {
  if (typeof value === "number") return value;
  if (value && typeof value === "object" && "amount" in value) {
    return Number((value as { amount?: number }).amount ?? 0);
  }
  return 0;
}

function normalizeSearchTerm(raw?: string | null): string {
  return (raw || "")
    .normalize("NFD")
    .replace(/[\u0300-\u036f]/g, "")
    .toLowerCase()
    .trim();
}

function formatCpfMask(raw: string): string {
  const digits = raw.replace(/\D/g, "").slice(0, 11);
  if (digits.length <= 3) return digits;
  if (digits.length <= 6) return `${digits.slice(0, 3)}.${digits.slice(3)}`;
  if (digits.length <= 9) return `${digits.slice(0, 3)}.${digits.slice(3, 6)}.${digits.slice(6)}`;
  return `${digits.slice(0, 3)}.${digits.slice(3, 6)}.${digits.slice(6, 9)}-${digits.slice(9, 11)}`;
}

function translatePaymentMethodName(raw: string): string {
  const n = raw.toLowerCase();
  if (n === "pix") return "PIX";
  if (n === "cash" || n === "dinheiro") return "Dinheiro";
  if (n === "creditcard") return "Cartão Crédito";
  if (n === "debitcard") return "Cartão Débito";
  if (n === "mealvoucher") return "Vale Refeição";
  if (n === "online") return "Online";
  return raw;
}

function parseSnapshotItems(json?: string | null): BasketLine[] {
  if (!json) return [];
  try {
    const arr = JSON.parse(json) as Partial<BasketLine>[];
    if (!Array.isArray(arr)) return [];
    return arr.map((x, idx) => ({
      id: x.id || `snap-${idx}`,
      productId: x.productId,
      variationId: x.variationId,
      imgSrc: x.imgSrc ?? null,
      title: x.title || "Item de venda",
      detail: x.detail || "",
      note: x.note || undefined,
      quantity: Number(x.quantity ?? 1),
      unitPrice: Number(x.unitPrice ?? 0),
      total: Number(x.total ?? 0),
    }));
  } catch {
    return [];
  }
}

function formatDeltaPct(current: number, prev?: number | null): { text: string; positive: boolean } | null {
  if (prev === null || prev === undefined || prev <= 0) return null;
  const pct = Math.round(((current - prev) / prev) * 100);
  const sign = pct > 0 ? "+" : "";
  return { text: `${pct >= 0 ? "↑" : "↓"} ${sign}${pct}%`, positive: pct >= 0 };
}

function resolveProductDisplay(p: CatalogProductQuick, preferredVariationId?: string) {
  const firstVar =
    (preferredVariationId
      ? p.variations?.find((v) => v.id === preferredVariationId && v.isActive)
      : undefined) ??
    p.variations?.find((v) => v.isActive && (!v.trackInventory || (v.stockQuantity ?? 0) > 0));
  const displayPrice = p.promotionalPrice ?? (firstVar ? firstVar.price : p.effectivePrice || p.basePrice);
  const label = firstVar ? `${p.name} (${firstVar.variationName})` : p.name;
  const displayCode = (firstVar?.sku || p.sku || p.code || p.id.slice(0, 6)).toUpperCase();
  const trackStock = Boolean(firstVar?.trackInventory ?? p.trackInventory);
  const availableStock = firstVar?.trackInventory ? (firstVar.stockQuantity ?? 0) : (p.stockQuantity ?? 0);
  const imgSrc = resolveMediaUrl(p.primaryImageUrl);
  return { label, displayPrice, displayCode, trackStock, availableStock, imgSrc, variationId: firstVar?.id };
}

function playScannerBeep() {
  try {
    if (typeof window === "undefined") return;
    const Ctx = window.AudioContext || (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
    if (!Ctx) return;
    const ctx = new Ctx();
    const osc = ctx.createOscillator();
    const gain = ctx.createGain();
    osc.type = "sine";
    osc.frequency.value = 1480;
    gain.gain.value = 0.08;
    osc.connect(gain);
    gain.connect(ctx.destination);
    osc.start();
    osc.stop(ctx.currentTime + 0.07);
    setTimeout(() => void ctx.close().catch(() => {}), 140);
  } catch {
  }
}

function PaymentBadge({ method }: { method: string }) {
  const lower = method.toLowerCase();
  if (lower.includes("pix")) {
    return (
      <span className="inline-flex items-center gap-1 rounded-lg bg-violet-50 px-2 py-0.5 text-[10px] font-bold text-violet-700 ring-1 ring-violet-200/70">
        <QrCode className="h-3 w-3" /> PIX
      </span>
    );
  }
  if (lower.includes("cash") || lower.includes("dinheiro")) {
    return (
      <span className="inline-flex items-center gap-1 rounded-lg bg-emerald-50 px-2 py-0.5 text-[10px] font-bold text-emerald-700 ring-1 ring-emerald-200/70">
        <Wallet className="h-3 w-3" /> Dinheiro
      </span>
    );
  }
  if (lower.includes("credit") || lower.includes("debit")) {
    return (
      <span className="inline-flex items-center gap-1 rounded-lg bg-sky-50 px-2 py-0.5 text-[10px] font-bold text-sky-700 ring-1 ring-sky-200/70">
        <CreditCard className="h-3 w-3" /> Cartão
      </span>
    );
  }
  return (
    <span className="inline-flex items-center gap-1 rounded-lg bg-indigo-50 px-2 py-0.5 text-[10px] font-bold text-indigo-700 ring-1 ring-indigo-200/70">
      <CreditCard className="h-3 w-3" /> {translatePaymentMethodName(method)}
    </span>
  );
}

export default function PdvPage() {
  const [activeTab, setActiveTab] = useState<"pdv" | "history">("pdv");
  const [authenticated, setAuthenticated] = useState(false);
  const [terminalCode, setTerminalCode] = useState("PDV-01");
  const [openingBalance, setOpeningBalance] = useState("200.00");
  const [activeSession, setActiveSession] = useState<PdvSessionDto | null>(null);
  const [branding, setBranding] = useState<StoreBrandingInfo | null>(null);
  const [logoFailed, setLogoFailed] = useState(false);
  const [bestSellerProducts, setBestSellerProducts] = useState<CatalogProductQuick[]>([]);
  const [catalogProducts, setCatalogProducts] = useState<CatalogProductQuick[]>([]);
  const [catalogSearch, setCatalogSearch] = useState("");
  const [barcodeScannerEnabled, setBarcodeScannerEnabled] = useState(false);
  const [autoOpenDrawerOnCash, setAutoOpenDrawerOnCash] = useState(true);
  const [hasMercadoPagoPoint, setHasMercadoPagoPoint] = useState(false);
  const [pointCharge, setPointCharge] = useState<{
    intentId: string;
    amount: number;
    paymentType: string;
    statusText: string;
  } | null>(null);
  const [sendingPoint, setSendingPoint] = useState(false);

  // Auto-read scale status from store configuration (/integracoes)
  const [scaleStatus, setScaleStatus] = useState<ScaleAutoReadDto | null>(null);

  // Basket, coupon-only discount, consumer CPF & payment
  const [basket, setBasket] = useState<BasketLine[]>([]);
  const [couponCodeInput, setCouponCodeInput] = useState("");
  const [appliedCoupon, setAppliedCoupon] = useState<{
    code: string;
    calculatedDiscount: number;
    description?: string | null;
  } | null>(null);
  const [couponFeedback, setCouponFeedback] = useState<{ type: "ok" | "err"; text: string } | null>(null);
  const [validatingCoupon, setValidatingCoupon] = useState(false);
  const [fulfillmentMode, setFulfillmentMode] = useState<2 | 3>(3);
  const [informCpf, setInformCpf] = useState(false);
  const [customerCpf, setCustomerCpf] = useState("");
  const [customerName, setCustomerName] = useState("");
  const [payments, setPayments] = useState<PaymentAllocationDraft[]>([
    { id: "pay-1", method: 1, amount: "" },
  ]);
  const [lastReceipt, setLastReceipt] = useState<ReceiptData | null>(null);
  const [editingNoteLineId, setEditingNoteLineId] = useState<string | null>(null);
  const [editingNoteText, setEditingNoteText] = useState("");
  const [finalizingSale, setFinalizingSale] = useState(false);

  // Cash movements modal & closing
  const [cashModalOpen, setCashModalOpen] = useState(false);
  const [cashModalTab, setCashModalTab] = useState<"resumo" | "supply" | "change" | "withdrawal" | "close">("resumo");
  const [movementAmount, setMovementAmount] = useState("50.00");
  const [movementReason, setMovementReason] = useState("Troco / Reposição de caixa");
  const [closeCountedCash, setCloseCountedCash] = useState("");
  const [closeNotes, setCloseNotes] = useState("Fechamento regular de turno no PDV");
  const [closeReport, setCloseReport] = useState<{
    terminalCode: string;
    openingBalance: number;
    expectedCashBalance: number;
    countedCashBalance: number;
    cashVariance: number;
  } | null>(null);

  // Sales History state
  const localTodayYmd = () => {
    const d = new Date();
    const y = d.getFullYear();
    const m = String(d.getMonth() + 1).padStart(2, "0");
    const day = String(d.getDate()).padStart(2, "0");
    return `${y}-${m}-${day}`;
  };
  const [periodPreset, setPeriodPreset] = useState<"today" | "this_week" | "this_month" | "previous_month" | "custom">("today");
  const [customStartDate, setCustomStartDate] = useState(() => localTodayYmd());
  const [customEndDate, setCustomEndDate] = useState(() => localTodayYmd());
  const [historySearch, setHistorySearch] = useState("");
  const [filterCustomer, setFilterCustomer] = useState("all");
  const [filterCpf, setFilterCpf] = useState("");
  const [filterPayment, setFilterPayment] = useState("all");
  const [filterOperator, setFilterOperator] = useState("all");
  const [filterStatus, setFilterStatus] = useState("all");
  const [historyPage, setHistoryPage] = useState(1);
  const [historyLoading, setHistoryLoading] = useState(false);
  const [historyData, setHistoryData] = useState<PdvHistoryResponseDto | null>(null);
  const [selectedSale, setSelectedSale] = useState<PdvHistoryItemDto | null>(null);
  const [receiptModalSale, setReceiptModalSale] = useState<ReceiptData | null>(null);
  const [cancelTargetSale, setCancelTargetSale] = useState<PdvHistoryItemDto | null>(null);
  const [cancelReason, setCancelReason] = useState("Cancelamento a pedido do cliente");

  const [isOnline, setIsOnline] = useState(() => (typeof navigator !== "undefined" ? navigator.onLine : true));
  const [usingOfflineSnapshot, setUsingOfflineSnapshot] = useState(false);
  const [offlinePendingSales, setOfflinePendingSales] = useState<OfflinePdvSaleRecord[]>([]);
  const [syncingOfflineSales, setSyncingOfflineSales] = useState(false);

  const [msg, setMsg] = useState<{ type: "ok" | "err" | "info"; text: string } | null>(null);
  const searchInputRef = useRef<HTMLInputElement | null>(null);
  const couponInputRef = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    if (!msg || !authenticated) return;
    const t = setTimeout(() => setMsg(null), 3200);
    return () => clearTimeout(t);
  }, [msg, authenticated]);

  const basketCount = useMemo(
    () => basket.reduce((sum, line) => sum + line.quantity, 0),
    [basket]
  );

  const basketGross = useMemo(
    () => Number(basket.reduce((sum, item) => sum + item.total, 0).toFixed(2)),
    [basket]
  );

  const discountVal = useMemo(() => {
    if (!appliedCoupon) return 0;
    return Math.min(basketGross, Math.max(0, Number(appliedCoupon.calculatedDiscount.toFixed(2))));
  }, [appliedCoupon, basketGross]);

  const basketNet = useMemo(
    () => Math.max(0, Number((basketGross - discountVal).toFixed(2))),
    [basketGross, discountVal]
  );

  const paymentSummary = useMemo(() => {
    const isSingle = payments.length === 1;
    const rows = payments.map((p, idx) => {
      const parsedAmount = Number(p.amount.replace(",", "."));
      const hasAmountInput = p.amount.trim().length > 0;
      const allocated =
        hasAmountInput && Number.isFinite(parsedAmount)
          ? Math.max(0, Number(parsedAmount.toFixed(2)))
          : isSingle && idx === 0
            ? basketNet
            : 0;
      const rawTenderedStr = (p.tenderedAmount ?? "").trim();
      const parsedTendered = Number(rawTenderedStr.replace(",", "."));
      const hasTenderedInput = p.method === 1 && rawTenderedStr.length > 0 && Number.isFinite(parsedTendered);
      const cashInsufficient = p.method === 1 && hasTenderedInput && parsedTendered < allocated - 0.009;
      const tendered = p.method === 1 && hasTenderedInput ? parsedTendered : allocated;
      const change = p.method === 1 && hasTenderedInput && parsedTendered >= allocated
        ? Number((parsedTendered - allocated).toFixed(2))
        : 0;
      return { id: p.id, method: p.method, allocated, tendered, change, cashInsufficient };
    });

    const sumAllocated = Number(rows.reduce((sum, r) => sum + r.allocated, 0).toFixed(2));
    const totalCashChange = Number(rows.reduce((sum, r) => sum + r.change, 0).toFixed(2));
    const hasCashUnderpayment = rows.some((r) => r.cashInsufficient);
    const hasAllocationMismatch = basketNet > 0 && Math.abs(sumAllocated - basketNet) > 0.01;

    const cpfDigits = customerCpf.replace(/\D/g, "");
    let blockReason: string | null = null;
    if (!authenticated) {
      blockReason = "Faça login para operar o PDV.";
    } else if (!activeSession) {
      blockReason = "Abra uma sessão de caixa para liberar o fechamento da venda.";
    } else if (basket.length === 0) {
      blockReason = "Adicione ao menos 1 item ao cupom para finalizar.";
    } else if (informCpf && cpfDigits.length !== 11) {
      blockReason = "Informe os 11 dígitos do CPF ou selecione 'Não informar CPF'.";
    } else if (hasCashUnderpayment) {
      blockReason = "Valor recebido em dinheiro está menor que o valor cobrado.";
    } else if (hasAllocationMismatch) {
      blockReason = `Soma das formas de pagamento (${brl(sumAllocated)}) difere do total (${brl(basketNet)}).`;
    }

    return {
      rows,
      sumAllocated,
      totalCashChange,
      hasCashUnderpayment,
      hasAllocationMismatch,
      blockReason,
    };
  }, [payments, basketNet, authenticated, activeSession, basket.length, informCpf, customerCpf]);

  const storeHeaderName = branding?.tradeName || branding?.legalName || "SUA LOJA";
  const storeSlogan = branding?.draft?.slogan || "";
  const storeLogoUrl = resolveMediaUrl(branding?.draft?.logoUrl);

  useEffect(() => {
    setLogoFailed(false);
  }, [storeLogoUrl]);

  const getPdvTenantKey = useCallback(() => {
    const s = loadSession();
    return s?.tenantId || s?.storeSlug || s?.email || "default";
  }, []);

  const refreshOfflineQueue = useCallback(async () => {
    const queued = await listQueuedPdvSales(getPdvTenantKey());
    setOfflinePendingSales(queued);
    return queued;
  }, [getPdvTenantKey]);

  const loadPdvState = useCallback(async () => {
    const session = loadSession();
    if (!session || session.scope !== "Establishment") {
      setAuthenticated(false);
      setMsg({
        type: "info",
        text: "Faça login em /login com perfil de Caixa/Gerente para abrir o PDV e registrar vendas reais.",
      });
      return;
    }
    setAuthenticated(true);
    const tenantKey = session.tenantId || session.storeSlug || session.email || "default";
    const queued = await listQueuedPdvSales(tenantKey);
    setOfflinePendingSales(queued);

    const openRes = await rawApiFetch<{ activeSession: PdvSessionDto | null; sales: PdvSaleSummaryDto[] }>(
      "/api/v1/pdv/sessions/open",
      {},
      session.accessToken
    );

    if (openRes.ok && openRes.data) {
      const [brandRes, catRes, scaleRes, opsRes] = await Promise.all([
        authedApi<StoreBrandingInfo>("/api/v1/store/branding").catch(() => null),
        authedApi<{ bestSellers: CatalogProductQuick[]; products: CatalogProductQuick[] }>("/api/v1/pdv/catalog").catch(() => ({
          bestSellers: [],
          products: [],
        })),
        authedApi<ScaleAutoReadDto>("/api/v1/weighing/auto-read").catch(() => null),
        authedApi<{
          enableBarcodeScanner?: boolean;
          autoOpenCashDrawerOnCashPayment?: boolean;
          hasMercadoPagoToken?: boolean;
          mercadoPagoPointDeviceId?: string | null;
        }>("/api/v1/store/operational-settings").catch(() => null),
      ]);

      const nextActiveSession = openRes.data.activeSession;
      const nextBestSellers = (catRes.bestSellers ?? []).slice(0, 6);
      const nextCatalog = (catRes.products ?? []).filter((p) => p.status !== "Inactive");

      const localOverride = typeof window !== "undefined" ? window.localStorage.getItem(`pitako_pdv_scanner:${tenantKey}`) : null;
      if (localOverride === "1" || localOverride === "0") {
        setBarcodeScannerEnabled(localOverride === "1");
      } else if (opsRes && typeof opsRes.enableBarcodeScanner === "boolean") {
        setBarcodeScannerEnabled(opsRes.enableBarcodeScanner);
      }
      if (opsRes && typeof opsRes.autoOpenCashDrawerOnCashPayment === "boolean") {
        setAutoOpenDrawerOnCash(opsRes.autoOpenCashDrawerOnCashPayment);
      }
      if (opsRes) {
        setHasMercadoPagoPoint(Boolean(opsRes.hasMercadoPagoToken && opsRes.mercadoPagoPointDeviceId));
      }

      setUsingOfflineSnapshot(false);
      setIsOnline(true);
      setActiveSession(nextActiveSession);
      if (nextActiveSession) {
        setCloseCountedCash(nextActiveSession.expectedCashBalance.toFixed(2));
      }
      if (brandRes) setBranding(brandRes);
      setBestSellerProducts(nextBestSellers);
      setCatalogProducts(nextCatalog);
      if (scaleRes) setScaleStatus(scaleRes);

      await saveOfflineSnapshot(`pdv:${tenantKey}`, {
        activeSession: nextActiveSession,
        branding: brandRes,
        bestSellers: nextBestSellers,
        products: nextCatalog,
      });
      return;
    }

    if (isOfflineOrNetworkFailure(openRes.status)) {
      const cached = await loadOfflineSnapshot<{
        activeSession: PdvSessionDto | null;
        branding: StoreBrandingInfo | null;
        bestSellers: CatalogProductQuick[];
        products: CatalogProductQuick[];
      }>(`pdv:${tenantKey}`);

      setIsOnline(false);
      if (cached?.value) {
        const offlineCashDelta = queued.reduce((sum, sale) => {
          const cashNet = sale.receiptPreview.payments
            .filter((p) => p.methodLabel.toLowerCase().includes("dinheiro"))
            .reduce((acc, p) => acc + p.allocated, 0);
          return sum + cashNet;
        }, 0);

        const cachedSession = cached.value.activeSession
          ? {
              ...cached.value.activeSession,
              expectedCashBalance: Number(
                (cached.value.activeSession.expectedCashBalance + offlineCashDelta).toFixed(2)
              ),
            }
          : null;

        setUsingOfflineSnapshot(true);
        setActiveSession(cachedSession);
        if (cachedSession) setCloseCountedCash(cachedSession.expectedCashBalance.toFixed(2));
        if (cached.value.branding) setBranding(cached.value.branding);
        setBestSellerProducts(cached.value.bestSellers || []);
        setCatalogProducts(cached.value.products || []);
        setMsg({
          type: "info",
          text: "Sem conexão: PDV operando em modo offline com cardápio e sessão em cache local.",
        });
        return;
      }
    }

    setMsg({ type: "err", text: openRes.errorMessage || "Erro ao carregar estado do PDV." });
  }, []);

  const syncOfflineSales = useCallback(
    async (silent = false): Promise<number> => {
      const session = loadSession();
      if (!session || session.scope !== "Establishment") return 0;
      const tenantKey = getPdvTenantKey();
      const queued = await listQueuedPdvSales(tenantKey);
      if (queued.length === 0) return 0;

      setSyncingOfflineSales(true);
      let syncedCount = 0;
      try {
        for (const item of queued) {
          const res = await rawApiFetch<{ receipt?: { receiptNumber?: string } }>(
            "/api/v1/pdv/sales",
            {
              method: "POST",
              body: JSON.stringify(item.payload),
            },
            session.accessToken
          );
          if (res.ok) {
            await removeQueuedPdvSale(item.idempotencyKey);
            syncedCount++;
          } else if (isOfflineOrNetworkFailure(res.status)) {
            setIsOnline(false);
            break;
          } else {
            await enqueueOfflinePdvSale({
              ...item,
              attempts: item.attempts + 1,
              lastError: res.errorMessage || `HTTP ${res.status}`,
            });
            setMsg({
              type: "err",
              text: `Venda offline ${item.localReceiptNumber} não pôde sincronizar: ${res.errorMessage || `HTTP ${res.status}`}`,
            });
          }
        }
        await refreshOfflineQueue();
        if (syncedCount > 0) {
          setIsOnline(true);
          if (!silent) {
            setMsg({
              type: "ok",
              text: `${syncedCount} venda(s) offline sincronizada(s) com sucesso no servidor!`,
            });
          }
          await loadPdvState();
        }
      } finally {
        setSyncingOfflineSales(false);
      }
      return syncedCount;
    },
    [getPdvTenantKey, refreshOfflineQueue, loadPdvState]
  );

  const loadHistory = useCallback(
    async (override?: {
      preset?: "today" | "this_week" | "this_month" | "previous_month" | "custom";
      page?: number;
      startDate?: string;
      endDate?: string;
      search?: string;
      customer?: string;
      cpf?: string;
      payment?: string;
      operator?: string;
      status?: string;
    }) => {
      const session = loadSession();
      if (!session || session.scope !== "Establishment") return;

      const presetToUse = override?.preset ?? periodPreset;
      const pageToUse = override?.page ?? historyPage;
      const startToUse = override?.startDate ?? customStartDate;
      const endToUse = override?.endDate ?? customEndDate;
      const searchToUse = override?.search ?? historySearch;
      const customerToUse = override?.customer ?? filterCustomer;
      const cpfToUse = override?.cpf ?? filterCpf;
      const paymentToUse = override?.payment ?? filterPayment;
      const operatorToUse = override?.operator ?? filterOperator;
      const statusToUse = override?.status ?? filterStatus;

      const params = new URLSearchParams({
        periodPreset: presetToUse,
        page: String(pageToUse),
        pageSize: "10",
      });
      if (presetToUse === "custom") {
        if (startToUse) params.set("startDate", startToUse);
        if (endToUse) params.set("endDate", endToUse);
      }
      if (searchToUse.trim()) params.set("search", searchToUse.trim());
      if (customerToUse !== "all" && customerToUse.trim()) params.set("customerName", customerToUse.trim());
      if (cpfToUse.replace(/\D/g, "")) params.set("customerCpf", cpfToUse.replace(/\D/g, ""));
      if (paymentToUse !== "all") params.set("paymentMethod", paymentToUse);
      if (operatorToUse !== "all") params.set("operatorName", operatorToUse);
      if (statusToUse !== "all") params.set("status", statusToUse);

      setHistoryLoading(true);
      try {
        const res = await authedApi<PdvHistoryResponseDto>(`/api/v1/pdv/sales/history?${params.toString()}`);
        setHistoryData(res);
        if (presetToUse !== "custom" && res.summary.resolvedStartDate && res.summary.resolvedEndDate) {
          setCustomStartDate(res.summary.resolvedStartDate);
          setCustomEndDate(res.summary.resolvedEndDate);
        }
        setSelectedSale((prev) => {
          if (res.items.length === 0) return null;
          if (prev) {
            const match = res.items.find((x) => x.id === prev.id);
            if (match) return match;
          }
          return res.items[0];
        });
      } catch (e) {
        setMsg({ type: "err", text: e instanceof Error ? e.message : "Erro ao carregar histórico de vendas." });
      } finally {
        setHistoryLoading(false);
      }
    },
    [periodPreset, historyPage, customStartDate, customEndDate, historySearch, filterCustomer, filterCpf, filterPayment, filterOperator, filterStatus]
  );

  function handleResetHistoryFilters() {
    const todayStr = localTodayYmd();
    setPeriodPreset("today");
    setCustomStartDate(todayStr);
    setCustomEndDate(todayStr);
    setHistorySearch("");
    setFilterCustomer("all");
    setFilterCpf("");
    setFilterPayment("all");
    setFilterOperator("all");
    setFilterStatus("all");
    setHistoryPage(1);
    void loadHistory({
      preset: "today",
      page: 1,
      startDate: todayStr,
      endDate: todayStr,
      search: "",
      customer: "all",
      cpf: "",
      payment: "all",
      operator: "all",
      status: "all",
    });
  }

  useEffect(() => {
    void loadPdvState();
  }, [loadPdvState]);

  useEffect(() => {
    if (!authenticated) return;
    if (typeof navigator !== "undefined" && navigator.onLine) {
      void syncOfflineSales(true);
    }
    const handleOnline = () => {
      setIsOnline(true);
      void syncOfflineSales(false);
    };
    const handleOffline = () => {
      setIsOnline(false);
      setMsg({
        type: "info",
        text: "Conexão perdida: vendas finalizadas agora serão salvas localmente na fila offline.",
      });
    };
    window.addEventListener("online", handleOnline);
    window.addEventListener("offline", handleOffline);
    return () => {
      window.removeEventListener("online", handleOnline);
      window.removeEventListener("offline", handleOffline);
    };
  }, [authenticated, syncOfflineSales]);

  useEffect(() => {
    if (authenticated && activeTab === "history") {
      void loadHistory();
    }
  }, [authenticated, activeTab, loadHistory]);

  // Automatic background scale refresh every 6s only when PDV tab is active & store has a configured scale
  useEffect(() => {
    if (!authenticated || activeTab !== "pdv" || !scaleStatus?.hasScale) return;
    const interval = setInterval(() => {
      void authedApi<ScaleAutoReadDto>("/api/v1/weighing/auto-read")
        .then((res) => setScaleStatus(res))
        .catch(() => {});
    }, 6000);
    return () => clearInterval(interval);
  }, [authenticated, activeTab, scaleStatus?.hasScale]);

  const shortcutActionsRef = useRef({
    focusDiscount: () => {
      couponInputRef.current?.focus();
      couponInputRef.current?.select();
    },
    splitPayment: () => {
      setPayments((prev) => [...prev, { id: `pay-${Date.now()}`, method: 1, amount: "" }]);
    },
    printFirst: () => {},
    reprintLast: () => {},
    newSaleOrCloseModal: () => {},
  });

  useEffect(() => {
    function handlePdvShortcut(ev: KeyboardEvent) {
      if (ev.key === "F2") {
        ev.preventDefault();
        searchInputRef.current?.focus();
      } else if (ev.key === "F3") {
        ev.preventDefault();
        shortcutActionsRef.current.printFirst();
      } else if (ev.key === "F4") {
        ev.preventDefault();
        shortcutActionsRef.current.reprintLast();
      } else if (ev.key === "F6") {
        ev.preventDefault();
        shortcutActionsRef.current.focusDiscount();
      } else if (ev.key === "F8") {
        ev.preventDefault();
        shortcutActionsRef.current.splitPayment();
      } else if (ev.key === "F12") {
        ev.preventDefault();
        document.querySelector<HTMLButtonElement>('[data-testid="pdv-finalize-btn"]')?.click();
      } else if (ev.key === "Escape") {
        ev.preventDefault();
        shortcutActionsRef.current.newSaleOrCloseModal();
      }
    }
    window.addEventListener("keydown", handlePdvShortcut);
    return () => window.removeEventListener("keydown", handlePdvShortcut);
  }, []);

  const searchQueryNorm = normalizeSearchTerm(catalogSearch);
  const isSearchingCatalog = searchQueryNorm.length > 0;

  const searchMatches = useMemo(() => {
    if (!isSearchingCatalog) return [];
    return catalogProducts.filter((p) => {
      const hay = [
        p.name,
        p.code,
        p.sku,
        p.barcode,
        ...(p.variations?.map((v) => `${v.variationName} ${v.sku || ""}`) ?? []),
      ]
        .map(normalizeSearchTerm)
        .join(" ");
      return hay.includes(searchQueryNorm);
    });
  }, [catalogProducts, isSearchingCatalog, searchQueryNorm]);

  async function handleOpenRegister() {
    try {
      const created = await authedApi<{
        id: string;
        terminalCode: string;
        openedAtUtc: string;
        openingBalance: { amount: number } | number;
        expectedCashBalance: { amount: number } | number;
      }>("/api/v1/pdv/sessions/open", {
        method: "POST",
        body: JSON.stringify({
          terminalCode: terminalCode.trim() || "PDV-01",
          openingBalance: Number(openingBalance.replace(",", ".")) || 0,
        }),
      });
      setCloseReport(null);
      setMsg({ type: "ok", text: `Caixa ${created.terminalCode} aberto com sucesso!` });
      await loadPdvState();
    } catch (err) {
      setMsg({ type: "err", text: err instanceof Error ? err.message : "Erro ao abrir caixa." });
    }
  }

  function openCashManagementModal(tab: "resumo" | "supply" | "change" | "withdrawal" | "close" = "resumo") {
    setCashModalTab(tab);
    if (tab === "change") {
      setMovementAmount("50.00");
      setMovementReason("Fundo de Troco - Reposição de caixa");
    } else if (tab === "supply") {
      setMovementAmount("100.00");
      setMovementReason("Suprimento / Reforço de caixa");
    } else if (tab === "withdrawal") {
      setMovementAmount("50.00");
      setMovementReason("Sangria de caixa");
    }
    setCashModalOpen(true);
    void loadPdvState();
  }

  async function handleCashMovement(kind: "supply" | "withdrawal", explicitReason?: string) {
    if (!activeSession) return;
    const numericAmt = Number(movementAmount.replace(",", "."));
    if (!Number.isFinite(numericAmt) || numericAmt <= 0) {
      setMsg({ type: "err", text: "Informe um valor maior que R$ 0,00 para movimentar o caixa." });
      return;
    }
    try {
      await authedApi(`/api/v1/pdv/sessions/${activeSession.id}/${kind}`, {
        method: "POST",
        body: JSON.stringify({
          amount: numericAmt,
          reason:
            (explicitReason ?? movementReason).trim() ||
            (kind === "supply" ? "Suprimento" : "Sangria"),
        }),
      });
      setMsg({
        type: "ok",
        text:
          kind === "supply"
            ? `${(explicitReason ?? movementReason).toLowerCase().includes("troco") ? "Fundo de troco" : "Suprimento"} de ${brl(numericAmt)} registrado!`
            : `Sangria de ${brl(numericAmt)} registrada!`,
      });
      setCashModalTab("resumo");
      await loadPdvState();
    } catch (err) {
      setMsg({ type: "err", text: err instanceof Error ? err.message : "Falha na movimentação." });
    }
  }

  async function handleCloseSession() {
    if (!activeSession) return;
    if (offlinePendingSales.length > 0) {
      await syncOfflineSales(false);
      const remaining = await listQueuedPdvSales(getPdvTenantKey());
      if (remaining.length > 0) {
        setMsg({
          type: "err",
          text: `Sincronize as ${remaining.length} venda(s) offline pendente(s) antes de fechar o caixa.`,
        });
        return;
      }
    }
    try {
      const report = await authedApi<{
        terminalCode: string;
        openingBalance: unknown;
        expectedCashBalance: unknown;
        countedCashBalance: unknown;
        cashVariance: unknown;
      }>(`/api/v1/pdv/sessions/${activeSession.id}/close`, {
        method: "POST",
        body: JSON.stringify({
          countedCashAmount: Number(closeCountedCash.replace(",", ".")) || 0,
          notes: closeNotes.trim() || "Fechamento regular de turno no PDV",
        }),
      });
      setCloseReport({
        terminalCode: report.terminalCode,
        openingBalance: readMoney(report.openingBalance),
        expectedCashBalance: readMoney(report.expectedCashBalance),
        countedCashBalance: readMoney(report.countedCashBalance),
        cashVariance: readMoney(report.cashVariance),
      });
      setCashModalOpen(false);
      setMsg({ type: "ok", text: "Caixa fechado e conferido!" });
      await loadPdvState();
    } catch (err) {
      setMsg({ type: "err", text: err instanceof Error ? err.message : "Erro ao fechar caixa." });
    }
  }

  async function handlePullConnectedScaleWeight(p?: CatalogProductQuick) {
    try {
      let fresh = await rawApiFetch<ScaleAutoReadDto>("/api/v1/weighing/auto-read", {}, loadSession()?.accessToken)
        .then((r) => (r.ok && r.data ? r.data : null));

      if (!fresh || !fresh.connected || !fresh.weightGrams || fresh.weightGrams <= 0) {
        const localReading = await readScaleViaLocalAgent();
        if (localReading?.connected && localReading.weightGrams && localReading.weightGrams > 0) {
          fresh = {
            hasScale: true,
            connected: true,
            connectionStatus: "Connected",
            weightGrams: localReading.weightGrams,
            defaultTareGrams: fresh?.defaultTareGrams ?? 0,
            message: localReading.message,
          };
        }
      }

      if (!fresh) {
        setMsg({ type: "info", text: "Balança não conectada no momento." });
        return;
      }

      setScaleStatus(fresh);
      if (!fresh.connected || !fresh.weightGrams || fresh.weightGrams <= 0) {
        setMsg({ type: "info", text: fresh.message });
        return;
      }
      if (!p) {
        setMsg({ type: "err", text: "Selecione um produto por kg antes de capturar o peso da balança." });
        return;
      }
      const tare = fresh.defaultTareGrams || 0;
      const netKg = Math.max(0.001, (fresh.weightGrams - tare) / 1000);
      const unitKgPrice = resolveProductDisplay(p).displayPrice;
      const lineTotal = Number((netKg * unitKgPrice).toFixed(2));
      const label = p.name;
      setBasket((prev) => [
        ...prev,
        {
          id: `scale-${Date.now()}`,
          productId: p.id,
          imgSrc: resolveMediaUrl(p.primaryImageUrl),
          title: label,
          detail: `${netKg.toFixed(3)} kg · Balança automática (tara ${tare}g)`,
          quantity: 1,
          unitPrice: lineTotal,
          total: lineTotal,
        },
      ]);
      setMsg({ type: "ok", text: `Peso capturado automaticamente: ${netKg.toFixed(3)} kg.` });
    } catch (e) {
      setMsg({ type: "err", text: e instanceof Error ? e.message : "Erro ao ler balança." });
    }
  }

  function addCatalogItem(p: CatalogProductQuick, preferredVariationId?: string) {
    const { label, displayPrice, displayCode, trackStock, availableStock, imgSrc, variationId } =
      resolveProductDisplay(p, preferredVariationId);
    setBasket((prev) => {
      const existing = prev.find((l) => l.productId === p.id && l.variationId === variationId);
      const currentQty = existing?.quantity ?? 0;
      if (trackStock && currentQty + 1 > availableStock) {
        setMsg({ type: "err", text: `Estoque disponível para "${label}": ${availableStock} un.` });
        return prev;
      }
      if (existing) {
        return prev.map((l) =>
          l.id === existing.id
            ? {
                ...l,
                quantity: l.quantity + 1,
                total: Number(((l.quantity + 1) * l.unitPrice).toFixed(2)),
              }
            : l
        );
      }
      return [
        ...prev,
        {
          id: `cat-${p.id}-${variationId ?? "base"}-${Date.now()}`,
          productId: p.id,
          variationId,
          maxStock: trackStock ? availableStock : null,
          imgSrc,
          title: label,
          detail: `Cód. ${displayCode}`,
          quantity: 1,
          unitPrice: displayPrice,
          total: displayPrice,
        },
      ];
    });
  }

  function handleBarcodeOrSearchEnter(rawTerm: string) {
    const clean = rawTerm.trim();
    if (!clean) return;
    const norm = clean.toLowerCase();

    for (const p of catalogProducts) {
      if (
        (p.barcode && p.barcode.trim().toLowerCase() === norm) ||
        (p.sku && p.sku.trim().toLowerCase() === norm) ||
        (p.code && p.code.trim().toLowerCase() === norm)
      ) {
        addCatalogItem(p);
        playScannerBeep();
        setMsg({ type: "ok", text: `Bipado: ${p.name}` });
        setCatalogSearch("");
        searchInputRef.current?.focus();
        return;
      }
      const matchedVar = p.variations?.find((v) => v.isActive && v.sku && v.sku.trim().toLowerCase() === norm);
      if (matchedVar) {
        addCatalogItem(p, matchedVar.id);
        playScannerBeep();
        setMsg({ type: "ok", text: `Bipado: ${p.name} (${matchedVar.variationName})` });
        setCatalogSearch("");
        searchInputRef.current?.focus();
        return;
      }
    }

    if (barcodeScannerEnabled && searchMatches.length === 1) {
      const onlyMatch = searchMatches[0];
      addCatalogItem(onlyMatch);
      playScannerBeep();
      setMsg({ type: "ok", text: `Bipado: ${onlyMatch.name}` });
      setCatalogSearch("");
      searchInputRef.current?.focus();
      return;
    }

    if (barcodeScannerEnabled) {
      setMsg({ type: "info", text: `Código "${clean}" não encontrado no catálogo.` });
      searchInputRef.current?.select();
    }
  }

  function removeBasketLine(id: string) {
    setBasket((prev) => prev.filter((l) => l.id !== id));
    if (editingNoteLineId === id) {
      setEditingNoteLineId(null);
      setEditingNoteText("");
    }
  }

  function startEditLineNote(line: BasketLine) {
    if (editingNoteLineId === line.id) {
      setEditingNoteLineId(null);
      setEditingNoteText("");
      return;
    }
    setEditingNoteLineId(line.id);
    setEditingNoteText(line.note ?? "");
  }

  function saveLineNote(id: string) {
    const cleaned = editingNoteText.trim();
    setBasket((prev) =>
      prev.map((l) => (l.id === id ? { ...l, note: cleaned || undefined } : l))
    );
    setEditingNoteLineId(null);
    setEditingNoteText("");
  }

  function handleStartNewSale() {
    setLastReceipt(null);
    setBasket([]);
    setAppliedCoupon(null);
    setCouponCodeInput("");
    setCouponFeedback(null);
    setInformCpf(false);
    setCustomerCpf("");
    setCustomerName("");
    setPayments([{ id: `pay-${Date.now()}`, method: 1, amount: "" }]);
    setEditingNoteLineId(null);
    setEditingNoteText("");
    setActiveTab("pdv");
    setMsg({ type: "info", text: "Novo cupom iniciado." });
    setTimeout(() => searchInputRef.current?.focus(), 40);
  }

  useEffect(() => {
    if (!appliedCoupon) return;
    if (basket.length === 0 || basketGross <= 0) {
      setAppliedCoupon(null);
      setCouponFeedback(null);
      return;
    }
    let cancelled = false;
    const code = appliedCoupon.code;
    const timer = window.setTimeout(async () => {
      try {
        const cpfDigits = customerCpf.replace(/\D/g, "");
        const res = await authedApi<{
          couponCode: string;
          description?: string | null;
          calculatedDiscount: number;
        }>("/api/v1/pdv/coupons/validate", {
          method: "POST",
          body: JSON.stringify({
            couponCode: code,
            basketGross,
            customerIdentifier: cpfDigits || customerName.trim() || undefined,
            items: basket.map((l) => ({
              productId: l.productId ?? null,
              categoryId: null,
              lineSubtotal: l.total,
            })),
          }),
        });
        if (cancelled) return;
        const nextDisc = Number(res.calculatedDiscount);
        if (Math.abs(nextDisc - appliedCoupon.calculatedDiscount) > 0.009) {
          setAppliedCoupon({
            code: res.couponCode,
            calculatedDiscount: nextDisc,
            description: res.description ?? null,
          });
          setCouponFeedback({
            type: "ok",
            text: `Cupom ${res.couponCode} atualizado (-${brl(nextDisc)}).`,
          });
        }
      } catch (err) {
        if (cancelled) return;
        setAppliedCoupon(null);
        setCouponFeedback({
          type: "err",
          text: `Cupom ${code} removido: ${err instanceof Error ? err.message : "não atende às regras do pedido."}`,
        });
      }
    }, 180);

    return () => {
      cancelled = true;
      window.clearTimeout(timer);
    };
  }, [appliedCoupon, basket, basketGross, customerCpf, customerName, authedApi]);

  async function handleApplyPdvCoupon() {
    const code = couponCodeInput.trim().toUpperCase();
    if (!code) {
      setCouponFeedback({ type: "err", text: "Digite o código do cupom para aplicar." });
      return;
    }
    if (basket.length === 0 || basketGross <= 0) {
      setCouponFeedback({ type: "err", text: "Adicione itens ao pedido antes de aplicar um cupom." });
      return;
    }
    setValidatingCoupon(true);
    setCouponFeedback(null);
    try {
      const cpfDigits = customerCpf.replace(/\D/g, "");
      const res = await authedApi<{
        couponCode: string;
        description?: string | null;
        calculatedDiscount: number;
      }>("/api/v1/pdv/coupons/validate", {
        method: "POST",
        body: JSON.stringify({
          couponCode: code,
          basketGross,
          customerIdentifier: cpfDigits || customerName.trim() || undefined,
          items: basket.map((l) => ({
            productId: l.productId ?? null,
            categoryId: null,
            lineSubtotal: l.total,
          })),
        }),
      });
      setAppliedCoupon({
        code: res.couponCode,
        calculatedDiscount: Number(res.calculatedDiscount),
        description: res.description ?? null,
      });
      setCouponCodeInput(res.couponCode);
      setCouponFeedback({
        type: "ok",
        text: `Cupom ${res.couponCode} válido aplicado (-${brl(Number(res.calculatedDiscount))}).`,
      });
    } catch (err) {
      setAppliedCoupon(null);
      setCouponFeedback({
        type: "err",
        text: err instanceof Error ? err.message : "Cupom inválido ou expirado.",
      });
    } finally {
      setValidatingCoupon(false);
    }
  }

  function handleRemovePdvCoupon() {
    setAppliedCoupon(null);
    setCouponCodeInput("");
    setCouponFeedback(null);
  }

  function buildPdvThermalPlainText(receipt: ReceiptData | null, previewLines: BasketLine[]): string {
    const lines = receipt ? receipt.lines : previewLines;
    const gross = receipt ? receipt.grossAmount : basketGross;
    const discount = receipt ? receipt.discountAmount : discountVal;
    const net = receipt ? receipt.netTotalAmount : basketNet;
    const mode: number = receipt?.fulfillmentMode ?? fulfillmentMode;
    const modeText = mode === 2 ? "=== PREPARAR PARA VIAGEM ===" : mode === 3 ? "=== CONSUMIR NO LOCAL ===" : "";
    const out: string[] = [
      storeHeaderName.toUpperCase(),
      `CNPJ: ${branding?.cnpj || "Nao informado"}`,
      "------------------------------------------------",
      "DOCUMENTO NAO FISCAL - CONFERENCIA PDV",
      receipt ? `Cupom: ${receipt.receiptNumber}` : "Pre-conferencia de caixa",
      ...(modeText ? [modeText] : []),
      "------------------------------------------------",
      ...lines.map((l) => `${l.quantity}x ${l.title} ... R$ ${l.total.toFixed(2)}${l.note ? `\n   Obs: ${l.note}` : ""}`),
      "------------------------------------------------",
      `Subtotal: R$ ${gross.toFixed(2)}`,
      ...(discount > 0 ? [`Desconto: -R$ ${discount.toFixed(2)}`] : []),
      `TOTAL:    R$ ${net.toFixed(2)}`,
      "------------------------------------------------",
      "PITAKO PDV"
    ];
    return out.join("\n");
  }

  async function tryPrintReceiptViaLocalAgentOrBrowser(receipt: ReceiptData | null, fallbackMsg?: string, openDrawer = false) {
    const health = await probeLocalAgent();
    if (health?.online) {
      const text = buildPdvThermalPlainText(receipt, basket);
      const printRes = await printViaLocalAgent({ plainText: text, copies: 1, openDrawer });
      if (printRes.printed) {
        setMsg({ type: "ok", text: printRes.message });
        return;
      }
    }
    if (fallbackMsg) {
      setMsg({ type: "ok", text: fallbackMsg });
    }
    setTimeout(() => window.print(), 80);
  }

  async function handleOpenDrawerManual() {
    const res = await openCashDrawerViaLocalAgent();
    setMsg({
      type: res.opened ? "ok" : "info",
      text: res.opened
        ? res.message
        : `${res.message} Certifique-se de rodar o Pitako Local Agent nesta máquina com impressora RJ11 conectada.`,
    });
  }

  async function handleSendToPointMachine() {
    if (paymentSummary.blockReason) {
      setMsg({ type: "err", text: paymentSummary.blockReason });
      return;
    }
    const targetRow = paymentSummary.rows.find((r) => r.method === 2 || r.method === 3 || r.method === 4);
    if (!targetRow || targetRow.allocated <= 0) {
      setMsg({ type: "info", text: "Selecione PIX, Débito ou Crédito para enviar à maquininha Point." });
      return;
    }
    const paymentType = targetRow.method === 3 ? "debit_card" : targetRow.method === 2 ? "qr" : "credit_card";
    setSendingPoint(true);
    try {
      const created = await authedApi<{ ok: boolean; intentId?: string; status?: string; errorMessage?: string }>(
        "/api/v1/payments/point/intent",
        {
          method: "POST",
          body: JSON.stringify({
            amount: Number(targetRow.allocated.toFixed(2)),
            paymentType,
            kind: "pdv",
            description: `PDV Pitako - ${brl(targetRow.allocated)}`
          })
        }
      );
      if (!created.intentId) {
        setMsg({ type: "err", text: created.errorMessage || "Não foi possível enviar à maquininha Point." });
        return;
      }
      setPointCharge({
        intentId: created.intentId,
        amount: targetRow.allocated,
        paymentType,
        statusText: "Aguardando cliente aproximar/inserir cartão ou ler PIX na maquininha Point..."
      });
    } catch (err) {
      setMsg({ type: "err", text: err instanceof Error ? err.message : "Erro ao acionar maquininha Point." });
    } finally {
      setSendingPoint(false);
    }
  }

  useEffect(() => {
    if (!pointCharge?.intentId) return;
    let active = true;
    const timer = window.setInterval(async () => {
      try {
        const st = await authedApi<{
          state: string;
          isApproved: boolean;
          isTerminalFailure: boolean;
          errorMessage?: string | null;
        }>(`/api/v1/payments/point/intent/${encodeURIComponent(pointCharge.intentId)}`);
        if (!active) return;
        if (st.isApproved) {
          window.clearInterval(timer);
          setPointCharge(null);
          setMsg({ type: "ok", text: `Pagamento de ${brl(pointCharge.amount)} APROVADO na Maquininha Point! Finalizando cupom...` });
          await handleFinalizeSale();
        } else if (st.isTerminalFailure) {
          window.clearInterval(timer);
          setPointCharge(null);
          setMsg({ type: "err", text: st.errorMessage || `Transação cancelada na maquininha (${st.state}).` });
        } else {
          setPointCharge((prev) =>
            prev ? { ...prev, statusText: `Status na Point: ${st.state}... aguardando confirmação.` } : prev
          );
        }
      } catch {
        // mantém polling em caso de oscilação momentânea
      }
    }, 2000);
    return () => {
      active = false;
      window.clearInterval(timer);
    };
  }, [pointCharge?.intentId]); // eslint-disable-line react-hooks/exhaustive-deps

  function handlePrintFirstCopy() {
    if (!lastReceipt && basket.length === 0) {
      setMsg({ type: "info", text: "Monte uma venda ou emita um cupom para imprimir a 1ª via." });
      return;
    }
    void tryPrintReceiptViaLocalAgentOrBrowser(lastReceipt);
  }

  async function handleReprintLastReceipt() {
    if (lastReceipt) {
      await tryPrintReceiptViaLocalAgentOrBrowser(lastReceipt);
      return;
    }
    try {
      const res = await authedApi<PdvHistoryResponseDto>(
        "/api/v1/pdv/sales/history?periodPreset=this_month&page=1&pageSize=1"
      );
      if (res.items && res.items.length > 0) {
        const rebuilt = buildReceiptFromHistory(res.items[0]);
        setLastReceipt(rebuilt);
        await tryPrintReceiptViaLocalAgentOrBrowser(
          rebuilt,
          `Último cupom #${rebuilt.receiptNumber} carregado para reimpressão.`
        );
      } else {
        setMsg({ type: "info", text: "Nenhum cupom finalizado ainda para reimprimir." });
      }
    } catch {
      setMsg({ type: "info", text: "Não foi possível carregar o último cupom." });
    }
  }

  function updateLineQty(id: string, delta: number) {
    const target = basket.find((l) => l.id === id);
    if (
      delta > 0 &&
      target?.maxStock !== null &&
      target?.maxStock !== undefined &&
      target.quantity + delta > target.maxStock
    ) {
      setMsg({ type: "err", text: `Estoque máximo disponível para "${target.title}": ${target.maxStock} un.` });
      return;
    }
    setBasket((prev) =>
      prev
        .map((line) => {
          if (line.id !== id) return line;
          const nextQty = line.quantity + delta;
          if (nextQty <= 0) return null;
          return { ...line, quantity: nextQty, total: Number((nextQty * line.unitPrice).toFixed(2)) };
        })
        .filter(Boolean) as BasketLine[]
    );
  }

  async function handleFinalizeSale() {
    if (paymentSummary.blockReason) {
      setMsg({ type: "err", text: paymentSummary.blockReason });
      return;
    }
    if (!activeSession) return;

    const allocatedPayments = paymentSummary.rows.map((p) => ({
      method: p.method,
      allocatedAmount: p.allocated,
      tenderedAmount: p.tendered,
    }));

    setFinalizingSale(true);
    try {
      const currentLines = [...basket];
      const soldCountsMap = new Map<string, { productId: string; quantity: number; variationId?: string }>();
      for (const line of currentLines) {
        if (line.productId && line.quantity > 0) {
          const k = `${line.productId}::${line.variationId ?? ""}`;
          const prevEntry = soldCountsMap.get(k);
          soldCountsMap.set(k, {
            productId: line.productId,
            variationId: line.variationId,
            quantity: (prevEntry?.quantity ?? 0) + line.quantity,
          });
        }
      }
      const soldProductCounts = Array.from(soldCountsMap.values());
      const itemsSnapshotJson = JSON.stringify(
        currentLines.map((l) => ({
          id: l.id,
          productId: l.productId ?? null,
          variationId: l.variationId ?? null,
          imgSrc: l.imgSrc ?? null,
          title: l.title,
          detail: l.detail,
          note: l.note ?? null,
          quantity: l.quantity,
          unitPrice: l.unitPrice,
          total: l.total,
        }))
      );

      const idempotencyKey = createOfflineId("pdv");
      const salePayload: Record<string, unknown> = {
        cashRegisterSessionId: activeSession.id,
        grossAmount: basketGross,
        discountAmount: discountVal,
        discountReason: appliedCoupon ? `Cupom ${appliedCoupon.code}` : discountVal > 0 ? "Desconto aplicado no caixa" : null,
        payments: allocatedPayments,
        idempotencyKey,
        soldProductCounts: soldProductCounts.length > 0 ? soldProductCounts : undefined,
        customerName: informCpf && customerName.trim() ? customerName.trim() : null,
        customerCpf: informCpf ? formatCpfMask(customerCpf) : null,
        itemsSnapshotJson,
        fulfillmentMode,
        appliedCouponCode: appliedCoupon?.code ?? null,
        couponBasketItems: appliedCoupon
          ? currentLines.map((l) => ({
              productId: l.productId ?? null,
              categoryId: null,
              lineSubtotal: l.total,
            }))
          : undefined,
      };

      const session = loadSession();
      const apiRes = await rawApiFetch<{
        receipt: {
          receiptNumber: string;
          settledAtUtc: string;
          grossAmount: unknown;
          discountAmount: unknown;
          netTotalAmount: unknown;
          totalChangeGiven: unknown;
          customerName?: string | null;
          customerCpf?: string | null;
          operatorName?: string | null;
          payments: { method: number; allocated: unknown; tendered: unknown; change: unknown }[];
        };
      }>(
        "/api/v1/pdv/sales",
        {
          method: "POST",
          body: JSON.stringify(salePayload),
        },
        session?.accessToken
      );

      if (!apiRes.ok || !apiRes.data) {
        if (isOfflineOrNetworkFailure(apiRes.status)) {
          const nowIso = new Date().toISOString();
          const localReceiptNumber = `#OFF-${nowIso.slice(11, 19).replace(/:/g, "")}`;
          const previewPayments = paymentSummary.rows.map((p) => ({
            methodLabel: PAYMENT_METHODS.find((m) => m.id === p.method)?.label ?? `Método ${p.method}`,
            allocated: p.allocated,
            tendered: p.tendered,
            change: p.change,
          }));
          const receiptPreview = {
            grossAmount: basketGross,
            discountAmount: discountVal,
            netTotalAmount: basketNet,
            fulfillmentMode,
            totalChangeGiven: paymentSummary.totalCashChange,
            customerName: informCpf && customerName.trim() ? customerName.trim() : null,
            customerCpf: informCpf ? formatCpfMask(customerCpf) : null,
            operatorName: session?.email || "Operador Local",
            lines: currentLines,
            payments: previewPayments,
          };

          await enqueueOfflinePdvSale({
            idempotencyKey,
            tenantKey: getPdvTenantKey(),
            localReceiptNumber,
            createdAtUtc: nowIso,
            payload: salePayload,
            receiptPreview,
            attempts: 0,
            lastError: null,
          });
          await refreshOfflineQueue();
          setIsOnline(false);

          setLastReceipt({
            receiptNumber: localReceiptNumber,
            settledAtUtc: nowIso,
            lines: currentLines,
            grossAmount: basketGross,
            discountAmount: discountVal,
            netTotalAmount: basketNet,
            fulfillmentMode,
            totalChangeGiven: paymentSummary.totalCashChange,
            customerName: receiptPreview.customerName,
            customerCpf: receiptPreview.customerCpf,
            operatorName: receiptPreview.operatorName,
            payments: previewPayments,
          });

          const cashAllocated = paymentSummary.rows
            .filter((p) => p.method === 1)
            .reduce((sum, p) => sum + p.allocated, 0);
          if (cashAllocated > 0) {
            setActiveSession((prev) =>
              prev ? { ...prev, expectedCashBalance: Number((prev.expectedCashBalance + cashAllocated).toFixed(2)) } : prev
            );
            if (autoOpenDrawerOnCash) {
              void openCashDrawerViaLocalAgent();
            }
          }

          setBasket([]);
          setAppliedCoupon(null);
          setCouponCodeInput("");
          setCouponFeedback(null);
          setFulfillmentMode(3);
          setInformCpf(false);
          setCustomerCpf("");
          setCustomerName("");
          setPayments([{ id: `pay-${Date.now()}`, method: 1, amount: "" }]);
          setEditingNoteLineId(null);
          setEditingNoteText("");
          setMsg({
            type: "info",
            text: `Sem internet: venda ${localReceiptNumber} salva no caixa offline e pronta para impressão! Sincronizará automaticamente ao reconectar.`,
          });
          return;
        }
        throw new Error(apiRes.errorMessage || "Erro ao finalizar venda no PDV.");
      }

      const r = apiRes.data.receipt;
      setLastReceipt({
        receiptNumber: r.receiptNumber,
        settledAtUtc: r.settledAtUtc,
        lines: currentLines,
        grossAmount: readMoney(r.grossAmount),
        discountAmount: readMoney(r.discountAmount),
        netTotalAmount: readMoney(r.netTotalAmount),
        fulfillmentMode,
        totalChangeGiven: readMoney(r.totalChangeGiven),
        customerName: r.customerName,
        customerCpf: r.customerCpf,
        operatorName: r.operatorName,
        payments: (r.payments ?? []).map((p) => ({
          methodLabel: PAYMENT_METHODS.find((m) => m.id === p.method)?.label ?? `Método ${p.method}`,
          allocated: readMoney(p.allocated),
          tendered: readMoney(p.tendered),
          change: readMoney(p.change),
        })),
      });

      const paidCashOnline = paymentSummary.rows.some((p) => p.method === 1 && p.allocated > 0);
      if (paidCashOnline && autoOpenDrawerOnCash) {
        void openCashDrawerViaLocalAgent();
      }

      setBasket([]);
      setAppliedCoupon(null);
      setCouponCodeInput("");
      setCouponFeedback(null);
      setFulfillmentMode(3);
      setInformCpf(false);
      setCustomerCpf("");
      setCustomerName("");
      setPayments([{ id: `pay-${Date.now()}`, method: 1, amount: "" }]);
      setEditingNoteLineId(null);
      setEditingNoteText("");
      setMsg({ type: "ok", text: `Venda concluída! Cupom ${r.receiptNumber} emitido.` });
      await loadPdvState();
    } catch (err) {
      setMsg({ type: "err", text: err instanceof Error ? err.message : "Erro ao finalizar venda no PDV." });
    } finally {
      setFinalizingSale(false);
    }
  }

  async function handleConfirmCancelSale() {
    if (!cancelTargetSale) return;
    try {
      await authedApi(`/api/v1/pdv/sales/${cancelTargetSale.id}/cancel`, {
        method: "POST",
        body: JSON.stringify({
          reason: cancelReason.trim() || "Cancelamento solicitado pelo operador",
        }),
      });
      setMsg({
        type: "ok",
        text: `Venda ${cancelTargetSale.receiptNumber} cancelada com estorno no caixa e devolução de estoque.`,
      });
      setCancelTargetSale(null);
      await Promise.all([loadPdvState(), loadHistory()]);
    } catch (err) {
      setMsg({ type: "err", text: err instanceof Error ? err.message : "Não foi possível cancelar a venda." });
    }
  }

  function buildReceiptFromHistory(sale: PdvHistoryItemDto): ReceiptData {
    return {
      receiptNumber: sale.receiptNumber,
      settledAtUtc: sale.settledAtUtc,
      lines: parseSnapshotItems(sale.itemsSnapshotJson),
      grossAmount: sale.grossAmount,
      discountAmount: sale.discountAmount,
      netTotalAmount: sale.netAmount,
      customerName: sale.customerName,
      customerCpf: sale.customerCpf,
      operatorName: sale.operatorName,
      totalChangeGiven: sale.payments.reduce((sum, p) => sum + p.change, 0),
      payments: sale.payments.map((p) => ({
        methodLabel: translatePaymentMethodName(p.method),
        allocated: p.amount,
        tendered: p.tendered,
        change: p.change,
      })),
    };
  }

  function renderThermalReceiptContent(receipt: ReceiptData | null, previewLines: BasketLine[]) {
    const activeLines = receipt ? receipt.lines : previewLines;
    const gross = receipt ? receipt.grossAmount : basketGross;
    const discount = receipt ? receipt.discountAmount : discountVal;
    const net = receipt ? receipt.netTotalAmount : basketNet;
    const receiptCustomer = receipt
      ? receipt.customerCpf
        ? `${receipt.customerName || "Consumidor"} · CPF ${receipt.customerCpf}`
        : receipt.customerName && receipt.customerName !== "Consumidor"
          ? receipt.customerName
          : null
      : informCpf && (customerCpf.trim() || customerName.trim())
        ? `${customerName.trim() || "Consumidor"} · CPF ${formatCpfMask(customerCpf) || "Em digitação"}`
        : null;

    return (
      <div className="mx-auto max-w-[320px] rounded-xl border border-dashed border-amber-300 bg-[#FFFCF3] p-5 font-mono text-[11px] text-slate-800 shadow-inner">
        <div className="flex flex-col items-center text-center">
          {storeLogoUrl && !logoFailed ? (
            <img
              data-testid="pdv-receipt-logo"
              src={storeLogoUrl}
              alt={storeHeaderName}
              onError={() => setLogoFailed(true)}
              className="mb-2 h-14 w-14 rounded-xl border border-slate-200 bg-white object-contain p-1 shadow-xs"
            />
          ) : (
            <div className="mb-2 flex h-12 w-12 items-center justify-center rounded-xl border border-slate-200 bg-white text-[10px] font-bold text-slate-500">
              {storeHeaderName.slice(0, 2).toUpperCase()}
            </div>
          )}
          <div className="text-sm font-extrabold uppercase tracking-wide text-slate-950">{storeHeaderName}</div>
          {storeSlogan && <div className="mt-0.5 text-[10px] italic text-slate-600">{storeSlogan}</div>}
          <div className="mt-1 text-[10px] text-slate-600">CNPJ: {branding?.cnpj || "Não informado"}</div>
          {branding?.address && <div className="text-[10px] text-slate-600">{branding.address}</div>}
        </div>

        <hr className="my-2.5 border-dashed border-slate-400" />
        <div className="text-center text-[10px] font-bold tracking-wider text-slate-800">
          DOCUMENTO NÃO FISCAL - CONFERÊNCIA
        </div>
        {receipt && (
          <div className="mt-1 text-center text-[10px] text-slate-600">
            Cupom {receipt.receiptNumber} · {new Date(receipt.settledAtUtc).toLocaleString("pt-BR")}
          </div>
        )}
        {receiptCustomer && (
          <div className="mt-1 rounded bg-amber-100/70 px-2 py-1 text-center text-[10px] font-semibold text-slate-800">
            Consumidor: {receiptCustomer}
          </div>
        )}
        {(() => {
          const mode: number = receipt?.fulfillmentMode ?? fulfillmentMode;
          const isTakeout = mode === 2;
          return (
            <div
              data-testid="pdv-receipt-fulfillment-banner"
              className={`mt-1.5 rounded border px-2 py-1 text-center text-[10px] font-extrabold uppercase tracking-wide ${
                isTakeout
                  ? "border-amber-500 bg-amber-100 text-amber-950"
                  : "border-emerald-300 bg-emerald-50 text-emerald-900"
              }`}
            >
              {isTakeout
                ? "*** PREPARAR PARA VIAGEM ***"
                : "CONSUMIR NO LOCAL"}
            </div>
          );
        })()}
        <hr className="my-2.5 border-dashed border-slate-400" />

        {activeLines.length > 0 ? (
          <>
            <div className="space-y-1.5">
              {activeLines.map((l) => (
                <div key={l.id} className="flex items-start justify-between gap-2">
                  <div className="min-w-0">
                    <div className="truncate font-semibold text-slate-900">
                      {l.quantity}x {l.title}
                    </div>
                    {l.note && <div className="truncate text-[10px] font-medium text-slate-600">Obs: {l.note}</div>}
                    {l.detail && <div className="truncate text-[10px] text-slate-500">{l.detail}</div>}
                  </div>
                  <span className="shrink-0 font-bold text-slate-900">{brl(l.total)}</span>
                </div>
              ))}
            </div>
            <hr className="my-2.5 border-dashed border-slate-400" />
            <div className="flex justify-between text-[11px]">
              <span>Subtotal</span>
              <span>{brl(gross)}</span>
            </div>
            {discount > 0 && (
              <div className="flex justify-between text-[11px] text-rose-700">
                <span>Desconto</span>
                <span>-{brl(discount)}</span>
              </div>
            )}
            <div className="mt-1 flex justify-between text-xs font-extrabold text-slate-950">
              <span>TOTAL</span>
              <span>{brl(net)}</span>
            </div>
            {receipt && receipt.payments.length > 0 && (
              <>
                <hr className="my-2 border-dashed border-slate-400" />
                {receipt.payments.map((p, idx) => (
                  <div key={idx} className="flex justify-between text-[10px] text-slate-700">
                    <span>{p.methodLabel}</span>
                    <span>{brl(p.allocated)}</span>
                  </div>
                ))}
                {receipt.totalChangeGiven > 0 && (
                  <div className="mt-1 flex justify-between text-[11px] font-bold">
                    <span>TROCO</span>
                    <span>{brl(receipt.totalChangeGiven)}</span>
                  </div>
                )}
              </>
            )}
            <hr className="my-2.5 border-dashed border-slate-400" />
            <div className="text-center text-[10px] text-slate-600">
              Obrigado pela preferência!
              <br />
              Volte sempre!
            </div>
          </>
        ) : (
          <div className="py-5 text-center text-[11px] text-slate-500">
            Selecione itens do catálogo ao lado ou finalize uma venda para imprimir o comprovante.
          </div>
        )}
      </div>
    );
  }

  shortcutActionsRef.current.printFirst = () => {
    if (lastReceipt || basket.length > 0) {
      void tryPrintReceiptViaLocalAgentOrBrowser(lastReceipt);
    } else {
      setMsg({ type: "info", text: "Monte uma venda ou emita um cupom para imprimir a 1ª via." });
    }
  };
  shortcutActionsRef.current.reprintLast = () => {
    void handleReprintLastReceipt();
  };
  shortcutActionsRef.current.newSaleOrCloseModal = () => {
    if (cashModalOpen) {
      setCashModalOpen(false);
      return;
    }
    if (receiptModalSale) {
      setReceiptModalSale(null);
      return;
    }
    if (cancelTargetSale) {
      setCancelTargetSale(null);
      return;
    }
    handleStartNewSale();
  };

  return (
    <StoreBrandShell activeSection="/pdv" showCurrentUserMenu wideLayout>
      <StorePageHeader
        icon={activeTab === "pdv" ? <Monitor className="h-6 w-6" /> : <History className="h-6 w-6" />}
        title={activeTab === "pdv" ? "Frente de Caixa (PDV)" : "Histórico de Vendas"}
        subtitle={
          activeTab === "pdv"
            ? "Abertura/fechamento de caixa, catálogo ágil, CPF opcional e cupom não fiscal em tempo real."
            : "Consulte todas as vendas realizadas, filtre por período e visualize os detalhes."
        }
        rightSlot={
          !authenticated ? (
            <Link
              href="/login"
              className="rounded-full bg-slate-900 px-4 py-2 text-xs font-bold text-white shadow-sm hover:bg-slate-800"
            >
              Entrar para operar Caixa (/login)
            </Link>
          ) : (
            <div className="flex flex-col items-end gap-1.5">
              {activeSession ? (
                <span
                  data-testid="pdv-session-summary-pill"
                  className="inline-flex items-center gap-2 rounded-full border border-emerald-200 bg-emerald-50 px-3.5 py-1.5 text-xs font-bold text-emerald-900 shadow-xs"
                >
                  <span className="h-2 w-2 rounded-full bg-emerald-500" />
                  <span>
                    {activeTab === "history" ? (
                      <>
                        Caixa Aberto: <strong className="font-extrabold">{activeSession.terminalCode}</strong> - Saldo Dinheiro{" "}
                        <strong className="font-mono font-extrabold text-emerald-800">
                          {brl(activeSession.expectedCashBalance)}
                        </strong>
                      </>
                    ) : (
                      <>
                        Sessão: <strong className="font-extrabold">{activeSession.terminalCode}</strong> | Caixa: Aberto | Saldo Dinheiro:{" "}
                        <strong className="font-mono font-extrabold text-emerald-800">
                          {brl(activeSession.expectedCashBalance)}
                        </strong>
                      </>
                    )}
                  </span>
                </span>
              ) : (
                <div className="flex flex-wrap items-center gap-2 text-xs">
                  <input
                    value={terminalCode}
                    onChange={(e) => setTerminalCode(e.target.value)}
                    className="w-24 rounded-full border border-slate-300 bg-white px-3 py-1.5 text-xs"
                    placeholder="PDV-01"
                  />
                  <input
                    value={openingBalance}
                    onChange={(e) => setOpeningBalance(e.target.value)}
                    className="w-24 rounded-full border border-slate-300 bg-white px-3 py-1.5 text-xs font-mono"
                    placeholder="200.00"
                  />
                  <button
                    onClick={() => void handleOpenRegister()}
                    className="rounded-full bg-slate-900 px-4 py-1.5 text-xs font-bold text-white shadow-sm hover:bg-slate-800"
                  >
                    Abrir Caixa
                  </button>
                </div>
              )}

              {(!isOnline || usingOfflineSnapshot || offlinePendingSales.length > 0) && (
                <div className="flex flex-wrap items-center justify-end gap-2">
                  <span
                    data-testid="pdv-offline-status-pill"
                    className={`inline-flex items-center gap-1.5 rounded-full border px-3 py-1 text-[11px] font-bold shadow-xs ${
                      !isOnline || usingOfflineSnapshot
                        ? "border-amber-300 bg-amber-50 text-amber-900"
                        : "border-sky-200 bg-sky-50 text-sky-900"
                    }`}
                  >
                    <WifiOff className="h-3.5 w-3.5" />
                    {!isOnline || usingOfflineSnapshot ? "Offline (Cache local)" : "Fila Offline"}
                    {offlinePendingSales.length > 0 && ` · ${offlinePendingSales.length} pendente(s)`}
                  </span>
                  {offlinePendingSales.length > 0 && isOnline && (
                    <button
                      type="button"
                      disabled={syncingOfflineSales}
                      onClick={() => void syncOfflineSales(false)}
                      className="inline-flex items-center gap-1 rounded-full bg-slate-900 px-3 py-1 text-[11px] font-bold text-white hover:bg-slate-800 disabled:opacity-50"
                    >
                      <CloudUpload className="h-3.5 w-3.5" />
                      {syncingOfflineSales ? "Sincronizando..." : "Sincronizar agora"}
                    </button>
                  )}
                </div>
              )}

              {activeTab === "pdv" && (
                <div
                  data-testid="pdv-scale-auto-pill"
                  className={`inline-flex items-center gap-2 rounded-full border px-3 py-1 text-[11px] font-semibold shadow-xs transition ${
                    scaleStatus?.connected
                      ? "border-emerald-200 bg-emerald-50/90 text-emerald-900"
                      : "border-slate-200 bg-white text-slate-600"
                  }`}
                  title={scaleStatus?.message || "Configurar balança em Integrações"}
                >
                  <span
                    className={`h-2 w-2 rounded-full ${scaleStatus?.connected ? "bg-emerald-500" : "bg-slate-400"}`}
                  />
                  <span>
                    Status Balança:{" "}
                    <strong className="font-bold">
                      {scaleStatus?.hasScale
                        ? scaleStatus.connected
                          ? `Conectada (${((scaleStatus.weightGrams ?? 0) / 1000).toFixed(3)} kg)`
                          : "Desconectada"
                        : "Desconectada"}
                    </strong>
                  </span>
                  {scaleStatus?.connected && (
                    <button
                      type="button"
                      onClick={() => void handlePullConnectedScaleWeight()}
                      className="rounded-full bg-emerald-600 px-2 py-0.5 text-[10px] font-bold text-white hover:bg-emerald-700"
                    >
                      + Puxar
                    </button>
                  )}
                  <Link
                    href="/integracoes"
                    data-testid="pdv-scale-settings-link"
                    aria-label="Configurar balança em Integrações"
                    title="Configurar balança em Integrações"
                    className="inline-flex h-5 w-5 items-center justify-center rounded-full text-slate-500 transition hover:bg-slate-200/80 hover:text-slate-900"
                  >
                    <Settings className="h-3.5 w-3.5" />
                  </Link>
                </div>
              )}
            </div>
          )
        }
      />

      {/* PDV / Histórico de Vendas Sub-tabs */}
      <div className="mb-5 flex flex-wrap items-center justify-between gap-3 border-b border-slate-200 pb-0 print:hidden">
        <div className="flex items-center gap-6">
          <button
            type="button"
            data-testid="pdv-tab-pdv"
            onClick={() => setActiveTab("pdv")}
            className={`inline-flex items-center gap-2 border-b-2 pb-3 text-sm font-bold transition ${
              activeTab === "pdv"
                ? "border-violet-700 text-violet-900"
                : "border-transparent text-slate-500 hover:text-slate-800"
            }`}
          >
            <Monitor className="h-4 w-4" />
            PDV
          </button>
          <button
            type="button"
            data-testid="pdv-tab-history"
            onClick={() => setActiveTab("history")}
            className={`inline-flex items-center gap-2 border-b-2 pb-3 text-sm font-bold transition ${
              activeTab === "history"
                ? "border-violet-700 text-violet-900"
                : "border-transparent text-slate-500 hover:text-slate-800"
            }`}
          >
            <History className="h-4 w-4" />
            Histórico de Vendas
          </button>
        </div>
      </div>

      {msg && (
        <div
          className={`mb-4 rounded-2xl border p-3 text-xs font-medium print:hidden ${
            msg.type === "ok"
              ? "border-emerald-200 bg-emerald-50 text-emerald-900"
              : msg.type === "err"
                ? "border-rose-200 bg-rose-50 text-rose-900"
                : "border-amber-200 bg-amber-50 text-amber-900"
          }`}
        >
          {msg.text}
        </div>
      )}

      {closeReport && (
        <div className="mb-5 rounded-2xl border border-indigo-200 bg-indigo-50 p-4 text-xs text-indigo-950 print:hidden">
          <div className="font-bold">Relatório de Fechamento · {closeReport.terminalCode}</div>
          <div className="mt-1 flex flex-wrap gap-4 font-mono">
            <span>Abertura: {brl(closeReport.openingBalance)}</span>
            <span>Esperado em Dinheiro: {brl(closeReport.expectedCashBalance)}</span>
            <span>Contado: {brl(closeReport.countedCashBalance)}</span>
            <span
              className={
                closeReport.cashVariance === 0 ? "font-bold text-emerald-700" : "font-bold text-rose-700"
              }
            >
              Quebra/Diferença: {brl(closeReport.cashVariance)}
            </span>
          </div>
        </div>
      )}

      {/* TAB 1: PDV OPERATIONAL SCREEN (MATCHING IMAGE 2, WITHOUT MANUAL SCALE BOX) */}
      {activeTab === "pdv" && (
        <div className="grid gap-5 lg:grid-cols-12">
          {/* Left Column: Quick Catalog + Cash Register Movement/Closing */}
          <div className="space-y-5 lg:col-span-4 print:hidden">
            <section className="rounded-2xl border border-slate-200/90 bg-white p-5 shadow-sm">
              <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <ShoppingCart className="h-4 w-4 text-rose-600" />
                  <div>
                    <h2 className="text-sm font-extrabold text-slate-900">Catálogo Rápido de Balcão</h2>
                    <p className="text-[11px] text-slate-500">
                      {isSearchingCatalog
                        ? `${searchMatches.length} produto(s) encontrado(s)`
                        : "6 produtos mais vendidos na loja"}
                    </p>
                  </div>
                </div>
                <div className="flex flex-wrap items-center gap-2">
                  <button
                    type="button"
                    data-testid="pdv-scanner-toggle"
                    onClick={() => {
                      const next = !barcodeScannerEnabled;
                      setBarcodeScannerEnabled(next);
                      if (typeof window !== "undefined") {
                        window.localStorage.setItem(`pitako_pdv_scanner:${getPdvTenantKey()}`, next ? "1" : "0");
                      }
                      if (next) setTimeout(() => searchInputRef.current?.focus(), 30);
                    }}
                    title="Opcional: ativa modo leitor de código de barras (USB/Bluetooth)"
                    className={`rounded-lg border px-2.5 py-1.5 text-[11px] font-bold transition ${
                      barcodeScannerEnabled
                        ? "border-emerald-300 bg-emerald-50 text-emerald-800"
                        : "border-slate-200 bg-slate-50 text-slate-600 hover:bg-slate-100"
                    }`}
                  >
                    {barcodeScannerEnabled ? "Leitor: ON" : "Leitor: OFF"}
                  </button>
                  <div className="relative w-full sm:w-48">
                    <Search className="pointer-events-none absolute left-2.5 top-2.5 h-3.5 w-3.5 text-slate-400" />
                    <input
                      ref={searchInputRef}
                      data-testid="pdv-catalog-search"
                      value={catalogSearch}
                      onChange={(e) => setCatalogSearch(e.target.value)}
                      onKeyDown={(e) => {
                        if (e.key === "Enter") {
                          e.preventDefault();
                          handleBarcodeOrSearchEnter(catalogSearch);
                        }
                      }}
                      placeholder={barcodeScannerEnabled ? "Bipe código ou digite... (F2)" : "Buscar produto... (F2)"}
                      className={`w-full rounded-lg border py-1.5 pl-8 pr-7 text-xs focus:bg-white focus:outline-none ${
                        barcodeScannerEnabled
                          ? "border-emerald-400 bg-emerald-50/40 focus:border-emerald-600"
                          : "border-slate-300 bg-slate-50 focus:border-violet-600"
                      }`}
                    />
                    {catalogSearch && (
                      <button
                        type="button"
                        onClick={() => setCatalogSearch("")}
                        aria-label="Limpar busca"
                        className="absolute right-2 top-2 text-slate-400 hover:text-slate-700"
                      >
                        <X className="h-3 w-3" />
                      </button>
                    )}
                  </div>
                </div>
              </div>

              {!authenticated ? (
                <p className="text-xs text-slate-500">Entre no painel para carregar o catálogo da loja.</p>
              ) : isSearchingCatalog ? (
                searchMatches.length === 0 ? (
                  <p
                    data-testid="pdv-search-empty"
                    className="rounded-lg border border-dashed border-slate-200 bg-slate-50 py-5 text-center text-xs text-slate-500"
                  >
                    Nenhum produto encontrado para &quot;{catalogSearch.trim()}&quot;.
                  </p>
                ) : (
                  <div data-testid="pdv-search-results" className="max-h-80 space-y-2 overflow-y-auto pr-1">
                    {searchMatches.map((p) => {
                      const { label, displayPrice, displayCode, trackStock, availableStock, imgSrc } =
                        resolveProductDisplay(p);
                      return (
                        <div
                          key={p.id}
                          data-testid="pdv-search-result-item"
                          className="flex items-center justify-between gap-2.5 rounded-xl border border-slate-200 bg-white p-2.5 transition hover:border-violet-400"
                        >
                          <div className="flex min-w-0 flex-1 items-start gap-2.5">
                            {imgSrc ? (
                              <img
                                src={imgSrc}
                                alt={label}
                                className="h-11 w-11 shrink-0 rounded-lg border border-slate-200 object-cover"
                              />
                            ) : (
                              <div className="flex h-11 w-11 shrink-0 items-center justify-center rounded-lg border border-slate-200 bg-slate-100 text-slate-500">
                                <Package className="h-4 w-4" />
                              </div>
                            )}
                            <div className="min-w-0 flex-1">
                              <div className="truncate text-xs font-bold text-slate-900">{label}</div>
                              <div className="mt-0.5 flex flex-wrap items-center gap-1.5 text-[10px]">
                                <span className="rounded bg-slate-100 px-1.5 py-0.5 font-mono font-semibold text-slate-700">
                                  {displayCode}
                                </span>
                                <span className="font-mono font-bold text-emerald-700">{brl(displayPrice)}</span>
                                {trackStock && (
                                  <span className="rounded-full bg-emerald-50 px-1.5 py-0.5 font-semibold text-emerald-800">
                                    Est: {availableStock}
                                  </span>
                                )}
                              </div>
                            </div>
                          </div>

                          <button
                            type="button"
                            data-testid="pdv-search-add-btn"
                            onClick={() => addCatalogItem(p)}
                            className="inline-flex shrink-0 items-center gap-1 rounded-lg bg-slate-900 px-2.5 py-1.5 text-[11px] font-bold text-white transition hover:bg-violet-700"
                          >
                            <Plus className="h-3.5 w-3.5" /> Add
                          </button>
                        </div>
                      );
                    })}
                  </div>
                )
              ) : bestSellerProducts.length === 0 ? (
                <p className="text-xs text-slate-500">Nenhum produto ativo disponível no catálogo desta loja.</p>
              ) : (
                <div data-testid="pdv-bestsellers-grid" className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                  {bestSellerProducts.map((p) => {
                    const { label, displayPrice, displayCode, trackStock, availableStock, imgSrc } =
                      resolveProductDisplay(p);
                    return (
                      <button
                        key={p.id}
                        type="button"
                        data-testid="pdv-bestseller-card"
                        onClick={() => addCatalogItem(p)}
                        className="group flex items-center gap-3 rounded-xl border border-slate-200/90 bg-white p-3 text-left transition hover:border-violet-600 hover:bg-violet-50/40 hover:shadow-xs"
                      >
                        {imgSrc ? (
                          <img
                            src={imgSrc}
                            alt={label}
                            className="h-12 w-12 shrink-0 rounded-lg border border-slate-200 object-cover transition group-hover:scale-105"
                          />
                        ) : (
                          <div className="flex h-12 w-12 shrink-0 items-center justify-center rounded-lg border border-slate-200 bg-slate-100 text-slate-400">
                            <Package className="h-5 w-5" />
                          </div>
                        )}
                        <div className="min-w-0 flex-1">
                          <span className="line-clamp-2 text-xs font-bold leading-snug text-slate-900">
                            {label}
                          </span>
                          <div className="mt-1 flex flex-wrap items-center gap-1.5">
                            <span className="font-mono text-xs font-extrabold text-slate-900">
                              {brl(displayPrice)}
                            </span>
                            {trackStock && (
                              <span className="rounded bg-emerald-50 px-1.5 py-0.5 text-[10px] font-semibold text-emerald-700">
                                Est: {availableStock}
                              </span>
                            )}
                          </div>
                          <div className="mt-0.5 font-mono text-[10px] text-slate-400">{displayCode}</div>
                        </div>
                      </button>
                    );
                  })}
                </div>
              )}
            </section>

            {authenticated && (
              <section className="rounded-2xl border border-slate-200/90 bg-white p-4 shadow-sm space-y-2">
                {activeSession ? (
                  <button
                    type="button"
                    data-testid="pdv-manage-cash-btn"
                    onClick={() => openCashManagementModal("resumo")}
                    className="flex w-full items-center justify-center gap-2 rounded-xl bg-[#2E1065] px-4 py-3.5 text-xs font-extrabold text-white shadow-sm transition hover:bg-violet-900"
                  >
                    <Wallet className="h-4 w-4" />
                    Gerenciar Movimentação de Caixa
                  </button>
                ) : (
                  <button
                    type="button"
                    data-testid="pdv-open-cash-btn"
                    onClick={() => void handleOpenRegister()}
                    className="flex w-full items-center justify-center gap-2 rounded-xl bg-emerald-700 px-4 py-3.5 text-xs font-extrabold text-white shadow-sm transition hover:bg-emerald-800"
                  >
                    <Wallet className="h-4 w-4" />
                    Abrir Caixa ({terminalCode || "PDV-01"})
                  </button>
                )}
                <button
                  type="button"
                  data-testid="pdv-open-drawer-btn"
                  onClick={() => void handleOpenDrawerManual()}
                  className="flex w-full items-center justify-center gap-2 rounded-xl border border-slate-200 bg-slate-50 px-4 py-2.5 text-[11px] font-extrabold text-slate-700 transition hover:bg-slate-100"
                >
                  <Printer className="h-3.5 w-3.5 text-violet-700" />
                  Abrir Gaveta (ESC/POS)
                </button>
              </section>
            )}
          </div>

          {/* Center Column: Cupom em Andamento (Matching Image 2) */}
          <section className="rounded-2xl border border-slate-200/90 bg-white p-5 shadow-sm lg:col-span-5 print:hidden">
            <div className="mb-4 flex items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                <ShoppingCart className="h-4 w-4 text-violet-700" />
                <h2 className="text-base font-extrabold text-slate-900">Cupom em Andamento</h2>
              </div>
              <div className="flex items-center gap-2">
                <span className="rounded-full bg-violet-800 px-3 py-1 text-xs font-bold text-white">
                  {basketCount} {basketCount === 1 ? "Item" : "Itens"}
                </span>
                {basket.length > 0 && (
                  <button
                    type="button"
                    onClick={() => setBasket([])}
                    className="rounded-full bg-rose-50 px-3 py-1 text-xs font-bold text-rose-600 transition hover:bg-rose-100"
                  >
                    Limpar
                  </button>
                )}
              </div>
            </div>

            {basket.length === 0 ? (
              <p className="rounded-xl border border-dashed border-slate-200 bg-slate-50/70 p-8 text-center text-xs text-slate-500">
                Clique em um produto ao lado para montar a venda ou puxe o peso da balança automática.
              </p>
            ) : (
              <div className="divide-y divide-slate-100">
                {basket.map((line) => (
                  <div key={line.id} data-testid="pdv-basket-row" className="py-2.5">
                    <div className="flex flex-wrap items-center justify-between gap-2 text-xs">
                      <div className="flex min-w-0 flex-1 items-center gap-2.5">
                        {line.imgSrc ? (
                          <img
                            src={line.imgSrc}
                            alt={line.title}
                            className="h-9 w-9 shrink-0 rounded-lg border border-slate-200 object-cover"
                          />
                        ) : (
                          <div className="flex h-9 w-9 shrink-0 items-center justify-center rounded-lg border border-slate-200 bg-slate-100 text-slate-400">
                            <Package className="h-4 w-4" />
                          </div>
                        )}
                        <div className="min-w-0 flex-1">
                          <div className="truncate font-bold text-slate-900">{line.title}</div>
                          <div className="flex flex-wrap items-center gap-2 text-[11px] text-slate-500">
                            <span className="font-mono font-semibold text-slate-700">{brl(line.total)}</span>
                            <span className="text-slate-300">·</span>
                            <span>{line.detail}</span>
                          </div>
                        </div>
                      </div>

                      <div className="flex items-center gap-2">
                        <div className="inline-flex items-center rounded-lg border border-slate-200 bg-slate-50">
                          <button
                            type="button"
                            onClick={() => updateLineQty(line.id, -1)}
                            className="px-2 py-1 font-bold text-slate-700 hover:bg-slate-200/70"
                          >
                            -
                          </button>
                          <span className="w-6 text-center font-mono font-bold">{line.quantity}</span>
                          <button
                            type="button"
                            onClick={() => updateLineQty(line.id, 1)}
                            className="px-2 py-1 font-bold text-slate-700 hover:bg-slate-200/70"
                          >
                            +
                          </button>
                        </div>

                        <button
                          type="button"
                          data-testid="pdv-item-note-btn"
                          onClick={() => startEditLineNote(line)}
                          title={line.note ? `Editar observação: ${line.note}` : "Adicionar observação no item"}
                          className={`inline-flex items-center gap-1 rounded-lg border px-2 py-1 text-[11px] transition ${
                            line.note || editingNoteLineId === line.id
                              ? "border-violet-300 bg-violet-50 font-semibold text-violet-800"
                              : "border-slate-200 bg-white text-slate-600 hover:border-violet-300 hover:text-violet-700"
                          }`}
                        >
                          <Pencil className="h-3 w-3 shrink-0" />
                          {line.note && <span className="max-w-[96px] truncate">{line.note}</span>}
                        </button>

                        <button
                          type="button"
                          onClick={() => removeBasketLine(line.id)}
                          aria-label="Remover item"
                          title="Remover item"
                          className="inline-flex h-7 w-7 items-center justify-center rounded-lg text-slate-400 transition hover:bg-rose-50 hover:text-rose-600"
                        >
                          <X className="h-4 w-4" />
                        </button>
                      </div>
                    </div>

                    {editingNoteLineId === line.id && (
                      <div className="mt-2 flex items-center gap-2 pl-11">
                        <input
                          data-testid="pdv-item-note-input"
                          value={editingNoteText}
                          onChange={(e) => setEditingNoteText(e.target.value)}
                          onKeyDown={(e) => {
                            if (e.key === "Enter") {
                              e.preventDefault();
                              saveLineNote(line.id);
                            }
                          }}
                          placeholder="Observação do item (ex: sem granola, menos açúcar)"
                          className="flex-1 rounded-lg border border-violet-300 bg-violet-50/40 px-2.5 py-1.5 text-xs focus:border-violet-600 focus:bg-white focus:outline-none"
                          autoFocus
                        />
                        <button
                          type="button"
                          data-testid="pdv-item-note-save"
                          onClick={() => saveLineNote(line.id)}
                          className="rounded-lg bg-violet-800 px-3 py-1.5 text-[11px] font-bold text-white hover:bg-violet-900"
                        >
                          Salvar
                        </button>
                      </div>
                    )}
                  </div>
                ))}
              </div>
            )}

            {/* Totals & Coupon-only Discount (R$) */}
            <div className="mt-4 space-y-2.5 border-t border-slate-200 pt-3.5 text-xs">
              <div className="flex items-center justify-between text-slate-700">
                <span className="font-semibold">Subtotal</span>
                <span className="font-mono text-sm font-bold text-slate-900">{brl(basketGross)}</span>
              </div>

              {/* Desconto (R$) exclusivamente via cupom promocional válido */}
              <div className="rounded-xl border border-slate-200 bg-slate-50/80 p-2.5 space-y-2">
                <div className="flex items-center justify-between gap-2">
                  <span className="font-semibold text-slate-700">
                    Desconto (R$) · Somente Cupom
                    <kbd className="ml-1.5 rounded bg-slate-200/80 px-1.5 py-0.5 font-mono text-[10px] text-slate-600">
                      F6
                    </kbd>
                  </span>
                  <span
                    data-testid="pdv-discount-value"
                    className="font-mono text-sm font-extrabold text-emerald-700"
                  >
                    {discountVal > 0 ? `-${brl(discountVal)}` : brl(0)}
                  </span>
                </div>
                <div className="flex flex-wrap items-center gap-2">
                  <input
                    ref={couponInputRef}
                    data-testid="pdv-coupon-input"
                    value={couponCodeInput}
                    disabled={Boolean(appliedCoupon) || validatingCoupon}
                    onChange={(e) => setCouponCodeInput(e.target.value.toUpperCase())}
                    onKeyDown={(e) => {
                      if (e.key === "Enter") {
                        e.preventDefault();
                        void handleApplyPdvCoupon();
                      }
                    }}
                    placeholder="Digite o código do cupom válido..."
                    className="min-w-0 flex-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 font-mono text-xs uppercase text-slate-900 disabled:bg-slate-100"
                  />
                  {appliedCoupon ? (
                    <button
                      type="button"
                      data-testid="pdv-coupon-remove-btn"
                      onClick={handleRemovePdvCoupon}
                      className="rounded-lg border border-rose-200 bg-rose-50 px-3 py-1.5 font-bold text-rose-700 hover:bg-rose-100"
                    >
                      Remover ({appliedCoupon.code})
                    </button>
                  ) : (
                    <button
                      type="button"
                      data-testid="pdv-coupon-apply-btn"
                      disabled={validatingCoupon || basket.length === 0}
                      onClick={() => void handleApplyPdvCoupon()}
                      className="rounded-lg bg-violet-700 px-3 py-1.5 font-bold text-white hover:bg-violet-800 disabled:opacity-50"
                    >
                      {validatingCoupon ? "Validando..." : "Aplicar Cupom"}
                    </button>
                  )}
                </div>
                {couponFeedback && (
                  <p
                    data-testid="pdv-coupon-feedback"
                    className={`text-[11px] font-semibold ${
                      couponFeedback.type === "ok" ? "text-emerald-700" : "text-rose-600"
                    }`}
                  >
                    {couponFeedback.text}
                  </p>
                )}
              </div>

              <div className="flex items-center justify-between rounded-xl bg-emerald-50 px-3.5 py-2.5">
                <span className="text-sm font-extrabold text-emerald-950">Total Líquido a Pagar</span>
                <span className="font-mono text-lg font-extrabold text-emerald-700">{brl(basketNet)}</span>
              </div>
            </div>

            {/* Modo de Consumo / Aviso de Preparo para Viagem */}
            <div className="mt-4 rounded-xl border border-amber-200/80 bg-amber-50/40 p-3.5 text-xs">
              <div className="mb-2 flex items-center justify-between gap-2 font-bold text-slate-800">
                <span>Preparo / Tipo de Consumo</span>
                <span
                  className={`rounded-full px-2 py-0.5 text-[10px] font-extrabold ${
                    fulfillmentMode === 2
                      ? "bg-amber-200 text-amber-950"
                      : "bg-emerald-100 text-emerald-900"
                  }`}
                >
                  {fulfillmentMode === 2 ? "Para Viagem (Kanban + Nota)" : "Consumir no Local"}
                </span>
              </div>
              <div className="grid grid-cols-2 gap-2">
                <button
                  type="button"
                  data-testid="pdv-fulfillment-dinein"
                  onClick={() => setFulfillmentMode(3)}
                  className={`flex items-center justify-center gap-1.5 rounded-lg border px-2.5 py-2 font-bold transition ${
                    fulfillmentMode === 3
                      ? "border-emerald-600 bg-white text-emerald-950 shadow-xs"
                      : "border-transparent bg-white/70 text-slate-600 hover:bg-white"
                  }`}
                >
                  <span>🍽️</span> Consumir no Local
                </button>
                <button
                  type="button"
                  data-testid="pdv-fulfillment-takeout"
                  onClick={() => setFulfillmentMode(2)}
                  className={`flex items-center justify-center gap-1.5 rounded-lg border px-2.5 py-2 font-bold transition ${
                    fulfillmentMode === 2
                      ? "border-amber-500 bg-amber-100 text-amber-950 shadow-xs"
                      : "border-transparent bg-white/70 text-slate-600 hover:bg-white"
                  }`}
                >
                  <span>🛍️</span> Para Viagem
                </button>
              </div>
            </div>

            {/* Identificação do Consumidor (Opcional) — Matching Image 2 */}
            <div className="mt-4 rounded-xl border border-violet-200/80 bg-violet-50/70 p-3.5 text-xs">
              <div className="mb-2 flex items-center gap-2 font-bold text-violet-950">
                <IdCard className="h-4 w-4 text-violet-700" />
                <span>Identificação do Consumidor</span>
                <span className="font-normal text-slate-500">(Opcional)</span>
              </div>
              <div className="grid grid-cols-2 gap-2">
                <button
                  type="button"
                  data-testid="pdv-consumer-cpf-none"
                  onClick={() => {
                    setInformCpf(false);
                    setCustomerCpf("");
                    setCustomerName("");
                  }}
                  className={`flex items-center gap-2 rounded-lg border px-3 py-2 font-semibold transition ${
                    !informCpf
                      ? "border-violet-600 bg-white text-violet-900 shadow-xs"
                      : "border-transparent bg-white/60 text-slate-600 hover:bg-white"
                  }`}
                >
                  <span
                    className={`flex h-4 w-4 items-center justify-center rounded-full border ${
                      !informCpf ? "border-violet-700" : "border-slate-300"
                    }`}
                  >
                    {!informCpf && <span className="h-2 w-2 rounded-full bg-violet-700" />}
                  </span>
                  Não informar CPF
                </button>
                <button
                  type="button"
                  data-testid="pdv-consumer-cpf-inform"
                  onClick={() => setInformCpf(true)}
                  className={`flex items-center gap-2 rounded-lg border px-3 py-2 font-semibold transition ${
                    informCpf
                      ? "border-violet-600 bg-white text-violet-900 shadow-xs"
                      : "border-transparent bg-white/60 text-slate-600 hover:bg-white"
                  }`}
                >
                  <span
                    className={`flex h-4 w-4 items-center justify-center rounded-full border ${
                      informCpf ? "border-violet-700" : "border-slate-300"
                    }`}
                  >
                    {informCpf && <span className="h-2 w-2 rounded-full bg-violet-700" />}
                  </span>
                  Informar CPF
                </button>
              </div>

              {informCpf && (
                <div className="mt-2.5 grid gap-2 sm:grid-cols-2">
                  <input
                    data-testid="pdv-consumer-cpf-input"
                    value={customerCpf}
                    onChange={(e) => setCustomerCpf(formatCpfMask(e.target.value))}
                    placeholder="CPF: 000.000.000-00"
                    maxLength={14}
                    className="rounded-lg border border-violet-300 bg-white px-3 py-2 font-mono text-xs focus:border-violet-600 focus:outline-none"
                  />
                  <input
                    data-testid="pdv-consumer-name-input"
                    value={customerName}
                    onChange={(e) => setCustomerName(e.target.value)}
                    placeholder="Nome do cliente (opcional)"
                    className="rounded-lg border border-violet-300 bg-white px-3 py-2 text-xs focus:border-violet-600 focus:outline-none"
                  />
                </div>
              )}
            </div>

            {/* Formas de Pagamento */}
            <div className="mt-4 space-y-2.5 border-t border-slate-100 pt-3.5 text-xs">
              <div className="flex items-center justify-between">
                <span className="font-extrabold text-slate-800">Formas de Pagamento</span>
                <button
                  type="button"
                  onClick={() =>
                    setPayments((prev) => [...prev, { id: `pay-${Date.now()}`, method: 1, amount: "" }])
                  }
                  className="font-bold text-violet-700 hover:underline"
                >
                  + Dividir Pagamento (F8)
                </button>
              </div>

              {payments.map((p, idx) => {
                const rowSummary = paymentSummary.rows[idx];
                return (
                  <div key={p.id} className="space-y-2 rounded-xl border border-slate-200/80 bg-slate-50/40 p-2.5">
                    <div className="grid grid-cols-12 items-center gap-2">
                      <select
                        data-testid={`pdv-payment-method-${idx}`}
                        value={p.method}
                        onChange={(e) =>
                          setPayments((prev) =>
                            prev.map((row) => (row.id === p.id ? { ...row, method: Number(e.target.value) } : row))
                          )
                        }
                        className="col-span-6 rounded-lg border border-slate-300 bg-white px-2.5 py-2 font-semibold"
                      >
                        {PAYMENT_METHODS.map((m) => (
                          <option key={m.id} value={m.id}>
                            {m.label}
                          </option>
                        ))}
                      </select>
                      <input
                        data-testid={`pdv-payment-amount-${idx}`}
                        value={p.amount}
                        onChange={(e) =>
                          setPayments((prev) =>
                            prev.map((row) => (row.id === p.id ? { ...row, amount: e.target.value } : row))
                          )
                        }
                        placeholder={payments.length === 1 ? `R$ ${basketNet.toFixed(2)}` : "Valor (R$)"}
                        className={`${idx > 0 ? "col-span-5" : "col-span-6"} rounded-lg border border-slate-300 bg-white px-2.5 py-2 font-mono font-semibold`}
                      />
                      {idx > 0 && (
                        <button
                          type="button"
                          onClick={() => setPayments((prev) => prev.filter((row) => row.id !== p.id))}
                          className="col-span-1 text-center font-bold text-rose-600 hover:text-rose-800"
                          title="Remover pagamento"
                        >
                          ×
                        </button>
                      )}
                    </div>

                    {p.method === 1 && (
                      <div className="grid grid-cols-12 items-center gap-2">
                        <div className="col-span-6">
                          <span className="mb-1 block text-[11px] font-semibold text-slate-600">
                            Valor Recebido (R$)
                          </span>
                          <input
                            data-testid="pdv-cash-tendered-input"
                            value={p.tenderedAmount ?? ""}
                            onChange={(e) =>
                              setPayments((prev) =>
                                prev.map((row) => (row.id === p.id ? { ...row, tenderedAmount: e.target.value } : row))
                              )
                            }
                            placeholder={`R$ ${(rowSummary?.allocated ?? basketNet).toFixed(2)}`}
                            className={`w-full rounded-lg border bg-white px-2.5 py-1.5 font-mono text-xs ${
                              rowSummary?.cashInsufficient
                                ? "border-rose-400 text-rose-700"
                                : "border-slate-300"
                            }`}
                          />
                        </div>
                        <div className="col-span-6">
                          <span className="mb-1 block text-[11px] font-semibold text-slate-600">Troco</span>
                          <div
                            data-testid="pdv-cash-change-display"
                            className={`rounded-lg border px-2.5 py-1.5 font-mono text-xs font-bold ${
                              rowSummary?.cashInsufficient
                                ? "border-rose-200 bg-rose-50 text-rose-700"
                                : (rowSummary?.change ?? 0) > 0
                                  ? "border-emerald-200 bg-emerald-50 text-emerald-800"
                                  : "border-slate-200 bg-white text-slate-600"
                            }`}
                          >
                            {rowSummary?.cashInsufficient
                              ? "Valor insuficiente"
                              : `Troco: ${brl(rowSummary?.change ?? 0)} (calculado)`}
                          </div>
                        </div>
                      </div>
                    )}
                  </div>
                );
              })}
            </div>

            <button
              type="button"
              data-testid="pdv-finalize-btn"
              disabled={Boolean(paymentSummary.blockReason) || finalizingSale}
              onClick={() => void handleFinalizeSale()}
              className={`mt-4 flex w-full items-center justify-center gap-2 rounded-xl py-3.5 text-xs font-extrabold transition ${
                paymentSummary.blockReason || finalizingSale
                  ? "cursor-not-allowed bg-slate-200 text-slate-500"
                  : "bg-slate-950 text-white shadow-sm hover:bg-violet-900"
              }`}
            >
              <CreditCard className="h-4 w-4" />
              {finalizingSale
                ? "Finalizando venda..."
                : "Finalizar Venda | Emitir Cupom Não Fiscal (F12)"}
            </button>
            {hasMercadoPagoPoint && paymentSummary.rows.some((r) => (r.method === 2 || r.method === 3 || r.method === 4) && r.allocated > 0) && (
              <button
                type="button"
                data-testid="pdv-send-point-btn"
                disabled={Boolean(paymentSummary.blockReason) || finalizingSale || sendingPoint || Boolean(pointCharge)}
                onClick={() => void handleSendToPointMachine()}
                className="mt-2 flex w-full items-center justify-center gap-2 rounded-xl bg-sky-600 py-3 text-xs font-extrabold text-white shadow-sm transition hover:bg-sky-700 disabled:opacity-50"
              >
                <CreditCard className="h-4 w-4" />
                {sendingPoint ? "Enviando valor p/ Point..." : "Enviar Valor Direto p/ Maquininha Point"}
              </button>
            )}
            {pointCharge && (
              <div className="mt-2 rounded-xl border border-sky-300 bg-sky-50 p-3 text-xs text-sky-950">
                <div className="flex items-center justify-between gap-2">
                  <span className="font-extrabold">Maquininha Point Ativa · {brl(pointCharge.amount)}</span>
                  <button
                    type="button"
                    onClick={() => setPointCharge(null)}
                    className="rounded-lg border border-sky-300 bg-white px-2 py-0.5 text-[11px] font-bold text-sky-800"
                  >
                    Parar Acompanhamento
                  </button>
                </div>
                <p className="mt-1 text-[11px] text-sky-800">{pointCharge.statusText}</p>
              </div>
            )}
            {paymentSummary.blockReason && (
              <p
                data-testid="pdv-finalize-guard-hint"
                className="mt-1.5 text-center text-[11px] font-medium text-slate-500"
              >
                {paymentSummary.blockReason}
              </p>
            )}
          </section>

          {/* Right Column: Área de Conferência e Ação Pós-Venda [9] */}
          <section className="rounded-2xl border border-slate-200/90 bg-white p-5 shadow-sm lg:col-span-3 print:col-span-12 print:border-0 print:p-0 print:shadow-none">
            <div className="mb-3 print:hidden">
              <div className="flex items-center gap-2">
                <UserIcon className="h-4 w-4 text-violet-700" />
                <h2 className="text-base font-extrabold text-slate-900">Área de Conferência e Ação Pós-Venda</h2>
              </div>
              <p className="mt-1 text-center text-xs font-extrabold text-slate-700">Cupom Não Fiscal</p>
            </div>

            {renderThermalReceiptContent(lastReceipt, basket)}

            <div className="mt-4 space-y-2.5 print:hidden">
              <button
                type="button"
                data-testid="pdv-print-first-btn"
                disabled={!lastReceipt && basket.length === 0}
                onClick={() => handlePrintFirstCopy()}
                className={`flex w-full items-center justify-center gap-2 rounded-xl px-4 py-3 text-xs font-extrabold transition ${
                  !lastReceipt && basket.length === 0
                    ? "cursor-not-allowed bg-violet-200/70 text-violet-900/50"
                    : "bg-[#2E1065] text-white shadow-sm hover:bg-violet-900"
                }`}
              >
                <Printer className="h-4 w-4" />
                Imprimir 1ª Via (F3)
              </button>

              <button
                type="button"
                data-testid="pdv-reprint-last-btn"
                onClick={() => void handleReprintLastReceipt()}
                className="flex w-full items-center justify-center gap-2 rounded-xl bg-[#2E1065] px-4 py-3 text-xs font-extrabold text-white shadow-sm transition hover:bg-violet-900"
              >
                <Printer className="h-4 w-4" />
                Reimprimir Último Cupom (F4)
              </button>

              <button
                type="button"
                data-testid="pdv-new-sale-btn"
                onClick={() => handleStartNewSale()}
                className="flex w-full items-center justify-center gap-2 rounded-xl bg-[#2E1065] px-4 py-3 text-xs font-extrabold text-white shadow-sm transition hover:bg-violet-900"
              >
                <Plus className="h-4 w-4" />
                Nova Venda (Esc)
              </button>
            </div>
          </section>
        </div>
      )}

      {/* TAB 2: HISTÓRICO DE VENDAS (MATCHING IMAGE 3 + IMAGE 4) */}
      {activeTab === "history" && (
        <div className="space-y-4 print:hidden">
          {/* Top Unified Filter Card matching screenshot */}
          <section className="rounded-2xl border border-slate-200/90 bg-white p-3.5 shadow-xs space-y-3">
            {/* Row 1: Period Presets + Data Inicial + Data Final + Pesquisar + Limpar */}
            <div className="flex flex-wrap items-end justify-between gap-2.5">
              <div className="flex flex-wrap items-center gap-1.5 text-xs">
                {(
                  [
                    { id: "today", label: "Hoje", testId: "pdv-history-period-today" },
                    { id: "this_week", label: "Esta Semana", testId: "pdv-history-period-week" },
                    { id: "this_month", label: "Este Mês", testId: "pdv-history-period-month" },
                    { id: "previous_month", label: "Mês Anterior", testId: "pdv-history-period-prev-month" },
                    { id: "custom", label: "Personalizado", testId: "pdv-history-period-custom" },
                  ] as const
                ).map((p) => (
                  <button
                    key={p.id}
                    type="button"
                    data-testid={p.testId}
                    onClick={() => {
                      setPeriodPreset(p.id);
                      setHistoryPage(1);
                      void loadHistory({ preset: p.id, page: 1 });
                    }}
                    className={`inline-flex items-center gap-1.5 rounded-xl px-3.5 py-2 text-xs font-bold transition ${
                      periodPreset === p.id
                        ? "bg-violet-700 text-white shadow-xs"
                        : "border border-slate-200 bg-slate-50/80 text-slate-700 hover:bg-slate-100"
                    }`}
                  >
                    <Calendar className="h-3.5 w-3.5" />
                    {p.label}
                  </button>
                ))}
              </div>

              <div className="flex flex-wrap items-end gap-2 text-xs">
                <label className="block">
                  <span className="mb-1 block text-[11px] font-bold text-slate-600">Data Inicial</span>
                  <input
                    type="date"
                    data-testid="pdv-history-start-date"
                    value={customStartDate}
                    onChange={(e) => {
                      setPeriodPreset("custom");
                      setCustomStartDate(e.target.value);
                    }}
                    className="rounded-xl border border-slate-300 bg-white px-2.5 py-1.5 font-mono text-xs text-slate-800"
                  />
                </label>

                <label className="block">
                  <span className="mb-1 block text-[11px] font-bold text-slate-600">Data Final</span>
                  <input
                    type="date"
                    data-testid="pdv-history-end-date"
                    value={customEndDate}
                    onChange={(e) => {
                      setPeriodPreset("custom");
                      setCustomEndDate(e.target.value);
                    }}
                    className="rounded-xl border border-slate-300 bg-white px-2.5 py-1.5 font-mono text-xs text-slate-800"
                  />
                </label>

                <button
                  type="button"
                  data-testid="pdv-history-search-btn"
                  onClick={() => {
                    setHistoryPage(1);
                    void loadHistory({ page: 1 });
                  }}
                  className="inline-flex items-center gap-1.5 rounded-xl bg-violet-700 px-4 py-2 text-xs font-bold text-white shadow-xs hover:bg-violet-800"
                >
                  <Search className="h-3.5 w-3.5" />
                  Pesquisar
                </button>

                <button
                  type="button"
                  data-testid="pdv-history-clear-btn"
                  onClick={handleResetHistoryFilters}
                  className="inline-flex items-center gap-1.5 rounded-xl border border-slate-300 bg-white px-3.5 py-2 text-xs font-bold text-slate-700 hover:bg-slate-50"
                >
                  <RotateCcw className="h-3.5 w-3.5" />
                  Limpar
                </button>
              </div>
            </div>

            {/* Row 2: Unified Search + 5 Inline Dropdown/Filter Controls */}
            <div className="grid gap-2.5 text-xs lg:grid-cols-12 items-end">
              <div className="lg:col-span-5">
                <div className="relative">
                  <Search className="pointer-events-none absolute left-3 top-2.5 h-3.5 w-3.5 text-slate-400" />
                  <input
                    data-testid="pdv-history-search-input"
                    value={historySearch}
                    onChange={(e) => setHistorySearch(e.target.value)}
                    onKeyDown={(e) => {
                      if (e.key === "Enter") {
                        e.preventDefault();
                        setHistoryPage(1);
                        void loadHistory({ page: 1 });
                      }
                    }}
                    placeholder="Pesquisar por Nº da Venda, Cliente, CPF ou Produto..."
                    className="w-full rounded-xl border border-slate-300 bg-white py-2 pl-9 pr-8 text-xs text-slate-800 focus:border-violet-500 focus:outline-none"
                  />
                  {historySearch && (
                    <button
                      type="button"
                      onClick={() => {
                        setHistorySearch("");
                        setHistoryPage(1);
                        void loadHistory({ search: "", page: 1 });
                      }}
                      className="absolute right-2.5 top-2 rounded p-0.5 text-slate-400 hover:text-slate-700"
                      title="Limpar busca"
                    >
                      <X className="h-3.5 w-3.5" />
                    </button>
                  )}
                </div>
              </div>

              <div className="grid gap-2 sm:grid-cols-5 lg:col-span-7">
                <label className="block">
                  <span className="mb-1 block text-[11px] font-bold text-slate-600">Cliente</span>
                  <select
                    value={filterCustomer}
                    onChange={(e) => {
                      const val = e.target.value;
                      setFilterCustomer(val);
                      setHistoryPage(1);
                      void loadHistory({ customer: val, page: 1 });
                    }}
                    className="w-full rounded-xl border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-800"
                  >
                    <option value="all">Todos</option>
                    {(historyData?.customers ?? []).map((c) => (
                      <option key={c} value={c}>
                        {c}
                      </option>
                    ))}
                  </select>
                </label>

                <label className="block">
                  <span className="mb-1 block text-[11px] font-bold text-slate-600">CPF</span>
                  <input
                    value={filterCpf}
                    onChange={(e) => setFilterCpf(formatCpfMask(e.target.value))}
                    onKeyDown={(e) => {
                      if (e.key === "Enter") {
                        e.preventDefault();
                        setHistoryPage(1);
                        void loadHistory({ page: 1 });
                      }
                    }}
                    placeholder="Todos"
                    className="w-full rounded-xl border border-slate-300 bg-white px-2.5 py-2 font-mono text-xs text-slate-800"
                  />
                </label>

                <label className="block">
                  <span className="mb-1 block text-[11px] font-bold text-slate-600">Pagamento</span>
                  <select
                    value={filterPayment}
                    onChange={(e) => {
                      const val = e.target.value;
                      setFilterPayment(val);
                      setHistoryPage(1);
                      void loadHistory({ payment: val, page: 1 });
                    }}
                    className="w-full rounded-xl border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-800"
                  >
                    <option value="all">Todos</option>
                    <option value="Pix">PIX</option>
                    <option value="Card">Cartão</option>
                    <option value="CreditCard">Cartão Crédito</option>
                    <option value="DebitCard">Cartão Débito</option>
                    <option value="Cash">Dinheiro</option>
                    <option value="MealVoucher">Vale Refeição</option>
                    <option value="Online">Online</option>
                    <option value="multi">Múltiplos</option>
                  </select>
                </label>

                <label className="block">
                  <span className="mb-1 block text-[11px] font-bold text-slate-600">Operador</span>
                  <select
                    value={filterOperator}
                    onChange={(e) => {
                      const val = e.target.value;
                      setFilterOperator(val);
                      setHistoryPage(1);
                      void loadHistory({ operator: val, page: 1 });
                    }}
                    className="w-full rounded-xl border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-800"
                  >
                    <option value="all">Todos</option>
                    {(historyData?.operators ?? []).map((op) => (
                      <option key={op} value={op}>
                        {op}
                      </option>
                    ))}
                  </select>
                </label>

                <label className="block">
                  <span className="mb-1 block text-[11px] font-bold text-slate-600">Status</span>
                  <select
                    value={filterStatus}
                    onChange={(e) => {
                      const val = e.target.value;
                      setFilterStatus(val);
                      setHistoryPage(1);
                      void loadHistory({ status: val, page: 1 });
                    }}
                    className="w-full rounded-xl border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-800"
                  >
                    <option value="all">Todos</option>
                    <option value="Settled">Concluída</option>
                    <option value="Cancelled">Cancelada</option>
                  </select>
                </label>
              </div>
            </div>
          </section>

          {/* 4 KPI Summary Cards matching screenshot */}
          <div className="grid gap-3.5 sm:grid-cols-2 lg:grid-cols-4">
            <div
              data-testid="pdv-history-kpi-sales"
              className="flex items-center justify-between rounded-2xl border border-violet-200/80 bg-gradient-to-br from-violet-50/90 to-white px-4 py-3.5 shadow-xs"
            >
              <div className="flex items-center gap-3">
                <div className="flex h-11 w-11 items-center justify-center rounded-xl bg-violet-100 text-violet-700">
                  <ShoppingCart className="h-5 w-5" />
                </div>
                <div>
                  <div className="text-xs font-semibold text-slate-600">Total de Vendas</div>
                  <div className="text-2xl font-black tracking-tight text-slate-900">
                    {historyData?.summary.totalSales ?? 0}
                  </div>
                </div>
              </div>
              {(() => {
                const delta = formatDeltaPct(
                  historyData?.summary.totalSales ?? 0,
                  historyData?.summary.previousTotalSales
                );
                return delta ? (
                  <span className={`shrink-0 whitespace-nowrap text-xs font-bold ${delta.positive ? "text-emerald-700" : "text-rose-600"}`}>
                    {delta.text}
                  </span>
                ) : null;
              })()}
            </div>

            <div
              data-testid="pdv-history-kpi-revenue"
              className="flex items-center justify-between gap-2 rounded-2xl border border-emerald-200/80 bg-gradient-to-br from-emerald-50/90 to-white px-4 py-3.5 shadow-xs"
            >
              <div className="flex items-center gap-3 min-w-0">
                <div className="flex h-11 w-11 shrink-0 items-center justify-center rounded-xl bg-emerald-100 text-emerald-700">
                  <DollarSign className="h-5 w-5" />
                </div>
                <div className="min-w-0">
                  <div className="truncate text-xs font-semibold text-slate-600">Faturamento do Período</div>
                  <div className="whitespace-nowrap text-xl font-black tracking-tight text-slate-900 xl:text-2xl">
                    {brl(historyData?.summary.totalRevenue ?? 0)}
                  </div>
                </div>
              </div>
              {(() => {
                const delta = formatDeltaPct(
                  historyData?.summary.totalRevenue ?? 0,
                  historyData?.summary.previousTotalRevenue
                );
                return delta ? (
                  <span className={`shrink-0 whitespace-nowrap text-xs font-bold ${delta.positive ? "text-emerald-700" : "text-rose-600"}`}>
                    {delta.text}
                  </span>
                ) : null;
              })()}
            </div>

            <div
              data-testid="pdv-history-kpi-ticket"
              className="flex items-center justify-between gap-2 rounded-2xl border border-sky-200/80 bg-gradient-to-br from-sky-50/90 to-white px-4 py-3.5 shadow-xs"
            >
              <div className="flex items-center gap-3 min-w-0">
                <div className="flex h-11 w-11 shrink-0 items-center justify-center rounded-xl bg-sky-100 text-sky-600">
                  <BarChart3 className="h-5 w-5" />
                </div>
                <div className="min-w-0">
                  <div className="truncate text-xs font-semibold text-slate-600">Ticket Médio</div>
                  <div className="whitespace-nowrap text-xl font-black tracking-tight text-slate-900 xl:text-2xl">
                    {brl(historyData?.summary.averageTicket ?? 0)}
                  </div>
                </div>
              </div>
              {(() => {
                const delta = formatDeltaPct(
                  historyData?.summary.averageTicket ?? 0,
                  historyData?.summary.previousAverageTicket
                );
                return delta ? (
                  <span className={`shrink-0 whitespace-nowrap text-xs font-bold ${delta.positive ? "text-emerald-700" : "text-rose-600"}`}>
                    {delta.text}
                  </span>
                ) : null;
              })()}
            </div>

            <div
              data-testid="pdv-history-kpi-cancelled"
              className="flex items-center justify-between gap-2 rounded-2xl border border-rose-200/80 bg-gradient-to-br from-rose-50/90 to-white px-4 py-3.5 shadow-xs"
            >
              <div className="flex items-center gap-3 min-w-0">
                <div className="flex h-11 w-11 shrink-0 items-center justify-center rounded-xl bg-rose-100 text-rose-600">
                  <Ban className="h-5 w-5" />
                </div>
                <div className="min-w-0">
                  <div className="truncate text-xs font-semibold text-slate-600">Vendas Canceladas</div>
                  <div className="whitespace-nowrap text-xl font-black tracking-tight text-slate-900 xl:text-2xl">
                    {historyData?.summary.cancelledCount ?? 0}
                  </div>
                </div>
              </div>
              {(() => {
                const delta = formatDeltaPct(
                  historyData?.summary.cancelledCount ?? 0,
                  historyData?.summary.previousCancelledCount
                );
                return delta ? (
                  <span className="shrink-0 whitespace-nowrap text-xs font-bold text-rose-600">{delta.text}</span>
                ) : null;
              })()}
            </div>
          </div>

          {/* Main Workspace: Left (Dynamic Chart + Table) | Right (Detalhes da Venda) */}
          <div className="grid gap-4 lg:grid-cols-[minmax(0,1fr)_316px] xl:grid-cols-[minmax(0,1fr)_360px] items-start">
            {/* Left Column: Chart + Table */}
            <div className="min-w-0 space-y-4">
              <SalesHistoryChart
                points={historyData?.dailySeries ?? []}
                loading={historyLoading}
              />

              {/* Vendas Realizadas Card */}
              <section className="overflow-hidden rounded-2xl border border-slate-200/90 bg-white shadow-xs">
                <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-100 px-4 py-3">
                  <div className="flex items-center gap-2">
                    <List className="h-4 w-4 text-violet-700" />
                    <h3 className="text-sm font-extrabold text-slate-900">Vendas Realizadas</h3>
                  </div>
                  <button
                    type="button"
                    onClick={() => void loadHistory()}
                    className="inline-flex items-center gap-1 rounded-lg border border-slate-200 bg-slate-50 px-2.5 py-1 text-[11px] font-semibold text-slate-600 hover:bg-slate-100"
                  >
                    <RefreshCw className={`h-3 w-3 ${historyLoading ? "animate-spin" : ""}`} />
                    Atualizar
                  </button>
                </div>

                <div className="overflow-x-auto">
                  <table data-testid="pdv-history-table" className="w-full text-left text-[11px]">
                    <thead>
                      <tr className="border-b border-slate-200 bg-slate-50/70 text-[10px] font-bold text-slate-600">
                        <th className="px-2 py-2.5 whitespace-nowrap">Venda Nº</th>
                        <th className="px-1 py-2.5 whitespace-nowrap">Data/Hora</th>
                        <th className="px-1.5 py-2.5">Cliente</th>
                        <th className="px-1 py-2.5 whitespace-nowrap">CPF</th>
                        <th className="px-1 py-2.5 whitespace-nowrap">Pagamento</th>
                        <th className="px-1 py-2.5 text-right whitespace-nowrap">Valor</th>
                        <th className="px-1 py-2.5 whitespace-nowrap">Status</th>
                        <th className="px-1 py-2.5 whitespace-nowrap">Operador</th>
                        <th className="px-2 py-2.5 text-right whitespace-nowrap">Ações</th>
                      </tr>
                    </thead>
                    <tbody className="divide-y divide-slate-100">
                      {(historyData?.items ?? []).length === 0 ? (
                        <tr>
                          <td colSpan={9} className="px-4 py-10 text-center text-slate-500">
                            {historyLoading
                              ? "Carregando vendas do período..."
                              : "Nenhuma venda encontrada para os filtros selecionados."}
                          </td>
                        </tr>
                      ) : (
                        (historyData?.items ?? []).map((sale) => {
                          const isSelected = selectedSale?.id === sale.id;
                          const isCancelled = sale.status === "Cancelled";
                          const cleanReceipt = sale.receiptNumber.replace(/^#+/, "");
                          return (
                            <tr
                              key={sale.id}
                              onClick={() => setSelectedSale(sale)}
                              className={`cursor-pointer transition ${
                                isSelected ? "bg-violet-50/75" : "hover:bg-slate-50/90"
                              }`}
                            >
                              <td className="px-2 py-2.5 whitespace-nowrap font-mono font-extrabold text-slate-900">
                                #{cleanReceipt}
                              </td>
                              <td className="px-1 py-2.5 whitespace-nowrap text-slate-600">
                                {new Date(sale.settledAtUtc).toLocaleDateString("pt-BR", {
                                  day: "2-digit",
                                  month: "2-digit",
                                })}{" "}
                                {new Date(sale.settledAtUtc).toLocaleTimeString("pt-BR", {
                                  hour: "2-digit",
                                  minute: "2-digit",
                                })}
                              </td>
                              <td className="max-w-[100px] truncate px-1.5 py-2.5 font-semibold text-slate-800" title={sale.customerName}>
                                {sale.customerName}
                              </td>
                              <td className="max-w-[68px] truncate px-1 py-2.5 whitespace-nowrap font-mono text-[10px] text-slate-500" title={sale.customerCpf || "-"}>
                                {sale.customerCpf || "-"}
                              </td>
                              <td className="px-1 py-2.5 whitespace-nowrap">
                                {sale.payments.length > 1 ? (
                                  <span className="rounded-lg bg-indigo-50 px-1.5 py-0.5 text-[10px] font-bold text-indigo-700 ring-1 ring-indigo-200/70">
                                    Múltiplos ({sale.payments.length})
                                  </span>
                                ) : sale.payments[0] ? (
                                  <PaymentBadge method={sale.payments[0].method} />
                                ) : (
                                  "-"
                                )}
                              </td>
                              <td className="px-1 py-2.5 whitespace-nowrap text-right font-mono font-extrabold text-slate-900">
                                {brl(sale.netAmount)}
                              </td>
                              <td className="px-1 py-2.5 whitespace-nowrap">
                                {isCancelled ? (
                                  <span className="inline-flex items-center gap-1 rounded-full bg-rose-100 px-1.5 py-0.5 text-[10px] font-bold text-rose-700">
                                    <span className="h-1.5 w-1.5 rounded-full bg-rose-600" />
                                    Cancelada
                                  </span>
                                ) : (
                                  <span className="inline-flex items-center gap-1 rounded-full bg-emerald-100 px-1.5 py-0.5 text-[10px] font-bold text-emerald-700">
                                    <span className="h-1.5 w-1.5 rounded-full bg-emerald-600" />
                                    Concluída
                                  </span>
                                )}
                              </td>
                              <td className="max-w-[84px] truncate px-1 py-2.5 whitespace-nowrap" title={sale.operatorName}>
                                <span className="inline-flex items-center gap-1 font-semibold text-slate-700">
                                  <UserIcon className="h-3 w-3 shrink-0 text-violet-700" />
                                  <span className="truncate">{sale.operatorName}</span>
                                </span>
                              </td>
                              <td className="px-2 py-2.5 text-right whitespace-nowrap">
                                <div className="inline-flex items-center gap-0.5" onClick={(e) => e.stopPropagation()}>
                                  <button
                                    type="button"
                                    onClick={() => setSelectedSale(sale)}
                                    className="rounded-lg p-1 text-violet-700 hover:bg-violet-50"
                                    title="Ver detalhes"
                                  >
                                    <Eye className="h-3.5 w-3.5" />
                                  </button>
                                  <button
                                    type="button"
                                    onClick={() => setReceiptModalSale(buildReceiptFromHistory(sale))}
                                    className="rounded-lg p-1 text-violet-700 hover:bg-violet-50"
                                    title="Visualizar comprovante"
                                  >
                                    <Printer className="h-3.5 w-3.5" />
                                  </button>
                                  <button
                                    type="button"
                                    disabled={isCancelled}
                                    onClick={() => setCancelTargetSale(sale)}
                                    className="rounded-lg p-1 text-slate-500 hover:bg-rose-50 hover:text-rose-700 disabled:opacity-35"
                                    title={isCancelled ? "Venda cancelada" : "Cancelar venda"}
                                  >
                                    <MoreVertical className="h-3.5 w-3.5" />
                                  </button>
                                </div>
                              </td>
                            </tr>
                          );
                        })
                      )}
                    </tbody>
                  </table>
                </div>

                {/* Pagination Footer */}
                <div className="flex flex-wrap items-center justify-between gap-3 border-t border-slate-200 px-4 py-3 text-xs text-slate-600">
                  <div>
                    Mostrando{" "}
                    <span className="font-bold text-slate-900">
                      {historyData && historyData.totalCount > 0
                        ? (historyData.page - 1) * historyData.pageSize + 1
                        : 0}
                    </span>{" "}
                    a{" "}
                    <span className="font-bold text-slate-900">
                      {historyData
                        ? Math.min(historyData.page * historyData.pageSize, historyData.totalCount)
                        : 0}
                    </span>{" "}
                    de <span className="font-bold text-slate-900">{historyData?.totalCount ?? 0}</span> vendas
                  </div>
                  <div className="flex items-center gap-1">
                    <button
                      type="button"
                      disabled={(historyData?.page ?? 1) <= 1}
                      onClick={() => setHistoryPage(1)}
                      className="rounded-lg border border-slate-200 p-1.5 hover:bg-slate-100 disabled:opacity-40"
                    >
                      <ChevronsLeft className="h-3.5 w-3.5" />
                    </button>
                    <button
                      type="button"
                      disabled={(historyData?.page ?? 1) <= 1}
                      onClick={() => setHistoryPage((p) => Math.max(1, p - 1))}
                      className="rounded-lg border border-slate-200 p-1.5 hover:bg-slate-100 disabled:opacity-40"
                    >
                      <ChevronLeft className="h-3.5 w-3.5" />
                    </button>
                    {(() => {
                      const totalP = historyData?.totalPages ?? 1;
                      const curP = historyData?.page ?? 1;
                      const count = Math.min(5, totalP);
                      const startP = Math.max(1, Math.min(curP - 2, totalP - count + 1));
                      return Array.from({ length: count }, (_, idx) => {
                        const pNum = startP + idx;
                        const active = curP === pNum;
                        return (
                          <button
                            key={pNum}
                            type="button"
                            onClick={() => setHistoryPage(pNum)}
                            className={`h-7 min-w-[28px] rounded-lg px-2 font-bold ${
                              active
                                ? "bg-violet-700 text-white"
                                : "border border-slate-200 bg-white text-slate-700 hover:bg-slate-100"
                            }`}
                          >
                            {pNum}
                          </button>
                        );
                      });
                    })()}
                    <button
                      type="button"
                      disabled={(historyData?.page ?? 1) >= (historyData?.totalPages ?? 1)}
                      onClick={() => setHistoryPage((p) => Math.min(historyData?.totalPages ?? 1, p + 1))}
                      className="rounded-lg border border-slate-200 p-1.5 hover:bg-slate-100 disabled:opacity-40"
                    >
                      <ChevronRight className="h-3.5 w-3.5" />
                    </button>
                    <button
                      type="button"
                      disabled={(historyData?.page ?? 1) >= (historyData?.totalPages ?? 1)}
                      onClick={() => setHistoryPage(historyData?.totalPages ?? 1)}
                      className="rounded-lg border border-slate-200 p-1.5 hover:bg-slate-100 disabled:opacity-40"
                    >
                      <ChevronsRight className="h-3.5 w-3.5" />
                    </button>
                  </div>
                </div>
              </section>
            </div>

            {/* Right Column: Detalhes da Venda Panel matching screenshot */}
            <aside
              data-testid="pdv-history-details"
              className="overflow-hidden rounded-2xl border border-slate-200/90 bg-white shadow-sm"
            >
              <div className="flex items-center justify-between bg-gradient-to-r from-violet-800 to-purple-800 px-4 py-3 text-white">
                <div className="flex items-center gap-2 text-sm font-extrabold">
                  <ReceiptText className="h-4 w-4" />
                  Detalhes da Venda
                </div>
                {selectedSale && (
                  <button
                    type="button"
                    onClick={() => setSelectedSale(null)}
                    className="rounded p-0.5 text-violet-200 hover:bg-violet-700 hover:text-white"
                  >
                    <X className="h-4 w-4" />
                  </button>
                )}
              </div>

              {!selectedSale ? (
                <div className="p-8 text-center text-xs text-slate-500">
                  Clique em uma venda na tabela ao lado para visualizar os itens, pagamento e comprovante.
                </div>
              ) : (
                <div className="space-y-3.5 p-4 text-xs">
                  {/* Meta Header */}
                  <div className="grid grid-cols-12 gap-2 border-b border-slate-100 pb-3">
                    <div className="col-span-3">
                      <div className="text-[11px] text-slate-500">Venda Nº</div>
                      <div className="font-mono text-sm font-extrabold text-slate-900">
                        #{selectedSale.receiptNumber.replace(/^#+/, "")}
                      </div>
                    </div>
                    <div className="col-span-5">
                      <div className="text-[11px] text-slate-500">Data/Hora</div>
                      <div className="whitespace-nowrap font-semibold text-slate-800">
                        {new Date(selectedSale.settledAtUtc).toLocaleDateString("pt-BR")} -{" "}
                        {new Date(selectedSale.settledAtUtc).toLocaleTimeString("pt-BR", {
                          hour: "2-digit",
                          minute: "2-digit",
                        })}
                      </div>
                    </div>
                    <div className="col-span-4 min-w-0">
                      <div className="text-[11px] text-slate-500">Operador</div>
                      <div className="flex items-center gap-1 font-semibold text-slate-800">
                        <UserIcon className="h-3 w-3 shrink-0 text-violet-700" />
                        <span className="truncate">{selectedSale.operatorName}</span>
                      </div>
                    </div>
                  </div>

                  {/* Customer, CPF & Paid Badge Row */}
                  <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-slate-200/80 bg-slate-50/80 px-3 py-2.5">
                    <div>
                      <div className="text-[11px] text-slate-500">Cliente</div>
                      <div className="inline-flex items-center gap-1 font-bold text-slate-900">
                        <UserIcon className="h-3 w-3 text-violet-700" />
                        {selectedSale.customerName}
                      </div>
                    </div>
                    <div>
                      <div className="text-[11px] text-slate-500">CPF</div>
                      <div className="font-mono font-semibold text-slate-800">
                        {selectedSale.customerCpf || "-"}
                      </div>
                    </div>
                    <span
                      className={`inline-flex items-center gap-1.5 rounded-full px-2.5 py-0.5 text-[11px] font-bold ${
                        selectedSale.status === "Cancelled"
                          ? "bg-rose-100 text-rose-700"
                          : "bg-emerald-100 text-emerald-700"
                      }`}
                    >
                      <span
                        className={`h-1.5 w-1.5 rounded-full ${
                          selectedSale.status === "Cancelled" ? "bg-rose-600" : "bg-emerald-600"
                        }`}
                      />
                      {selectedSale.status === "Cancelled" ? "Cancelada" : "Pago"}
                    </span>
                  </div>

                  {/* Products Table with Thumbnails, Unit Price, Total */}
                  <div>
                    <div className="mb-2 flex items-center gap-1.5 font-extrabold text-slate-800">
                      <ShoppingCart className="h-3.5 w-3.5 text-violet-700" />
                      Produtos
                    </div>
                    {(() => {
                      const items = parseSnapshotItems(selectedSale.itemsSnapshotJson);
                      if (items.length === 0) {
                        return (
                          <div className="rounded-xl border border-dashed border-slate-200 p-3 text-center text-[11px] text-slate-500">
                            Venda sem detalhamento de itens armazenado.
                          </div>
                        );
                      }
                      return (
                        <div className="space-y-2 rounded-xl border border-slate-200/80 bg-white p-2.5">
                          <div className="grid grid-cols-12 text-[10px] font-bold text-slate-500">
                            <span className="col-span-6">Produto</span>
                            <span className="col-span-1 text-center">Qtd.</span>
                            <span className="col-span-2 text-right">Valor Unit.</span>
                            <span className="col-span-3 text-right">Valor Total</span>
                          </div>
                          {items.map((it) => {
                            const thumbUrl = resolveMediaUrl(it.imgSrc);
                            const unitVal = it.unitPrice > 0 ? it.unitPrice : it.quantity > 0 ? it.total / it.quantity : 0;
                            return (
                              <div
                                key={it.id}
                                className="grid grid-cols-12 items-center gap-1 border-t border-slate-100 pt-2"
                              >
                                <div className="col-span-6 flex items-center gap-2 min-w-0 pr-1">
                                  {thumbUrl ? (
                                    <img
                                      src={thumbUrl}
                                      alt={it.title}
                                      className="h-7 w-7 shrink-0 rounded-lg border border-slate-200 object-cover"
                                    />
                                  ) : (
                                    <div className="flex h-7 w-7 shrink-0 items-center justify-center rounded-lg bg-violet-100 text-violet-700">
                                      <Package className="h-3.5 w-3.5" />
                                    </div>
                                  )}
                                  <div className="min-w-0">
                                    <div className="truncate font-semibold text-slate-900">{it.title}</div>
                                    {it.detail && (
                                      <div className="truncate text-[10px] text-slate-500">{it.detail}</div>
                                    )}
                                  </div>
                                </div>
                                <div className="col-span-1 text-center font-mono text-slate-700">
                                  {it.quantity}
                                </div>
                                <div className="col-span-2 text-right font-mono text-[11px] text-slate-600">
                                  {brl(unitVal)}
                                </div>
                                <div className="col-span-3 text-right font-mono font-bold text-slate-900">
                                  {brl(it.total)}
                                </div>
                              </div>
                            );
                          })}
                        </div>
                      );
                    })()}
                  </div>

                  {/* Summary Totals */}
                  <div className="space-y-1.5 border-t border-slate-100 pt-3">
                    <div className="flex justify-between text-slate-700">
                      <span>Subtotal</span>
                      <span className="font-mono font-semibold">{brl(selectedSale.grossAmount)}</span>
                    </div>
                    <div className="flex justify-between text-slate-700">
                      <span>Desconto</span>
                      <span className="font-mono font-semibold text-emerald-700">
                        {brl(selectedSale.discountAmount)}
                      </span>
                    </div>
                    <div className="flex items-center justify-between rounded-xl bg-emerald-50/90 px-3 py-2.5">
                      <span className="text-sm font-extrabold text-emerald-950">Total da Venda</span>
                      <span className="font-mono text-xl font-black text-emerald-700">
                        {brl(selectedSale.netAmount)}
                      </span>
                    </div>
                  </div>

                  {/* Pagamento Section */}
                  <div className="space-y-2 border-t border-slate-100 pt-3">
                    <div className="flex items-center gap-1.5 font-extrabold text-slate-800">
                      <ShoppingCart className="h-3.5 w-3.5 text-violet-700" />
                      Pagamento
                    </div>
                    {selectedSale.payments.map((p, idx) => (
                      <div key={idx} className="flex items-center justify-between rounded-xl bg-slate-50 px-3 py-2">
                        <PaymentBadge method={p.method} />
                        <span className="font-mono font-extrabold text-slate-900">{brl(p.amount)}</span>
                        <span
                          className={`inline-flex items-center gap-1 rounded-full px-2.5 py-0.5 text-[10px] font-bold ${
                            selectedSale.status === "Cancelled"
                              ? "bg-rose-100 text-rose-700"
                              : "bg-emerald-100 text-emerald-700"
                          }`}
                        >
                          <span
                            className={`h-1.5 w-1.5 rounded-full ${
                              selectedSale.status === "Cancelled" ? "bg-rose-600" : "bg-emerald-600"
                            }`}
                          />
                          {selectedSale.status === "Cancelled" ? "Estornado" : "Pago"}
                        </span>
                      </div>
                    ))}
                    {selectedSale.cancellationReason && (
                      <p className="rounded-xl bg-rose-50 px-3 py-2 text-[11px] text-rose-700">
                        Motivo do cancelamento: {selectedSale.cancellationReason}
                      </p>
                    )}
                  </div>

                  {/* Action Buttons */}
                  <div className="flex flex-wrap xl:flex-nowrap gap-1.5 border-t border-slate-100 pt-3 text-[11px]">
                    <button
                      type="button"
                      onClick={() => {
                        const built = buildReceiptFromHistory(selectedSale);
                        setLastReceipt(built);
                        void tryPrintReceiptViaLocalAgentOrBrowser(built);
                      }}
                      className="inline-flex flex-1 whitespace-nowrap items-center justify-center gap-1 rounded-xl bg-violet-700 px-2.5 py-2 font-bold text-white shadow-xs hover:bg-violet-800"
                    >
                      <Printer className="h-3.5 w-3.5 shrink-0" /> Reimprimir
                    </button>
                    <button
                      type="button"
                      onClick={() => setReceiptModalSale(buildReceiptFromHistory(selectedSale))}
                      className="inline-flex flex-1 whitespace-nowrap items-center justify-center gap-1 rounded-xl border border-slate-300 bg-white px-2.5 py-2 font-bold text-slate-700 hover:bg-slate-50"
                    >
                      <Eye className="h-3.5 w-3.5 shrink-0" /> Comprovante
                    </button>
                    <button
                      type="button"
                      data-testid="pdv-history-cancel-btn"
                      disabled={selectedSale.status === "Cancelled"}
                      onClick={() => setCancelTargetSale(selectedSale)}
                      className="inline-flex flex-1 whitespace-nowrap items-center justify-center gap-1 rounded-xl border border-rose-200 bg-rose-50 px-2.5 py-2 font-bold text-rose-700 hover:bg-rose-100 disabled:opacity-40"
                    >
                      <Ban className="h-3.5 w-3.5 shrink-0" /> Cancelar Venda
                    </button>
                  </div>
                </div>
              )}
            </aside>
          </div>
        </div>
      )}

      {/* Visualizar Comprovante Modal (for History Tab) */}
      {receiptModalSale && (
        <div
          data-testid="pdv-history-receipt-modal"
          className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4 print:hidden"
        >
          <div className="w-full max-w-sm rounded-2xl bg-white p-5 shadow-xl">
            <div className="mb-3 flex items-center justify-between">
              <h3 className="text-sm font-extrabold text-slate-900">
                Comprovante · #{receiptModalSale.receiptNumber}
              </h3>
              <button
                type="button"
                onClick={() => setReceiptModalSale(null)}
                className="rounded-lg p-1 text-slate-500 hover:bg-slate-100"
              >
                <X className="h-4 w-4" />
              </button>
            </div>
            {renderThermalReceiptContent(receiptModalSale, [])}
            <div className="mt-4 flex gap-2">
              <button
                type="button"
                onClick={() => {
                  const targetReceipt = receiptModalSale;
                  setLastReceipt(targetReceipt);
                  setReceiptModalSale(null);
                  void tryPrintReceiptViaLocalAgentOrBrowser(targetReceipt);
                }}
                className="flex-1 rounded-xl bg-violet-700 py-2.5 text-xs font-bold text-white hover:bg-violet-800"
              >
                Imprimir Cupom
              </button>
              <button
                type="button"
                onClick={() => setReceiptModalSale(null)}
                className="rounded-xl border border-slate-300 px-4 py-2.5 text-xs font-bold text-slate-700 hover:bg-slate-50"
              >
                Fechar
              </button>
            </div>
          </div>
        </div>
      )}

      {/* Cancel Sale Confirmation Modal */}
      {cancelTargetSale && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4 print:hidden">
          <div className="w-full max-w-md rounded-2xl bg-white p-5 shadow-xl">
            <h3 className="text-base font-extrabold text-slate-900">
              Cancelar Venda #{cancelTargetSale.receiptNumber}
            </h3>
            <p className="mt-1 text-xs text-slate-600">
              O cancelamento estorna o valor ({brl(cancelTargetSale.netAmount)}) na sessão de caixa aberta e devolve automaticamente os itens ao estoque.
            </p>
            <label className="mt-3 block text-xs">
              <span className="mb-1 block font-bold text-slate-700">Motivo do Cancelamento</span>
              <input
                value={cancelReason}
                onChange={(e) => setCancelReason(e.target.value)}
                className="w-full rounded-lg border border-slate-300 px-3 py-2"
                placeholder="Ex: Erro de lançamento ou desistência"
              />
            </label>
            <div className="mt-4 flex justify-end gap-2">
              <button
                type="button"
                onClick={() => setCancelTargetSale(null)}
                className="rounded-xl border border-slate-300 px-4 py-2 text-xs font-bold text-slate-700 hover:bg-slate-50"
              >
                Voltar
              </button>
              <button
                type="button"
                data-testid="pdv-confirm-cancel-sale-btn"
                onClick={() => void handleConfirmCancelSale()}
                className="rounded-xl bg-rose-600 px-4 py-2 text-xs font-bold text-white hover:bg-rose-700"
              >
                Confirmar Cancelamento
              </button>
            </div>
          </div>
        </div>
      )}

      {/* Gerenciamento de Movimentação de Caixa Modal (Image 3) */}
      {cashModalOpen && activeSession && (
        <div
          data-testid="pdv-cash-modal"
          className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4 backdrop-blur-xs print:hidden"
        >
          <div className="w-full max-w-2xl overflow-hidden rounded-2xl bg-white shadow-2xl">
            <div className="flex items-center justify-between border-b border-slate-200 bg-slate-50 px-5 py-4">
              <div className="flex items-center gap-2.5">
                <div className="flex h-9 w-9 items-center justify-center rounded-xl bg-[#2E1065] text-white">
                  <Wallet className="h-4 w-4" />
                </div>
                <div>
                  <h3 className="text-sm font-extrabold text-slate-900">
                    Gerenciamento de Movimentação de Caixa ({activeSession.terminalCode})
                  </h3>
                  <p className="text-[11px] text-slate-500">
                    Aberto em {new Date(activeSession.openedAtUtc).toLocaleString("pt-BR")}
                  </p>
                </div>
              </div>
              <button
                type="button"
                aria-label="Fechar modal de caixa"
                onClick={() => setCashModalOpen(false)}
                className="rounded-lg p-1.5 text-slate-500 transition hover:bg-slate-200/70 hover:text-slate-900"
              >
                <X className="h-4 w-4" />
              </button>
            </div>

            {/* Modal Sub-tabs */}
            <div className="flex flex-wrap border-b border-slate-200 bg-white px-5 pt-2 text-xs">
              {(
                [
                  { id: "resumo", label: "Resumo do Caixa" },
                  { id: "supply", label: "Suprimento" },
                  { id: "change", label: "Fundo de Troco" },
                  { id: "withdrawal", label: "Sangria" },
                  { id: "close", label: "Fechar Caixa | Conferir" },
                ] as const
              ).map((t) => (
                <button
                  key={t.id}
                  type="button"
                  data-testid={`pdv-cash-tab-${t.id}`}
                  onClick={() => {
                    setCashModalTab(t.id);
                    if (t.id === "change") setMovementReason("Fundo de Troco");
                    else if (t.id === "supply") setMovementReason("Suprimento / Reforço de caixa");
                    else if (t.id === "withdrawal") setMovementReason("Sangria de caixa");
                  }}
                  className={`border-b-2 px-3.5 py-2.5 font-bold transition ${
                    cashModalTab === t.id
                      ? "border-[#2E1065] text-[#2E1065]"
                      : "border-transparent text-slate-500 hover:text-slate-800"
                  }`}
                >
                  {t.label}
                </button>
              ))}
            </div>

            <div className="p-5">
              {cashModalTab === "resumo" && (
                <div className="space-y-4">
                  <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
                    <div className="rounded-xl border border-slate-200 bg-slate-50 p-3">
                      <div className="text-[11px] font-semibold text-slate-500">Saldo Inicial</div>
                      <div className="mt-1 font-mono text-sm font-extrabold text-slate-900">
                        {brl(activeSession.openingBalance)}
                      </div>
                    </div>
                    <div className="rounded-xl border border-emerald-200 bg-emerald-50/70 p-3">
                      <div className="text-[11px] font-semibold text-emerald-700">Entradas</div>
                      <div className="mt-1 font-mono text-sm font-extrabold text-emerald-800">
                        {brl(activeSession.totalInflows ?? 0)}
                      </div>
                    </div>
                    <div className="rounded-xl border border-rose-200 bg-rose-50/70 p-3">
                      <div className="text-[11px] font-semibold text-rose-700">Sangrias</div>
                      <div className="mt-1 font-mono text-sm font-extrabold text-rose-700">
                        {brl(activeSession.totalWithdrawals ?? 0)}
                      </div>
                    </div>
                    <div className="rounded-xl border border-violet-200 bg-violet-50 p-3">
                      <div className="text-[11px] font-semibold text-violet-800">Saldo Atual em Caixa</div>
                      <div className="mt-1 font-mono text-sm font-extrabold text-violet-950">
                        {brl(activeSession.expectedCashBalance)}
                      </div>
                    </div>
                  </div>

                  <div>
                    <div className="mb-2 flex items-center justify-between text-xs">
                      <span className="font-extrabold text-slate-800">Movimentos da Sessão</span>
                      <span className="text-[11px] text-slate-500">
                        {activeSession.movements?.length ?? activeSession.movementsCount} lançamento(s)
                      </span>
                    </div>
                    <div className="max-h-60 overflow-y-auto rounded-xl border border-slate-200">
                      <table className="w-full text-left text-xs">
                        <thead className="sticky top-0 bg-slate-50 text-[11px] font-bold text-slate-600">
                          <tr className="border-b border-slate-200">
                            <th className="px-3 py-2.5">Tipo de Movimento</th>
                            <th className="px-3 py-2.5 text-right">Valor (R$)</th>
                            <th className="px-3 py-2.5">Hora</th>
                            <th className="px-3 py-2.5">Responsável</th>
                          </tr>
                        </thead>
                        <tbody className="divide-y divide-slate-100">
                          {activeSession.movements && activeSession.movements.length > 0 ? (
                            activeSession.movements.map((mv) => (
                              <tr key={mv.id} className="hover:bg-slate-50/70">
                                <td className="px-3 py-2">
                                  <div className="font-bold text-slate-900">{mv.typeLabel}</div>
                                  {mv.reason && (
                                    <div className="truncate text-[10px] text-slate-500">{mv.reason}</div>
                                  )}
                                </td>
                                <td
                                  className={`px-3 py-2 text-right font-mono font-bold ${
                                    mv.signedAmount < 0 ? "text-rose-600" : "text-emerald-700"
                                  }`}
                                >
                                  {mv.signedAmount < 0 ? "-" : ""}
                                  {brl(Math.abs(mv.signedAmount))}
                                </td>
                                <td className="px-3 py-2 font-mono text-slate-600">
                                  {new Date(mv.occurredAtUtc).toLocaleTimeString("pt-BR", {
                                    hour: "2-digit",
                                    minute: "2-digit",
                                  })}
                                </td>
                                <td className="px-3 py-2 font-medium text-slate-700">{mv.actorName}</td>
                              </tr>
                            ))
                          ) : (
                            <tr>
                              <td colSpan={4} className="px-3 py-6 text-center text-xs text-slate-500">
                                Nenhuma movimentação registrada ainda nesta sessão.
                              </td>
                            </tr>
                          )}
                        </tbody>
                      </table>
                    </div>
                  </div>

                  <div className="flex flex-wrap justify-between gap-2 border-t border-slate-100 pt-3">
                    <div className="flex gap-2">
                      <button
                        type="button"
                        onClick={() => {
                          setMovementReason("Suprimento / Reforço de caixa");
                          setCashModalTab("supply");
                        }}
                        className="rounded-xl border border-emerald-600 bg-emerald-50 px-3 py-2 text-xs font-bold text-emerald-700 hover:bg-emerald-100"
                      >
                        + Suprimento
                      </button>
                      <button
                        type="button"
                        onClick={() => {
                          setMovementReason("Sangria de caixa");
                          setCashModalTab("withdrawal");
                        }}
                        className="rounded-xl border border-rose-500 bg-rose-50 px-3 py-2 text-xs font-bold text-rose-700 hover:bg-rose-100"
                      >
                        - Sangria
                      </button>
                    </div>
                    <button
                      type="button"
                      onClick={() => setCashModalTab("close")}
                      className="rounded-xl bg-[#2E1065] px-5 py-2 text-xs font-extrabold text-white hover:bg-violet-900"
                    >
                      Gerenciar / Fechar Caixa
                    </button>
                  </div>
                </div>
              )}

              {(cashModalTab === "supply" || cashModalTab === "change" || cashModalTab === "withdrawal") && (
                <div className="space-y-4 text-xs">
                  <div className="rounded-xl border border-slate-200 bg-slate-50 p-3 text-slate-700">
                    {cashModalTab === "supply" &&
                      "Suprimento adiciona dinheiro manualmente na gaveta (aumenta o saldo em dinheiro esperado)."}
                    {cashModalTab === "change" &&
                      "Fundo de Troco reforça a gaveta com cédulas/moedas para troco no atendimento."}
                    {cashModalTab === "withdrawal" &&
                      "Sangria registra retirada em dinheiro da gaveta (pagamento de fornecedor, depósito ou alívio de gaveta)."}
                  </div>
                  <div className="grid gap-3 sm:grid-cols-2">
                    <label className="block">
                      <span className="mb-1 block font-bold text-slate-700">Valor (R$)</span>
                      <input
                        data-testid="pdv-cash-modal-amount"
                        value={movementAmount}
                        onChange={(e) => setMovementAmount(e.target.value)}
                        placeholder="50.00"
                        className="w-full rounded-xl border border-slate-300 px-3 py-2.5 font-mono text-sm font-bold"
                      />
                    </label>
                    <label className="block">
                      <span className="mb-1 block font-bold text-slate-700">Motivo / Descrição</span>
                      <input
                        data-testid="pdv-cash-modal-reason"
                        value={movementReason}
                        onChange={(e) => setMovementReason(e.target.value)}
                        placeholder="Informe o motivo"
                        className="w-full rounded-xl border border-slate-300 px-3 py-2.5 text-xs"
                      />
                    </label>
                  </div>
                  <div className="flex justify-end gap-2 pt-2">
                    <button
                      type="button"
                      onClick={() => setCashModalTab("resumo")}
                      className="rounded-xl border border-slate-300 px-4 py-2.5 font-bold text-slate-700 hover:bg-slate-50"
                    >
                      Voltar ao Resumo
                    </button>
                    <button
                      type="button"
                      data-testid="pdv-cash-modal-submit"
                      onClick={() =>
                        void handleCashMovement(
                          cashModalTab === "withdrawal" ? "withdrawal" : "supply",
                          cashModalTab === "change" && !movementReason.toLowerCase().includes("troco")
                            ? `Fundo de Troco - ${movementReason}`
                            : movementReason
                        )
                      }
                      className={`rounded-xl px-5 py-2.5 font-extrabold text-white shadow-sm ${
                        cashModalTab === "withdrawal"
                          ? "bg-rose-600 hover:bg-rose-700"
                          : "bg-emerald-700 hover:bg-emerald-800"
                      }`}
                    >
                      {cashModalTab === "withdrawal"
                        ? "- Registrar Sangria"
                        : cashModalTab === "change"
                          ? "+ Registrar Fundo de Troco"
                          : "+ Registrar Suprimento"}
                    </button>
                  </div>
                </div>
              )}

              {cashModalTab === "close" && (
                <div className="space-y-4 text-xs">
                  <div className="grid grid-cols-2 gap-3">
                    <div className="rounded-xl border border-slate-200 bg-slate-50 p-3">
                      <div className="text-[11px] font-semibold text-slate-500">Saldo Esperado em Dinheiro</div>
                      <div className="mt-1 font-mono text-base font-extrabold text-slate-900">
                        {brl(activeSession.expectedCashBalance)}
                      </div>
                    </div>
                    <div className="rounded-xl border border-violet-200 bg-violet-50 p-3">
                      <div className="text-[11px] font-semibold text-violet-700">Diferença Estimada</div>
                      {(() => {
                        const counted = Number(closeCountedCash.replace(",", ".")) || 0;
                        const diff = Number((counted - activeSession.expectedCashBalance).toFixed(2));
                        return (
                          <div
                            className={`mt-1 font-mono text-base font-extrabold ${
                              Math.abs(diff) < 0.01 ? "text-emerald-700" : "text-rose-700"
                            }`}
                          >
                            {brl(diff)}
                          </div>
                        );
                      })()}
                    </div>
                  </div>
                  <div className="grid gap-3 sm:grid-cols-2">
                    <label className="block">
                      <span className="mb-1 block font-bold text-slate-700">Dinheiro Contado na Gaveta (R$)</span>
                      <input
                        data-testid="pdv-cash-close-counted"
                        value={closeCountedCash}
                        onChange={(e) => setCloseCountedCash(e.target.value)}
                        className="w-full rounded-xl border border-slate-300 px-3 py-2.5 font-mono text-sm font-bold"
                      />
                    </label>
                    <label className="block">
                      <span className="mb-1 block font-bold text-slate-700">Observações de Fechamento</span>
                      <input
                        value={closeNotes}
                        onChange={(e) => setCloseNotes(e.target.value)}
                        className="w-full rounded-xl border border-slate-300 px-3 py-2.5 text-xs"
                      />
                    </label>
                  </div>
                  <div className="flex justify-end gap-2 pt-2">
                    <button
                      type="button"
                      onClick={() => setCashModalTab("resumo")}
                      className="rounded-xl border border-slate-300 px-4 py-2.5 font-bold text-slate-700 hover:bg-slate-50"
                    >
                      Voltar
                    </button>
                    <button
                      type="button"
                      data-testid="pdv-cash-close-submit"
                      onClick={() => void handleCloseSession()}
                      className="rounded-xl bg-[#2E1065] px-5 py-2.5 font-extrabold text-white shadow-sm hover:bg-violet-900"
                    >
                      Fechar Caixa | Conferir
                    </button>
                  </div>
                </div>
              )}
            </div>
          </div>
        </div>
      )}
    </StoreBrandShell>
  );
}
