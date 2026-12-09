"use client";

import {
  AlertTriangle,
  ArrowUpDown,
  CheckCircle2,
  Clock,
  Copy,
  Crosshair,
  Edit2,
  ExternalLink,
  History,
  Link2,
  MapPin,
  Maximize2,
  MessageSquare,
  Minimize2,
  Monitor,
  Navigation,
  Play,
  Plus,
  Printer,
  Radio,
  Repeat,
  Send,
  ShieldCheck,
  TrendingUp,
  Truck,
  UserCheck,
  UserX,
  Users,
  Zap
} from "lucide-react";
import Link from "next/link";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { ListPaginationBar } from "@/components/ListPaginationBar";
import { apiFetch, loadSession, saveSession } from "@/lib/api";
import { LIST_PAGE_SIZE, paginateItems } from "@/lib/pagination";
import {
  assignExclusiveRouteColors,
  EXCLUSIVE_ROUTE_PALETTE,
  getOrderMarkerAppearance,
  ORDER_STATUS_VISUALS,
  RouteAssignmentInfo
} from "@/lib/routeColors";
import { usePitakoRealtime } from "@/lib/usePitakoRealtime";

export interface PedidoOrderItem {
  id: string;
  orderNumber: string;
  pickupCallCode?: string | null;
  isTestOrder?: boolean;
  channel: string;
  sourceKey?: string;
  sourceCategory?: string;
  sourceLabel?: string;
  sourceProvider?: string | null;
  sourceMerchantId?: string | null;
  fulfillmentMode: string;
  fulfillmentModeCode: number;
  status: string;
  statusCode: number;
  customerName: string;
  customerPhone: string;
  deliveryAddressSummary: string;
  destinationLatitude?: number | null;
  destinationLongitude?: number | null;
  deliveryPinCode?: string | null;
  paymentMethod: string;
  isPaymentConfirmed: boolean;
  awaitingOnlinePayment?: boolean;
  netDeliveryFee: number;
  totalAmount: number;
  placedAtUtc: string;
}

export interface CourierDto {
  id: string;
  fullName: string;
  phone: string;
  vehicleType: string;
  vehicleTypeCode?: number;
  status: string;
  isActive?: boolean;
  licensePlate?: string | null;
  documentNumber?: string | null;
  photoUrl?: string | null;
  commissionMode?: string;
  commissionModeCode?: number;
  fixedCommissionAmount?: number;
  freightCommissionPercentage?: number;
  dailyRateAmount?: number;
  perKmRateAmount?: number;
  linkedUserId?: string | null;
  hasLiveGps?: boolean;
  lastKnownLatitude?: number | null;
  lastKnownLongitude?: number | null;
  lastLocationAtUtc?: string | null;
}

export interface CourierUserOption {
  id: string;
  fullName: string;
  email: string;
}

export interface TransferLogDto {
  id: string;
  orderId: string;
  orderNumber: string;
  sourceRunId: string;
  targetRunId: string;
  fromCourierName: string;
  toCourierName: string;
  reason: string;
  transferredAtUtc: string;
}

export interface DeliveryOccurrenceDto {
  id: string;
  dispatchRunId: string;
  dispatchStopId: string;
  orderId: string;
  orderNumber: string;
  courierId: string;
  courierName: string;
  reasonCode: string;
  reasonLabel: string;
  details: string;
  photoUrl?: string | null;
  latitude?: number | null;
  longitude?: number | null;
  resolutionStatus: string;
  resolutionNotes?: string | null;
  reportedAtUtc: string;
  resolvedAtUtc?: string | null;
}

interface GeneratedRoute {
  courierName: string;
  courierPhone?: string;
  color: string;
  stops: Array<{
    sequence: number;
    orderNumber: string;
    customerName: string;
    address: string;
    lat: number;
    lng: number;
  }>;
  estimatedKm: number;
}

export interface DispatchRunDto {
  id: string;
  courierId: string;
  runCode: string;
  status?: string;
  startedAtUtc?: string | null;
  completedAtUtc?: string | null;
  cancelledAtUtc?: string | null;
  cancellationReason?: string | null;
  totalEstimatedDistanceKm: number;
  courierCommissionAmount: number;
  assignedAtUtc: string;
  stops: Array<{
    id: string;
    stopSequence: number;
    orderId: string;
    orderNumber: string;
    customerName: string;
    destinationAddress: string;
    destinationLatitude: number;
    destinationLongitude: number;
    distanceFromPreviousKm: number;
    commissionAmount?: number;
    status: string;
    failureReason?: string | null;
    completedAtUtc?: string | null;
  }>;
}

interface HubOpsPayload {
  storeSlug: string;
  storeName: string;
  settings: {
    autoDispatchEnabled: boolean;
    slaTargetMinutes: number;
    externalHubActive: boolean;
    externalHubPartner: string;
    autoSyncMarketplaces: boolean;
    requireDeliveryPin?: boolean;
    requireDeliveryPhoto?: boolean;
    whatsappNotifyOnDispatch?: boolean;
  };
  shifts: Array<{
    id: string;
    courierId?: string | null;
    courierName: string;
    shiftWindow: string;
    dailyRate: number;
    daysCsv: string;
    active: boolean;
  }>;
  chatMessages: Array<{
    id: string;
    courierId?: string | null;
    courierName: string;
    senderRole: string;
    orderNumber?: string | null;
    message: string;
    sentAtUtc: string;
  }>;
  confirmations: Array<{
    orderId: string;
    orderNumber: string;
    confirmationCode: string;
    notes: string;
    confirmedAtUtc: string;
  }>;
  gpsPositions: Array<{
    courierId: string;
    courierName: string;
    status: string;
    vehicleType: string;
    hasLiveGps?: boolean;
    latitude?: number | null;
    longitude?: number | null;
    batteryPct?: number | null;
    lastPingUtc?: string | null;
  }>;
  policy?: {
    mode: string;
    fixedAmount: number;
    freeOverAmount?: number | null;
    estimatedMinutes: number;
    maxRadiusKm: number;
  } | null;
  integrations: Array<{
    id: string;
    provider: string;
    externalStoreName: string;
    status: string;
    autoAcceptOrders: boolean;
    lastSyncUtc?: string | null;
  }>;
}

interface DeliveryRoutesModalProps {
  open: boolean;
  onClose: () => void;
  orders: PedidoOrderItem[];
  couriers: CourierDto[];
  recentRuns?: DispatchRunDto[];
  activeOrderIds?: string[];
  courierUsers?: CourierUserOption[];
  transferLogs?: TransferLogDto[];
  occurrences?: DeliveryOccurrenceDto[];
  storeSlug?: string;
  storeName: string;
  storeAddress: string;
  originLat: number;
  originLng: number;
  token: string;
  onRoutesGenerated: () => Promise<void>;
}

type HubTabKey = "routes" | "orders_sla" | "courier_hub" | "analytics";

function latLngToTileFloat(lat: number, lng: number, zoom: number): { tx: number; ty: number } {
  const safeLat = Math.max(-85.05, Math.min(85.05, lat));
  const n = Math.pow(2, zoom);
  const tx = ((lng + 180) / 360) * n;
  const latRad = (safeLat * Math.PI) / 180;
  const ty = ((1 - Math.log(Math.tan(latRad) + 1 / Math.cos(latRad)) / Math.PI) / 2) * n;
  return { tx, ty };
}

function tileFloatToLatLng(tx: number, ty: number, zoom: number): { lat: number; lng: number } {
  const n = Math.pow(2, zoom);
  const lng = (tx / n) * 360 - 180;
  const latRad = Math.atan(Math.sinh(Math.PI * (1 - (2 * ty) / n)));
  const lat = (latRad * 180) / Math.PI;
  return {
    lat: Number(Math.max(-85, Math.min(85, lat)).toFixed(6)),
    lng: Number(Math.max(-180, Math.min(180, lng)).toFixed(6))
  };
}

function partitionOrdersByProximity<T>(
  originLat: number,
  originLng: number,
  items: T[],
  getCoords: (item: T) => { lat: number; lng: number },
  bucketCount: number
): T[][] {
  if (items.length === 0 || bucketCount <= 0) return [];
  if (bucketCount === 1 || items.length === 1) return [items];

  const k = Math.min(bucketCount, items.length);
  const cosLat = Math.cos((originLat * Math.PI) / 180);
  const projected = items
    .map((item, idx) => {
      const { lat, lng } = getCoords(item);
      const dLat = lat - originLat;
      const dLng = (lng - originLng) * cosLat;
      return {
        item,
        angle: Math.atan2(dLat, dLng),
        distSq: dLat * dLat + dLng * dLng,
        idx
      };
    })
    .sort((a, b) => a.angle - b.angle || a.distSq - b.distSq || a.idx - b.idx);

  let bestCut = 0;
  let largestGap = -1;
  for (let i = 0; i < projected.length; i++) {
    const next = (i + 1) % projected.length;
    let gap = projected[next].angle - projected[i].angle;
    if (next === 0) gap += 2 * Math.PI;
    if (gap > largestGap) {
      largestGap = gap;
      bestCut = next;
    }
  }

  const ordered: T[] = [];
  for (let i = 0; i < projected.length; i++) {
    ordered.push(projected[(bestCut + i) % projected.length].item);
  }

  const baseSize = Math.floor(ordered.length / k);
  const remainder = ordered.length % k;
  const buckets: T[][] = [];
  let cursor = 0;
  for (let b = 0; b < k; b++) {
    const take = baseSize + (b < remainder ? 1 : 0);
    buckets.push(ordered.slice(cursor, cursor + take));
    cursor += take;
  }
  return buckets;
}

function formatElapsedMinutes(isoDate: string): number {
  const diffMs = Math.max(0, Date.now() - new Date(isoDate).getTime());
  return Math.floor(diffMs / 60000);
}

function formatGpsAge(iso?: string | null, nowMs = Date.now()): { label: string; isFresh: boolean } {
  if (!iso) return { label: "sem sinal", isFresh: false };
  const diffSec = Math.max(0, Math.floor((nowMs - new Date(iso).getTime()) / 1000));
  if (diffSec < 15) return { label: "agora", isFresh: true };
  if (diffSec < 60) return { label: `${diffSec}s`, isFresh: true };
  const min = Math.floor(diffSec / 60);
  if (min <= 5) return { label: `${min}m`, isFresh: true };
  if (min < 60) return { label: `${min}m`, isFresh: false };
  return { label: `${Math.floor(min / 60)}h`, isFresh: false };
}

function CourierVehicleSvg({ vehicleType }: { vehicleType?: string }) {
  const low = (vehicleType || "").toLowerCase();
  if (low.includes("car") || low.includes("carro")) {
    return (
      <svg viewBox="0 0 24 24" className="h-4 w-4 shrink-0" fill="none" stroke="currentColor" strokeWidth="2.1" strokeLinecap="round" strokeLinejoin="round">
        <path d="M5 17H3v-5l2-5h11l4 5v5h-2" />
        <circle cx="7" cy="17" r="2" />
        <circle cx="17" cy="17" r="2" />
        <path d="M5 12h15" />
      </svg>
    );
  }
  return (
    <svg viewBox="0 0 24 24" className="h-4 w-4 shrink-0" fill="none" stroke="currentColor" strokeWidth="2.1" strokeLinecap="round" strokeLinejoin="round">
      <circle cx="5.5" cy="16.5" r="3" />
      <circle cx="18.5" cy="16.5" r="3" />
      <path d="M8.5 16.5H13l2-5h3" />
      <path d="M13 11.5L10.5 8.5H7.5" />
      <path d="M15.5 8.5h2.5" />
    </svg>
  );
}

function buildCourierWhatsAppShareUrl(courierPhone: string | undefined, storeName: string, run: DispatchRunDto) {
  const digits = (courierPhone || "").replace(/\D/g, "");
  const formattedStops = run.stops
    .map((s) => `${s.stopSequence}. Pedido ${s.orderNumber} - ${s.customerName}\n   📍 ${s.destinationAddress}`)
    .join("\n");
  const text = encodeURIComponent(
    `🛵 *Romaneio ${run.runCode} — ${storeName}*\n` +
      `Distância est.: ${run.totalEstimatedDistanceKm.toFixed(1)} km\n\n` +
      `*Paradas:*\n${formattedStops}`
  );
  if (digits.length >= 10) {
    const waDigits = digits.startsWith("55") ? digits : `55${digits}`;
    return `https://wa.me/${waDigits}?text=${text}`;
  }
  return `https://wa.me/?text=${text}`;
}

function buildCourierPortalLink(slug: string): string {
  const cleanSlug = (slug || "").trim();
  if (!cleanSlug) return "";
  const origin = typeof window !== "undefined" ? window.location.origin : "";
  return `${origin}/portal/${encodeURIComponent(cleanSlug)}?online=1`;
}

function buildCourierInviteWhatsAppUrl(
  courierPhone: string | undefined,
  courierName: string,
  storeName: string,
  slug: string,
  linkedEmail?: string
): string {
  const digits = (courierPhone || "").replace(/\D/g, "");
  const portalUrl = buildCourierPortalLink(slug);
  if (!portalUrl) return "#";
  const emailLine = linkedEmail ? `\n📧 Login: ${linkedEmail}` : "";
  const text = encodeURIComponent(
    `🛵 *Portal do Entregador — ${storeName}*\n` +
      `Olá, ${courierName}! Acesse seu painel de entregas pelo link:\n` +
      `${portalUrl}${emailLine}\n\n` +
      `Ao entrar, toque em *"Ficar Online + GPS"* para receber suas rotas em tempo real!`
  );
  if (digits.length >= 10) {
    const waDigits = digits.startsWith("55") ? digits : `55${digits}`;
    return `https://wa.me/${waDigits}?text=${text}`;
  }
  return `https://wa.me/?text=${text}`;
}

export function DeliveryRoutesModal({
  open,
  onClose,
  orders,
  couriers,
  recentRuns = [],
  activeOrderIds = [],
  courierUsers = [],
  transferLogs = [],
  occurrences = [],
  storeSlug = "",
  storeName,
  storeAddress,
  originLat,
  originLng,
  token,
  onRoutesGenerated
}: DeliveryRoutesModalProps) {
  const [activeHubTab, setActiveHubTab] = useState<HubTabKey>("routes");
  const [isFullscreenTv, setIsFullscreenTv] = useState(false);
  const [filterMode, setFilterMode] = useState<"ACTIVE" | "READY" | "DISPATCHED">("ACTIVE");
  const [dispatchStageFilter, setDispatchStageFilter] = useState<"ALL_FREE" | "READY_ONLY">("ALL_FREE");
  const [motoboyCount, setMotoboyCount] = useState(1);
  const [selectedCourierIds, setSelectedCourierIds] = useState<string[]>([]);
  const [zoom, setZoom] = useState(14);
  const [mapCenter, setMapCenter] = useState<{ lat: number; lng: number } | null>(null);
  const [followingCourierId, setFollowingCourierId] = useState<string | null>(null);
  const [selectedGpsCourierId, setSelectedGpsCourierId] = useState<string | null>(null);
  const [nowTickMs, setNowTickMs] = useState<number>(() => Date.now());
  const [pinningOrderId, setPinningOrderId] = useState<string | null>(null);
  const [excludedOrderIds, setExcludedOrderIds] = useState<string[]>([]);
  const [generating, setGenerating] = useState(false);
  const mapCanvasRef = useRef<HTMLDivElement | null>(null);
  const panDragRef = useRef<{
    startX: number;
    startY: number;
    startLat: number;
    startLng: number;
    moved: boolean;
  } | null>(null);
  const [geocodingPending, setGeocodingPending] = useState(false);
  const [settlingId, setSettlingId] = useState<string | null>(null);
  const [statusMsg, setStatusMsg] = useState<string | null>(null);
  const [generatedRoutes, setGeneratedRoutes] = useState<GeneratedRoute[]>([]);
  const [hubOps, setHubOps] = useState<HubOpsPayload | null>(null);
  const [geocodedCoords, setGeocodedCoords] = useState<Record<string, { lat: number; lng: number }>>({});
  const [unlocalizedOrderIds, setUnlocalizedOrderIds] = useState<string[]>([]);
  const [liveGpsMap, setLiveGpsMap] = useState<Record<string, { lat: number; lng: number; updatedAt: string; speedKmh?: number | null }>>({});
  const [routeColorMap, setRouteColorMap] = useState<Record<string, string>>({});
  const [routeGeomCache, setRouteGeomCache] = useState<Record<string, Array<{ lat: number; lng: number }>>>({});
  const [hoveredOrderId, setHoveredOrderId] = useState<string | null>(null);
  const [pinnedOrderId, setPinnedOrderId] = useState<string | null>(null);
  const [hoveredRouteId, setHoveredRouteId] = useState<string | null>(null);
  const [pinnedRouteId, setPinnedRouteId] = useState<string | null>(null);
  const [showAllRouteLines, setShowAllRouteLines] = useState(false);
  const routeGeomFetchRef = useRef<Set<string>>(new Set());
  const autoGeocodeAttemptedRef = useRef<Set<string>>(new Set());
  const realtimeRefreshTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const followingCourierIdRef = useRef<string | null>(null);
  followingCourierIdRef.current = followingCourierId;

  // Courier CRUD modal/form state
  const [courierHubPage, setCourierHubPage] = useState(1);
  const [courierFormOpen, setCourierFormOpen] = useState(false);
  const [courierQuickMode, setCourierQuickMode] = useState(true);
  const [editingCourierId, setEditingCourierId] = useState<string | null>(null);
  const [cName, setCName] = useState("");
  const [cPhone, setCPhone] = useState("");
  const [cPlate, setCPlate] = useState("");
  const [cVehicleType, setCVehicleType] = useState("1");
  const [cCommMode, setCCommMode] = useState("1");
  const [cFixedAmt, setCFixedAmt] = useState("6.50");
  const [cPctAmt, setCPctAmt] = useState("0");
  const [cPerKmAmt, setCPerKmAmt] = useState("0");
  const [cDailyAmt, setCDailyAmt] = useState("0");
  const [cDocNum, setCDocNum] = useState("");
  const [cPhotoUrl, setCPhotoUrl] = useState("");
  const [cLinkedUserId, setCLinkedUserId] = useState("");
  const [cLoginEmail, setCLoginEmail] = useState("");
  const [cLoginPassword, setCLoginPassword] = useState("");
  const [historyCourierId, setHistoryCourierId] = useState<string | null>(null);
  const [courierHistoryData, setCourierHistoryData] = useState<{
    courierName: string;
    totalRuns: number;
    deliveredCount: number;
    totalCommission: number;
    runs: Array<{ id: string; runCode: string; status: string; totalEstimatedDistanceKm: number; commission: number; assignedAtUtc: string }>;
  } | null>(null);

  // Stop Transfer & Run Cancel modals
  const [transferTarget, setTransferTarget] = useState<{ runId: string; stopId: string; orderNumber: string; currentCourierId: string } | null>(null);
  const [transferCourierId, setTransferCourierId] = useState("");
  const [transferReason, setTransferReason] = useState("Redistribuição operacional");
  const [cancelRunPrompt, setCancelRunPrompt] = useState<{ runId: string; runCode: string } | null>(null);
  const [cancelReason, setCancelReason] = useState("Cancelamento operacional na central");

  // Shifts form
  const [shiftCourier, setShiftCourier] = useState("");
  const [shiftWindow, setShiftWindow] = useState("18:00 - 23:30");
  const [shiftDailyRate, setShiftDailyRate] = useState("90.00");
  const [shiftDays, setShiftDays] = useState("Sex, Sáb, Dom");

  // Chat form
  const [chatCourierName, setChatCourierName] = useState("");
  const [chatText, setChatText] = useState("");
  const [chatOrderRef, setChatOrderRef] = useState("");

  // Pin confirmations
  const [confirmCodes, setConfirmCodes] = useState<Record<string, string>>({});

  const loadHubOps = useCallback(async () => {
    if (!token || !open) return;
    const res = await apiFetch<HubOpsPayload>("/api/v1/delivery/hub-ops", {}, token);
    if (res.ok && res.data) {
      setHubOps(res.data);
      if (!shiftCourier && couriers.length > 0) setShiftCourier(couriers[0].fullName);
      if (!chatCourierName && couriers.length > 0) setChatCourierName(couriers[0].fullName);
    }
  }, [token, open, couriers, shiftCourier, chatCourierName]);

  useEffect(() => {
    if (open) void loadHubOps();
  }, [open, loadHubOps]);

  useEffect(() => {
    if (!open) return;
    const t = setInterval(() => setNowTickMs(Date.now()), 10000);
    return () => clearInterval(t);
  }, [open]);

  const rtState = usePitakoRealtime(open ? token : null, {
    onCourierGpsUpdated: (payload) => {
      if (!payload || typeof payload !== "object") return;
      const p = payload as {
        courierId?: string;
        latitude?: number;
        longitude?: number;
        speedKmh?: number | null;
        recordedAtUtc?: string;
      };
      if (p.courierId && typeof p.latitude === "number" && typeof p.longitude === "number") {
        setLiveGpsMap((prev) => ({
          ...prev,
          [p.courierId!]: {
            lat: p.latitude!,
            lng: p.longitude!,
            speedKmh: p.speedKmh ?? null,
            updatedAt: p.recordedAtUtc || new Date().toISOString()
          }
        }));
        if (followingCourierIdRef.current === p.courierId) {
          setMapCenter({ lat: p.latitude, lng: p.longitude });
        }
      }
    },
    onOrderUpdated: () => {
      if (!open) return;
      if (realtimeRefreshTimerRef.current) clearTimeout(realtimeRefreshTimerRef.current);
      realtimeRefreshTimerRef.current = setTimeout(() => {
        void onRoutesGenerated();
        void loadHubOps();
      }, 180);
    }
  });

  useEffect(() => {
    return () => {
      if (realtimeRefreshTimerRef.current) clearTimeout(realtimeRefreshTimerRef.current);
    };
  }, []);

  useEffect(() => {
    if (!open && isFullscreenTv) {
      setIsFullscreenTv(false);
      if (typeof document !== "undefined" && document.fullscreenElement) {
        document.exitFullscreen?.().catch(() => {});
      }
    }
  }, [open, isFullscreenTv]);

  useEffect(() => {
    if (typeof document === "undefined") return;
    const onFsChange = () => {
      if (!document.fullscreenElement && isFullscreenTv) {
        setIsFullscreenTv(false);
      }
    };
    document.addEventListener("fullscreenchange", onFsChange);
    return () => document.removeEventListener("fullscreenchange", onFsChange);
  }, [isFullscreenTv]);

  const activeOrderSet = useMemo(() => {
    const set = new Set<string>(activeOrderIds);
    for (const run of recentRuns) {
      if (run.status === "Cancelled" || run.status === "Completed") continue;
      for (const st of run.stops) {
        if (st.status === "Pending") set.add(st.orderId);
      }
    }
    return set;
  }, [activeOrderIds, recentRuns]);

  const activeEligibleCouriers = useMemo(
    () => couriers.filter((c) => c.isActive !== false && c.status !== "Suspended" && c.status !== "Offline"),
    [couriers]
  );

  const availableCouriers = useMemo(
    () => couriers.filter((c) => c.isActive !== false && c.status === "Available"),
    [couriers]
  );

  const todayRuns = useMemo(() => {
    const now = new Date();
    const y = now.getFullYear();
    const m = now.getMonth();
    const d = now.getDate();
    return recentRuns.filter((run) => {
      if (!run.assignedAtUtc) return false;
      const dt = new Date(run.assignedAtUtc);
      return dt.getFullYear() === y && dt.getMonth() === m && dt.getDate() === d;
    });
  }, [recentRuns]);

  // Apenas pedidos ativos no mapa (concluídos/cancelados ficam só no histórico)
  const deliveryOrders = useMemo(() => {
    return orders.filter((o) => {
      const isDelivery = o.fulfillmentModeCode === 1 || o.fulfillmentMode.toLowerCase() === "delivery";
      if (!isDelivery) return false;
      if (o.statusCode >= 6) return false;
      if (filterMode === "READY") return o.statusCode === 4;
      if (filterMode === "DISPATCHED") return o.statusCode === 5;
      return o.statusCode >= 1 && o.statusCode <= 5;
    });
  }, [orders, filterMode]);

  const allFreeOrders = useMemo(
    () => deliveryOrders.filter((o) => !activeOrderSet.has(o.id)),
    [deliveryOrders, activeOrderSet]
  );

  const dispatchableOrders = useMemo(() => {
    if (dispatchStageFilter === "READY_ONLY") {
      return allFreeOrders.filter((o) => o.statusCode === 4);
    }
    return allFreeOrders;
  }, [allFreeOrders, dispatchStageFilter]);

  const allDeliveryHistory = useMemo(
    () => orders.filter((o) => o.fulfillmentModeCode === 1 || o.fulfillmentMode.toLowerCase() === "delivery"),
    [orders]
  );

  const selectedOrders = useMemo(
    () => dispatchableOrders.filter((o) => !excludedOrderIds.includes(o.id)),
    [dispatchableOrders, excludedOrderIds]
  );

  const stopCoordByOrderId = useMemo(() => {
    const map: Record<string, { lat: number; lng: number }> = {};
    for (const run of recentRuns) {
      if (run.status === "Cancelled" || run.status === "Completed") continue;
      for (const st of run.stops) {
        if (
          typeof st.destinationLatitude === "number" &&
          typeof st.destinationLongitude === "number" &&
          (Math.abs(st.destinationLatitude - originLat) > 0.00005 || Math.abs(st.destinationLongitude - originLng) > 0.00005)
        ) {
          map[st.orderId] = { lat: st.destinationLatitude, lng: st.destinationLongitude };
        }
      }
    }
    return map;
  }, [recentRuns, originLat, originLng]);

  const resolveOrderCoords = useCallback(
    (o: PedidoOrderItem): { lat: number; lng: number } | null => {
      if (typeof o.destinationLatitude === "number" && typeof o.destinationLongitude === "number") {
        return { lat: o.destinationLatitude, lng: o.destinationLongitude };
      }
      if (geocodedCoords[o.id]) return geocodedCoords[o.id];
      if (stopCoordByOrderId[o.id]) return stopCoordByOrderId[o.id];
      return null;
    },
    [geocodedCoords, stopCoordByOrderId]
  );

  const stopsWithRealCoords = useMemo(() => {
    return deliveryOrders
      .map((o) => {
        const coords = resolveOrderCoords(o);
        return coords ? { order: o, lat: coords.lat, lng: coords.lng } : null;
      })
      .filter((x): x is { order: PedidoOrderItem; lat: number; lng: number } => x !== null);
  }, [deliveryOrders, resolveOrderCoords]);

  const activePersistedRuns = useMemo(() => {
    return recentRuns.filter(
      (r) =>
        r.status !== "Cancelled" &&
        r.status !== "Completed" &&
        r.stops.some((s) => s.status === "Pending")
    );
  }, [recentRuns]);

  useEffect(() => {
    setRouteColorMap((prev) => assignExclusiveRouteColors(activePersistedRuns, prev));
  }, [activePersistedRuns]);

  const effectiveRouteColors = useMemo(
    () => assignExclusiveRouteColors(activePersistedRuns, routeColorMap),
    [activePersistedRuns, routeColorMap]
  );

  const orderAssignmentMap = useMemo(() => {
    const map: Record<string, RouteAssignmentInfo> = {};
    for (const run of activePersistedRuns) {
      const courierObj = couriers.find((c) => c.id === run.courierId);
      const courierName = courierObj?.fullName?.trim() || null;
      const routeColor = effectiveRouteColors[run.id] || EXCLUSIVE_ROUTE_PALETTE[0];
      for (const st of run.stops) {
        if (st.status !== "Pending") continue;
        map[st.orderId] = {
          runId: run.id,
          runCode: run.runCode,
          courierId: run.courierId,
          courierName,
          routeColor,
          stopSequence: st.stopSequence,
          runStatus: run.status ?? "Assigned"
        };
      }
    }
    return map;
  }, [activePersistedRuns, couriers, effectiveRouteColors]);

  const orderByIdMap = useMemo(() => {
    const map: Record<string, PedidoOrderItem> = {};
    for (const o of deliveryOrders) map[o.id] = o;
    return map;
  }, [deliveryOrders]);

  const activeRenderRoutes = useMemo(() => {
    return activePersistedRuns
      .map((run) => {
        const courierObj = couriers.find((c) => c.id === run.courierId);
        const courierName = courierObj?.fullName?.trim() || null;
        const routeColor = effectiveRouteColors[run.id] || EXCLUSIVE_ROUTE_PALETTE[0];
        const sortedStops = [...run.stops]
          .filter((s) => s.status === "Pending")
          .sort((a, b) => a.stopSequence - b.stopSequence);

        const waypoints: Array<{ orderId: string; orderNumber: string; lat: number; lng: number }> = [];
        for (const st of sortedStops) {
          const matchingOrder = orderByIdMap[st.orderId];
          const ordCoords = matchingOrder ? resolveOrderCoords(matchingOrder) : null;
          const lat = ordCoords?.lat ?? st.destinationLatitude ?? null;
          const lng = ordCoords?.lng ?? st.destinationLongitude ?? null;
          if (typeof lat === "number" && typeof lng === "number") {
            waypoints.push({ orderId: st.orderId, orderNumber: st.orderNumber, lat, lng });
          }
        }
        const geomKey = `${run.id}:${originLat.toFixed(5)},${originLng.toFixed(5)}|${waypoints
          .map((w) => `${w.lat.toFixed(5)},${w.lng.toFixed(5)}`)
          .join(";")}`;
        return {
          runId: run.id,
          runCode: run.runCode,
          courierId: run.courierId,
          courierName,
          status: run.status,
          color: routeColor,
          estimatedKm: run.totalEstimatedDistanceKm,
          waypoints,
          geomKey,
          streetPoints: routeGeomCache[geomKey] ?? null
        };
      })
      .filter((r) => r.waypoints.length > 0);
  }, [activePersistedRuns, couriers, effectiveRouteColors, orderByIdMap, resolveOrderCoords, originLat, originLng, routeGeomCache]);

  useEffect(() => {
    if (!open || !token || activeRenderRoutes.length === 0) return;
    let cancelled = false;
    for (const r of activeRenderRoutes) {
      if (r.streetPoints || routeGeomFetchRef.current.has(r.geomKey)) continue;
      routeGeomFetchRef.current.add(r.geomKey);
      void apiFetch<{ provider?: string; points?: Array<{ latitude: number; longitude: number }> }>(
        "/api/v1/delivery/route-geometry",
        {
          method: "POST",
          body: JSON.stringify({
            originLatitude: originLat,
            originLongitude: originLng,
            waypoints: r.waypoints.map((w) => ({ latitude: w.lat, longitude: w.lng }))
          })
        },
        token
      ).then((res) => {
        if (cancelled) return;
        const pts = (res.ok && res.data?.points ? res.data.points : [])
          .filter((p) => typeof p.latitude === "number" && typeof p.longitude === "number")
          .map((p) => ({ lat: p.latitude, lng: p.longitude }));
        if (pts.length >= 2) {
          setRouteGeomCache((prev) => ({ ...prev, [r.geomKey]: pts }));
        }
      });
    }
    return () => {
      cancelled = true;
    };
  }, [open, token, activeRenderRoutes, originLat, originLng]);

  const unmappedCount = useMemo(
    () => deliveryOrders.filter((o) => !resolveOrderCoords(o)).length,
    [deliveryOrders, resolveOrderCoords]
  );

  const unmappedOrderNumbers = useMemo(
    () => deliveryOrders.filter((o) => !resolveOrderCoords(o)).map((o) => `#${o.orderNumber.replace(/^#/, "")}`),
    [deliveryOrders, resolveOrderCoords]
  );

  const slaTarget = hubOps?.settings.slaTargetMinutes ?? 35;
  const allChecked = dispatchableOrders.length > 0 && selectedOrders.length === dispatchableOrders.length;

  function toggleAll() {
    if (allChecked) setExcludedOrderIds(dispatchableOrders.map((o) => o.id));
    else setExcludedOrderIds([]);
  }

  function toggleOne(id: string) {
    setExcludedOrderIds((prev) => (prev.includes(id) ? prev.filter((x) => x !== id) : [...prev, id]));
  }

  const geocodeSingleOrder = useCallback(
    async (order: PedidoOrderItem): Promise<{ lat: number; lng: number } | null> => {
      const existing = resolveOrderCoords(order);
      if (existing) return existing;
      const address = (order.deliveryAddressSummary || "").trim();
      if (!address) {
        setUnlocalizedOrderIds((prev) => (prev.includes(order.id) ? prev : [...prev, order.id]));
        return null;
      }
      const res = await apiFetch<{ found?: boolean; latitude?: number | null; longitude?: number | null }>(
        "/api/v1/delivery/geocode",
        { method: "POST", body: JSON.stringify({ address, orderId: order.id }) },
        token
      );
      if (res.ok && res.data?.found && typeof res.data.latitude === "number" && typeof res.data.longitude === "number") {
        const pair = { lat: res.data.latitude, lng: res.data.longitude };
        setGeocodedCoords((prev) => ({ ...prev, [order.id]: pair }));
        setUnlocalizedOrderIds((prev) => prev.filter((id) => id !== order.id));
        return pair;
      }
      setUnlocalizedOrderIds((prev) => (prev.includes(order.id) ? prev : [...prev, order.id]));
      return null;
    },
    [resolveOrderCoords, token]
  );

  useEffect(() => {
    if (!open || !token) return;
    const pendingGeo = deliveryOrders.filter(
      (o) =>
        !resolveOrderCoords(o) &&
        (o.deliveryAddressSummary || "").trim().length >= 5 &&
        !autoGeocodeAttemptedRef.current.has(o.id)
    );
    if (pendingGeo.length === 0) return;

    let cancelled = false;
    (async () => {
      for (const ord of pendingGeo.slice(0, 6)) {
        if (cancelled) break;
        autoGeocodeAttemptedRef.current.add(ord.id);
        await geocodeSingleOrder(ord);
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [open, token, deliveryOrders, resolveOrderCoords, geocodeSingleOrder]);

  async function handleGeocodePendingOrders() {
    const targets = deliveryOrders.filter((o) => !resolveOrderCoords(o));
    if (targets.length === 0) return;
    setGeocodingPending(true);
    let localized = 0;
    for (const ord of targets.slice(0, 8)) {
      const geo = await geocodeSingleOrder(ord);
      if (geo) localized++;
    }
    setGeocodingPending(false);
    if (localized > 0) {
      await onRoutesGenerated();
    }
    setStatusMsg(
      localized > 0
        ? `${localized} endereço(s) geocodificado(s) com coordenadas reais no mapa!`
        : "Não foi possível geocodificar alguns endereços com precisão neste momento; nenhum pino fictício foi inserido."
    );
  }

  function openNewCourierForm() {
    setEditingCourierId(null);
    setCourierQuickMode(true);
    setCName("");
    setCPhone("");
    setCPlate("");
    setCVehicleType("1");
    setCCommMode("1");
    setCFixedAmt("6.50");
    setCPctAmt("0");
    setCPerKmAmt("0");
    setCDailyAmt("0");
    setCDocNum("");
    setCPhotoUrl("");
    setCLinkedUserId("");
    setCLoginEmail("");
    setCLoginPassword("");
    setCourierFormOpen(true);
  }

  function openEditCourierForm(c: CourierDto) {
    setEditingCourierId(c.id);
    setCourierQuickMode(false);
    setCName(c.fullName);
    setCPhone(c.phone);
    setCPlate(c.licensePlate || "");
    setCVehicleType(String(c.vehicleTypeCode ?? 1));
    setCCommMode(String(c.commissionModeCode ?? 1));
    setCFixedAmt(String(c.fixedCommissionAmount ?? 6.5));
    setCPctAmt(String(c.freightCommissionPercentage ?? 0));
    setCPerKmAmt(String(c.perKmRateAmount ?? 0));
    setCDailyAmt(String(c.dailyRateAmount ?? 0));
    setCDocNum(c.documentNumber || "");
    setCPhotoUrl(c.photoUrl || "");
    setCLinkedUserId(c.linkedUserId || "");
    setCLoginEmail("");
    setCLoginPassword("");
    setCourierFormOpen(true);
  }

  async function handleSaveCourier(e: React.FormEvent) {
    e.preventDefault();
    const body = {
      fullName: cName.trim(),
      phone: cPhone.trim(),
      vehicleType: Number(cVehicleType),
      commissionMode: Number(cCommMode),
      fixedCommissionAmount: Number(cFixedAmt) || 0,
      freightCommissionPercentage: Number(cPctAmt) || 0,
      perKmRateAmount: Number(cPerKmAmt) || 0,
      dailyRateAmount: Number(cDailyAmt) || 0,
      licensePlate: cPlate.trim() || null,
      documentNumber: courierQuickMode ? null : cDocNum.trim() || null,
      photoUrl: courierQuickMode ? null : cPhotoUrl.trim() || null,
      linkedUserId: cLinkedUserId || null,
      loginEmail: !cLinkedUserId && cLoginEmail.trim() ? cLoginEmail.trim() : null,
      loginPassword: !cLinkedUserId && cLoginPassword.trim() ? cLoginPassword.trim() : null
    };
    const res = editingCourierId
      ? await apiFetch(`/api/v1/delivery/couriers/${editingCourierId}`, { method: "PUT", body: JSON.stringify(body) }, token)
      : await apiFetch("/api/v1/delivery/couriers", { method: "POST", body: JSON.stringify(body) }, token);

    if (res.ok) {
      setCourierFormOpen(false);
      setStatusMsg(editingCourierId ? `Cadastro de ${cName} atualizado!` : `Motoboy ${cName} cadastrado na frota própria!`);
      await onRoutesGenerated();
      await loadHubOps();
    } else {
      setStatusMsg(res.errorMessage || "Erro ao salvar cadastro do motoboy.");
    }
  }

  async function handleCourierAction(courierId: string, action: "Activate" | "Deactivate" | "Suspend" | "Available" | "Offline") {
    const res = await apiFetch(
      `/api/v1/delivery/couriers/${courierId}/status`,
      { method: "POST", body: JSON.stringify({ action }) },
      token
    );
    if (res.ok) {
      setStatusMsg(`Status do motoboy atualizado (${action}).`);
      await onRoutesGenerated();
      await loadHubOps();
    } else {
      setStatusMsg(res.errorMessage || "Erro ao atualizar status do motoboy.");
    }
  }

  async function handleLoadCourierHistory(courierId: string) {
    if (historyCourierId === courierId) {
      setHistoryCourierId(null);
      return;
    }
    const res = await apiFetch<{
      courierName: string;
      totalRuns: number;
      deliveredCount: number;
      totalCommission: number;
      runs: Array<{ id: string; runCode: string; status: string; totalEstimatedDistanceKm: number; commission: number; assignedAtUtc: string }>;
    }>(`/api/v1/delivery/couriers/${courierId}/history`, {}, token);
    if (res.ok && res.data) {
      setHistoryCourierId(courierId);
      setCourierHistoryData(res.data);
    }
  }

  async function handleStartRun(runId: string) {
    setSettlingId(runId);
    const res = await apiFetch(`/api/v1/delivery/dispatch-runs/${runId}/start`, { method: "POST" }, token);
    setSettlingId(null);
    if (res.ok) {
      setStatusMsg("Saída iniciada! Pedidos em entrega e cliente notificado conforme configuração.");
      await onRoutesGenerated();
    } else {
      setStatusMsg(res.errorMessage || "Não foi possível iniciar a rota.");
    }
  }

  async function handleResolveStop(runId: string, stopId: string, adminOverride = false) {
    setSettlingId(stopId);
    const pin = (confirmCodes[stopId] || "").trim();
    const res = await apiFetch(
      `/api/v1/delivery/dispatch-runs/${runId}/stops/${stopId}/resolve`,
      {
        method: "POST",
        body: JSON.stringify({
          delivered: true,
          pinCode: pin || null,
          adminOverride,
          notes: adminOverride ? "Baixa administrativa na central" : "Entrega confirmada"
        })
      },
      token
    );
    setSettlingId(null);
    if (res.ok) {
      setStatusMsg("Parada baixada e pedido concluído!");
      await onRoutesGenerated();
      await loadHubOps();
    } else {
      setStatusMsg(res.errorMessage || "Não foi possível baixar a parada. Informe o PIN do cliente ou use Baixa Admin.");
    }
  }

  async function handleCompleteAllRun(runId: string) {
    setSettlingId(runId);
    const res = await apiFetch(
      `/api/v1/delivery/dispatch-runs/${runId}/complete-all`,
      {
        method: "POST",
        body: JSON.stringify({ adminOverride: true, notes: "Baixa coletiva na Central Logística" })
      },
      token
    );
    setSettlingId(null);
    if (res.ok) {
      setStatusMsg("Baixa completa da rota realizada! Motoboy liberado.");
      await onRoutesGenerated();
      await loadHubOps();
    } else {
      setStatusMsg(res.errorMessage || "Erro ao finalizar toda a rota.");
    }
  }

  async function handleConfirmCancelRun() {
    if (!cancelRunPrompt) return;
    setSettlingId(cancelRunPrompt.runId);
    const res = await apiFetch(
      `/api/v1/delivery/dispatch-runs/${cancelRunPrompt.runId}/cancel`,
      { method: "POST", body: JSON.stringify({ reason: cancelReason.trim() || "Cancelamento operacional" }) },
      token
    );
    setSettlingId(null);
    setCancelRunPrompt(null);
    if (res.ok) {
      setStatusMsg("Romaneio cancelado e pedidos retornados para fila de Prontos!");
      await onRoutesGenerated();
      await loadHubOps();
    } else {
      setStatusMsg(res.errorMessage || "Erro ao cancelar romaneio.");
    }
  }

  async function handleConfirmTransferStop() {
    if (!transferTarget || !transferCourierId) return;
    setSettlingId(transferTarget.stopId);
    const res = await apiFetch(
      `/api/v1/delivery/dispatch-runs/${transferTarget.runId}/stops/${transferTarget.stopId}/transfer`,
      {
        method: "POST",
        body: JSON.stringify({
          targetCourierId: transferCourierId,
          originLatitude: originLat,
          originLongitude: originLng,
          reason: transferReason.trim() || "Transferência operacional"
        })
      },
      token
    );
    setSettlingId(null);
    setTransferTarget(null);
    if (res.ok) {
      setStatusMsg(`Pedido ${transferTarget.orderNumber} transferido com recálculo de rota e comissão!`);
      await onRoutesGenerated();
      await loadHubOps();
    } else {
      setStatusMsg(res.errorMessage || "Erro ao transferir parada.");
    }
  }

  async function handleMoveStopOrder(run: DispatchRunDto, stopId: string, direction: -1 | 1) {
    const pending = run.stops.filter((s) => s.status === "Pending").sort((a, b) => a.stopSequence - b.stopSequence);
    const idx = pending.findIndex((s) => s.id === stopId);
    const swapIdx = idx + direction;
    if (idx < 0 || swapIdx < 0 || swapIdx >= pending.length) return;
    const reordered = [...pending];
    [reordered[idx], reordered[swapIdx]] = [reordered[swapIdx], reordered[idx]];
    const res = await apiFetch(
      `/api/v1/delivery/dispatch-runs/${run.id}/reorder`,
      {
        method: "POST",
        body: JSON.stringify({
          orderedStopIds: reordered.map((s) => s.id),
          originLatitude: originLat,
          originLongitude: originLng
        })
      },
      token
    );
    if (res.ok) {
      setStatusMsg(`Sequência do romaneio ${run.runCode} recalculada!`);
      await onRoutesGenerated();
    } else {
      setStatusMsg(res.errorMessage || "Erro ao reordenar paradas.");
    }
  }

  async function handleResolveOccurrence(occId: string, resolutionStatus: number) {
    const res = await apiFetch(
      `/api/v1/delivery/occurrences/${occId}/resolve`,
      { method: "POST", body: JSON.stringify({ resolutionStatus, notes: "Tratado pela central" }) },
      token
    );
    if (res.ok) {
      setStatusMsg(resolutionStatus === 2 ? "Pedido reenviado para fila de despacho!" : "Ocorrência resolvida e pedido tratado.");
      await onRoutesGenerated();
      await loadHubOps();
    } else {
      setStatusMsg(res.errorMessage || "Erro ao tratar ocorrência.");
    }
  }

  async function handleAutoDispatch() {
    setGenerating(true);
    const res = await apiFetch<{ runCode: string; routesCreated?: number; courierName: string; dispatchedOrders: number; totalEstimatedDistanceKm: number }>(
      "/api/v1/delivery/hub-ops/auto-dispatch",
      { method: "POST" },
      token
    );
    setGenerating(false);
    if (res.ok && res.data) {
      setStatusMsg(
        `Despacho Automático (${res.data.routesCreated || 1} rota(s)): ${res.data.dispatchedOrders} pedido(s) atribuídos a ${res.data.courierName} (${res.data.totalEstimatedDistanceKm.toFixed(1)} km).`
      );
      await onRoutesGenerated();
      await loadHubOps();
    } else {
      setStatusMsg(res.errorMessage || "Nenhum motoboy disponível ou pedido elegível para despacho automático.");
    }
  }

  async function handleSaveHubSettings(patch: Partial<HubOpsPayload["settings"]>) {
    if (!hubOps) return;
    const next = { ...hubOps.settings, ...patch };
    const res = await apiFetch<HubOpsPayload["settings"]>(
      "/api/v1/delivery/hub-ops/settings",
      { method: "PUT", body: JSON.stringify(next) },
      token
    );
    if (res.ok && res.data) {
      setHubOps({ ...hubOps, settings: res.data });
      setStatusMsg("Configurações logísticas atualizadas.");
    }
  }

  async function handleAddShift(e: React.FormEvent) {
    e.preventDefault();
    if (!shiftCourier.trim()) return;
    const matched = couriers.find((c) => c.fullName.toLowerCase() === shiftCourier.trim().toLowerCase());
    const res = await apiFetch<HubOpsPayload["shifts"]>(
      "/api/v1/delivery/hub-ops/shifts",
      {
        method: "POST",
        body: JSON.stringify({
          courierId: matched?.id ?? null,
          courierName: shiftCourier.trim(),
          shiftWindow: shiftWindow.trim(),
          dailyRate: Number(shiftDailyRate) || 0,
          daysCsv: shiftDays.trim() || "Todos os dias"
        })
      },
      token
    );
    if (res.ok && res.data && hubOps) {
      setHubOps({ ...hubOps, shifts: res.data });
      setStatusMsg("Escala / diária cadastrada no banco!");
    }
  }

  async function handleToggleOrDeleteShift(payload: { toggleId?: string; deleteId?: string }) {
    const res = await apiFetch<HubOpsPayload["shifts"]>(
      "/api/v1/delivery/hub-ops/shifts",
      { method: "POST", body: JSON.stringify(payload) },
      token
    );
    if (res.ok && res.data && hubOps) {
      setHubOps({ ...hubOps, shifts: res.data });
    }
  }

  async function handleSendChat(e: React.FormEvent) {
    e.preventDefault();
    if (!chatText.trim()) return;
    const targetName = chatCourierName || couriers[0]?.fullName || "Motoboy";
    const matched = couriers.find((c) => c.fullName === targetName);
    const res = await apiFetch<HubOpsPayload["chatMessages"][number]>(
      "/api/v1/delivery/hub-ops/chat",
      {
        method: "POST",
        body: JSON.stringify({
          courierId: matched?.id ?? null,
          courierName: targetName,
          senderRole: "Loja / Despacho",
          orderNumber: chatOrderRef.trim() || null,
          message: chatText.trim()
        })
      },
      token
    );
    if (res.ok && res.data && hubOps) {
      setHubOps({ ...hubOps, chatMessages: [...hubOps.chatMessages, res.data] });
      setChatText("");
    }
  }

  async function handleConfirmOrderDelivery(order: PedidoOrderItem, adminOverride = false) {
    setSettlingId(order.id);
    const pin = (confirmCodes[order.id] || "").trim();
    const res = await apiFetch(
      "/api/v1/delivery/hub-ops/confirm-delivery",
      {
        method: "POST",
        body: JSON.stringify({
          orderId: order.id,
          confirmationCode: pin || null,
          adminOverride,
          notes: adminOverride ? "Baixa administrativa na Central" : pin ? `Confirmado com PIN ${pin}` : "Confirmado na Central"
        })
      },
      token
    );
    setSettlingId(null);
    if (res.ok) {
      setStatusMsg(`Pedido ${order.orderNumber} confirmado como entregue!`);
      await onRoutesGenerated();
      await loadHubOps();
    } else {
      setStatusMsg(res.errorMessage || "PIN inválido ou obrigatório. Informe o PIN do cliente ou use Baixa Admin.");
    }
  }

  const targetDispatchPool = useMemo(() => {
    const activeSelectedIds = selectedCourierIds.filter((id) =>
      availableCouriers.some((c) => c.id === id)
    );
    const pool = activeSelectedIds.length > 0
      ? availableCouriers.filter((c) => activeSelectedIds.includes(c.id))
      : availableCouriers;
    const count = activeSelectedIds.length > 0 ? pool.length : Math.min(motoboyCount, pool.length);
    return pool.slice(0, Math.max(0, count));
  }, [availableCouriers, selectedCourierIds, motoboyCount]);

  const plannedClustersPreview = useMemo(() => {
    if (selectedOrders.length === 0 || targetDispatchPool.length === 0) return [];
    const buckets = partitionOrdersByProximity(
      originLat,
      originLng,
      selectedOrders,
      (o) => resolveOrderCoords(o) ?? { lat: originLat, lng: originLng },
      targetDispatchPool.length
    );
    return buckets
      .map((ordersGroup, idx) => ({
        courier: targetDispatchPool[idx],
        orders: ordersGroup,
        color: EXCLUSIVE_ROUTE_PALETTE[idx % EXCLUSIVE_ROUTE_PALETTE.length]
      }))
      .filter((item) => item.courier && item.orders.length > 0);
  }, [selectedOrders, targetDispatchPool, originLat, originLng, resolveOrderCoords]);

  async function handleGenerateRoutes(autoStart = false) {
    if (selectedOrders.length === 0) {
      setStatusMsg("Selecione ao menos 1 pedido livre (não vinculado a rota ativa) para despachar.");
      return;
    }

    const activeSelectedIds = selectedCourierIds.filter((id) =>
      availableCouriers.some((c) => c.id === id)
    );
    const pool = activeSelectedIds.length > 0
      ? availableCouriers.filter((c) => activeSelectedIds.includes(c.id))
      : availableCouriers;

    if (pool.length === 0) {
      setStatusMsg("Nenhum motoboy próprio ativo e disponível! Cadastre ou ative um motoboy em '+ Motoboy'.");
      return;
    }

    setGenerating(true);
    setStatusMsg(null);

    try {
      const targetCouriers = activeSelectedIds.length > 0
        ? pool
        : pool.slice(0, Math.min(motoboyCount, pool.length));

      // Resolve/geocodifica antes do agrupamento — bloqueia destino fake na loja se faltar GPS real
      const resolvedCoordMap = new Map<string, { lat: number; lng: number }>();
      const unmappedOrdersList: PedidoOrderItem[] = [];
      for (const o of selectedOrders) {
        let coords = resolveOrderCoords(o);
        if (!coords) coords = await geocodeSingleOrder(o);
        if (coords) {
          resolvedCoordMap.set(o.id, coords);
        } else {
          unmappedOrdersList.push(o);
        }
      }

      if (unmappedOrdersList.length > 0) {
        setPinningOrderId(unmappedOrdersList[0].id);
        setStatusMsg(
          `Bloqueado por segurança (sem destino fake na loja): ${unmappedOrdersList
            .map((o) => o.orderNumber)
            .join(", ")} sem GPS localizado. Clique no mapa para marcar a localização de ${unmappedOrdersList[0].orderNumber}.`
        );
        return;
      }

      const buckets = partitionOrdersByProximity(
        originLat,
        originLng,
        selectedOrders,
        (o) => resolvedCoordMap.get(o.id)!,
        targetCouriers.length
      );

      const results: GeneratedRoute[] = [];
      let startedCount = 0;
      for (let b = 0; b < buckets.length; b++) {
        const group = buckets[b];
        if (group.length === 0) continue;
        const courier = targetCouriers[b];

        const stopsPayload = group.map((o) => {
          const coords = resolvedCoordMap.get(o.id)!;
          return {
            orderId: o.id,
            orderNumber: o.orderNumber,
            customerName: o.customerName,
            destinationAddress: o.deliveryAddressSummary || "Endereço informado no pedido",
            destinationLatitude: coords.lat,
            destinationLongitude: coords.lng,
            deliveryFee: o.netDeliveryFee || 6
          };
        });

        const res = await apiFetch<{
          id?: string;
          totalPlannedDistanceKm?: number;
          stops?: Array<{
            sequenceNumber: number;
            orderNumber: string;
            customerName: string;
            destinationAddress: string;
            destinationLatitude: number;
            destinationLongitude: number;
          }>;
        }>(
          "/api/v1/delivery/dispatch-runs/optimize",
          {
            method: "POST",
            body: JSON.stringify({
              courierId: courier.id,
              originLatitude: originLat,
              originLongitude: originLng,
              stops: stopsPayload,
              notes: `Rota otimizada (proximidade + 2-opt) para ${courier.fullName}`
            })
          },
          token
        );

        if (res.ok && res.data) {
          if (autoStart && res.data.id) {
            const startRes = await apiFetch(`/api/v1/delivery/dispatch-runs/${res.data.id}/start`, { method: "POST" }, token);
            if (startRes.ok) startedCount++;
          }
          const plannedStops = (res.data.stops ?? []).map((s, sIdx) => ({
            sequence: s.sequenceNumber ?? sIdx + 1,
            orderNumber: s.orderNumber,
            customerName: s.customerName,
            address: s.destinationAddress,
            lat: s.destinationLatitude ?? stopsPayload[sIdx]?.destinationLatitude ?? originLat,
            lng: s.destinationLongitude ?? stopsPayload[sIdx]?.destinationLongitude ?? originLng
          }));
          const usedColors = new Set([
            ...Object.values(effectiveRouteColors),
            ...results.map((r) => r.color)
          ]);
          const exclusiveColor =
            EXCLUSIVE_ROUTE_PALETTE.find((hex) => !usedColors.has(hex)) ??
            EXCLUSIVE_ROUTE_PALETTE[b % EXCLUSIVE_ROUTE_PALETTE.length];
          results.push({
            courierName: courier.fullName,
            courierPhone: courier.phone,
            color: exclusiveColor,
            stops: plannedStops,
            estimatedKm: Number(res.data.totalPlannedDistanceKm ?? 0)
          });
        } else {
          setStatusMsg(res.errorMessage || "Erro ao otimizar rota.");
        }
      }

      if (results.length > 0) {
        setGeneratedRoutes(results);
        setStatusMsg(
          autoStart
            ? `${results.length} rota(s) agrupada(s) e ${startedCount} saída(s) iniciada(s) em trânsito!`
            : `Romaneio agrupado por proximidade para ${results.length} motoboy(s)! Clique em 'Iniciar Saída' ao liberar.`
        );
        await onRoutesGenerated();
        await loadHubOps();
      }
    } catch {
      setStatusMsg("Não foi possível gerar o romaneio otimizado.");
    } finally {
      setGenerating(false);
    }
  }

  const effectiveStoreSlug = (hubOps?.storeSlug || storeSlug || loadSession()?.storeSlug || "").trim();

  async function ensureResolvedSlugAsync(): Promise<string> {
    const current = (hubOps?.storeSlug || storeSlug || loadSession()?.storeSlug || "").trim();
    if (current) return current;
    const [hubRes, meRes] = await Promise.all([
      apiFetch<HubOpsPayload>("/api/v1/delivery/hub-ops", {}, token),
      apiFetch<{ storeSlug?: string; storeTradeName?: string }>("/api/v1/auth/me", {}, token)
    ]);
    if (hubRes.ok && hubRes.data) {
      setHubOps(hubRes.data);
    }
    const fetched = (hubRes.data?.storeSlug || meRes.data?.storeSlug || "").trim();
    if (fetched) {
      const curSession = loadSession();
      if (curSession && curSession.storeSlug !== fetched) {
        saveSession({ ...curSession, storeSlug: fetched });
      }
    }
    return fetched;
  }

  function buildClientTrackingUrl(order: PedidoOrderItem): string {
    const slug = effectiveStoreSlug;
    const base = typeof window !== "undefined" ? window.location.origin : "";
    const digits = (order.customerPhone || "").replace(/\D/g, "");
    const suffix = digits.length >= 4 ? `&tel=${encodeURIComponent(digits.slice(-4))}` : "";
    return `${base}/loja/${encodeURIComponent(slug)}?pedido=${encodeURIComponent(order.orderNumber)}${suffix}`;
  }

  async function copyTrackingLink(order: PedidoOrderItem) {
    const url = buildClientTrackingUrl(order);
    try {
      if (typeof navigator !== "undefined" && navigator.clipboard) {
        await navigator.clipboard.writeText(url);
      }
      setStatusMsg(`Link de rastreamento copiado para ${order.orderNumber}!`);
    } catch {
      setStatusMsg(`Link gerado: ${url}`);
    }
  }

  if (!open) return null;

  // Projeção Web Mercator exata alinhada com os tiles 3x3 do OpenStreetMap
  const effectiveCenterLat = mapCenter?.lat ?? originLat;
  const effectiveCenterLng = mapCenter?.lng ?? originLng;
  const originTileFloat = latLngToTileFloat(effectiveCenterLat, effectiveCenterLng, zoom);
  const centerTile = { x: Math.floor(originTileFloat.tx), y: Math.floor(originTileFloat.ty) };

  function projectToPercent(lat: number, lng: number): { left: number; top: number } {
    const pt = latLngToTileFloat(lat, lng, zoom);
    const left = Math.min(96, Math.max(4, ((pt.tx - (centerTile.x - 1)) / 3) * 100));
    const top = Math.min(96, Math.max(4, ((pt.ty - (centerTile.y - 1)) / 3) * 100));
    return { left, top };
  }

  const gpsList = (hubOps?.gpsPositions || []).map((g) => {
    const courierStatus = couriers.find((c) => c.id === g.courierId)?.status ?? g.status;
    if (courierStatus === "Offline") {
      return {
        ...g,
        status: courierStatus,
        hasLiveGps: false,
        latitude: null,
        longitude: null,
        speedKmh: null as number | null,
        lastPingUtc: null
      };
    }
    const live = liveGpsMap[g.courierId];
    const lastPing = live?.updatedAt ?? g.lastPingUtc;
    const lat = live?.lat ?? g.latitude;
    const lng = live?.lng ?? g.longitude;
    const age = formatGpsAge(lastPing, nowTickMs);
    return {
      ...g,
      status: courierStatus,
      hasLiveGps: Boolean(lat != null && lng != null && age.isFresh),
      latitude: lat,
      longitude: lng,
      speedKmh: live?.speedKmh ?? null,
      lastPingUtc: lastPing
    };
  });

  function handleFitAllOnMap() {
    const pts: Array<{ lat: number; lng: number }> = [
      { lat: originLat, lng: originLng },
      ...stopsWithRealCoords.map((s) => ({ lat: s.lat, lng: s.lng })),
      ...gpsList
        .filter((g) => g.hasLiveGps && typeof g.latitude === "number" && typeof g.longitude === "number")
        .map((g) => ({ lat: g.latitude!, lng: g.longitude! }))
    ];
    if (pts.length === 0) {
      setMapCenter(null);
      setZoom(14);
      return;
    }
    const minLat = Math.min(...pts.map((p) => p.lat));
    const maxLat = Math.max(...pts.map((p) => p.lat));
    const minLng = Math.min(...pts.map((p) => p.lng));
    const maxLng = Math.max(...pts.map((p) => p.lng));
    setMapCenter({ lat: (minLat + maxLat) / 2, lng: (minLng + maxLng) / 2 });

    let bestZoom = 8;
    for (let z = 16; z >= 8; z--) {
      const tl = latLngToTileFloat(maxLat, minLng, z);
      const br = latLngToTileFloat(minLat, maxLng, z);
      if (Math.abs(br.tx - tl.tx) <= 2.3 && Math.abs(br.ty - tl.ty) <= 2.3) {
        bestZoom = z;
        break;
      }
    }
    setZoom(bestZoom);
  }

  async function handleAssignPinClick(clientX: number, clientY: number) {
    if (!pinningOrderId || !mapCanvasRef.current) return;
    const rect = mapCanvasRef.current.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return;
    const fracX = (clientX - rect.left) / rect.width;
    const fracY = (clientY - rect.top) / rect.height;
    const tx = centerTile.x - 1 + fracX * 3;
    const ty = centerTile.y - 1 + fracY * 3;
    const coords = tileFloatToLatLng(tx, ty, zoom);
    const targetId = pinningOrderId;
    setPinningOrderId(null);

    const res = await apiFetch(
      `/api/v1/delivery/orders/${targetId}/coordinates`,
      { method: "POST", body: JSON.stringify({ latitude: coords.lat, longitude: coords.lng }) },
      token
    );
    if (res.ok) {
      setGeocodedCoords((prev) => ({ ...prev, [targetId]: coords }));
      setUnlocalizedOrderIds((prev) => prev.filter((id) => id !== targetId));
      setStatusMsg("Localização salva no mapa manualmente para o pedido!");
      await onRoutesGenerated();
    } else {
      setStatusMsg(res.errorMessage || "Não foi possível salvar coordenada manual.");
    }
  }

  function toggleFullscreenTv() {
    const next = !isFullscreenTv;
    setIsFullscreenTv(next);
    if (typeof document !== "undefined") {
      if (next && !document.fullscreenElement) {
        document.documentElement.requestFullscreen?.().catch(() => {});
      } else if (!next && document.fullscreenElement) {
        document.exitFullscreen?.().catch(() => {});
      }
    }
  }

  const overdueOrders = deliveryOrders.filter((o) => formatElapsedMinutes(o.placedAtUtc) > slaTarget);
  const validRuns = recentRuns.filter((r) => r.status !== "Cancelled");
  const totalCommissionDue = validRuns.reduce((sum, r) => sum + r.courierCommissionAmount, 0);
  const totalShiftRates = (hubOps?.shifts || []).filter((s) => s.active).reduce((sum, s) => sum + s.dailyRate, 0);
  const completedDeliveryCount = allDeliveryHistory.filter((o) => o.statusCode === 6).length;
  const openOccurrences = occurrences.filter((o) => o.resolutionStatus === "Pending");
  const courierHubPagination = paginateItems(couriers, courierHubPage, LIST_PAGE_SIZE);

  return (
    <div
      className={`fixed inset-0 z-50 flex items-center justify-center bg-slate-950/85 backdrop-blur-sm ${
        isFullscreenTv ? "p-0" : "p-2 sm:p-3"
      }`}
    >
      <div
        className={`flex flex-col overflow-hidden bg-[#140e24] text-white shadow-2xl ${
          isFullscreenTv
            ? "h-screen w-screen max-w-none max-h-none rounded-none border-0"
            : "h-[95vh] max-h-[95vh] w-full max-w-7xl rounded-2xl border border-rose-500/30 2xl:max-w-[1720px] min-[1920px]:max-w-[97vw]"
        }`}
      >
        {/* Top bar */}
        <div className="flex flex-wrap items-center justify-between gap-3 border-b border-white/10 px-4 py-3 sm:px-5">
          <div>
            <div className="flex flex-wrap items-center gap-2">
              <h2 className="text-base font-extrabold text-white">Central Logística, Rotas | GPS Real</h2>
              <span className="inline-flex items-center gap-1 rounded-full bg-emerald-500/20 px-2.5 py-0.5 text-[10px] font-extrabold text-emerald-300">
                <Radio className="h-3 w-3" /> {rtState === "connected" ? "GPS Ao Vivo Conectado" : "Frota Própria"}
              </span>
              {openOccurrences.length > 0 && (
                <span className="inline-flex items-center gap-1 rounded-full bg-rose-600/30 px-2.5 py-0.5 text-[10px] font-extrabold text-rose-200">
                  <AlertTriangle className="h-3 w-3" /> {openOccurrences.length} ocorrência(s)
                </span>
              )}
              {overdueOrders.length > 0 && (
                <span className="inline-flex items-center gap-1 rounded-full bg-amber-500/20 px-2.5 py-0.5 text-[10px] font-extrabold text-amber-300">
                  <Clock className="h-3 w-3" /> {overdueOrders.length} SLA ({slaTarget}m)
                </span>
              )}
            </div>
            <p className="text-xs text-slate-300">
              Distribuição anti-duplicidade, transferência com recálculo, PIN de entrega, ocorrências e painel exclusivo /entregador.
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              onClick={async () => {
                const slug = await ensureResolvedSlugAsync();
                const url = buildCourierPortalLink(slug);
                if (!url) {
                  setStatusMsg("Não foi possível identificar o slug desta loja.");
                  return;
                }
                try {
                  if (typeof navigator !== "undefined" && navigator.clipboard) {
                    await navigator.clipboard.writeText(url);
                  }
                  setStatusMsg(`Link do App do Motoboy copiado: ${url}`);
                } catch {
                  setStatusMsg(`Link do App do Motoboy: ${url}`);
                }
              }}
              className="inline-flex items-center gap-1 rounded-lg border border-sky-400/40 bg-sky-500/15 px-3 py-1.5 text-xs font-extrabold text-sky-200 hover:bg-sky-500/25"
              title="Copiar link para enviar ao motoboy"
            >
              <Copy className="h-3.5 w-3.5" /> Link Motoboy
            </button>
            <button
              type="button"
              onClick={openNewCourierForm}
              className="inline-flex items-center gap-1 rounded-lg border border-emerald-400/40 bg-emerald-500/15 px-3 py-1.5 text-xs font-extrabold text-emerald-200 hover:bg-emerald-500/25"
            >
              <Plus className="h-3.5 w-3.5" /> Motoboy
            </button>
            <button
              type="button"
              disabled={generating}
              onClick={() => void handleAutoDispatch()}
              className="inline-flex items-center gap-1.5 rounded-lg bg-rose-600 px-3 py-1.5 text-xs font-extrabold text-white shadow hover:bg-rose-500 disabled:opacity-50"
            >
              <Zap className="h-3.5 w-3.5" /> Despacho Automático
            </button>
            <button
              type="button"
              onClick={toggleFullscreenTv}
              className={`inline-flex items-center gap-1.5 rounded-lg border px-3 py-1.5 text-xs font-extrabold transition ${
                isFullscreenTv
                  ? "border-violet-400 bg-violet-600 text-white hover:bg-violet-500"
                  : "border-violet-400/40 bg-violet-500/15 text-violet-200 hover:bg-violet-500/25"
              }`}
              title="Expandir Central Logística | Mapa em Tela Cheia para TV"
            >
              {isFullscreenTv ? <Minimize2 className="h-3.5 w-3.5" /> : <Monitor className="h-3.5 w-3.5" />}
              {isFullscreenTv ? "Sair Tela Cheia" : "Tela Cheia / TV"}
            </button>
            <button
              onClick={() => {
                if (typeof document !== "undefined" && document.fullscreenElement) {
                  document.exitFullscreen?.().catch(() => {});
                }
                setIsFullscreenTv(false);
                onClose();
              }}
              className="rounded-lg border border-white/15 bg-white/5 px-3 py-1.5 text-xs font-semibold text-slate-200 hover:bg-white/15"
            >
              × Fechar
            </button>
          </div>
        </div>

        {/* Navigation sub-tabs */}
        <div className="flex flex-wrap items-center gap-1.5 border-b border-white/10 bg-[#1b1330] px-4 py-2.5 text-xs sm:px-5">
          {[
            { id: "routes" as const, label: "Roteirizador | GPS Ao Vivo", icon: Navigation },
            { id: "orders_sla" as const, label: `SLA, PIN | Ocorrências (${openOccurrences.length})`, icon: ShieldCheck },
            { id: "courier_hub" as const, label: `Frota Própria (${couriers.length}), Escalas | Chat`, icon: Truck },
            { id: "analytics" as const, label: "Taxas, Auditoria | BI", icon: TrendingUp }
          ].map((t) => {
            const Icon = t.icon;
            return (
              <button
                key={t.id}
                type="button"
                onClick={() => setActiveHubTab(t.id)}
                className={`inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 font-bold transition ${
                  activeHubTab === t.id
                    ? "bg-rose-600 text-white shadow"
                    : "bg-white/5 text-slate-300 hover:bg-white/10"
                }`}
              >
                <Icon className="h-3.5 w-3.5" />
                {t.label}
              </button>
            );
          })}
        </div>

        {statusMsg && (
          <div className="flex items-center justify-between border-b border-emerald-400/20 bg-emerald-950/70 px-5 py-2 text-xs font-semibold text-emerald-200">
            <span>{statusMsg}</span>
            <button type="button" onClick={() => setStatusMsg(null)} className="text-emerald-300 underline">Ok</button>
          </div>
        )}

        {/* Modal / Inline Form Cadastro Rápido ou Completo de Motoboy */}
        {courierFormOpen && (
          <form onSubmit={handleSaveCourier} className="border-b border-emerald-400/30 bg-[#1d1533] px-5 py-4 text-xs space-y-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex items-center gap-3">
                <h3 className="text-sm font-extrabold text-white">
                  {editingCourierId ? "Editar Motoboy Próprio" : "Cadastrar Motoboy Próprio"}
                </h3>
                {!editingCourierId && (
                  <button
                    type="button"
                    onClick={() => setCourierQuickMode((q) => !q)}
                    className="rounded-lg bg-white/10 px-2.5 py-1 text-[11px] font-bold text-amber-300 hover:bg-white/20"
                  >
                    {courierQuickMode ? "Abrir Cadastro Completo" : "Usar Cadastro Rápido"}
                  </button>
                )}
              </div>
              <button type="button" onClick={() => setCourierFormOpen(false)} className="text-slate-300 hover:text-white">Cancelar</button>
            </div>
            <div className="grid gap-2.5 sm:grid-cols-4">
              <input value={cName} onChange={(e) => setCName(e.target.value)} required placeholder="Nome completo *" className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 text-white" />
              <input value={cPhone} onChange={(e) => setCPhone(e.target.value)} required placeholder="WhatsApp com DDD *" className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 font-mono text-white" />
              <input value={cPlate} onChange={(e) => setCPlate(e.target.value.toUpperCase())} placeholder="Placa (ex: ABC-1D23)" className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 font-mono text-white" />
              <select value={cLinkedUserId} onChange={(e) => setCLinkedUserId(e.target.value)} className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 text-white">
                <option value="">Vincular login existente (/entregador)...</option>
                {courierUsers.map((u) => (
                  <option key={u.id} value={u.id}>{u.fullName} ({u.email})</option>
                ))}
              </select>

              {!cLinkedUserId && (
                <>
                  <input
                    type="email"
                    value={cLoginEmail}
                    onChange={(e) => setCLoginEmail(e.target.value)}
                    placeholder="Criar/vincular e-mail login (/entregador)"
                    className="rounded-lg border border-sky-400/30 bg-[#140e24] px-3 py-1.5 text-white sm:col-span-2"
                  />
                  <input
                    type="password"
                    value={cLoginPassword}
                    onChange={(e) => setCLoginPassword(e.target.value)}
                    placeholder="Senha inicial do motoboy (mín. 8)"
                    className="rounded-lg border border-sky-400/30 bg-[#140e24] px-3 py-1.5 text-white sm:col-span-2"
                  />
                </>
              )}

              {!courierQuickMode && (
                <>
                  <select value={cVehicleType} onChange={(e) => setCVehicleType(e.target.value)} className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 text-white">
                    <option value="1">Moto</option>
                    <option value="2">Bicicleta / E-bike</option>
                    <option value="3">Carro Utilitário</option>
                  </select>
                  <select value={cCommMode} onChange={(e) => setCCommMode(e.target.value)} className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 text-white">
                    <option value="1">Comissão Fixa / Entrega</option>
                    <option value="2">% do Frete</option>
                    <option value="3">Mista (Fixa + %)</option>
                    <option value="4">Por KM Rodado</option>
                  </select>
                  <input type="number" step="0.5" value={cFixedAmt} onChange={(e) => setCFixedAmt(e.target.value)} placeholder="Valor Fixo R$" className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 font-mono text-white" />
                  <input type="number" step="1" value={cPctAmt} onChange={(e) => setCPctAmt(e.target.value)} placeholder="% Frete" className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 font-mono text-white" />
                  <input type="number" step="0.5" value={cPerKmAmt} onChange={(e) => setCPerKmAmt(e.target.value)} placeholder="R$ por KM" className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 font-mono text-white" />
                  <input type="number" step="1" value={cDailyAmt} onChange={(e) => setCDailyAmt(e.target.value)} placeholder="Diária Base R$" className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 font-mono text-white" />
                  <input value={cDocNum} onChange={(e) => setCDocNum(e.target.value)} placeholder="CPF ou CNH (opc.)" className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 font-mono text-white" />
                  <input value={cPhotoUrl} onChange={(e) => setCPhotoUrl(e.target.value)} placeholder="URL Foto (opc.)" className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 text-white" />
                </>
              )}
            </div>
            <button type="submit" className="rounded-lg bg-emerald-600 px-4 py-1.5 font-extrabold text-white hover:bg-emerald-500">
              {editingCourierId ? "Salvar Alterações" : "Cadastrar Motoboy"}
            </button>
          </form>
        )}

        {/* Prompt Cancelamento de Rota */}
        {cancelRunPrompt && (
          <div className="flex flex-wrap items-center gap-2 border-b border-rose-500/40 bg-rose-950/60 px-5 py-3 text-xs">
            <span className="font-bold text-rose-200">Cancelar rota {cancelRunPrompt.runCode}:</span>
            <input value={cancelReason} onChange={(e) => setCancelReason(e.target.value)} placeholder="Motivo do cancelamento *" className="flex-1 rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 text-white" />
            <button type="button" onClick={() => void handleConfirmCancelRun()} className="rounded-lg bg-rose-600 px-3 py-1.5 font-bold text-white hover:bg-rose-500">Confirmar Cancelamento</button>
            <button type="button" onClick={() => setCancelRunPrompt(null)} className="text-slate-300 underline">Voltar</button>
          </div>
        )}

        {/* Prompt Transferência de Parada entre Motoboys */}
        {transferTarget && (
          <div className="flex flex-wrap items-center gap-2 border-b border-amber-500/40 bg-amber-950/50 px-5 py-3 text-xs">
            <span className="font-bold text-amber-200">Transferir {transferTarget.orderNumber} para:</span>
            <select value={transferCourierId} onChange={(e) => setTransferCourierId(e.target.value)} className="rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 text-white">
              <option value="">Escolha o novo motoboy...</option>
              {activeEligibleCouriers
                .filter((c) => c.id !== transferTarget.currentCourierId)
                .map((c) => (
                  <option key={c.id} value={c.id}>{c.fullName} ({c.status})</option>
                ))}
            </select>
            <input value={transferReason} onChange={(e) => setTransferReason(e.target.value)} placeholder="Motivo da transferência" className="min-w-[160px] flex-1 rounded-lg border border-white/20 bg-[#140e24] px-3 py-1.5 text-white" />
            <button type="button" disabled={!transferCourierId} onClick={() => void handleConfirmTransferStop()} className="rounded-lg bg-amber-500 px-3 py-1.5 font-extrabold text-slate-950 hover:bg-amber-400 disabled:opacity-50">Confirmar Transferência</button>
            <button type="button" onClick={() => setTransferTarget(null)} className="text-slate-300 underline">Voltar</button>
          </div>
        )}

        {/* TAB 1: ROTEIRIZADOR & GPS */}
        {activeHubTab === "routes" && (
          <div className="grid flex-1 overflow-y-auto lg:grid-cols-12">
            {/* Map Canvas com aspect 1:1 para projeção exata dos pins OSM */}
            <div
              className={`relative flex min-h-[420px] items-center justify-center overflow-hidden bg-[#0e0a1a] ${
                isFullscreenTv ? "lg:col-span-8" : "lg:col-span-7 2xl:col-span-8"
              }`}
            >
              <div
                ref={mapCanvasRef}
                onPointerDown={(e) => {
                  if (pinningOrderId) return;
                  if ((e.target as HTMLElement).closest("button, select, a")) return;
                  panDragRef.current = {
                    startX: e.clientX,
                    startY: e.clientY,
                    startLat: effectiveCenterLat,
                    startLng: effectiveCenterLng,
                    moved: false
                  };
                }}
                onPointerMove={(e) => {
                  const drag = panDragRef.current;
                  if (!drag || !mapCanvasRef.current) return;
                  const dx = e.clientX - drag.startX;
                  const dy = e.clientY - drag.startY;
                  if (!drag.moved && Math.hypot(dx, dy) < 5) return;
                  drag.moved = true;
                  const rect = mapCanvasRef.current.getBoundingClientRect();
                  if (rect.width <= 0 || rect.height <= 0) return;
                  const baseFloat = latLngToTileFloat(drag.startLat, drag.startLng, zoom);
                  const nextCenter = tileFloatToLatLng(
                    baseFloat.tx - (dx / rect.width) * 3,
                    baseFloat.ty - (dy / rect.height) * 3,
                    zoom
                  );
                  setMapCenter(nextCenter);
                }}
                onPointerUp={(e) => {
                  const wasMoved = panDragRef.current?.moved ?? false;
                  panDragRef.current = null;
                  if (!wasMoved && pinningOrderId) {
                    void handleAssignPinClick(e.clientX, e.clientY);
                  }
                }}
                onPointerCancel={() => {
                  panDragRef.current = null;
                }}
                className={`relative aspect-square w-full select-none overflow-hidden bg-slate-200 ${
                  pinningOrderId ? "cursor-crosshair" : "cursor-grab active:cursor-grabbing"
                } ${
                  isFullscreenTv
                    ? "max-w-[min(85vh,1060px)]"
                    : "max-w-[min(78vh,840px)] min-[1920px]:max-w-[min(82vh,960px)]"
                }`}
              >
                <div className="pointer-events-none absolute inset-0 grid grid-cols-3 grid-rows-3 opacity-95">
                  {[-1, 0, 1].flatMap((dy) =>
                    [-1, 0, 1].map((dx) => (
                      <img
                        key={`${zoom}-${centerTile.x + dx}-${centerTile.y + dy}`}
                        src={`https://tile.openstreetmap.org/${zoom}/${centerTile.x + dx}/${centerTile.y + dy}.png`}
                        alt=""
                        draggable={false}
                        className="h-full w-full object-fill"
                        onError={(e) => {
                          (e.currentTarget as HTMLImageElement).style.opacity = "0";
                        }}
                      />
                    ))
                  )}
                </div>

                {/* Pinning banner */}
                {pinningOrderId && (
                  <div className="absolute right-3 top-3 z-30 flex items-center gap-2 rounded-xl border border-amber-300 bg-slate-950/90 px-3 py-2 text-xs font-bold text-amber-200 shadow-lg">
                    <MapPin className="h-4 w-4 text-amber-400" />
                    <span>Clique no mapa para marcar a localização deste pedido</span>
                    <button
                      type="button"
                      onClick={(e) => {
                        e.stopPropagation();
                        setPinningOrderId(null);
                      }}
                      className="rounded bg-white/15 px-2 py-0.5 text-[10px] text-white hover:bg-white/25"
                    >
                      Cancelar
                    </button>
                  </div>
                )}

                {/* Live Follow Banner */}
                {followingCourierId && (() => {
                  const followed = gpsList.find((g) => g.courierId === followingCourierId);
                  if (!followed) return null;
                  return (
                    <div
                      data-testid="map-following-courier-banner"
                      className="absolute right-3 top-3 z-30 flex items-center gap-2 rounded-xl border border-sky-400 bg-slate-950/90 px-3 py-1.5 text-xs font-bold text-sky-200 shadow-lg"
                    >
                      <Navigation className="h-3.5 w-3.5 text-sky-400" />
                      <span>Acompanhando {followed.courierName.split(" ")[0]} ao vivo</span>
                      <button
                        type="button"
                        onClick={(e) => {
                          e.stopPropagation();
                          setFollowingCourierId(null);
                        }}
                        className="rounded bg-white/15 px-2 py-0.5 text-[10px] text-white hover:bg-white/25"
                      >
                        Soltar
                      </button>
                    </div>
                  );
                })()}

                {/* Zoom + Fit/Center + Filter overlay */}
                <div className="absolute left-3 top-3 z-30 flex flex-col gap-2">
                  <div className="flex w-fit flex-col overflow-hidden rounded-lg border border-slate-300 bg-white text-slate-900 shadow">
                    <button type="button" onClick={() => setZoom((z) => Math.min(16, z + 1))} className="border-b border-slate-200 px-2.5 py-1 text-sm font-bold hover:bg-slate-100">+</button>
                    <button type="button" onClick={() => setZoom((z) => Math.max(8, z - 1))} className="border-b border-slate-200 px-2.5 py-1 text-sm font-bold hover:bg-slate-100">-</button>
                    <button
                      type="button"
                      onClick={() => handleFitAllOnMap()}
                      title="Enquadrar loja, pedidos e motoboys"
                      className="border-b border-slate-200 p-1.5 hover:bg-slate-100"
                    >
                      <Maximize2 className="h-3.5 w-3.5" />
                    </button>
                    <button
                      type="button"
                      onClick={() => {
                        setMapCenter(null);
                        setZoom(14);
                      }}
                      title="Centralizar na loja"
                      className="p-1.5 hover:bg-slate-100"
                    >
                      <Crosshair className="h-3.5 w-3.5" />
                    </button>
                  </div>
                  <select
                    value={filterMode}
                    onChange={(e) => setFilterMode(e.target.value as typeof filterMode)}
                    className="rounded-lg border border-slate-300 bg-white px-2.5 py-1 text-[11px] font-bold text-slate-800 shadow"
                  >
                    <option value="ACTIVE">Ativos ({deliveryOrders.length})</option>
                    <option value="READY">Prontos</option>
                    <option value="DISPATCHED">Em Entrega</option>
                  </select>
                  <button
                    type="button"
                    data-testid="toggle-route-lines-btn"
                    onClick={() => setShowAllRouteLines((v) => !v)}
                    className={`rounded-lg border px-2.5 py-1 text-[11px] font-extrabold shadow transition ${
                      showAllRouteLines
                        ? "border-violet-500 bg-violet-600 text-white"
                        : "border-slate-300 bg-white text-slate-800 hover:bg-slate-50"
                    }`}
                    title="Por padrão, a linha da rota aparece apenas quando você clica em um pedido"
                  >
                    {showAllRouteLines ? "Linhas: Todas" : "Linhas: Ao clicar pedido"}
                  </button>
                  {unmappedCount > 0 && (
                    <button
                      type="button"
                      disabled={geocodingPending}
                      onClick={() => void handleGeocodePendingOrders()}
                      className="inline-flex items-center gap-1 rounded-lg bg-amber-500 px-2.5 py-1 text-[11px] font-extrabold text-slate-950 shadow hover:bg-amber-400 disabled:opacity-50"
                    >
                      <MapPin className="h-3 w-3" /> {geocodingPending ? "Buscando GPS..." : `Geocodificar (${unmappedCount})`}
                    </button>
                  )}
                </div>

                <svg viewBox="0 0 100 100" preserveAspectRatio="none" className="pointer-events-none absolute inset-0 z-10 h-full w-full">
                  {(() => {
                    const focusedOrderRouteId = pinnedOrderId ? orderAssignmentMap[pinnedOrderId]?.runId ?? null : null;
                    const focusedRouteTarget = focusedOrderRouteId ?? pinnedRouteId ?? hoveredRouteId;
                    const pinnedOrderObj = pinnedOrderId ? orderByIdMap[pinnedOrderId] : null;

                    if (activeRenderRoutes.length > 0) {
                      const visibleRoutes = showAllRouteLines
                        ? activeRenderRoutes
                        : activeRenderRoutes.filter((r) => r.runId === focusedRouteTarget);

                      return visibleRoutes.map((route) => {
                        const pathNodes =
                          route.streetPoints && route.streetPoints.length >= 2
                            ? route.streetPoints
                            : [
                                { lat: originLat, lng: originLng },
                                ...route.waypoints.map((w) => ({ lat: w.lat, lng: w.lng }))
                              ];
                        const pts = pathNodes
                          .map((pt) => {
                            const p = projectToPercent(pt.lat, pt.lng);
                            return `${p.left},${p.top}`;
                          })
                          .join(" ");
                        const isRouteFocused = hoveredRouteId === route.runId || pinnedRouteId === route.runId || focusedOrderRouteId === route.runId;
                        return (
                          <g
                            key={route.runId}
                            className="pointer-events-auto cursor-pointer"
                            onMouseEnter={() => setHoveredRouteId(route.runId)}
                            onMouseLeave={() => setHoveredRouteId((prev) => (prev === route.runId ? null : prev))}
                            onClick={(e) => {
                              e.stopPropagation();
                              setPinnedRouteId((prev) => (prev === route.runId ? null : route.runId));
                            }}
                          >
                            {/* Halo branco para alto contraste sobre ruas do mapa */}
                            <polyline
                              points={pts}
                              fill="none"
                              stroke="#ffffff"
                              strokeOpacity={0.85}
                              strokeWidth={isRouteFocused ? "2.4" : "1.8"}
                              strokeLinecap="round"
                              strokeLinejoin="round"
                            />
                            {/* Trajeto real colorido com a cor exclusiva do entregador */}
                            <polyline
                              points={pts}
                              fill="none"
                              stroke={route.color}
                              strokeWidth={isRouteFocused ? "1.65" : "1.15"}
                              strokeLinecap="round"
                              strokeLinejoin="round"
                              strokeDasharray={route.status === "Assigned" ? "2.2 1.1" : undefined}
                            />
                            {/* Área de toque/hover invisível mais larga */}
                            <polyline points={pts} fill="none" stroke="transparent" strokeWidth="4.2" />
                          </g>
                        );
                      });
                    }

                    const visibleGenerated = showAllRouteLines
                      ? generatedRoutes
                      : generatedRoutes.filter(
                          (route) =>
                            pinnedOrderObj &&
                            route.stops.some((s) => s.orderNumber === pinnedOrderObj.orderNumber)
                        );

                    return visibleGenerated.map((route, rIdx) => {
                      const originPos = projectToPercent(originLat, originLng);
                      const pts = [
                        `${originPos.left},${originPos.top}`,
                        ...route.stops.map((s) => {
                          const p = projectToPercent(s.lat, s.lng);
                          return `${p.left},${p.top}`;
                        })
                      ].join(" ");
                      return (
                        <polyline
                          key={rIdx}
                          points={pts}
                          fill="none"
                          stroke={route.color}
                          strokeWidth="1.2"
                          strokeDasharray="2 1"
                        />
                      );
                    });
                  })()}
                </svg>

                {/* Tooltip flutuante de Rota ao passar o mouse ou tocar */}
                {(() => {
                  const targetRouteId = hoveredRouteId || pinnedRouteId;
                  const activeRoute = targetRouteId
                    ? activeRenderRoutes.find((r) => r.runId === targetRouteId)
                    : null;
                  if (!activeRoute || activeRoute.waypoints.length === 0) return null;
                  const midStop = activeRoute.waypoints[Math.floor(activeRoute.waypoints.length / 2)];
                  const midPos = projectToPercent(midStop.lat, midStop.lng);
                  const anchorLeft = Math.min(78, Math.max(22, midPos.left));
                  const anchorTop = midPos.top < 30 ? midPos.top + 8 : midPos.top - 8;
                  const translateY = midPos.top < 30 ? "translateY(0)" : "translateY(-100%)";
                  return (
                    <div
                      style={{ left: `${anchorLeft}%`, top: `${anchorTop}%`, transform: `translate(-50%, 0) ${translateY}` }}
                      className="pointer-events-auto absolute z-40 w-60 rounded-xl border border-slate-700 bg-slate-950/95 p-2.5 text-[11px] text-white shadow-2xl backdrop-blur"
                      onClick={(e) => e.stopPropagation()}
                    >
                      <div className="flex items-center justify-between gap-2">
                        <span className="inline-flex items-center gap-1.5 font-extrabold">
                          <span className="h-2.5 w-2.5 rounded-full border border-white" style={{ backgroundColor: activeRoute.color }} />
                          {activeRoute.runCode}
                        </span>
                        {pinnedRouteId === activeRoute.runId && (
                          <button type="button" onClick={() => setPinnedRouteId(null)} className="text-slate-400 hover:text-white">✕</button>
                        )}
                      </div>
                      <div className="mt-1 text-slate-200">
                        <span className="font-semibold text-slate-400">Entregador: </span>
                        <span className="font-bold text-white">{activeRoute.courierName ?? "Não vinculado"}</span>
                      </div>
                      <div className="mt-0.5 text-slate-300">
                        {activeRoute.waypoints.length} parada(s) · ~{activeRoute.estimatedKm.toFixed(1)} km ·{" "}
                        {activeRoute.streetPoints ? "Trajeto viário real" : "Coordenadas reais"}
                      </div>
                      <div className="mt-1 flex flex-wrap gap-1">
                        {activeRoute.waypoints.map((w, idx) => (
                          <span key={w.orderId} className="rounded bg-white/10 px-1.5 py-0.5 font-mono text-[10px]">
                            {idx + 1}. #{w.orderNumber.replace(/^#/, "")}
                          </span>
                        ))}
                      </div>
                    </div>
                  );
                })()}

                {/* Store Origin */}
                {(() => {
                  const p = projectToPercent(originLat, originLng);
                  return (
                    <div style={{ left: `${p.left}%`, top: `${p.top}%` }} className="absolute z-20 -translate-x-1/2 -translate-y-1/2" title={`${storeName} (Ponto de Partida)`}>
                      <div className="flex h-10 w-10 items-center justify-center rounded-full border-2 border-white bg-slate-900 text-[10px] font-extrabold text-white shadow-lg">LOJA</div>
                    </div>
                  );
                })()}

                {/* Live Courier GPS Markers (SVG motinha real, somente Online e com sinal recente <= 5m) */}
                {gpsList
                  .filter((g) => g.hasLiveGps && g.latitude != null && g.longitude != null)
                  .map((g) => {
                    const p = projectToPercent(g.latitude!, g.longitude!);
                    const courierRun = activePersistedRuns.find((r) => r.courierId === g.courierId);
                    const courierRouteColor = courierRun ? effectiveRouteColors[courierRun.id] : undefined;
                    const age = formatGpsAge(g.lastPingUtc, nowTickMs);
                    const isFollowingThis = followingCourierId === g.courierId;
                    const isPopoverOpen = selectedGpsCourierId === g.courierId;
                    const markerColor = courierRouteColor || "#059669";
                    const popoverAlignClass =
                      p.left > 65 ? "right-0" : p.left < 35 ? "left-0" : "left-1/2 -translate-x-1/2";
                    const popoverVerticalClass = p.top < 42 ? "top-full mt-2" : "bottom-full mb-2";

                    return (
                      <div
                        key={g.courierId}
                        style={{ left: `${p.left}%`, top: `${p.top}%` }}
                        className={`absolute -translate-x-1/2 -translate-y-1/2 ${isPopoverOpen ? "z-50" : isFollowingThis ? "z-40" : "z-30"}`}
                        onClick={(e) => e.stopPropagation()}
                      >
                        <button
                          type="button"
                          data-testid={`courier-gps-marker-${g.courierId}`}
                          onClick={() => setSelectedGpsCourierId((prev) => (prev === g.courierId ? null : g.courierId))}
                          style={{ backgroundColor: markerColor }}
                          className={`group relative flex items-center gap-1.5 rounded-full border-2 px-2.5 py-1 text-[10px] font-extrabold text-white shadow-lg transition hover:scale-105 ${
                            isFollowingThis ? "border-amber-300 ring-4 ring-amber-400/35" : "border-white"
                          }`}
                          title={`${g.courierName} · GPS ao vivo (${age.label})`}
                        >
                          {age.isFresh && (
                            <span
                              style={{ backgroundColor: markerColor }}
                              className="pointer-events-none absolute -inset-1 -z-10 animate-ping rounded-full opacity-40"
                            />
                          )}
                          <CourierVehicleSvg vehicleType={g.vehicleType} />
                          <span className="max-w-[74px] truncate">{g.courierName.split(" ")[0]}</span>
                          <span className="rounded bg-black/30 px-1 py-0.5 font-mono text-[9px] font-bold">
                            {age.label}
                          </span>
                        </button>

                        {isPopoverOpen && (
                          <div
                            className={`absolute ${popoverAlignClass} ${popoverVerticalClass} z-50 w-60 rounded-xl border border-white/20 bg-slate-950/95 p-3 text-left text-[11px] text-white shadow-2xl backdrop-blur-md`}
                          >
                            <div className="flex items-start justify-between gap-2">
                              <div>
                                <div className="font-extrabold text-white">{g.courierName}</div>
                                <div className="text-[10px] text-emerald-300">
                                  GPS Real · {age.label}
                                  {typeof g.speedKmh === "number" && g.speedKmh > 0
                                    ? ` · ${Math.round(g.speedKmh)} km/h`
                                    : ""}
                                </div>
                              </div>
                              <button
                                type="button"
                                onClick={() => setSelectedGpsCourierId(null)}
                                className="rounded px-1 text-slate-400 hover:bg-white/10 hover:text-white"
                              >
                                ✕
                              </button>
                            </div>
                            {courierRun && (
                              <div className="mt-1.5 rounded-lg border border-white/10 bg-white/5 px-2 py-1 text-[10px] text-slate-200">
                                Rota <span className="font-mono font-bold text-amber-300">{courierRun.runCode}</span> ·{" "}
                                {courierRun.stops.filter((s) => s.status === "Pending").length} parada(s) pendente(s)
                              </div>
                            )}
                            <div className="mt-2 flex items-center gap-1.5">
                              <button
                                type="button"
                                data-testid={`follow-courier-btn-${g.courierId}`}
                                onClick={() => {
                                  if (isFollowingThis) {
                                    setFollowingCourierId(null);
                                  } else {
                                    setFollowingCourierId(g.courierId);
                                    setMapCenter({ lat: g.latitude!, lng: g.longitude! });
                                    setZoom((z) => Math.max(z, 15));
                                  }
                                }}
                                className={`flex flex-1 items-center justify-center gap-1 rounded-lg px-2 py-1.5 text-[10px] font-extrabold transition ${
                                  isFollowingThis
                                    ? "bg-amber-400 text-slate-950"
                                    : "bg-emerald-600 text-white hover:bg-emerald-500"
                                }`}
                              >
                                <Crosshair className="h-3 w-3" />
                                {isFollowingThis ? "Parar de acompanhar" : "Acompanhar no mapa"}
                              </button>
                            </div>
                          </div>
                        )}
                      </div>
                    );
                  })}

                {/* Real Coordinate Order Stop Pins (somente pedidos ativos com cores reais de status + anel da rota exclusiva) */}
                {stopsWithRealCoords.map(({ order, lat, lng }) => {
                  const p = projectToPercent(lat, lng);
                  const isAssigned = activeOrderSet.has(order.id);
                  const isSelected = !isAssigned && !excludedOrderIds.includes(order.id);
                  const assignment = orderAssignmentMap[order.id] ?? null;
                  const appearance = getOrderMarkerAppearance(order.statusCode, assignment);
                  const cleanOrderNum = order.orderNumber.replace(/^#/, "");
                  const isTooltipOpen = hoveredOrderId === order.id || pinnedOrderId === order.id;

                  const tooltipAlignClass =
                    p.left > 65 ? "right-0" : p.left < 35 ? "left-0" : "left-1/2 -translate-x-1/2";
                  const tooltipVerticalClass = p.top < 36 ? "top-full mt-2" : "bottom-full mb-2";

                  return (
                    <div
                      key={order.id}
                      style={{ left: `${p.left}%`, top: `${p.top}%` }}
                      className={`absolute -translate-x-1/2 -translate-y-1/2 ${isTooltipOpen ? "z-40" : "z-20"}`}
                      onMouseEnter={() => setHoveredOrderId(order.id)}
                      onMouseLeave={() => setHoveredOrderId((prev) => (prev === order.id ? null : prev))}
                    >
                      <button
                        type="button"
                        data-order-marker={cleanOrderNum}
                        data-status-code={order.statusCode}
                        data-status-color={appearance.fillHex}
                        data-route-color={appearance.routeColor ?? ""}
                        onClick={() => {
                          setPinnedOrderId((prev) => (prev === order.id ? null : order.id));
                          if (!isAssigned) toggleOne(order.id);
                        }}
                        style={{
                          backgroundColor: appearance.fillHex,
                          color: appearance.textHex,
                          boxShadow: appearance.ringHex
                            ? `0 0 0 3px ${appearance.ringHex}, 0 4px 12px rgba(0,0,0,0.5)`
                            : "0 4px 10px rgba(0,0,0,0.4)"
                        }}
                        className={`flex items-center gap-1 rounded-full border-2 border-white px-2.5 py-1 text-[11px] font-extrabold tracking-tight transition hover:scale-105 ${
                          !isAssigned && !isSelected ? "opacity-70 ring-1 ring-slate-900/40" : ""
                        }`}
                        aria-label={`Pedido #${cleanOrderNum} - ${appearance.statusLabel}`}
                      >
                        <span>#{cleanOrderNum}</span>
                        {assignment && (
                          <span
                            className="inline-block h-2 w-2 rounded-full border border-white"
                            style={{ backgroundColor: assignment.routeColor }}
                          />
                        )}
                      </button>

                      {isTooltipOpen && (
                        <div
                          role="tooltip"
                          data-order-tooltip={cleanOrderNum}
                          onClick={(e) => e.stopPropagation()}
                          className={`absolute ${tooltipVerticalClass} ${tooltipAlignClass} z-50 w-64 rounded-xl border border-slate-700 bg-slate-950/95 p-3 text-left text-[11px] text-white shadow-2xl backdrop-blur`}
                        >
                          <div className="flex items-center justify-between gap-2">
                            <span className="font-mono text-xs font-extrabold text-amber-300">
                              #{cleanOrderNum}
                            </span>
                            <div className="flex items-center gap-1.5">
                              <span
                                style={{ backgroundColor: appearance.fillHex, color: appearance.textHex }}
                                className="rounded-full px-2 py-0.5 text-[10px] font-extrabold"
                              >
                                {appearance.statusLabel}
                              </span>
                              {pinnedOrderId === order.id && (
                                <button
                                  type="button"
                                  onClick={() => setPinnedOrderId(null)}
                                  className="rounded px-1 text-slate-400 hover:bg-white/10 hover:text-white"
                                  aria-label="Fechar detalhes"
                                >
                                  ✕
                                </button>
                              )}
                            </div>
                          </div>
                          <div className="mt-1.5 font-bold text-white">{order.customerName}</div>
                          <div className="mt-0.5 text-[10px] leading-snug text-slate-300">
                            {order.deliveryAddressSummary || "Endereço de entrega não informado"}
                          </div>
                          {appearance.courierName && (
                            <div className="mt-2 flex items-center gap-1.5 rounded-lg border border-white/10 bg-white/5 px-2 py-1 text-[10px]">
                              <span
                                className="inline-block h-2.5 w-2.5 shrink-0 rounded-full border border-white"
                                style={{ backgroundColor: appearance.routeColor || undefined }}
                              />
                              <span className="font-semibold text-slate-200">
                                Entregador: <strong className="text-white">{appearance.courierName}</strong>
                              </span>
                              {appearance.runCode && (
                                <span className="ml-auto font-mono text-[9px] text-slate-400">
                                  {appearance.runCode}
                                </span>
                              )}
                            </div>
                          )}
                        </div>
                      )}
                    </div>
                  );
                })}
              </div>

              {/* Legenda de Cores de Status + Rotas Exclusivas + Aviso sem GPS */}
              <div className="pointer-events-none absolute bottom-2 left-2 right-2 z-20 flex flex-wrap items-end justify-between gap-2">
                <div className="pointer-events-auto flex max-w-[75%] flex-wrap items-center gap-1.5 rounded-lg bg-slate-950/90 px-2.5 py-1.5 text-[10px] font-bold text-white shadow backdrop-blur">
                  <span className="inline-flex items-center gap-1">
                    <span className="h-2.5 w-2.5 rounded-full border border-white" style={{ backgroundColor: ORDER_STATUS_VISUALS[1].fillHex }} />
                    Recebido
                  </span>
                  <span className="inline-flex items-center gap-1">
                    <span className="h-2.5 w-2.5 rounded-full border border-white" style={{ backgroundColor: ORDER_STATUS_VISUALS[3].fillHex }} />
                    Preparo
                  </span>
                  <span className="inline-flex items-center gap-1">
                    <span className="h-2.5 w-2.5 rounded-full border border-white" style={{ backgroundColor: ORDER_STATUS_VISUALS[4].fillHex }} />
                    Pronto
                  </span>
                  {activeRenderRoutes.map((r) => (
                    <span key={r.runId} className="inline-flex items-center gap-1 border-l border-white/20 pl-1.5">
                      <span className="h-2.5 w-2.5 rounded-full border border-white" style={{ backgroundColor: r.color }} />
                      {r.courierName ? r.courierName.split(" ")[0] : r.runCode}
                    </span>
                  ))}
                  {unmappedOrderNumbers.length > 0 && (
                    <span
                      className="inline-flex items-center gap-1 rounded bg-amber-500/20 px-1.5 py-0.5 text-amber-300"
                      title={`Pedidos com endereço não geocodificado: ${unmappedOrderNumbers.join(", ")}`}
                    >
                      ⚠ {unlocalizedOrderIds.length > 0 ? "Não localizado(s)" : "Sem coordenadas"}: {unmappedOrderNumbers.slice(0, 3).join(", ")}
                      {unmappedOrderNumbers.length > 3 ? ` +${unmappedOrderNumbers.length - 3}` : ""}
                    </span>
                  )}
                </div>

                <div className="rounded bg-white/95 px-2.5 py-1 text-[10px] font-bold text-slate-800 shadow">
                  {stopsWithRealCoords.length} pin(s) reais · {gpsList.filter((g) => g.hasLiveGps).length} moto(s) GPS · Zoom {zoom}x
                </div>
              </div>
            </div>

            {/* Right Routing Sidebar */}
            <div
              className={`flex flex-col gap-3 border-t border-white/10 p-4 sm:p-5 lg:border-l lg:border-t-0 ${
                isFullscreenTv ? "lg:col-span-4 overflow-y-auto" : "lg:col-span-5 2xl:col-span-4"
              }`}
            >
              <div className="flex items-center justify-between">
                <h3 className="text-sm font-bold text-amber-300">Roteirizador Frota Própria</h3>
                <span className="rounded-full bg-white/10 px-2.5 py-0.5 text-[11px] text-slate-200">
                  {selectedOrders.length} livres / {deliveryOrders.length} ativos
                </span>
              </div>

              <div className="rounded-xl border border-violet-400/25 bg-violet-950/50 p-3">
                <div className="text-[10px] font-bold tracking-wider text-violet-300">PONTO DE PARTIDA (LOJA)</div>
                <div className="mt-0.5 text-sm font-bold text-white">{storeName}</div>
                <div className="text-xs text-slate-300">{storeAddress}</div>
                {hubOps && !hubOps.policy && (
                  <div className="mt-2 rounded-lg border border-amber-400/40 bg-amber-500/15 px-2.5 py-1.5 text-[10px] font-semibold text-amber-200">
                    ⚠ Política de frete/raio não configurada. Pedidos sem GPS exigem marcação manual no mapa.
                  </div>
                )}
              </div>

              {(() => {
                const selectedAvailable = availableCouriers.filter((c) => selectedCourierIds.includes(c.id));
                const onRouteCouriers = couriers.filter(
                  (c) =>
                    c.isActive !== false &&
                    (c.status === "OnRoute" || c.status === "Busy" || activePersistedRuns.some((r) => r.courierId === c.id))
                );
                const offlineCouriers = couriers.filter((c) => c.isActive === false || c.status === "Offline");
                const singleDirectCourier = selectedAvailable.length === 1 ? selectedAvailable[0] : null;

                return (
                  <div className="rounded-xl border border-white/10 bg-white/5 p-3 space-y-2.5">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <div>
                        <div className="text-xs font-bold text-white">Frota em Tempo Real</div>
                        <div className="text-[11px] text-slate-300">
                          Selecione 1 motoboy para atribuir direto ou deixe no Automático (sem limite/moto)
                        </div>
                      </div>
                      <label className="flex items-center gap-1.5 text-[11px] font-semibold text-emerald-300">
                        <input
                          type="checkbox"
                          checked={Boolean(hubOps?.settings.autoDispatchEnabled)}
                          onChange={(e) => void handleSaveHubSettings({ autoDispatchEnabled: e.target.checked })}
                        />
                        Auto-despacho
                      </label>
                    </div>

                    <div className="grid grid-cols-3 gap-1.5 text-center text-[10px] font-bold">
                      <div className="rounded-lg border border-emerald-400/25 bg-emerald-500/10 px-2 py-1 text-emerald-200">
                        🟢 Disponíveis ({availableCouriers.length})
                      </div>
                      <div className="rounded-lg border border-sky-400/25 bg-sky-500/10 px-2 py-1 text-sky-200">
                        🔵 Em Rota ({onRouteCouriers.length})
                      </div>
                      <div className="rounded-lg border border-white/15 bg-white/5 px-2 py-1 text-slate-300">
                        ⚫ Offline ({offlineCouriers.length})
                      </div>
                    </div>

                    {availableCouriers.length === 0 ? (
                      <div className="rounded-xl border border-amber-400/30 bg-amber-500/10 px-3 py-2 text-[11px] font-semibold text-amber-200">
                        Nenhum motoboy com status Disponível agora. Abra o portal <span className="font-mono">/entregador</span> ou altere um entregador para Disponível na aba Frota.
                      </div>
                    ) : (
                      <div className="max-h-44 space-y-1.5 overflow-y-auto pr-0.5">
                        <button
                          type="button"
                          onClick={() => setSelectedCourierIds([])}
                          className={`flex w-full items-center justify-between rounded-xl border px-2.5 py-2 text-left text-[11px] font-bold transition ${
                            selectedAvailable.length === 0
                              ? "border-violet-400/60 bg-violet-600/30 text-violet-100"
                              : "border-white/10 bg-[#18102b] text-slate-300 hover:bg-white/10"
                          }`}
                        >
                          <span>✨ Automático (distribuir por proximidade entre disponíveis)</span>
                          {selectedAvailable.length === 0 && <span className="text-violet-200">✓</span>}
                        </button>

                        {availableCouriers.map((c) => {
                          const picked = selectedCourierIds.includes(c.id);
                          const gpsInfo = gpsList.find((g) => g.courierId === c.id);
                          const age = formatGpsAge(gpsInfo?.lastPingUtc ?? c.lastLocationAtUtc, nowTickMs);
                          const hasLive = Boolean(gpsInfo?.hasLiveGps && gpsInfo.latitude != null && gpsInfo.longitude != null);
                          return (
                            <div
                              key={c.id}
                              data-testid={`fleet-assign-card-${c.id}`}
                              className={`flex items-center justify-between gap-2 rounded-xl border px-2.5 py-2 text-[11px] transition ${
                                picked
                                  ? "border-emerald-400/60 bg-emerald-500/20 text-emerald-100"
                                  : "border-white/10 bg-[#18102b] text-slate-200 hover:border-white/25"
                              }`}
                            >
                              <label className="flex flex-1 cursor-pointer items-center gap-2 min-w-0">
                                <input
                                  type="checkbox"
                                  checked={picked}
                                  onChange={() =>
                                    setSelectedCourierIds((prev) =>
                                      prev.includes(c.id) ? prev.filter((x) => x !== c.id) : [...prev, c.id]
                                    )
                                  }
                                  className="h-3.5 w-3.5 shrink-0 rounded accent-emerald-500"
                                />
                                <CourierVehicleSvg vehicleType={c.vehicleType} />
                                <span className="truncate font-bold">{c.fullName}</span>
                              </label>
                              <div className="flex shrink-0 items-center gap-1.5">
                                <span
                                  className={`rounded-full px-2 py-0.5 text-[9px] font-bold ${
                                    hasLive
                                      ? "bg-emerald-500/25 text-emerald-200"
                                      : "bg-white/10 text-slate-300"
                                  }`}
                                >
                                  {hasLive ? `GPS ${age.label}` : "Sem GPS vivo"}
                                </span>
                                {hasLive && gpsInfo?.latitude != null && gpsInfo.longitude != null && (
                                  <button
                                    type="button"
                                    onClick={() => {
                                      setFollowingCourierId((prev) => (prev === c.id ? null : c.id));
                                      setMapCenter({ lat: gpsInfo.latitude!, lng: gpsInfo.longitude! });
                                      setZoom((z) => Math.max(z, 15));
                                    }}
                                    title="Acompanhar motinha no mapa"
                                    className={`rounded-lg px-1.5 py-1 text-[9px] font-extrabold ${
                                      followingCourierId === c.id
                                        ? "bg-amber-400 text-slate-950"
                                        : "bg-white/10 text-slate-200 hover:bg-white/20"
                                    }`}
                                  >
                                    <Crosshair className="h-3 w-3" />
                                  </button>
                                )}
                              </div>
                            </div>
                          );
                        })}
                      </div>
                    )}

                    <div className="flex flex-wrap items-center gap-2">
                      {selectedAvailable.length === 0 && (
                        <div className="flex items-center overflow-hidden rounded-lg border border-white/15 bg-[#1b1330]">
                          <button type="button" onClick={() => setMotoboyCount((c) => Math.max(1, c - 1))} className="px-3 py-1.5 text-sm font-bold hover:bg-white/10">-</button>
                          <span className="w-8 text-center font-mono text-sm font-bold">{motoboyCount}</span>
                          <button
                            type="button"
                            onClick={() => setMotoboyCount((c) => Math.min(Math.max(12, availableCouriers.length), c + 1))}
                            className="px-3 py-1.5 text-sm font-bold hover:bg-white/10"
                          >
                            +
                          </button>
                        </div>
                      )}
                      <button
                        type="button"
                        data-testid="routes-dispatch-start-btn"
                        disabled={generating || selectedOrders.length === 0}
                        onClick={() => void handleGenerateRoutes(true)}
                        className="inline-flex flex-1 items-center justify-center gap-1.5 rounded-lg bg-emerald-600 px-3 py-2 text-xs font-extrabold text-white shadow hover:bg-emerald-500 disabled:opacity-50"
                      >
                        <Play className="h-3.5 w-3.5" />
                        {generating
                          ? "Despachando..."
                          : singleDirectCourier
                            ? `Despachar p/ ${singleDirectCourier.fullName.split(" ")[0]}`
                            : "Despachar e Iniciar"}
                      </button>
                      <button
                        type="button"
                        data-testid="routes-save-only-btn"
                        disabled={generating || selectedOrders.length === 0}
                        onClick={() => void handleGenerateRoutes(false)}
                        className="rounded-lg border border-violet-400/50 bg-violet-600/80 px-3 py-2 text-xs font-bold text-white hover:bg-violet-500 disabled:opacity-50"
                        title="Montar romaneio sem iniciar a saída ainda"
                      >
                        {generating ? "..." : "Gerar Rotas"}
                      </button>
                    </div>

                    {plannedClustersPreview.length > 0 && (
                      <div className="rounded-lg border border-white/10 bg-[#140e24]/80 p-2 text-[11px]">
                        <div className="mb-1 flex items-center justify-between text-[10px] font-bold uppercase tracking-wide text-slate-300">
                          <span>Prévia por Proximidade ({selectedOrders.length} sem limite)</span>
                        </div>
                        <div className="flex flex-wrap gap-1.5">
                          {plannedClustersPreview.map((grp) => (
                            <span
                              key={grp.courier.id}
                              className="inline-flex items-center gap-1.5 rounded-md border border-white/15 bg-white/5 px-2 py-0.5 text-[10px] font-semibold text-white"
                            >
                              <span className="h-2 w-2 rounded-full" style={{ backgroundColor: grp.color }} />
                              <span>{grp.courier.fullName.split(" ")[0]}:</span>
                              <span className="font-mono text-emerald-300">
                                {grp.orders.map((o) => o.orderNumber).join(", ")} ({grp.orders.length})
                              </span>
                            </span>
                          ))}
                        </div>
                      </div>
                    )}
                  </div>
                );
              })()}

              <div className="flex flex-wrap items-center justify-between gap-2 pt-1 text-xs">
                <div className="flex items-center gap-1">
                  <button
                    type="button"
                    onClick={() => setDispatchStageFilter("ALL_FREE")}
                    className={`rounded-md px-2 py-0.5 text-[10px] font-bold transition ${
                      dispatchStageFilter === "ALL_FREE" ? "bg-violet-600 text-white" : "bg-white/10 text-slate-300 hover:bg-white/15"
                    }`}
                  >
                    Todos Livres ({allFreeOrders.length})
                  </button>
                  <button
                    type="button"
                    onClick={() => setDispatchStageFilter("READY_ONLY")}
                    className={`rounded-md px-2 py-0.5 text-[10px] font-bold transition ${
                      dispatchStageFilter === "READY_ONLY" ? "bg-emerald-600 text-white" : "bg-white/10 text-slate-300 hover:bg-white/15"
                    }`}
                  >
                    Só Prontos ({allFreeOrders.filter((o) => o.statusCode === 4).length})
                  </button>
                </div>
                <label className="flex cursor-pointer items-center gap-1.5 text-slate-200">
                  <input type="checkbox" checked={allChecked} onChange={toggleAll} className="h-3.5 w-3.5 rounded accent-violet-500" />
                  Selecionar todos
                </label>
              </div>

              {deliveryOrders.length === 0 ? (
                <div className="rounded-xl border border-dashed border-white/15 p-4 text-center text-xs text-slate-400">
                  Nenhum pedido de delivery ativo no momento.
                </div>
              ) : (
                <div className="max-h-44 space-y-1.5 overflow-y-auto pr-1">
                  {deliveryOrders
                    .filter((o) => dispatchStageFilter === "ALL_FREE" || activeOrderSet.has(o.id) || o.statusCode === 4)
                    .map((order) => {
                      const inRun = activeOrderSet.has(order.id);
                      const checked = !inRun && !excludedOrderIds.includes(order.id);
                      const elapsed = formatElapsedMinutes(order.placedAtUtc);
                      const late = elapsed > slaTarget;
                      const hasRealGps = Boolean(resolveOrderCoords(order));
                      const isReady = order.statusCode === 4;
                      return (
                        <div
                          key={order.id}
                          onClick={() => {
                            if (inRun) setPinnedOrderId((prev) => (prev === order.id ? null : order.id));
                          }}
                          className={`flex items-start justify-between gap-2 rounded-lg border px-3 py-2 text-xs transition ${
                            pinnedOrderId === order.id
                              ? "border-amber-400 bg-amber-500/15 ring-1 ring-amber-400/50"
                              : inRun
                                ? "cursor-pointer border-violet-500/30 bg-violet-950/30 hover:bg-violet-950/50"
                                : "border-white/10 bg-white/5 hover:bg-white/10"
                          }`}
                        >
                          <label className={`flex flex-1 items-start gap-2 ${inRun ? "cursor-pointer" : "cursor-pointer"}`}>
                            <input
                              type="checkbox"
                              disabled={inRun}
                              checked={checked}
                              onClick={(e) => e.stopPropagation()}
                              onChange={() => {
                                toggleOne(order.id);
                                setPinnedOrderId((prev) => (prev === order.id ? null : order.id));
                              }}
                              className="mt-0.5 h-3.5 w-3.5 rounded accent-violet-500"
                            />
                            <div>
                              <div className="flex flex-wrap items-center gap-1.5 font-bold text-white">
                                <span>{order.orderNumber} · {order.customerName}</span>
                                <span className={`rounded px-1.5 py-0.5 text-[9px] font-extrabold ${late ? "bg-rose-600 text-white" : "bg-emerald-500/20 text-emerald-300"}`}>{elapsed}m</span>
                                {isReady && <span className="rounded bg-emerald-500/25 px-1.5 py-0.5 text-[9px] font-bold text-emerald-200">Pronto</span>}
                                {!isReady && !inRun && <span className="rounded bg-sky-500/20 px-1.5 py-0.5 text-[9px] font-bold text-sky-200">Preparo</span>}
                                {inRun && <span className="rounded bg-violet-600/40 px-1.5 py-0.5 text-[9px] font-bold text-violet-200">Em rota ativa</span>}
                                {!hasRealGps && (
                                  <button
                                    type="button"
                                    onClick={(e) => {
                                      e.preventDefault();
                                      setPinningOrderId(order.id);
                                      setStatusMsg(`Clique no mapa onde fica a entrega do pedido ${order.orderNumber}.`);
                                    }}
                                    className="rounded bg-amber-500/25 px-1.5 py-0.5 text-[9px] font-extrabold text-amber-200 hover:bg-amber-500/40"
                                    title="Clique para posicionar este pedido manualmente no mapa"
                                  >
                                    Sem GPS · Marcar
                                  </button>
                                )}
                              </div>
                              <div className="text-[11px] text-slate-300">{order.deliveryAddressSummary || "Endereço de entrega"}</div>
                            </div>
                          </label>
                          <span className="shrink-0 font-mono font-semibold text-emerald-300">R$ {order.totalAmount.toFixed(2)}</span>
                        </div>
                      );
                    })}
                </div>
              )}

              {generatedRoutes.length > 0 && (
                <div className="space-y-2 border-t border-white/10 pt-3">
                  <div className="text-xs font-bold text-white">Últimas Rotas Otimizadas</div>
                  {generatedRoutes.map((route, idx) => {
                    const waypoints = route.stops.map((s) => encodeURIComponent(s.address)).join("/");
                    const mapsUrl = `https://www.google.com/maps/dir/${encodeURIComponent(storeAddress)}/${waypoints}`;
                    return (
                      <div key={idx} className="rounded-xl border border-white/15 bg-[#1d1533] p-2.5 text-xs flex items-center justify-between gap-2">
                        <span className="font-bold" style={{ color: route.color }}>
                          {route.courierName} · {route.stops.length} parada(s) · ~{route.estimatedKm.toFixed(1)} km
                        </span>
                        <a href={mapsUrl} target="_blank" rel="noreferrer" className="rounded bg-white/10 px-2 py-0.5 text-[10px] font-semibold text-white hover:bg-white/20">
                          Google Maps
                        </a>
                      </div>
                    );
                  })}
                </div>
              )}

              <div className="space-y-2 border-t border-white/10 pt-3">
                <div className="flex items-center justify-between gap-2">
                  <div className="text-xs font-bold text-white">Romaneios, Reordenação | Transferências ({todayRuns.length})</div>
                  <span className="rounded-full bg-white/10 px-2 py-0.5 text-[10px] font-semibold text-slate-300">Hoje</span>
                </div>
                {todayRuns.length === 0 ? (
                  <div className="rounded-xl border border-dashed border-white/15 p-3 text-center text-[11px] text-slate-400">
                    Nenhum romaneio registrado hoje.
                  </div>
                ) : (
                  <div className="max-h-56 space-y-2 overflow-y-auto pr-1">
                    {todayRuns.map((run) => {
                      const courierObj = couriers.find((c) => c.id === run.courierId);
                      const courierName = courierObj?.fullName || "Motoboy";
                      const isCancelled = run.status === "Cancelled";
                      const isDone = isCancelled || run.status === "Completed" || run.stops.every((s) => s.status !== "Pending");
                      const runColor = !isDone ? effectiveRouteColors[run.id] : undefined;
                      const pendingStops = run.stops.filter((s) => s.status === "Pending");
                      return (
                        <div key={run.id} className="rounded-xl border border-white/15 bg-[#1b1330] p-2.5 text-xs">
                          <div className="flex flex-wrap items-center justify-between gap-1.5">
                            <div className="flex flex-wrap items-center gap-1.5">
                              {runColor && (
                                <span
                                  className="inline-block h-3 w-3 rounded-full border border-white shadow"
                                  style={{ backgroundColor: runColor }}
                                  title="Cor exclusiva desta rota no mapa"
                                />
                              )}
                              <span className="font-extrabold text-amber-300">{run.runCode}</span>
                              <span className="font-bold text-white">{courierName}</span>
                              <span className="text-[11px] text-slate-300">· {run.totalEstimatedDistanceKm.toFixed(1)} km · R$ {run.courierCommissionAmount.toFixed(2)}</span>
                            </div>
                            <div className="flex flex-wrap items-center gap-1">
                              {!isDone && run.status !== "InTransit" && (
                                <button type="button" disabled={settlingId === run.id} onClick={() => void handleStartRun(run.id)} className="rounded bg-violet-600 px-2 py-1 text-[10px] font-bold text-white hover:bg-violet-500">Iniciar Saída</button>
                              )}
                              {!isDone && (
                                <>
                                  <button type="button" disabled={settlingId === run.id} onClick={() => void handleCompleteAllRun(run.id)} className="rounded bg-emerald-600 px-2 py-1 text-[10px] font-extrabold text-white hover:bg-emerald-500">Baixa Total ✓</button>
                                  <a href={buildCourierWhatsAppShareUrl(courierObj?.phone, storeName, run)} target="_blank" rel="noreferrer" className="rounded bg-emerald-700/40 px-2 py-1 text-[10px] font-bold text-emerald-200 hover:bg-emerald-700/60" title="Enviar rota no WhatsApp do motoboy">WA</a>
                                  <button type="button" onClick={() => setCancelRunPrompt({ runId: run.id, runCode: run.runCode })} className="rounded bg-rose-700/40 px-2 py-1 text-[10px] font-bold text-rose-200 hover:bg-rose-700">Cancelar</button>
                                </>
                              )}
                              {isCancelled && <span className="rounded-full bg-rose-500/20 px-2 py-0.5 text-[10px] font-bold text-rose-300">Cancelada</span>}
                              {!isCancelled && isDone && <span className="rounded-full bg-emerald-500/20 px-2 py-0.5 text-[10px] font-bold text-emerald-300">Concluída ✓</span>}
                            </div>
                          </div>
                          <ul className="mt-2 space-y-1">
                            {run.stops.map((st) => (
                              <li key={st.id} className="flex flex-wrap items-center justify-between gap-1.5 rounded bg-white/5 px-2 py-1 text-[11px]">
                                <span className={st.status === "Delivered" ? "text-emerald-300 line-through" : st.status === "Failed" || st.status === "Cancelled" ? "text-rose-300" : "text-slate-200"}>
                                  {st.stopSequence}. {st.orderNumber} · {st.customerName}
                                </span>
                                {st.status === "Pending" ? (
                                  <div className="flex flex-wrap items-center gap-1">
                                    {pendingStops.length > 1 && (
                                      <>
                                        <button type="button" onClick={() => void handleMoveStopOrder(run, st.id, -1)} className="rounded bg-white/10 px-1.5 py-0.5 text-[10px] hover:bg-white/20" title="Subir parada"><ArrowUpDown className="inline h-3 w-3" />▲</button>
                                        <button type="button" onClick={() => void handleMoveStopOrder(run, st.id, 1)} className="rounded bg-white/10 px-1.5 py-0.5 text-[10px] hover:bg-white/20" title="Descer parada">▼</button>
                                      </>
                                    )}
                                    <button
                                      type="button"
                                      onClick={() => {
                                        setTransferTarget({ runId: run.id, stopId: st.id, orderNumber: st.orderNumber, currentCourierId: run.courierId });
                                        setTransferCourierId("");
                                      }}
                                      className="rounded bg-amber-500/25 px-1.5 py-0.5 text-[10px] font-bold text-amber-200 hover:bg-amber-500/40"
                                      title="Transferir para outro motoboy"
                                    >
                                      <Repeat className="inline h-3 w-3" /> Transferir
                                    </button>
                                    {hubOps?.settings.requireDeliveryPin && (
                                      <input
                                        value={confirmCodes[st.id] || ""}
                                        onChange={(e) => setConfirmCodes({ ...confirmCodes, [st.id]: e.target.value })}
                                        placeholder="PIN"
                                        className="w-14 rounded border border-white/20 bg-[#140e24] px-1.5 py-0.5 font-mono text-[10px] text-white"
                                      />
                                    )}
                                    <button type="button" disabled={settlingId === st.id} onClick={() => void handleResolveStop(run.id, st.id, false)} className="rounded bg-emerald-600 px-2 py-0.5 text-[10px] font-bold text-white hover:bg-emerald-500">Baixar</button>
                                    {hubOps?.settings.requireDeliveryPin && (
                                      <button type="button" disabled={settlingId === st.id} onClick={() => void handleResolveStop(run.id, st.id, true)} className="rounded bg-slate-700 px-1.5 py-0.5 text-[9px] font-bold text-slate-200 hover:bg-slate-600" title="Confirmar sem PIN com registro administrativo">Admin</button>
                                    )}
                                  </div>
                                ) : (
                                  <span className={`font-bold ${st.status === "Delivered" ? "text-emerald-400" : "text-rose-300"}`}>
                                    {st.status === "Delivered" ? "Entregue ✓" : st.status}
                                  </span>
                                )}
                              </li>
                            ))}
                          </ul>
                        </div>
                      );
                    })}
                  </div>
                )}
              </div>
            </div>
          </div>
        )}

        {/* TAB 2: SLA, PIN, RASTREAMENTO CLIENTE & OCORRÊNCIAS */}
        {activeHubTab === "orders_sla" && (
          <div className="flex-1 space-y-5 overflow-y-auto p-5 text-xs">
            <div className="grid gap-3 sm:grid-cols-4">
              <div className="rounded-xl border border-white/10 bg-white/5 p-3.5">
                <p className="text-[10px] font-bold uppercase text-slate-400">Meta SLA</p>
                <div className="mt-1 flex items-center gap-2">
                  <input
                    type="number"
                    min="10"
                    max="180"
                    value={slaTarget}
                    onChange={(e) => void handleSaveHubSettings({ slaTargetMinutes: Math.max(10, Number(e.target.value) || 35) })}
                    className="w-16 rounded-lg border border-white/20 bg-[#1b1330] px-2 py-1 font-mono font-bold text-white"
                  />
                  <span className="text-slate-300">minutos</span>
                </div>
              </div>
              <div className="rounded-xl border border-white/10 bg-white/5 p-3.5 space-y-1.5">
                <p className="text-[10px] font-bold uppercase text-slate-400">Regras de Confirmação</p>
                <label className="flex items-center gap-2 font-bold text-emerald-300">
                  <input type="checkbox" checked={hubOps?.settings.requireDeliveryPin ?? true} onChange={(e) => void handleSaveHubSettings({ requireDeliveryPin: e.target.checked })} />
                  Exigir PIN do Cliente
                </label>
                <label className="flex items-center gap-2 font-bold text-sky-300">
                  <input type="checkbox" checked={Boolean(hubOps?.settings.requireDeliveryPhoto)} onChange={(e) => void handleSaveHubSettings({ requireDeliveryPhoto: e.target.checked })} />
                  Foto Opcional/Exigida
                </label>
              </div>
              <div className="rounded-xl border border-white/10 bg-white/5 p-3.5 space-y-1.5">
                <p className="text-[10px] font-bold uppercase text-slate-400">Notificações | Atrasos</p>
                <label className="flex items-center gap-2 font-bold text-amber-300">
                  <input type="checkbox" checked={hubOps?.settings.whatsappNotifyOnDispatch ?? true} onChange={(e) => void handleSaveHubSettings({ whatsappNotifyOnDispatch: e.target.checked })} />
                  WhatsApp ao Sair (com PIN)
                </label>
                <p className="text-[11px] font-bold text-rose-400">{overdueOrders.length} em atraso · {openOccurrences.length} ocorrências</p>
              </div>
              <div className="rounded-xl border border-white/10 bg-white/5 p-3.5">
                <p className="text-[10px] font-bold uppercase text-slate-400">Confirmadas / Concluídas</p>
                <p className="mt-1 text-xl font-extrabold text-emerald-400">{hubOps?.confirmations.length ?? completedDeliveryCount}</p>
              </div>
            </div>

            {occurrences.length > 0 && (
              <div className="space-y-2 rounded-xl border border-rose-500/30 bg-rose-950/20 p-4">
                <h3 className="flex items-center gap-1.5 text-sm font-extrabold text-rose-200">
                  <AlertTriangle className="h-4 w-4 text-rose-400" /> Ocorrências de Entrega ({occurrences.length})
                </h3>
                <div className="grid gap-2 md:grid-cols-2">
                  {occurrences.map((occ) => (
                    <div key={occ.id} className="rounded-xl border border-white/15 bg-[#1b1330] p-3 flex flex-wrap items-center justify-between gap-2">
                      <div>
                        <p className="font-extrabold text-white">{occ.orderNumber} · {occ.courierName}</p>
                        <p className="text-amber-300 font-bold">{occ.reasonLabel}</p>
                        <p className="text-[11px] text-slate-300">{occ.details}</p>
                        <p className="text-[10px] text-slate-400">{new Date(occ.reportedAtUtc).toLocaleString("pt-BR")} · Status: {occ.resolutionStatus}</p>
                      </div>
                      {occ.resolutionStatus === "Pending" && (
                        <div className="flex flex-col gap-1">
                          <button type="button" onClick={() => void handleResolveOccurrence(occ.id, 2)} className="rounded bg-amber-500 px-2.5 py-1 text-[10px] font-extrabold text-slate-950 hover:bg-amber-400">Reenviar p/ Fila</button>
                          <button type="button" onClick={() => void handleResolveOccurrence(occ.id, 3)} className="rounded bg-rose-600 px-2.5 py-1 text-[10px] font-bold text-white hover:bg-rose-500">Devolver / Cancelar</button>
                        </div>
                      )}
                    </div>
                  ))}
                </div>
              </div>
            )}

            <div className="space-y-2.5">
              <h3 className="text-sm font-extrabold text-white">Cronômetro SLA, PIN, Rastreio Cliente | Baixa Direta</h3>
              {deliveryOrders.length === 0 ? (
                <div className="rounded-xl border border-dashed border-white/15 p-6 text-center text-slate-400">
                  Nenhum pedido de delivery ativo no momento.
                </div>
              ) : (
                <div className="grid gap-3 md:grid-cols-2">
                  {deliveryOrders.map((ord) => {
                    const elapsed = formatElapsedMinutes(ord.placedAtUtc);
                    const isLate = elapsed > slaTarget;
                    const trackUrl = buildClientTrackingUrl(ord);
                    return (
                      <div key={ord.id} className={`rounded-xl border p-4 ${isLate ? "border-rose-500/60 bg-rose-950/30" : "border-white/15 bg-white/5"}`}>
                        <div className="flex flex-wrap items-start justify-between gap-2">
                          <div>
                            <div className="flex flex-wrap items-center gap-2">
                              <span className="font-extrabold text-white">{ord.orderNumber}</span>
                              {ord.deliveryPinCode && (
                                <span className="rounded bg-indigo-500/30 px-2 py-0.5 font-mono text-[10px] font-extrabold text-indigo-200">PIN: {ord.deliveryPinCode}</span>
                              )}
                              <span className={`inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-[10px] font-extrabold ${isLate ? "bg-rose-600 text-white" : "bg-emerald-500/20 text-emerald-300"}`}>
                                <Clock className="h-3 w-3" /> {elapsed} min
                              </span>
                            </div>
                            <p className="mt-1 font-semibold text-slate-200">{ord.customerName} · {ord.customerPhone}</p>
                            <p className="text-[11px] text-slate-400">{ord.deliveryAddressSummary}</p>
                          </div>
                          <span className="font-mono text-sm font-extrabold text-emerald-300">R$ {ord.totalAmount.toFixed(2)}</span>
                        </div>

                        <div className="mt-3 flex flex-wrap items-center gap-2 border-t border-white/10 pt-3">
                          <button type="button" onClick={() => void copyTrackingLink(ord)} className="inline-flex items-center gap-1 rounded-lg bg-violet-600 px-2.5 py-1.5 text-[11px] font-bold text-white hover:bg-violet-500">
                            <Copy className="h-3.5 w-3.5" /> Link Cliente
                          </button>
                          <a href={trackUrl} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1 rounded-lg border border-white/20 bg-white/5 px-2.5 py-1.5 text-[11px] font-bold text-slate-200 hover:bg-white/10">
                            <ExternalLink className="h-3.5 w-3.5" /> Abrir
                          </a>
                          <input
                            value={confirmCodes[ord.id] || ""}
                            onChange={(e) => setConfirmCodes({ ...confirmCodes, [ord.id]: e.target.value })}
                            placeholder="PIN do cliente"
                            className="w-28 rounded-lg border border-white/20 bg-[#1b1330] px-2 py-1 font-mono text-[11px] text-white"
                          />
                          <button
                            type="button"
                            disabled={settlingId === ord.id}
                            onClick={() => void handleConfirmOrderDelivery(ord, false)}
                            className="inline-flex items-center gap-1 rounded-lg bg-emerald-600 px-2.5 py-1.5 text-[11px] font-extrabold text-white hover:bg-emerald-500"
                          >
                            <CheckCircle2 className="h-3.5 w-3.5" /> Confirmar
                          </button>
                          <button
                            type="button"
                            disabled={settlingId === ord.id}
                            onClick={() => void handleConfirmOrderDelivery(ord, true)}
                            className="rounded-lg border border-white/15 bg-white/5 px-2 py-1.5 text-[10px] font-bold text-slate-300 hover:bg-white/10"
                          >
                            Baixa Admin
                          </button>
                        </div>
                      </div>
                    );
                  })}
                </div>
              )}
            </div>
          </div>
        )}

        {/* TAB 3: FROTA PRÓPRIA (CRUD), ESCALAS & CHAT MOTOBOY */}
        {activeHubTab === "courier_hub" && (
          <div className="grid flex-1 gap-5 overflow-y-auto p-5 text-xs lg:grid-cols-12">
            {/* Gestão Completa da Frota Própria */}
            <div className="space-y-3 rounded-xl border border-white/10 bg-white/5 p-4 lg:col-span-7">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <h3 className="flex items-center gap-1.5 text-sm font-extrabold text-white">
                  <Users className="h-4 w-4 text-emerald-400" /> Gestão de Motoboys Próprios ({couriers.length})
                </h3>
                <button type="button" onClick={openNewCourierForm} className="inline-flex items-center gap-1 rounded-lg bg-emerald-600 px-3 py-1.5 font-extrabold text-white hover:bg-emerald-500">
                  <Plus className="h-3.5 w-3.5" /> Novo Motoboy
                </button>
              </div>

              <div className="space-y-2">
                {courierHubPagination.items.map((c) => {
                  const gps = gpsList.find((g) => g.courierId === c.id);
                  const activeFlag = c.isActive !== false;
                  return (
                    <div key={c.id} className="rounded-xl border border-white/10 bg-[#1b1330] p-3 space-y-2">
                      <div className="flex flex-wrap items-center justify-between gap-2">
                        <div>
                          <div className="flex flex-wrap items-center gap-2">
                            <span className="font-extrabold text-white">{c.fullName}</span>
                            {c.licensePlate && <span className="rounded bg-white/10 px-1.5 py-0.5 font-mono text-[10px] text-amber-200">{c.licensePlate}</span>}
                            <span className={`rounded-full px-2 py-0.5 text-[10px] font-bold ${
                              !activeFlag ? "bg-slate-600 text-slate-200" : c.status === "Suspended" ? "bg-rose-500/20 text-rose-300" : "bg-emerald-500/20 text-emerald-300"
                            }`}>
                              {!activeFlag ? "Inativo" : c.status}
                            </span>
                            {c.linkedUserId ? (
                              <span className="rounded bg-sky-500/20 px-1.5 py-0.5 text-[10px] font-bold text-sky-300">
                                App /entregador ✓
                              </span>
                            ) : (
                              <button
                                type="button"
                                onClick={() => openEditCourierForm(c)}
                                className="rounded bg-amber-500/20 px-1.5 py-0.5 text-[10px] font-bold text-amber-300 hover:bg-amber-500/35"
                                title="Clique para criar ou vincular o e-mail/senha de login deste motoboy"
                              >
                                ⚠ Criar/Vincular Login
                              </button>
                            )}
                          </div>
                          <p className="text-[11px] text-slate-300">
                            {c.phone} · {c.vehicleType} · {c.commissionMode || "Fixa"} (R$ {(c.fixedCommissionAmount ?? 0).toFixed(2)}{c.freightCommissionPercentage ? ` + ${c.freightCommissionPercentage}%` : ""}{c.perKmRateAmount ? ` · R$ ${c.perKmRateAmount.toFixed(2)}/km` : ""})
                            {c.linkedUserId && courierUsers.find((u) => u.id === c.linkedUserId)?.email
                              ? ` · Login: ${courierUsers.find((u) => u.id === c.linkedUserId)?.email}`
                              : ""}
                          </p>
                          <p className="text-[10px] text-slate-400">
                            {gps?.hasLiveGps && gps.latitude != null ? `GPS: ${gps.latitude}, ${gps.longitude}` : "Sem sinal GPS recente"}
                          </p>
                        </div>

                        <div className="flex flex-wrap items-center gap-1">
                          <button
                            type="button"
                            onClick={async () => {
                              const slug = await ensureResolvedSlugAsync();
                              const url = buildCourierPortalLink(slug);
                              if (!url) {
                                setStatusMsg("Não foi possível identificar o slug desta loja.");
                                return;
                              }
                              try {
                                if (typeof navigator !== "undefined" && navigator.clipboard) {
                                  await navigator.clipboard.writeText(url);
                                }
                                setStatusMsg(`Link do portal copiado para ${c.fullName}: ${url}`);
                              } catch {
                                setStatusMsg(`Link de ${c.fullName}: ${url}`);
                              }
                            }}
                            className="rounded bg-sky-500/25 px-2 py-1 text-[10px] font-bold text-sky-200 hover:bg-sky-500/40"
                            title="Copiar link direto do portal do motoboy"
                          >
                            <Copy className="inline h-3 w-3" /> Link
                          </button>
                          <a
                            href={
                              effectiveStoreSlug
                                ? buildCourierInviteWhatsAppUrl(
                                    c.phone,
                                    c.fullName,
                                    hubOps?.storeName || storeName,
                                    effectiveStoreSlug,
                                    courierUsers.find((u) => u.id === c.linkedUserId)?.email
                                  )
                                : "#"
                            }
                            onClick={async (e) => {
                              if (effectiveStoreSlug) return;
                              e.preventDefault();
                              const slug = await ensureResolvedSlugAsync();
                              if (!slug) {
                                setStatusMsg("Não foi possível identificar o slug desta loja.");
                                return;
                              }
                              const waUrl = buildCourierInviteWhatsAppUrl(
                                c.phone,
                                c.fullName,
                                hubOps?.storeName || storeName,
                                slug,
                                courierUsers.find((u) => u.id === c.linkedUserId)?.email
                              );
                              window.open(waUrl, "_blank", "noopener,noreferrer");
                            }}
                            target="_blank"
                            rel="noreferrer"
                            className="rounded bg-emerald-600/35 px-2 py-1 text-[10px] font-extrabold text-emerald-200 hover:bg-emerald-600/55"
                            title="Enviar link de acesso no WhatsApp do motoboy"
                          >
                            WhatsApp
                          </a>
                          <button type="button" onClick={() => openEditCourierForm(c)} className="rounded bg-white/10 px-2 py-1 text-[10px] font-bold text-white hover:bg-white/20" title="Editar motoboy"><Edit2 className="inline h-3 w-3" /> Editar</button>
                          <button type="button" onClick={() => void handleLoadCourierHistory(c.id)} className="rounded bg-indigo-500/25 px-2 py-1 text-[10px] font-bold text-indigo-200 hover:bg-indigo-500/40"><History className="inline h-3 w-3" /> Histórico</button>
                          {activeFlag ? (
                            <button type="button" onClick={() => void handleCourierAction(c.id, "Deactivate")} className="rounded bg-rose-600/30 px-2 py-1 text-[10px] font-bold text-rose-200 hover:bg-rose-600/50"><UserX className="inline h-3 w-3" /> Desativar</button>
                          ) : (
                            <button type="button" onClick={() => void handleCourierAction(c.id, "Activate")} className="rounded bg-emerald-600/30 px-2 py-1 text-[10px] font-bold text-emerald-200 hover:bg-emerald-600/50"><UserCheck className="inline h-3 w-3" /> Reativar</button>
                          )}
                        </div>
                      </div>

                      {historyCourierId === c.id && courierHistoryData && (
                        <div className="rounded-lg border border-indigo-400/25 bg-[#120b21] p-2.5 text-[11px]">
                          <p className="font-bold text-indigo-200">
                            Histórico {courierHistoryData.courierName}: {courierHistoryData.totalRuns} corridas · {courierHistoryData.deliveredCount} entregas · Comissões R$ {courierHistoryData.totalCommission.toFixed(2)}
                          </p>
                        </div>
                      )}
                    </div>
                  );
                })}
              </div>

              <ListPaginationBar
                currentPage={courierHubPagination.currentPage}
                totalPages={courierHubPagination.totalPages}
                totalItems={courierHubPagination.totalItems}
                startIndex={courierHubPagination.startIndex}
                endIndex={courierHubPagination.endIndex}
                onPageChange={setCourierHubPage}
                tone="dark"
                itemLabel="motoboys"
                testId="couriers-hub-pagination"
              />

              {/* Escalas / Diárias */}
              <div className="border-t border-white/10 pt-3 space-y-2.5">
                <h4 className="font-extrabold text-amber-300">Escalas | Diárias da Frota</h4>
                <form onSubmit={handleAddShift} className="grid gap-2 sm:grid-cols-4">
                  <input value={shiftCourier} onChange={(e) => setShiftCourier(e.target.value)} placeholder="Motoboy / Turno" className="rounded-lg border border-white/20 bg-[#1b1330] px-2.5 py-1.5 text-white" />
                  <input value={shiftWindow} onChange={(e) => setShiftWindow(e.target.value)} placeholder="18:00 - 23:30" className="rounded-lg border border-white/20 bg-[#1b1330] px-2.5 py-1.5 text-white" />
                  <input type="number" step="0.01" value={shiftDailyRate} onChange={(e) => setShiftDailyRate(e.target.value)} placeholder="Diária R$" className="rounded-lg border border-white/20 bg-[#1b1330] px-2.5 py-1.5 text-white" />
                  <div className="flex gap-1.5">
                    <input value={shiftDays} onChange={(e) => setShiftDays(e.target.value)} placeholder="Dias" className="w-full rounded-lg border border-white/20 bg-[#1b1330] px-2 py-1.5 text-white" />
                    <button type="submit" className="shrink-0 rounded-lg bg-emerald-600 px-3 py-1.5 font-bold text-white hover:bg-emerald-500">Salvar</button>
                  </div>
                </form>
                <div className="space-y-1.5">
                  {(hubOps?.shifts || []).map((sh) => (
                    <div key={sh.id} className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-white/10 bg-[#1b1330] px-3 py-2">
                      <div>
                        <span className="font-bold text-white">{sh.courierName}</span>
                        <span className="ml-2 text-slate-300">{sh.shiftWindow} · {sh.daysCsv}</span>
                      </div>
                      <div className="flex items-center gap-2">
                        <span className="font-mono font-bold text-emerald-300">R$ {sh.dailyRate.toFixed(2)}</span>
                        <button type="button" onClick={() => void handleToggleOrDeleteShift({ toggleId: sh.id })} className={`rounded px-2 py-0.5 text-[10px] font-bold ${sh.active ? "bg-emerald-500/20 text-emerald-300" : "bg-slate-600 text-slate-200"}`}>{sh.active ? "Ativa" : "Pausada"}</button>
                        <button type="button" onClick={() => void handleToggleOrDeleteShift({ deleteId: sh.id })} className="rounded bg-rose-700 px-2 py-0.5 text-[10px] font-bold text-white">Excluir</button>
                      </div>
                    </div>
                  ))}
                </div>
              </div>
            </div>

            {/* Chat Motoboy + Auditoria Transferências */}
            <div className="space-y-4 rounded-xl border border-white/10 bg-white/5 p-4 lg:col-span-5">
              <h3 className="flex items-center gap-1.5 text-sm font-extrabold text-white">
                <MessageSquare className="h-4 w-4 text-rose-400" /> Chat com Motoboys (/entregador)
              </h3>
              <div className="max-h-52 space-y-2 overflow-y-auto rounded-xl border border-white/10 bg-[#120b21] p-3">
                {(hubOps?.chatMessages || []).length === 0 ? (
                  <p className="text-center text-slate-400">Nenhuma mensagem enviada ao motoboy ainda.</p>
                ) : (
                  (hubOps?.chatMessages || []).map((m) => (
                    <div key={m.id} className="rounded-lg bg-white/10 p-2">
                      <div className="flex items-center justify-between text-[10px] text-slate-300">
                        <span className="font-bold text-rose-300">{m.senderRole} · {m.courierName}</span>
                        {m.orderNumber && <span className="rounded bg-white/10 px-1.5 py-0.5">{m.orderNumber}</span>}
                      </div>
                      <p className="mt-1 text-white">{m.message}</p>
                    </div>
                  ))
                )}
              </div>

              <form onSubmit={handleSendChat} className="space-y-2">
                <div className="grid grid-cols-2 gap-2">
                  <select value={chatCourierName} onChange={(e) => setChatCourierName(e.target.value)} className="rounded-lg border border-white/20 bg-[#1b1330] px-2.5 py-1.5 text-white">
                    {couriers.map((c) => <option key={c.id} value={c.fullName}>{c.fullName}</option>)}
                  </select>
                  <input value={chatOrderRef} onChange={(e) => setChatOrderRef(e.target.value)} placeholder="Pedido ref. (opc.)" className="rounded-lg border border-white/20 bg-[#1b1330] px-2.5 py-1.5 text-white" />
                </div>
                <div className="flex gap-2">
                  <input value={chatText} onChange={(e) => setChatText(e.target.value)} placeholder="Mensagem direta ao motoboy..." className="flex-1 rounded-lg border border-white/20 bg-[#1b1330] px-3 py-1.5 text-white" />
                  <button type="submit" className="inline-flex items-center gap-1 rounded-lg bg-rose-600 px-3 py-1.5 font-bold text-white hover:bg-rose-500">
                    <Send className="h-3.5 w-3.5" /> Enviar
                  </button>
                </div>
              </form>

              {transferLogs.length > 0 && (
                <div className="border-t border-white/10 pt-3 space-y-1.5">
                  <h4 className="font-extrabold text-amber-300">Transferências Auditadas</h4>
                  {transferLogs.slice(0, 6).map((t) => (
                    <div key={t.id} className="rounded-lg bg-[#1b1330] px-3 py-1.5 text-[11px]">
                      <span className="font-bold text-white">{t.orderNumber}</span>: {t.fromCourierName} → {t.toCourierName}
                      <span className="block text-[10px] text-slate-400">{t.reason} · {new Date(t.transferredAtUtc).toLocaleString("pt-BR")}</span>
                    </div>
                  ))}
                </div>
              )}
            </div>
          </div>
        )}

        {/* TAB 4: TAXAS, FINANCEIRO, INTEGRAÇÕES & DASHBOARDS */}
        {activeHubTab === "analytics" && (
          <div className="flex-1 space-y-5 overflow-y-auto p-5 text-xs">
            <div className="grid gap-4 md:grid-cols-2">
              <div className="rounded-xl border border-white/10 bg-white/5 p-4 space-y-2">
                <div className="flex items-center justify-between">
                  <h3 className="flex items-center gap-1.5 text-sm font-extrabold text-white">
                    <MapPin className="h-4 w-4 text-rose-400" /> Política Oficial de Frete
                  </h3>
                  <Link href="/admin?tab=settings" className="rounded-lg bg-white/10 px-2.5 py-1 text-[11px] font-bold text-white hover:bg-white/20">
                    Editar no Admin
                  </Link>
                </div>
                {hubOps?.policy ? (
                  <div className="grid grid-cols-2 gap-2 text-[11px] text-slate-200">
                    <div className="rounded-lg bg-[#1b1330] p-2.5">Modo: <strong>{hubOps.policy.mode}</strong></div>
                    <div className="rounded-lg bg-[#1b1330] p-2.5">Valor Base: <strong>R$ {hubOps.policy.fixedAmount.toFixed(2)}</strong></div>
                    <div className="rounded-lg bg-[#1b1330] p-2.5">Raio Máximo: <strong>{hubOps.policy.maxRadiusKm} km</strong></div>
                    <div className="rounded-lg bg-[#1b1330] p-2.5">Frete Grátis Acima: <strong>{hubOps.policy.freeOverAmount ? `R$ ${hubOps.policy.freeOverAmount.toFixed(2)}` : "Desativado"}</strong></div>
                  </div>
                ) : (
                  <p className="text-slate-300">Configure sua política completa em Painel Loja → Configurações.</p>
                )}
              </div>

              <div className="rounded-xl border border-white/10 bg-white/5 p-4 space-y-2">
                <div className="flex items-center justify-between">
                  <h3 className="flex items-center gap-1.5 text-sm font-extrabold text-white">
                    <Link2 className="h-4 w-4 text-emerald-400" /> Integrações PDV | Marketplaces
                  </h3>
                  <Link href="/integracoes" className="rounded-lg bg-rose-600 px-2.5 py-1 text-[11px] font-bold text-white hover:bg-rose-500">
                    Abrir Marketplaces
                  </Link>
                </div>
                <div className="space-y-1.5">
                  {(hubOps?.integrations || []).map((intg) => (
                    <div key={intg.id} className="flex items-center justify-between rounded-lg bg-[#1b1330] px-3 py-2">
                      <div>
                        <span className="font-bold text-white">{intg.provider}</span>
                        <span className="ml-2 text-slate-300">{intg.externalStoreName}</span>
                      </div>
                      <span className="rounded-full bg-emerald-500/20 px-2 py-0.5 text-[10px] font-bold text-emerald-300">{intg.status}</span>
                    </div>
                  ))}
                  {(!hubOps?.integrations || hubOps.integrations.length === 0) && (
                    <p className="text-slate-300">Vincule iFood, 99Food e PDVs em /integracoes.</p>
                  )}
                </div>
              </div>
            </div>

            <div className="grid gap-4 md:grid-cols-2">
              <div className="rounded-xl border border-white/10 bg-white/5 p-4 space-y-2">
                <div className="flex items-center justify-between">
                  <h3 className="text-sm font-extrabold text-white">Controle Financeiro dos Entregadores</h3>
                  <Link href="/admin?tab=reports" className="inline-flex items-center gap-1 rounded-lg bg-white/10 px-2.5 py-1 text-[11px] font-bold text-white hover:bg-white/20">
                    <Printer className="h-3.5 w-3.5" /> Acertos | CSV / PDF
                  </Link>
                </div>
                <div className="grid grid-cols-3 gap-2 text-center">
                  <div className="rounded-lg bg-[#1b1330] p-2.5">
                    <p className="text-[10px] text-slate-400">Rotas Válidas</p>
                    <p className="text-lg font-extrabold text-white">{validRuns.length}</p>
                  </div>
                  <div className="rounded-lg bg-[#1b1330] p-2.5">
                    <p className="text-[10px] text-slate-400">Comissões</p>
                    <p className="text-lg font-extrabold text-emerald-300">R$ {totalCommissionDue.toFixed(2)}</p>
                  </div>
                  <div className="rounded-lg bg-[#1b1330] p-2.5">
                    <p className="text-[10px] text-slate-400">Diárias Escala</p>
                    <p className="text-lg font-extrabold text-amber-300">R$ {totalShiftRates.toFixed(2)}</p>
                  </div>
                </div>
              </div>

              <div className="rounded-xl border border-white/10 bg-white/5 p-4 space-y-2">
                <h3 className="text-sm font-extrabold text-white">Desempenho | Frota</h3>
                <div className="grid grid-cols-3 gap-2 text-center">
                  <div className="rounded-lg bg-[#1b1330] p-2.5">
                    <p className="text-[10px] text-slate-400">Histórico Total</p>
                    <p className="text-lg font-extrabold text-white">{allDeliveryHistory.length}</p>
                  </div>
                  <div className="rounded-lg bg-[#1b1330] p-2.5">
                    <p className="text-[10px] text-slate-400">Concluídas</p>
                    <p className="text-lg font-extrabold text-emerald-300">{completedDeliveryCount}</p>
                  </div>
                  <div className="rounded-lg bg-[#1b1330] p-2.5">
                    <p className="text-[10px] text-slate-400">SLA Ativo</p>
                    <p className="text-lg font-extrabold text-violet-300">
                      {deliveryOrders.length > 0
                        ? `${Math.round(((deliveryOrders.length - overdueOrders.length) / deliveryOrders.length) * 100)}%`
                        : "100%"}
                    </p>
                  </div>
                </div>
              </div>
            </div>
          </div>
        )}
      </div>
    </div>
  );
}
