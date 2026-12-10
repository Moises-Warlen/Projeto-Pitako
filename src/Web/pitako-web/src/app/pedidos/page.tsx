"use client";

import {
  Activity,
  BellRing,
  Calendar,
  Check,
  CheckCheck,
  ChefHat,
  ClipboardCheck,
  ClipboardList,
  Clock,
  CreditCard,
  Filter,
  LayoutGrid,
  List,
  MapPin,
  Minimize2,
  Plus,
  Printer,
  Radio,
  RefreshCw,
  Truck,
  Tv,
  Volume2,
  VolumeX,
  XCircle
} from "lucide-react";
import Link from "next/link";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { DetachableDragTrigger } from "@/components/DetachableDragTrigger";
import { StoreBrandShell } from "@/components/StoreBrandShell";
import { StorePageHeader } from "@/components/StorePageHeader";
import {
  CourierDto,
  CourierUserOption,
  DeliveryOccurrenceDto,
  DeliveryRoutesModal,
  DispatchRunDto,
  PedidoOrderItem,
  TransferLogDto,
} from "@/components/pedidos/DeliveryRoutesModal";
import { ThermalComandaModal } from "@/components/pedidos/ThermalComandaModal";
import { apiFetch, loadSession, saveSession, toLocalDateInputValue } from "@/lib/api";
import { ALL_STORE_SPECIAL_FEATURE_CODES } from "@/lib/permissionsCatalog";
import {
  broadcastOrdersReceivedCount,
  getOrderAlarmMuted,
  setOrderAlarmMuted,
  stopContinuousOrderRing,
  subscribeOrderAlarmMute
} from "@/lib/soundAlerts";
import { usePitakoRealtime } from "@/lib/usePitakoRealtime";

interface FullOrderDto extends PedidoOrderItem {
  customerOrderCount?: number;
  customerPreviousOrdersCount?: number;
  itemsSubtotal: number;
  itemsDiscount: number;
  completedAtUtc?: string | null;
  cancelledAtUtc?: string | null;
  cancellationReason?: string | null;
  items: Array<{
    id: string;
    itemTitle: string;
    customizationSummaryText: string;
    quantity: number;
    lineSubtotal: number;
    customerNotes?: string | null;
  }>;
}

interface DeliveryPolicyCoords {
  originLatitude: number;
  originLongitude: number;
}

interface StoreMetaDto {
  tradeName?: string;
  legalName?: string;
  address?: string;
  slug?: string;
}

const SEVEN_COLUMNS = [
  {
    code: 1,
    key: "received",
    label: "Novos Pedidos",
    accent: "border-t-rose-500",
    headerBg: "bg-rose-50/75",
    iconBg: "bg-rose-600 text-white",
    badgeBg: "bg-rose-100 text-rose-700",
    haloBg: "bg-rose-100/80 text-rose-600",
    barColor: "bg-rose-500",
  },
  {
    code: 2,
    key: "accepted",
    label: "Aceitos",
    accent: "border-t-blue-500",
    headerBg: "bg-blue-50/75",
    iconBg: "bg-blue-600 text-white",
    badgeBg: "bg-blue-100 text-blue-700",
    haloBg: "bg-blue-100/80 text-blue-600",
    barColor: "bg-blue-500",
  },
  {
    code: 3,
    key: "preparing",
    label: "Em Preparo",
    accent: "border-t-violet-500",
    headerBg: "bg-violet-50/75",
    iconBg: "bg-violet-600 text-white",
    badgeBg: "bg-violet-100 text-violet-700",
    haloBg: "bg-violet-100/80 text-violet-600",
    barColor: "bg-violet-500",
  },
  {
    code: 4,
    key: "ready",
    label: "Prontos",
    accent: "border-t-emerald-500",
    headerBg: "bg-emerald-50/75",
    iconBg: "bg-emerald-600 text-white",
    badgeBg: "bg-emerald-100 text-emerald-700",
    haloBg: "bg-emerald-100/80 text-emerald-600",
    barColor: "bg-emerald-500",
  },
  {
    code: 5,
    key: "dispatched",
    label: "Em Entrega",
    accent: "border-t-indigo-500",
    headerBg: "bg-indigo-50/75",
    iconBg: "bg-indigo-600 text-white",
    badgeBg: "bg-indigo-100 text-indigo-700",
    haloBg: "bg-indigo-100/80 text-indigo-600",
    barColor: "bg-indigo-500",
  },
  {
    code: 6,
    key: "completed",
    label: "Concluídos",
    accent: "border-t-slate-600",
    headerBg: "bg-slate-100/80",
    iconBg: "bg-slate-700 text-white",
    badgeBg: "bg-slate-200 text-slate-700",
    haloBg: "bg-slate-200/70 text-slate-600",
    barColor: "bg-slate-500",
  },
  {
    code: 7,
    key: "cancelled",
    label: "Cancelados",
    accent: "border-t-amber-500",
    headerBg: "bg-amber-50/75",
    iconBg: "bg-amber-600 text-white",
    badgeBg: "bg-amber-100 text-amber-800",
    haloBg: "bg-amber-100/80 text-amber-600",
    barColor: "bg-amber-500",
  },
];

function renderColumnHeaderIcon(code: number) {
  switch (code) {
    case 1:
      return <Plus className="h-3.5 w-3.5" />;
    case 2:
    case 4:
      return <Check className="h-3.5 w-3.5" />;
    case 3:
      return <ChefHat className="h-3.5 w-3.5" />;
    case 5:
      return <Truck className="h-3.5 w-3.5" />;
    case 6:
      return <CheckCheck className="h-3.5 w-3.5" />;
    default:
      return <XCircle className="h-3.5 w-3.5" />;
  }
}

function renderColumnEmptyIcon(code: number) {
  switch (code) {
    case 1:
      return <ClipboardList className="h-8 w-8" />;
    case 3:
      return <ChefHat className="h-8 w-8" />;
    case 5:
      return <Truck className="h-8 w-8" />;
    default:
      return <ClipboardCheck className="h-8 w-8" />;
  }
}

function brl(val: number): string {
  return val.toLocaleString("pt-BR", { style: "currency", currency: "BRL" });
}

function isTotemOrder(o: PedidoOrderItem): boolean {
  return o.channel === "SelfServiceTotem" || o.sourceKey === "totem";
}

function formatOrderFulfillmentBadge(o: PedidoOrderItem): { label: string; className: string } {
  const modeLow = (o.fulfillmentMode || "").toLowerCase();
  const isDelivery = o.fulfillmentModeCode === 1 || modeLow === "delivery";
  const isPickup = o.fulfillmentModeCode === 2 || modeLow === "counterpickup";

  if (isDelivery) {
    return { label: "Delivery", className: "bg-slate-100 text-slate-700" };
  }
  if (isTotemOrder(o) || o.channel === "PdvCounter") {
    return isPickup
      ? { label: "🛍️ PARA VIAGEM", className: "border border-amber-400 bg-amber-100 text-amber-950 font-extrabold" }
      : { label: "🍽️ Consumir no Local", className: "border border-emerald-300 bg-emerald-100 text-emerald-950 font-extrabold" };
  }
  if (isPickup) {
    return { label: "🛍️ PARA VIAGEM", className: "border border-amber-400 bg-amber-100 text-amber-950 font-extrabold" };
  }
  if (o.channel === "QrCodeTable" || o.channel === "TableWaiter") {
    return { label: "Mesa / Salão", className: "bg-violet-50 text-violet-900" };
  }
  return { label: "Consumir no Local", className: "bg-emerald-50 text-emerald-900" };
}

function originBadgeClasses(category?: string): string {
  const low = (category || "").toLowerCase();
  if (low.includes("ifood")) return "border-red-200 bg-red-100 text-red-800";
  if (low.includes("99")) return "border-amber-300 bg-amber-100 text-amber-950";
  if (low.includes("menudino")) return "border-indigo-200 bg-indigo-100 text-indigo-800";
  if (low.includes("whatsapp")) return "border-emerald-200 bg-emerald-100 text-emerald-800";
  if (low.includes("cardápio") || low.includes("delivery") || low.includes("own")) {
    return "border-sky-200 bg-sky-100 text-sky-800";
  }
  if (low.includes("totem") || low.includes("mesa") || low.includes("salão")) {
    return "border-violet-200 bg-violet-100 text-violet-800";
  }
  return "border-slate-200 bg-slate-100 text-slate-700";
}

export default function OrdersKanbanPage() {
  const [token, setToken] = useState<string>("");
  const [orders, setOrders] = useState<FullOrderDto[]>([]);
  const [couriers, setCouriers] = useState<CourierDto[]>([]);
  const [recentRuns, setRecentRuns] = useState<DispatchRunDto[]>([]);
  const [activeOrderIds, setActiveOrderIds] = useState<string[]>([]);
  const [courierUsers, setCourierUsers] = useState<CourierUserOption[]>([]);
  const [transferLogs, setTransferLogs] = useState<TransferLogDto[]>([]);
  const [occurrences, setOccurrences] = useState<DeliveryOccurrenceDto[]>([]);
  const [originCoords, setOriginCoords] = useState<DeliveryPolicyCoords>({
    originLatitude: -20.5386,
    originLongitude: -47.4008,
  });
  const [storeMeta, setStoreMeta] = useState<StoreMetaDto>({
    tradeName: "Loja PITAKO",
    address: "Centro — Ponto de Partida",
  });

  // View mode & filters (aligned with reference screenshots)
  const [viewMode, setViewMode] = useState<"LIVE4" | "ALL7">("LIVE4");
  const [tvMode, setTvMode] = useState<"OFF" | "KDS" | "SENHAS">("OFF");
  const [nowMs, setNowMs] = useState<number>(() => Date.now());
  const [statusFilter, setStatusFilter] = useState<string>("ALL");
  const [sourceFilter, setSourceFilter] = useState<string>("ALL");
  const [dateFilter, setDateFilter] = useState<"ALL" | "TODAY" | "7D" | "30D">("ALL");
  const [paymentFilter, setPaymentFilter] = useState<
    "ALL" | "PIX" | "CASH" | "CARD" | "CONFIRMED" | "COD" | "PENDING"
  >("ALL");

  const [routesOpen, setRoutesOpen] = useState(false);
  const [isDetached, setIsDetached] = useState(false);
  const [allowedFeatures, setAllowedFeatures] = useState<string[] | null>(null);
  const [isAdminUser, setIsAdminUser] = useState(false);
  const [cancelModalOrder, setCancelModalOrder] = useState<FullOrderDto | null>(null);
  const [cancelReasonText, setCancelReasonText] = useState("");
  const [cancellingOrder, setCancellingOrder] = useState(false);
  const [printState, setPrintState] = useState<{ orderId: string; width: 58 | 80; printerId?: string } | null>(null);
  const [printers, setPrinters] = useState<Array<{ id: string; displayName: string; sector: string; paperWidthMm: number }>>([]);
  const [colPrinterMap, setColPrinterMap] = useState<Record<string, string>>({});
  const [alarmMuted, setAlarmMuted] = useState(false);
  const [autoAcceptKanban, setAutoAcceptKanban] = useState(false);
  const [autoAcceptTarget, setAutoAcceptTarget] = useState<"Accepted" | "InPreparation">("Accepted");
  const [autoAcceptSaving, setAutoAcceptSaving] = useState(false);
  const [msg, setMsg] = useState<{ type: "ok" | "err" | "info"; text: string } | null>(null);
  const [loading, setLoading] = useState(true);
  const [colPageMap, setColPageMap] = useState<Record<number, number>>({});
  const hasLoadedOnceRef = useRef(false);
  const loadInFlightRef = useRef(false);

  const KANBAN_PAGE_SIZE = 4;

  useEffect(() => {
    if (typeof window === "undefined") return;
    try {
      const raw = window.localStorage.getItem("pitako_kanban_col_printers");
      if (raw) setColPrinterMap(JSON.parse(raw) as Record<string, string>);
    } catch {
      // ignore invalid saved printer map
    }
  }, []);

  function updateColPrinter(colKey: string, printerId: string) {
    setColPrinterMap((prev) => {
      const next = { ...prev, [colKey]: printerId };
      if (!printerId) delete next[colKey];
      if (typeof window !== "undefined") {
        window.localStorage.setItem("pitako_kanban_col_printers", JSON.stringify(next));
      }
      return next;
    });
  }

  useEffect(() => {
    setColPageMap({});
  }, [sourceFilter, statusFilter, dateFilter, paymentFilter, viewMode]);

  const loadBoardData = useCallback(async () => {
    const session = loadSession();
    if (!session || session.scope !== "Establishment") {
      setToken("");
      setLoading(false);
      setMsg({
        type: "info",
        text: "Faça login em /login com usuário da loja para acompanhar pedidos, confirmar pagamentos e gerar rotas.",
      });
      return;
    }

    if (loadInFlightRef.current) return;
    loadInFlightRef.current = true;

    try {
      setToken(session.accessToken);
      if (session.storeSlug) {
        setStoreMeta((prev) => (prev.slug ? prev : { ...prev, slug: session.storeSlug }));
      }
      if (!hasLoadedOnceRef.current) {
        setLoading(true);
      }

      const [ordersRes, couriersRes, policyRes, brandRes, meRes, printersRes] = await Promise.all([
        apiFetch<FullOrderDto[]>("/api/v1/orders/all", {}, session.accessToken),
        apiFetch<{
          storeSlug?: string;
          storeName?: string;
          couriers: CourierDto[];
          recentRuns?: DispatchRunDto[];
          activeOrderIds?: string[];
          courierUsers?: CourierUserOption[];
          transferLogs?: TransferLogDto[];
          occurrences?: DeliveryOccurrenceDto[];
        }>("/api/v1/delivery/couriers", {}, session.accessToken),
        apiFetch<DeliveryPolicyCoords | null>("/api/v1/delivery/policy", {}, session.accessToken),
        apiFetch<StoreMetaDto>("/api/v1/store/branding", {}, session.accessToken),
        apiFetch<{ storeSlug?: string; storeTradeName?: string }>("/api/v1/auth/me", {}, session.accessToken),
        apiFetch<{ printers?: Array<{ id: string; displayName: string; sector: string; paperWidthMm: number }> }>("/api/v1/printing/printers", {}, session.accessToken),
      ]);

      if (printersRes.ok && printersRes.data?.printers) {
        setPrinters(printersRes.data.printers);
      }

      if (ordersRes.ok && ordersRes.data) {
        setOrders(ordersRes.data);
        broadcastOrdersReceivedCount(ordersRes.data.filter((o) => o.statusCode === 1 && !o.awaitingOnlinePayment).length);
        setMsg((prev) => (prev?.type === "err" ? null : prev));
      } else if (!hasLoadedOnceRef.current) {
        setMsg({ type: "err", text: ordersRes.errorMessage || "Erro ao carregar pedidos." });
      }

      if (couriersRes.ok && couriersRes.data?.couriers) {
        setCouriers(couriersRes.data.couriers);
        setRecentRuns(couriersRes.data.recentRuns ?? []);
        setActiveOrderIds(couriersRes.data.activeOrderIds ?? []);
        setCourierUsers(couriersRes.data.courierUsers ?? []);
        setTransferLogs(couriersRes.data.transferLogs ?? []);
        setOccurrences(couriersRes.data.occurrences ?? []);
      }
      if (policyRes.ok && policyRes.data) {
        setOriginCoords({
          originLatitude: policyRes.data.originLatitude,
          originLongitude: policyRes.data.originLongitude,
        });
      }
      const resolvedSlug = (
        brandRes.data?.slug ||
        couriersRes.data?.storeSlug ||
        meRes.data?.storeSlug ||
        session.storeSlug ||
        ""
      ).trim();
      const resolvedTradeName = (
        brandRes.data?.tradeName ||
        brandRes.data?.legalName ||
        couriersRes.data?.storeName ||
        meRes.data?.storeTradeName ||
        "Loja"
      ).trim();
      if (resolvedSlug && resolvedSlug !== session.storeSlug) {
        saveSession({ ...session, storeSlug: resolvedSlug });
      }
      setStoreMeta((prev) => {
        const nextAddress = brandRes.data?.address || "Endereço da Loja";
        if (prev.tradeName === resolvedTradeName && prev.address === nextAddress && prev.slug === resolvedSlug) {
          return prev;
        }
        return { tradeName: resolvedTradeName, address: nextAddress, slug: resolvedSlug };
      });
    } finally {
      hasLoadedOnceRef.current = true;
      loadInFlightRef.current = false;
      setLoading(false);
    }
  }, []);

  const realtimeState = usePitakoRealtime(token || null, {
    onOrderUpdated: () => {
      void loadBoardData();
    },
    onCourierGpsUpdated: () => {
      if (routesOpen) void loadBoardData();
    }
  });

  const canFeature = useCallback(
    (code: string) => isAdminUser || allowedFeatures === null || allowedFeatures.includes(code),
    [isAdminUser, allowedFeatures]
  );

  useEffect(() => {
    if (typeof window === "undefined") return;
    const sp = new URLSearchParams(window.location.search);
    if (sp.get("tv") === "senhas") setTvMode("SENHAS");
    if (sp.get("routes") === "1") setRoutesOpen(true);
    if (sp.get("detached") === "1") setIsDetached(true);
  }, []);

  useEffect(() => {
    if (!token) return;
    let active = true;
    void apiFetch<{ establishmentRole?: number | string; effectiveFeatures?: string[] }>(
      "/api/v1/auth/me",
      {},
      token
    ).then((res) => {
      if (!active || !res.ok || !res.data) return;
      const role = res.data.establishmentRole;
      const admin = role === 1 || String(role ?? "").toLowerCase() === "administrator";
      setIsAdminUser(admin);
      if (Array.isArray(res.data.effectiveFeatures)) {
        setAllowedFeatures(res.data.effectiveFeatures);
      } else if (admin) {
        setAllowedFeatures(ALL_STORE_SPECIAL_FEATURE_CODES);
      }
    });
    void apiFetch<{
      autoAcceptKanbanOrders: boolean;
      autoAcceptIncludeMarketplaces: boolean;
      autoAcceptTargetStatus: string;
    }>("/api/v1/orders/auto-accept-setting", {}, token).then((aaRes) => {
      if (!active || !aaRes.ok || !aaRes.data) return;
      setAutoAcceptKanban(Boolean(aaRes.data.autoAcceptKanbanOrders));
      setAutoAcceptTarget(aaRes.data.autoAcceptTargetStatus === "InPreparation" ? "InPreparation" : "Accepted");
    });
    return () => {
      active = false;
    };
  }, [token]);

  useEffect(() => {
    if (allowedFeatures === null || isAdminUser) return;
    if (!allowedFeatures.includes("nav:pedidos") && allowedFeatures.includes("nav:painel_senhas_tv")) {
      setTvMode("SENHAS");
    }
    const allow4 = allowedFeatures.includes("orders:view_live4");
    const allow7 = allowedFeatures.includes("orders:view_all7");
    if (viewMode === "LIVE4" && !allow4 && allow7) setViewMode("ALL7");
    else if (viewMode === "ALL7" && !allow7 && allow4) setViewMode("LIVE4");
  }, [allowedFeatures, isAdminUser, viewMode]);

  useEffect(() => {
    setAlarmMuted(getOrderAlarmMuted());
    return subscribeOrderAlarmMute(setAlarmMuted);
  }, []);

  useEffect(() => {
    void loadBoardData();
  }, [loadBoardData]);

  useEffect(() => {
    const pollMs = realtimeState === "connected" ? 15000 : 4000;
    const id = setInterval(() => void loadBoardData(), pollMs);
    return () => clearInterval(id);
  }, [loadBoardData, realtimeState]);

  useEffect(() => {
    const id = setInterval(() => setNowMs(Date.now()), 30000);
    return () => clearInterval(id);
  }, []);

  useEffect(() => {
    function onKeyDown(ev: KeyboardEvent) {
      if (ev.key === "Escape" && tvMode !== "OFF") {
        setTvMode("OFF");
      }
    }
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [tvMode]);

  function enterOrExitTvMode(next: "OFF" | "KDS" | "SENHAS") {
    setTvMode(next);
    if (typeof document !== "undefined") {
      if (next !== "OFF" && !document.fullscreenElement) {
        document.documentElement.requestFullscreen?.().catch(() => {});
      } else if (next === "OFF" && document.fullscreenElement) {
        document.exitFullscreen?.().catch(() => {});
      }
    }
  }

  async function handleToggleKanbanAutoAccept(nextEnabled?: boolean, nextTarget?: "Accepted" | "InPreparation") {
    if (!token || autoAcceptSaving) return;
    const enabledVal = nextEnabled ?? !autoAcceptKanban;
    const targetVal = nextTarget ?? autoAcceptTarget;
    setAutoAcceptSaving(true);
    const res = await apiFetch<{
      autoAcceptKanbanOrders: boolean;
      autoAcceptTargetStatus: string;
    }>(
      "/api/v1/orders/auto-accept-setting",
      {
        method: "PUT",
        body: JSON.stringify({
          autoAcceptKanbanOrders: enabledVal,
          autoAcceptTargetStatus: targetVal,
        }),
      },
      token
    );
    setAutoAcceptSaving(false);
    if (res.ok && res.data) {
      setAutoAcceptKanban(Boolean(res.data.autoAcceptKanbanOrders));
      setAutoAcceptTarget(res.data.autoAcceptTargetStatus === "InPreparation" ? "InPreparation" : "Accepted");
      setMsg({
        type: "ok",
        text: res.data.autoAcceptKanbanOrders
          ? `Aceite Automático ATIVADO (novos pedidos irão direto para "${res.data.autoAcceptTargetStatus === "InPreparation" ? "Em Preparo" : "Aceitos"}").`
          : "Aceite Automático DESATIVADO (novos pedidos entrarão em Novos Pedidos).",
      });
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Sem permissão ou erro ao alterar Aceite Automático." });
    }
  }

  async function handleConfirmCancelOrder(e: React.FormEvent) {
    e.preventDefault();
    if (!cancelModalOrder || cancellingOrder) return;
    const cleanReason = cancelReasonText.trim();
    if (cleanReason.length < 3) {
      setMsg({ type: "err", text: "Informe o motivo do cancelamento (mínimo 3 caracteres)." });
      return;
    }
    setCancellingOrder(true);
    try {
      await handleTransitionStatus(cancelModalOrder.id, 7, cleanReason);
      const wasTable =
        cancelModalOrder.channel === "QrCodeTable" || cancelModalOrder.channel === "TableWaiter";
      setCancelModalOrder(null);
      setCancelReasonText("");
      if (wasTable) {
        setMsg({
          type: "ok",
          text: `Pedido #${cancelModalOrder.orderNumber.replace(/^#/, "")} cancelado e mesa liberada no Salão.`
        });
      }
    } finally {
      setCancellingOrder(false);
    }
  }

  useEffect(() => {
    if (!msg || !token) return;
    const t = setTimeout(() => setMsg(null), 2500);
    return () => clearTimeout(t);
  }, [msg, token]);

  const originSummary = useMemo(() => {
    const map = new Map<string, { key: string; label: string; category: string; count: number }>();
    for (const o of orders) {
      const key = o.sourceKey || o.channel || "other";
      const label = o.sourceLabel || o.channel || "Canal";
      const category = o.sourceCategory || label;
      const existing = map.get(key);
      if (existing) {
        existing.count += 1;
      } else {
        map.set(key, { key, label, category, count: 1 });
      }
    }
    return Array.from(map.values()).sort((a, b) => b.count - a.count || a.label.localeCompare(b.label));
  }, [orders]);

  const awaitingOnlinePaymentOrders = useMemo(
    () => orders.filter((o) => o.awaitingOnlinePayment && !o.isPaymentConfirmed && o.statusCode !== 7),
    [orders]
  );

  const filteredOrders = useMemo(() => {
    const now = Date.now();
    const todayStr = toLocalDateInputValue();

    return orders.filter((o) => {
      if (o.awaitingOnlinePayment && !o.isPaymentConfirmed && paymentFilter !== "PENDING") {
        return false;
      }

      if (statusFilter !== "ALL" && o.statusCode !== Number(statusFilter)) {
        return false;
      }

      if (sourceFilter !== "ALL") {
        const key = o.sourceKey || o.channel || "other";
        if (key !== sourceFilter) return false;
      }

      if (dateFilter !== "ALL") {
        const placedMs = new Date(o.placedAtUtc).getTime();
        if (dateFilter === "TODAY" && o.placedAtUtc.slice(0, 10) !== todayStr) return false;
        if (dateFilter === "7D" && now - placedMs > 7 * 86400_000) return false;
        if (dateFilter === "30D" && now - placedMs > 30 * 86400_000) return false;
      }

      const pm = (o.paymentMethod || "").toLowerCase();
      if (paymentFilter === "PIX" && !pm.includes("pix")) return false;
      if (paymentFilter === "CASH" && !pm.includes("dinheiro") && !pm.includes("troco") && !pm.includes("cash")) {
        return false;
      }
      if (
        paymentFilter === "CARD" &&
        !pm.includes("cart") &&
        !pm.includes("crédito") &&
        !pm.includes("débito") &&
        !pm.includes("card")
      ) {
        return false;
      }
      if (paymentFilter === "CONFIRMED" && !o.isPaymentConfirmed) return false;
      if (paymentFilter === "COD" && (o.isPaymentConfirmed || pm.includes("online"))) return false;
      if (paymentFilter === "PENDING" && o.isPaymentConfirmed) return false;

      return true;
    });
  }, [orders, statusFilter, sourceFilter, dateFilter, paymentFilter]);

  const visibleColumns = useMemo(() => {
    if (viewMode === "LIVE4") {
      return SEVEN_COLUMNS.filter((c) => c.code >= 1 && c.code <= 4);
    }
    return SEVEN_COLUMNS;
  }, [viewMode]);

  async function handleTransitionStatus(orderId: string, nextStatus: number, reason?: string) {
    if (!token) return;
    const res = await apiFetch(
      `/api/v1/orders/${orderId}/status`,
      {
        method: "POST",
        body: JSON.stringify({ nextStatus, reason: reason ?? null }),
      },
      token
    );
    if (res.ok) {
      const remainingReceived = orders.filter((o) => o.id !== orderId && o.statusCode === 1).length;
      setOrders((prev) => prev.map((o) => (o.id === orderId ? { ...o, statusCode: nextStatus } : o)));
      broadcastOrdersReceivedCount(remainingReceived);
      if (remainingReceived === 0) stopContinuousOrderRing();
      if (typeof window !== "undefined") window.dispatchEvent(new Event("pitako:refresh-alerts"));
      setMsg({ type: "ok", text: "Status do pedido atualizado no Kanban." });
      await loadBoardData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Não foi possível alterar o status." });
    }
  }

  async function handleConfirmPayment(order: FullOrderDto) {
    if (!token) return;
    const res = await apiFetch(
      `/api/v1/orders/${order.id}/confirm-payment`,
      {
        method: "POST",
        body: JSON.stringify({ notes: "Pagamento conferido pelo operador no Kanban" }),
      },
      token
    );
    if (res.ok) {
      setMsg({ type: "ok", text: `Pagamento confirmado para o pedido ${order.orderNumber}.` });
      await loadBoardData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Falha ao confirmar pagamento." });
    }
  }

  function nextStepFor(statusCode: number, fulfillmentMode: string): { next: number; label: string } | null {
    switch (statusCode) {
      case 1:
        return { next: 2, label: "Aceitar Pedido" };
      case 2:
        return { next: 3, label: "Enviar p/ Preparo" };
      case 3:
        return { next: 4, label: "Marcar Pronto" };
      case 4:
        return fulfillmentMode === "Delivery"
          ? { next: 5, label: "Despachar Entrega" }
          : { next: 6, label: "Entregar / Concluir" };
      case 5:
        return { next: 6, label: "Concluir" };
      default:
        return null;
    }
  }

  const pendingAcceptanceOrders = useMemo(
    () => orders.filter((o) => o.statusCode === 1 && !o.awaitingOnlinePayment),
    [orders]
  );

  async function acceptAllPendingOrders() {
    if (!token || pendingAcceptanceOrders.length === 0) return;
    await Promise.all(
      pendingAcceptanceOrders.map((o) =>
        apiFetch(`/api/v1/orders/${o.id}/status`, { method: "POST", body: JSON.stringify({ nextStatus: 2, reason: "Aceite em lote no Gestor de Pedidos" }) }, token)
      )
    );
    setOrders((prev) => prev.map((o) => (o.statusCode === 1 ? { ...o, statusCode: 2 } : o)));
    broadcastOrdersReceivedCount(0);
    stopContinuousOrderRing();
    if (typeof window !== "undefined") window.dispatchEvent(new Event("pitako:refresh-alerts"));
    setMsg({ type: "ok", text: `${pendingAcceptanceOrders.length} pedido(s) aceito(s)!` });
    await loadBoardData();
  }

  return (
    <StoreBrandShell
      activeSection={tvMode === "SENHAS" ? "/pedidos?tv=senhas" : "/pedidos"}
      wideLayout
      hideTopHeader={tvMode !== "OFF" || isDetached}
    >
      {isDetached && tvMode === "OFF" && (
        <div className="mb-3 flex flex-wrap items-center justify-between gap-2 rounded-2xl border border-slate-300 bg-white px-4 py-2 text-xs shadow-xs">
          <span className="font-bold text-slate-700">Janela separada · {routesOpen ? "Rotas e Entregas" : "Gestor de Pedidos"}</span>
          <button
            type="button"
            data-testid="pedidos-detached-exit-btn"
            onClick={() => {
              if (typeof window !== "undefined") {
                const url = new URL(window.location.href);
                url.searchParams.delete("detached");
                url.searchParams.delete("routes");
                window.location.href = url.toString();
              }
            }}
            className="rounded-full border border-slate-300 bg-slate-50 px-3 py-1 font-bold text-slate-700 hover:bg-slate-100"
          >
            Exibir Menu Completo
          </button>
        </div>
      )}
      {tvMode !== "OFF" && (
        <div className="mb-4 flex flex-wrap items-center justify-between gap-3 rounded-2xl border border-slate-700 bg-slate-950 px-5 py-3 text-white shadow-xl">
          <div className="flex flex-wrap items-center gap-3">
            <span className="inline-flex items-center gap-2 rounded-xl bg-violet-600 px-3 py-1 text-xs font-black uppercase tracking-wider">
              <Tv className="h-4 w-4" /> {tvMode === "KDS" ? "Modo TV Cozinha (KDS)" : "Painel de Senhas · Totem"}
            </span>
            <span className="text-sm font-bold text-slate-200">{storeMeta.tradeName}</span>
            {token && (
              <span className="inline-flex items-center gap-1 rounded-full bg-emerald-500/20 px-2.5 py-0.5 text-xs font-bold text-emerald-300">
                <Radio className="h-3.5 w-3.5" /> {realtimeState === "connected" ? "SignalR Ao Vivo" : "Sincronizando"}
              </span>
            )}
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              onClick={() => enterOrExitTvMode(tvMode === "KDS" ? "SENHAS" : "KDS")}
              className="rounded-xl border border-slate-700 bg-slate-900 px-3.5 py-2 text-xs font-bold text-slate-100 hover:bg-slate-800"
            >
              {tvMode === "KDS" ? "Alternar p/ Painel Senhas" : "Alternar p/ Cozinha (KDS)"}
            </button>
            <button
              type="button"
              onClick={() => enterOrExitTvMode("OFF")}
              className="inline-flex items-center gap-1.5 rounded-xl bg-rose-600 px-3.5 py-2 text-xs font-bold text-white hover:bg-rose-700"
            >
              <Minimize2 className="h-3.5 w-3.5" /> Sair do Modo TV (ESC)
            </button>
          </div>
        </div>
      )}

      {tvMode === "SENHAS" ? (() => {
        const totemOrders = orders.filter(isTotemOrder);
        const preparingTotemOrders = totemOrders.filter((o) => o.statusCode === 2 || o.statusCode === 3);
        const readyTotemOrders = totemOrders.filter((o) => o.statusCode === 4);
        return (
        <div className="grid min-h-[78vh] gap-6 md:grid-cols-2" data-testid="painel-senhas-board">
          <section className="flex flex-col rounded-3xl border-2 border-amber-500/40 bg-slate-950 p-6 text-white shadow-2xl">
            <h2 className="mb-5 border-b border-slate-800 pb-4 text-center text-2xl font-black uppercase tracking-wider text-amber-400 2xl:text-4xl">
              Em Preparo ({preparingTotemOrders.length})
            </h2>
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 2xl:grid-cols-3">
              {preparingTotemOrders
                .slice(0, 18)
                .map((o) => (
                    <div
                      key={o.id}
                      data-testid="senhas-card-preparing"
                      data-channel={o.channel}
                      className="flex flex-col items-center justify-center rounded-2xl border border-amber-400/30 bg-slate-900 p-5 text-center"
                    >
                      <span className="font-mono text-4xl font-black tracking-wider text-amber-300 2xl:text-5xl">
                        {o.pickupCallCode || o.orderNumber}
                      </span>
                      {o.pickupCallCode && (
                        <span className="mt-0.5 font-mono text-[11px] font-bold text-slate-400">
                          {o.orderNumber}
                        </span>
                      )}
                      <span className="mt-2 truncate text-base font-bold text-slate-200 2xl:text-xl">
                        {(o.customerName || "Cliente").split(" ")[0]}
                      </span>
                    </div>
                ))}
              {preparingTotemOrders.length === 0 && (
                <p className="col-span-full py-16 text-center text-lg font-semibold text-slate-500">
                  Nenhum pedido do Totem em preparo no momento.
                </p>
              )}
            </div>
          </section>

          <section className="flex flex-col rounded-3xl border-2 border-emerald-500/50 bg-slate-950 p-6 text-white shadow-2xl">
            <h2 className="mb-5 border-b border-slate-800 pb-4 text-center text-2xl font-black uppercase tracking-wider text-emerald-400 2xl:text-4xl">
              Pronto p/ Retirada ({readyTotemOrders.length})
            </h2>
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 2xl:grid-cols-3">
              {readyTotemOrders
                .slice(0, 18)
                .map((o) => (
                    <div
                      key={o.id}
                      data-testid="senhas-card-ready-blinking"
                      data-channel={o.channel}
                      className="animate-pulse flex flex-col items-center justify-center rounded-2xl border-2 border-emerald-400 bg-emerald-900/80 p-6 text-center ring-4 ring-emerald-400/50 shadow-2xl shadow-emerald-500/30"
                    >
                      <span className="mb-2 inline-flex items-center gap-1 rounded-full bg-emerald-400 px-2.5 py-0.5 text-[11px] font-black uppercase tracking-wider text-emerald-950">
                        🔔 PRONTO · RETIRE AQUI
                      </span>
                      <span className="font-mono text-5xl font-black tracking-wider text-emerald-200 2xl:text-6xl">
                        {o.pickupCallCode || o.orderNumber}
                      </span>
                      {o.pickupCallCode && (
                        <span className="mt-0.5 font-mono text-[11px] font-bold text-emerald-300/80">
                          {o.orderNumber}
                        </span>
                      )}
                      <span className="mt-2 truncate text-lg font-extrabold text-white 2xl:text-2xl">
                        {(o.customerName || "Cliente").split(" ")[0]}
                      </span>
                    </div>
                ))}
              {readyTotemOrders.length === 0 && (
                <p className="col-span-full py-16 text-center text-lg font-semibold text-slate-500">
                  Aguardando pedidos do Totem prontos para chamada.
                </p>
              )}
            </div>
          </section>
        </div>
        );
      })() : (
      <>
      {/* Trava de Pagamento Online: pedidos aguardando PIX / Cartão / Totem não disparam cozinha */}
      {token && awaitingOnlinePaymentOrders.length > 0 && (
        <div className="mb-4 rounded-2xl border border-indigo-200 bg-indigo-50/90 px-4 py-3 text-xs text-indigo-950 shadow-xs">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div>
              <p className="font-extrabold">
                ⏳ {awaitingOnlinePaymentOrders.length} pedido(s) online aguardando pagamento antes de liberar para a cozinha
              </p>
              <p className="text-[11px] text-indigo-800">
                Assim que constar PAGO via Mercado Pago (PIX / Cartão / Point), o pedido entra automaticamente no fluxo da cozinha.
              </p>
            </div>
          </div>
          <div className="mt-2.5 grid gap-2 sm:grid-cols-2 lg:grid-cols-3">
            {awaitingOnlinePaymentOrders.slice(0, 6).map((o) => (
              <div key={o.id} className="flex items-center justify-between gap-2 rounded-xl border border-indigo-200 bg-white px-3 py-2">
                <div className="min-w-0">
                  <p className="truncate font-mono font-extrabold text-slate-900">
                    {o.orderNumber} · {o.customerName}
                  </p>
                  <p className="truncate text-[11px] text-slate-600">
                    {o.paymentMethod} · R$ {Number(o.totalAmount || 0).toFixed(2)}
                  </p>
                </div>
                <button
                  type="button"
                  onClick={() => void handleConfirmPayment(o)}
                  className="shrink-0 rounded-lg bg-indigo-700 px-2.5 py-1.5 text-[11px] font-bold text-white hover:bg-indigo-800"
                >
                  Liberar Manual
                </button>
              </div>
            ))}
          </div>
        </div>
      )}

      {/* Banner Urgente de Campainha Contínua iFood para Novos Pedidos */}
      {token && pendingAcceptanceOrders.length > 0 && (
        <div className="mb-4 flex flex-wrap items-center justify-between gap-3 rounded-2xl border-2 border-amber-400 bg-amber-50 px-4 py-3 text-xs text-amber-950 shadow-md">
          <div className="flex items-center gap-2.5">
            <span className="flex h-8 w-8 items-center justify-center rounded-xl bg-amber-500 text-white">
              <BellRing className="h-4 w-4 animate-bounce" />
            </span>
            <div>
              <p className="text-sm font-extrabold">
                {pendingAcceptanceOrders.length} pedido(s) novo(s) aguardando aceite!
              </p>
              <p className="text-[11px] text-amber-900">
                {alarmMuted
                  ? "Alarme sonoro silenciado manualmente neste terminal."
                  : "Alerta sonoro contínuo ativo até você aceitar ou cancelar os novos pedidos."}
              </p>
            </div>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              onClick={() => void acceptAllPendingOrders()}
              className="rounded-xl bg-emerald-600 px-3.5 py-2 font-extrabold text-white shadow-sm hover:bg-emerald-700"
            >
              Aceitar Todos Agora ({pendingAcceptanceOrders.length})
            </button>
            <button
              type="button"
              onClick={() => setOrderAlarmMuted(!alarmMuted)}
              className={`inline-flex items-center gap-1 rounded-xl border px-3 py-2 font-bold ${
                alarmMuted ? "border-emerald-300 bg-white text-emerald-800" : "border-rose-300 bg-rose-100 text-rose-900"
              }`}
            >
              {alarmMuted ? <Volume2 className="h-3.5 w-3.5" /> : <VolumeX className="h-3.5 w-3.5" />}
              {alarmMuted ? "Reativar Som" : "Silenciar Alarme"}
            </button>
          </div>
        </div>
      )}

      {/* Header & Top Action Filters */}
      {tvMode === "OFF" && (
        <>
          <StorePageHeader
            icon={<ClipboardList className="h-6 w-6" />}
            title="Gestor de Pedidos"
            subtitle="Acompanhe em tempo real, gerencie e organize todos os pedidos da sua loja."
            badge={
              token ? (
                <span
                  className={`inline-flex items-center gap-1 rounded-full px-2.5 py-0.5 text-[10px] font-extrabold ${
                    realtimeState === "connected"
                      ? "bg-emerald-100 text-emerald-800"
                      : "bg-amber-100 text-amber-800"
                  }`}
                >
                  <Radio className="h-3 w-3" />
                  {realtimeState === "connected" ? "SignalR Ao Vivo" : "Sincronizando..."}
                </span>
              ) : undefined
            }
            showMessagesShortcut
          />

          <div className="mb-4 flex flex-wrap items-center gap-2">
            {canFeature("orders:filter_channel") && (
              <div
                data-testid="orders-filter-channel"
                className="relative inline-flex items-center rounded-full border border-slate-200 bg-white pl-3.5 pr-3 shadow-sm"
              >
                <Filter className="mr-1.5 h-3.5 w-3.5 shrink-0 text-slate-400" />
                <select
                  aria-label="Origem / Canal"
                  value={sourceFilter}
                  onChange={(e) => setSourceFilter(e.target.value)}
                  className="bg-transparent py-2 pr-1 text-xs font-bold text-slate-800 focus:outline-none"
                >
                  <option value="ALL">Canal / Unidade (Todos)</option>
                  {originSummary.map((orig) => (
                    <option key={orig.key} value={orig.key}>
                      {orig.label} ({orig.count})
                    </option>
                  ))}
                </select>
              </div>
            )}

            {canFeature("orders:filter_status") && (
              <div
                data-testid="orders-filter-status"
                className="relative inline-flex items-center rounded-full border border-slate-200 bg-white pl-3.5 pr-3 shadow-sm"
              >
                <Activity className="mr-1.5 h-3.5 w-3.5 shrink-0 text-slate-400" />
                <select
                  aria-label="Status Pedidos"
                  value={statusFilter}
                  onChange={(e) => setStatusFilter(e.target.value)}
                  className="bg-transparent py-2 pr-1 text-xs font-bold text-slate-800 focus:outline-none"
                >
                  <option value="ALL">Status do pedido (Todos)</option>
                  {SEVEN_COLUMNS.map((c) => (
                    <option key={c.code} value={String(c.code)}>
                      {c.label}
                    </option>
                  ))}
                </select>
              </div>
            )}

            {canFeature("orders:filter_period") && (
              <div
                data-testid="orders-filter-period"
                className="relative inline-flex items-center rounded-full border border-slate-200 bg-white pl-3.5 pr-3 shadow-sm"
              >
                <Calendar className="mr-1.5 h-3.5 w-3.5 shrink-0 text-slate-400" />
                <select
                  aria-label="Período"
                  value={dateFilter}
                  onChange={(e) => setDateFilter(e.target.value as typeof dateFilter)}
                  className="bg-transparent py-2 pr-1 text-xs font-bold text-slate-800 focus:outline-none"
                >
                  <option value="ALL">Período (Geral)</option>
                  <option value="TODAY">Hoje</option>
                  <option value="7D">Últimos 7 Dias</option>
                  <option value="30D">Últimos 30 Dias</option>
                </select>
              </div>
            )}

            {canFeature("orders:filter_payment") && (
              <div
                data-testid="orders-filter-payment"
                className="relative inline-flex items-center rounded-full border border-slate-200 bg-white pl-3.5 pr-3 shadow-sm"
              >
                <CreditCard className="mr-1.5 h-3.5 w-3.5 shrink-0 text-slate-400" />
                <select
                  aria-label="Pagamento"
                  value={paymentFilter}
                  onChange={(e) => setPaymentFilter(e.target.value as typeof paymentFilter)}
                  className="bg-transparent py-2 pr-1 text-xs font-bold text-slate-800 focus:outline-none"
                >
                  <option value="ALL">Formas de pagamento</option>
                  <option value="PIX">Pix (Online / Entrega)</option>
                  <option value="CASH">Dinheiro (com Troco)</option>
                  <option value="CARD">Cartão (Máquina / Online)</option>
                  <option value="CONFIRMED">Pagamento Confirmado</option>
                  <option value="COD">Cobrar na Entrega</option>
                  <option value="PENDING">Aguardando Pagamento</option>
                </select>
              </div>
            )}

            {canFeature("orders:btn_routes") && (
              <DetachableDragTrigger
                detachHref="/pedidos?routes=1&detached=1"
                detachTitle="Rotas e Entregas"
                windowKey="pedidos_routes"
              >
                <button
                  type="button"
                  data-testid="orders-btn-routes"
                  onClick={() => setRoutesOpen(true)}
                  className="inline-flex items-center gap-1.5 rounded-full border border-amber-300 bg-amber-50 px-4 py-2 text-xs font-bold text-amber-950 shadow-sm transition hover:bg-amber-100"
                >
                  <MapPin className="h-3.5 w-3.5 text-amber-700" /> Rotas e entregas
                </button>
              </DetachableDragTrigger>
            )}

            {canFeature("orders:btn_tv_senhas") && (
              <DetachableDragTrigger
                detachHref="/pedidos?tv=senhas"
                detachTitle="Painel Senhas TV"
                windowKey="pedidos_tv_senhas"
              >
                <button
                  type="button"
                  data-testid="orders-btn-tv-senhas"
                  onClick={() => enterOrExitTvMode("SENHAS")}
                  className="inline-flex items-center gap-1.5 rounded-full border border-emerald-200 bg-emerald-50 px-3.5 py-2 text-xs font-bold text-emerald-900 shadow-sm transition hover:bg-emerald-100"
                  title="Painel gigante para TV de chamada de senhas no balcão (clique ou arraste para outra tela)"
                >
                  <Tv className="h-3.5 w-3.5" /> Painel Senhas TV
                </button>
              </DetachableDragTrigger>
            )}

            {token && (
              <div
                data-testid="orders-auto-accept-toggle"
                className={`inline-flex items-center overflow-hidden rounded-full border shadow-sm ${
                  autoAcceptKanban
                    ? "border-emerald-300 bg-emerald-50 text-emerald-900"
                    : "border-slate-200 bg-white text-slate-700"
                }`}
              >
                <button
                  type="button"
                  disabled={autoAcceptSaving}
                  onClick={() => void handleToggleKanbanAutoAccept()}
                  className="inline-flex items-center gap-1.5 px-3.5 py-2 text-xs font-extrabold transition hover:opacity-85 disabled:opacity-60"
                  title="Ligar ou desligar o aceite automático de novos pedidos nesta loja"
                >
                  <CheckCheck className={`h-3.5 w-3.5 ${autoAcceptKanban ? "text-emerald-600" : "text-slate-400"}`} />
                  Aceite Auto: {autoAcceptKanban ? "ON" : "OFF"}
                </button>
                {autoAcceptKanban && (
                  <select
                    aria-label="Coluna destino do aceite automático"
                    value={autoAcceptTarget}
                    disabled={autoAcceptSaving}
                    onChange={(e) =>
                      void handleToggleKanbanAutoAccept(true, e.target.value === "InPreparation" ? "InPreparation" : "Accepted")
                    }
                    className="border-l border-emerald-200 bg-emerald-100/70 py-2 pl-2 pr-2.5 text-[11px] font-bold text-emerald-900 focus:outline-none"
                  >
                    <option value="Accepted">→ Aceitos</option>
                    <option value="InPreparation">→ Em Preparo</option>
                  </select>
                )}
              </div>
            )}

            {token && canFeature("orders:btn_refresh") && (
              <button
                type="button"
                data-testid="orders-btn-refresh"
                onClick={() => void loadBoardData()}
                className="inline-flex items-center gap-1.5 rounded-full border border-slate-200 bg-white px-4 py-2 text-xs font-bold text-slate-700 shadow-sm transition hover:border-slate-300 hover:bg-slate-50"
              >
                <RefreshCw className="h-3.5 w-3.5 text-slate-500" /> Atualizar dados
              </button>
            )}
          </div>
        </>
      )}

      {/* Mode Switch + Filter Summary */}
      {tvMode === "OFF" && (
      <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
        {(canFeature("orders:view_live4") || canFeature("orders:view_all7")) && (
          <div className="inline-flex rounded-full border border-slate-200 bg-white p-1 shadow-sm">
            {canFeature("orders:view_live4") && (
              <button
                type="button"
                data-testid="orders-view-live4"
                onClick={() => setViewMode("LIVE4")}
                className={`inline-flex items-center gap-1.5 rounded-full px-4 py-1.5 text-xs font-bold transition ${
                  viewMode === "LIVE4" ? "bg-violet-600 text-white shadow-sm" : "text-slate-700 hover:bg-slate-100"
                }`}
              >
                <LayoutGrid className="h-3.5 w-3.5" /> Visão (4 Colunas)
              </button>
            )}
            {canFeature("orders:view_all7") && (
              <button
                type="button"
                data-testid="orders-view-all7"
                onClick={() => setViewMode("ALL7")}
                className={`inline-flex items-center gap-1.5 rounded-full px-4 py-1.5 text-xs font-bold transition ${
                  viewMode === "ALL7" ? "bg-violet-600 text-white shadow-sm" : "text-slate-700 hover:bg-slate-100"
                }`}
              >
                <List className="h-3.5 w-3.5" /> Fluxo Completo (7 Colunas)
              </button>
            )}
          </div>
        )}

        <div className="rounded-full border border-slate-200 bg-white px-4 py-1.5 text-xs text-slate-600 shadow-sm">
          <strong className="text-slate-900">{filteredOrders.length} pedido(s)</strong> encontrado(s) com os filtros ativos
          {" "}(de {orders.length} no total)
        </div>
      </div>
      )}

      {tvMode === "OFF" && originSummary.length > 0 && canFeature("orders:all_channels_bar") && (
        <div className="mb-4 flex flex-wrap items-center gap-1.5" data-testid="orders-all-channels-bar">
          <button
            type="button"
            onClick={() => setSourceFilter("ALL")}
            className={`rounded-full border px-3 py-1 text-[11px] font-bold transition ${
              sourceFilter === "ALL"
                ? "border-slate-900 bg-slate-900 text-white"
                : "border-slate-200 bg-white text-slate-700 hover:bg-slate-50"
            }`}
          >
            Todos os Canais
          </button>
        </div>
      )}

      {!token && (
        <div className="mb-5 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-amber-300 bg-amber-50 p-4 text-xs text-amber-950">
          <span>{msg?.text}</span>
          <Link href="/login" className="rounded-lg bg-slate-900 px-3.5 py-2 font-bold text-white">
            Entrar em /login
          </Link>
        </div>
      )}

      {token && msg && (
        <div
          className={`mb-4 rounded-xl border p-3 text-xs font-medium ${
            msg.type === "ok"
              ? "border-emerald-200 bg-emerald-50 text-emerald-900"
              : "border-rose-200 bg-rose-50 text-rose-900"
          }`}
        >
          {msg.text}
        </div>
      )}

      {/* Kanban Grid */}
      <div
        className={`grid gap-3 ${
          tvMode === "KDS"
            ? "grid-cols-1 md:grid-cols-2 xl:grid-cols-4 gap-5"
            : viewMode === "LIVE4"
              ? "grid-cols-1 md:grid-cols-2 xl:grid-cols-4"
              : "grid-cols-1 md:grid-cols-3 xl:grid-cols-7"
        }`}
      >
        {visibleColumns.map((col) => {
          const cards = filteredOrders.filter((o) => o.statusCode === col.code);
          const effectivePageSize = tvMode === "KDS" ? 8 : KANBAN_PAGE_SIZE;
          const totalPages = Math.max(1, Math.ceil(cards.length / effectivePageSize));
          const currentPage = Math.min(colPageMap[col.code] ?? 1, totalPages);
          const paginatedCards = cards.slice(
            (currentPage - 1) * effectivePageSize,
            currentPage * effectivePageSize
          );
          const setColPage = (nextPage: number) =>
            setColPageMap((prev) => ({ ...prev, [col.code]: Math.max(1, Math.min(totalPages, nextPage)) }));

          return (
            <section
              key={col.key}
              className={`flex min-h-[330px] flex-col overflow-hidden rounded-2xl border border-slate-200/90 border-t-4 ${col.accent} bg-white shadow-sm`}
            >
              <div className={`${col.headerBg} border-b border-slate-200/70 px-3.5 py-3`}>
                <div className="flex items-center justify-between gap-2">
                  <div className="flex items-center gap-2">
                    <span className={`flex h-6 w-6 shrink-0 items-center justify-center rounded-full shadow-sm ${col.iconBg}`}>
                      {renderColumnHeaderIcon(col.code)}
                    </span>
                    <h2 className="text-sm font-extrabold text-slate-900">{col.label}</h2>
                  </div>
                  <span className={`flex h-6 min-w-[24px] items-center justify-center rounded-full px-2 text-xs font-extrabold ${col.badgeBg}`}>
                    {cards.length}
                  </span>
                </div>
                {printers.length > 0 && (
                  <div className="relative mt-2.5 flex items-center rounded-xl border border-slate-200/90 bg-white px-2.5 shadow-2xs">
                    <Printer className="mr-1.5 h-3.5 w-3.5 shrink-0 text-slate-500" />
                    <select
                      value={colPrinterMap[col.key] || ""}
                      onChange={(e) => updateColPrinter(col.key, e.target.value)}
                      aria-label={`Impressora da coluna ${col.label}`}
                      className="w-full bg-transparent py-1.5 text-[11px] font-semibold text-slate-700 focus:outline-none"
                    >
                      <option value="">Impressora: Automática</option>
                      {printers.map((p) => (
                        <option key={p.id} value={p.id}>
                          {p.displayName} ({p.paperWidthMm}mm)
                        </option>
                      ))}
                    </select>
                  </div>
                )}
              </div>

              <div className="flex flex-1 flex-col p-3">
                {loading ? (
                  <p className="py-10 text-center text-xs text-slate-400">Carregando...</p>
                ) : cards.length === 0 ? (
                  <div className="flex flex-1 flex-col items-center justify-center py-8 text-center">
                    <div className={`mb-3 flex h-16 w-16 items-center justify-center rounded-full ${col.haloBg} shadow-inner`}>
                      {renderColumnEmptyIcon(col.code)}
                    </div>
                    <p className="text-xs font-medium text-slate-500">Nenhum pedido nesta coluna.</p>
                    <div className={`mt-4 h-1 w-14 rounded-full ${col.barColor} opacity-80`} />
                  </div>
                ) : (
                  <>
                    <div className="space-y-2.5">
                    {paginatedCards.map((o) => {
                    const action = nextStepFor(o.statusCode, o.fulfillmentMode);
                    const elapsedMin = Math.max(
                      0,
                      Math.floor((nowMs - (new Date(o.placedAtUtc).getTime() || nowMs)) / 60000)
                    );
                    const slaClass =
                      o.statusCode >= 5
                        ? "bg-slate-100 text-slate-600"
                        : elapsedMin >= 20
                          ? "animate-pulse bg-rose-600 text-white"
                          : elapsedMin >= 10
                            ? "bg-amber-100 text-amber-900"
                            : "bg-emerald-100 text-emerald-800";
                    return (
                      <article
                        key={o.id}
                        data-testid={o.statusCode === 1 ? "kanban-card-new-blinking" : undefined}
                        className={`relative overflow-hidden rounded-xl p-3 transition ${
                          tvMode === "KDS" ? "text-sm" : "text-xs"
                        } ${
                          o.statusCode === 1
                            ? "animate-pulse border-2 border-rose-500 bg-rose-50/75 ring-2 ring-rose-300 shadow-md"
                            : o.isTestOrder || o.orderNumber.toUpperCase().startsWith("TESTE-")
                              ? "border border-amber-400 bg-amber-50/40 shadow-sm"
                              : "border border-slate-200 bg-white shadow-sm"
                        }`}
                      >
                        {(o.isTestOrder || o.orderNumber.toUpperCase().startsWith("TESTE-")) && (
                          <>
                            <div className="pointer-events-none absolute inset-0 flex items-center justify-center">
                              <span className="-rotate-12 select-none text-3xl font-black tracking-widest text-amber-500/20">
                                TESTE
                              </span>
                            </div>
                            <div className="mb-1.5 rounded-lg bg-amber-400/90 px-2 py-0.5 text-center text-[10px] font-black uppercase tracking-wider text-amber-950">
                              MODO TESTE · SEM ESTOQUE / SEM COBRANÇA
                            </div>
                          </>
                        )}
                        <div className="flex flex-wrap items-center justify-between gap-1">
                          <div className="flex flex-wrap items-center gap-1.5">
                            <span className={`font-mono font-bold text-slate-900 ${tvMode === "KDS" ? "text-base font-black" : "text-xs"}`}>
                              {o.orderNumber}
                            </span>
                            {o.pickupCallCode && (
                              <span className="rounded-md bg-slate-900 px-1.5 py-0.5 font-mono text-[10px] font-black text-white">
                                Senha {o.pickupCallCode}
                              </span>
                            )}
                            <span
                              className={`rounded-full border px-2 py-0.5 text-[10px] font-extrabold ${originBadgeClasses(o.sourceCategory || o.channel)}`}
                            >
                              {o.sourceLabel || o.channel}
                            </span>
                            <span className={`inline-flex items-center gap-0.5 rounded-full px-2 py-0.5 text-[10px] font-bold ${slaClass}`}>
                              <Clock className="h-2.5 w-2.5" /> {elapsedMin}m
                            </span>
                          </div>
                          {(() => {
                            const fulfillment = formatOrderFulfillmentBadge(o);
                            return (
                              <span
                                data-testid="kanban-order-fulfillment-badge"
                                className={`rounded px-1.5 py-0.5 text-[10px] font-semibold ${fulfillment.className}`}
                              >
                                {fulfillment.label}
                              </span>
                            );
                          })()}
                        </div>

                        <div className="mt-1 flex flex-wrap items-center justify-between gap-1">
                          <span className="font-semibold text-slate-900">{o.customerName}</span>
                          {typeof o.customerOrderCount === "number" && (
                            <span
                              className={`rounded-full px-2 py-0.5 text-[10px] font-bold ${
                                o.customerOrderCount <= 1
                                  ? "bg-indigo-100 text-indigo-800"
                                  : "bg-emerald-100 text-emerald-800"
                              }`}
                            >
                              {o.customerOrderCount <= 1
                                ? "1º Pedido"
                                : `${o.customerOrderCount} pedidos na loja`}
                            </span>
                          )}
                        </div>
                        {o.customerPhone && (
                          <div className="text-[11px] text-slate-500">{o.customerPhone}</div>
                        )}
                        {o.deliveryAddressSummary && (
                          <div className="mt-1 rounded bg-slate-50 p-1.5 text-[11px] text-slate-600">
                            {o.deliveryAddressSummary}
                          </div>
                        )}
                        {(o.fulfillmentModeCode === 2 || (o.fulfillmentMode || "").toLowerCase() === "counterpickup") && (
                          <div
                            data-testid="kanban-takeout-warning"
                            className="mt-1.5 flex items-center gap-1.5 rounded-lg border-2 border-amber-400 bg-amber-100 px-2.5 py-1 text-[11px] font-black text-amber-950"
                          >
                            <span>🛍️</span>
                            <span>PREPARAR PARA VIAGEM (EMBALAR)</span>
                          </div>
                        )}

                        {o.items?.length > 0 && (
                          <ul className="mt-2 space-y-1 border-t border-slate-100 pt-1.5 text-[11px]">
                            {o.items.map((it) => (
                              <li key={it.id} className="text-slate-700">
                                <span className="font-semibold">
                                  {it.quantity}x {it.itemTitle}
                                </span>
                                {it.customizationSummaryText && (
                                  <div className="text-[10px] text-slate-500">{it.customizationSummaryText}</div>
                                )}
                                {it.customerNotes && (
                                  <div className="text-[10px] italic text-amber-700">Obs: {it.customerNotes}</div>
                                )}
                              </li>
                            ))}
                          </ul>
                        )}

                        <div className="mt-2 flex flex-wrap items-center justify-between gap-1 border-t border-slate-100 pt-2">
                          <span className="text-[11px] font-medium text-slate-600">{o.paymentMethod}</span>
                          <span className="font-mono text-xs font-bold text-slate-900">{brl(o.totalAmount)}</span>
                        </div>

                        <div className="mt-2 flex flex-wrap items-center gap-1.5">
                          {o.isPaymentConfirmed ? (
                            <span className="rounded-full bg-emerald-100 px-2 py-0.5 text-[10px] font-bold text-emerald-800">
                              Pagamento Confirmado
                            </span>
                          ) : (
                            <button
                              onClick={() => void handleConfirmPayment(o)}
                              className="rounded-lg border border-amber-400 bg-amber-50 px-2 py-1 text-[10px] font-bold text-amber-900 hover:bg-amber-100"
                            >
                              Confirmar Pagamento
                            </button>
                          )}
                        </div>

                        <div className="mt-2.5 flex flex-wrap items-center gap-1.5">
                          {action && (
                            <button
                              onClick={() => void handleTransitionStatus(o.id, action.next)}
                              className="flex-1 rounded-lg bg-slate-900 px-2.5 py-1.5 text-[11px] font-bold text-white hover:bg-slate-800"
                            >
                              {action.label}
                            </button>
                          )}
                          <button
                            type="button"
                            title="Imprimir comanda térmica"
                            onClick={() => {
                              const chosenId = colPrinterMap[col.key] || "";
                              const chosenPrinter = printers.find((p) => p.id === chosenId);
                              setPrintState({
                                orderId: o.id,
                                width: chosenPrinter?.paperWidthMm === 58 ? 58 : 80,
                                printerId: chosenId || undefined
                              });
                            }}
                            className="inline-flex items-center gap-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-[10px] font-bold text-slate-700 hover:bg-slate-100"
                          >
                            <Printer className="h-3 w-3" /> Imprimir
                          </button>
                          {o.statusCode === 7 && o.cancellationReason && (
                            <p
                              data-testid="order-cancellation-reason"
                              className="w-full rounded-lg border border-rose-200 bg-rose-50 px-2.5 py-1.5 text-[10px] font-semibold text-rose-800"
                            >
                              Motivo: {o.cancellationReason}
                            </p>
                          )}
                          {o.statusCode < 6 && (
                            <button
                              type="button"
                              data-testid="kanban-cancel-order-btn"
                              onClick={() => {
                                setCancelModalOrder(o);
                                setCancelReasonText("");
                              }}
                              className="rounded-lg border border-rose-200 px-2 py-1.5 text-[10px] font-semibold text-rose-700 hover:bg-rose-50"
                            >
                              Cancelar
                            </button>
                          )}
                        </div>
                      </article>
                    );
                  })}
                  </div>

                  {totalPages > 1 && (
                    <div
                      data-kanban-pagination={col.key}
                      className="mt-auto flex items-center justify-between gap-1 border-t border-slate-200 pt-2.5 text-[10px]"
                    >
                      <button
                        type="button"
                        disabled={currentPage <= 1}
                        onClick={() => setColPage(currentPage - 1)}
                        className="rounded-lg border border-slate-300 bg-white px-2 py-1 font-bold text-slate-700 hover:bg-slate-100 disabled:opacity-40"
                      >
                        ‹ Ant.
                      </button>
                      <div className="flex flex-wrap items-center justify-center gap-1">
                        {Array.from({ length: totalPages }, (_, idx) => idx + 1)
                          .filter((pg) => totalPages <= 4 || pg === 1 || pg === totalPages || Math.abs(pg - currentPage) <= 1)
                          .map((pg) => (
                            <button
                              key={pg}
                              type="button"
                              onClick={() => setColPage(pg)}
                              className={`min-w-[22px] rounded-md px-1.5 py-0.5 font-extrabold ${
                                pg === currentPage
                                  ? "bg-slate-900 text-white"
                                  : "bg-white text-slate-700 ring-1 ring-slate-200 hover:bg-slate-100"
                              }`}
                            >
                              {pg}
                            </button>
                          ))}
                      </div>
                      <button
                        type="button"
                        disabled={currentPage >= totalPages}
                        onClick={() => setColPage(currentPage + 1)}
                        className="rounded-lg border border-slate-300 bg-white px-2 py-1 font-bold text-slate-700 hover:bg-slate-100 disabled:opacity-40"
                      >
                        Próx. ›
                      </button>
                    </div>
                  )}
                </>
              )}
              </div>
            </section>
          );
        })}
      </div>

      <DeliveryRoutesModal
        open={routesOpen}
        onClose={() => setRoutesOpen(false)}
        orders={orders}
        couriers={couriers}
        recentRuns={recentRuns}
        activeOrderIds={activeOrderIds}
        courierUsers={courierUsers}
        transferLogs={transferLogs}
        occurrences={occurrences}
        storeSlug={storeMeta.slug || ""}
        storeName={storeMeta.tradeName || "Loja"}
        storeAddress={storeMeta.address || "Ponto de Partida"}
        originLat={originCoords.originLatitude}
        originLng={originCoords.originLongitude}
        token={token}
        onRoutesGenerated={loadBoardData}
      />

      <ThermalComandaModal
        open={Boolean(printState)}
        orderId={printState?.orderId ?? null}
        initialWidthMm={printState?.width ?? 80}
        initialPrinterId={printState?.printerId}
        token={token}
        onClose={() => setPrintState(null)}
      />

      {cancelModalOrder && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4 backdrop-blur-xs"
          data-testid="order-cancel-modal"
        >
          <form
            onSubmit={handleConfirmCancelOrder}
            className="w-full max-w-md space-y-4 rounded-3xl border border-slate-200 bg-white p-6 shadow-2xl"
          >
            <div className="flex items-start justify-between gap-3">
              <div>
                <h3 className="flex items-center gap-2 text-base font-extrabold text-slate-900">
                  <XCircle className="h-5 w-5 text-rose-600" />
                  Cancelar Pedido #{cancelModalOrder.orderNumber.replace(/^#/, "")}
                </h3>
                <p className="mt-1 text-xs text-slate-600">
                  Explique o motivo do cancelamento. Ele ficará registrado no histórico e nos cancelados.
                </p>
              </div>
              <button
                type="button"
                onClick={() => setCancelModalOrder(null)}
                className="text-xs font-bold text-slate-500 underline"
              >
                Fechar
              </button>
            </div>

            {(cancelModalOrder.channel === "QrCodeTable" || cancelModalOrder.channel === "TableWaiter") && (
              <div className="rounded-2xl border border-amber-200 bg-amber-50 px-3.5 py-2.5 text-xs font-semibold text-amber-950">
                Este pedido veio do Salão/Mesa ({cancelModalOrder.deliveryAddressSummary || cancelModalOrder.customerName}). Se não restarem outros itens ativos, a mesa será liberada automaticamente após cancelar.
              </div>
            )}

            <div className="flex flex-wrap gap-1.5">
              {[
                "Cliente desistiu / solicitou cancelamento",
                "Erro no lançamento do pedido",
                "Produto em falta no estoque",
                "Cliente saiu sem consumo"
              ].map((preset) => (
                <button
                  key={preset}
                  type="button"
                  onClick={() => setCancelReasonText(preset)}
                  className="rounded-full border border-slate-200 bg-slate-50 px-2.5 py-1 text-[11px] font-semibold text-slate-700 hover:bg-slate-100"
                >
                  {preset}
                </button>
              ))}
            </div>

            <label className="block space-y-1 text-xs">
              <span className="font-bold text-slate-800">Motivo obrigatório do cancelamento</span>
              <textarea
                required
                minLength={3}
                rows={3}
                data-testid="order-cancel-reason-input"
                value={cancelReasonText}
                onChange={(e) => setCancelReasonText(e.target.value)}
                placeholder="Descreva o motivo do cancelamento..."
                className="w-full rounded-2xl border border-slate-300 bg-white px-3 py-2 text-xs text-slate-900 focus:border-rose-500 focus:outline-none"
              />
            </label>

            <div className="flex flex-wrap justify-end gap-2">
              <button
                type="button"
                onClick={() => setCancelModalOrder(null)}
                className="rounded-xl border border-slate-300 bg-white px-4 py-2 text-xs font-bold text-slate-700 hover:bg-slate-50"
              >
                Voltar
              </button>
              <button
                type="submit"
                disabled={cancellingOrder || cancelReasonText.trim().length < 3}
                data-testid="order-cancel-confirm-btn"
                className="inline-flex items-center gap-1.5 rounded-xl bg-rose-600 px-4 py-2 text-xs font-extrabold text-white shadow-sm hover:bg-rose-700 disabled:opacity-50"
              >
                <XCircle className="h-3.5 w-3.5" />
                {cancellingOrder ? "Cancelando..." : "Confirmar Cancelamento"}
              </button>
            </div>
          </form>
        </div>
      )}
      </>
      )}
    </StoreBrandShell>
  );
}
