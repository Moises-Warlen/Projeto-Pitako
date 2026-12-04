"use client";

import {
  AlertTriangle,
  Ban,
  Bell,
  Camera,
  CheckCircle2,
  ChevronDown,
  Clock,
  CloudUpload,
  Download,
  FileDown,
  History,
  LogOut,
  MapPin,
  Menu,
  MessageSquare,
  Navigation,
  Pause,
  Phone,
  Play,
  Power,
  RefreshCw,
  Send,
  Signal,
  Sun,
  Truck,
  User,
  WifiOff,
  X
} from "lucide-react";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { usePwaInstall } from "@/components/PwaInstallSupport";
import { apiFetch, compressImageFileToDataUrl, loadSession, logoutSession } from "@/lib/api";
import { downloadCourierHistoryPdf } from "@/lib/courierHistoryPdf";
import {
  createOfflineId,
  enqueueOfflineCourierAction,
  enqueueOfflineGpsPing,
  isOfflineOrNetworkFailure,
  listQueuedCourierActions,
  listQueuedGpsPings,
  loadOfflineSnapshot,
  removeQueuedCourierAction,
  removeQueuedGpsPings,
  saveOfflineSnapshot
} from "@/lib/offlineStore";
import { usePitakoRealtime } from "@/lib/usePitakoRealtime";

interface CourierStopDto {
  id: string;
  stopSequence: number;
  orderId: string;
  orderNumber: string;
  customerName: string;
  customerPhone?: string | null;
  destinationAddress: string;
  destinationLatitude: number;
  destinationLongitude: number;
  legDistanceKm: number;
  commission: number;
  paymentMethod?: string | null;
  totalAmount: number;
  isPaymentConfirmed: boolean;
  status: string;
  completedAtUtc?: string | null;
  resolutionNotes?: string | null;
}

interface CourierRunHistoryDto {
  id: string;
  runCode: string;
  status: string;
  deliveredStops: number;
  commission: number;
  totalEstimatedDistanceKm: number;
  assignedAtUtc: string;
  completedAtUtc?: string | null;
}

interface CourierDashboardDto {
  storeName: string;
  storeSlug?: string;
  storeCnpj?: string;
  storeLogoUrl?: string | null;
  storeAddress: string;
  originLatitude: number;
  originLongitude: number;
  requireDeliveryPin: boolean;
  requireDeliveryPhoto: boolean;
  courier: {
    id: string;
    fullName: string;
    phone: string;
    vehicleType: string;
    licensePlate?: string | null;
    status: string;
    lastKnownLatitude?: number | null;
    lastKnownLongitude?: number | null;
    lastLocationAtUtc?: string | null;
  };
  activeRun: {
    id: string;
    runCode: string;
    status: string;
    totalEstimatedDistanceKm: number;
    estimatedCommission: number;
    assignedAtUtc: string;
    dispatchedAtUtc?: string | null;
    stops: CourierStopDto[];
  } | null;
  recentRuns: CourierRunHistoryDto[];
  chatMessages: Array<{
    id: string;
    senderRole: string;
    courierName: string;
    orderNumber?: string | null;
    message: string;
    sentAtUtc: string;
  }>;
  occurrences: Array<{
    id: string;
    orderNumber: string;
    reasonLabel: string;
    details: string;
    status: string;
    occurredAtUtc: string;
  }>;
}

interface QueuedGpsPing {
  latitude: number;
  longitude: number;
  activeDispatchRunId?: string | null;
  speedKmh?: number | null;
  recordedAtUtc: string;
}

type CourierAppTab = "route" | "chat" | "history" | "occurrences" | "profile";

const GPS_QUEUE_KEY = "pitako_courier_gps_queue";

function formatLocalYmd(date: Date): string {
  const y = date.getFullYear();
  const m = String(date.getMonth() + 1).padStart(2, "0");
  const d = String(date.getDate()).padStart(2, "0");
  return `${y}-${m}-${d}`;
}

function buildWhatsAppCustomerUrl(phone: string, orderNumber: string, customerName: string): string | null {
  const digits = phone.replace(/\D/g, "");
  if (digits.length < 8) return null;
  const full = digits.length <= 11 ? `55${digits}` : digits;
  const msg = `Olá ${customerName || "cliente"}! Sou o entregador do seu pedido ${orderNumber}. Estou a caminho!`;
  return `https://wa.me/${full}?text=${encodeURIComponent(msg)}`;
}

function playGentleDispatchChime() {
  try {
    if (typeof window === "undefined") return;
    if (typeof navigator !== "undefined" && typeof navigator.vibrate === "function") {
      navigator.vibrate([120, 60, 120]);
    }
    const AudioCtx = window.AudioContext || (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
    if (!AudioCtx) return;
    const ctx = new AudioCtx();
    const osc = ctx.createOscillator();
    const gain = ctx.createGain();
    osc.type = "sine";
    osc.frequency.setValueAtTime(784, ctx.currentTime);
    osc.frequency.setValueAtTime(1046.5, ctx.currentTime + 0.12);
    gain.gain.setValueAtTime(0.08, ctx.currentTime);
    gain.gain.exponentialRampToValueAtTime(0.001, ctx.currentTime + 0.32);
    osc.connect(gain);
    gain.connect(ctx.destination);
    osc.start();
    osc.stop(ctx.currentTime + 0.34);
  } catch {
    // WebAudio blocked or unsupported before user gesture
  }
}

function CourierEmptyBikeIllustration() {
  return (
    <svg viewBox="0 0 260 140" className="mx-auto h-32 w-60" aria-hidden="true">
      {/* Skyline silhouette */}
      <g fill="#f1f5f9">
        <rect x="28" y="45" width="22" height="65" rx="2" />
        <rect x="55" y="28" width="28" height="82" rx="2" />
        <rect x="90" y="52" width="18" height="58" rx="2" />
        <rect x="160" y="34" width="26" height="76" rx="2" />
        <rect x="192" y="50" width="24" height="60" rx="2" />
      </g>
      {/* Speed lines */}
      <g stroke="#cbd5e1" strokeWidth="2.5" strokeLinecap="round">
        <line x1="36" y1="74" x2="72" y2="74" />
        <line x1="26" y1="84" x2="66" y2="84" />
        <line x1="42" y1="94" x2="70" y2="94" />
      </g>
      {/* Map pin */}
      <path d="M214 34c-7.7 0-14 6.3-14 14 0 10.5 14 25 14 25s14-14.5 14-25c0-7.7-6.3-14-14-14z" fill="#dc2626" />
      <circle cx="214" cy="48" r="5" fill="#ffffff" />
      {/* Ground line */}
      <line x1="20" y1="114" x2="240" y2="114" stroke="#cbd5e1" strokeWidth="2.5" strokeLinecap="round" />
      {/* Wheels */}
      <circle cx="96" cy="100" r="14" fill="none" stroke="#0f172a" strokeWidth="5" />
      <circle cx="96" cy="100" r="5" fill="#94a3b8" />
      <circle cx="164" cy="100" r="14" fill="none" stroke="#0f172a" strokeWidth="5" />
      <circle cx="164" cy="100" r="5" fill="#94a3b8" />
      {/* Scooter body */}
      <path d="M90 88h32l12 12h30l-8-22-18-6-6-16h-12l2 14H86z" fill="#dc2626" />
      {/* Delivery box */}
      <rect x="74" y="48" width="38" height="28" rx="4" fill="#dc2626" stroke="#991b1b" strokeWidth="1.5" />
      <text x="93" y="66" textAnchor="middle" fill="#ffffff" fontSize="9.5" fontWeight="900" fontFamily="sans-serif">
        PITAKO
      </text>
      {/* Courier rider */}
      <path d="M126 42c6 0 10 4 10 10v18h-16V52c0-6 2-10 6-10z" fill="#ef4444" />
      <path d="M124 68l16 10-4 20h-10l3-15-9-6z" fill="#1e3a8a" />
      <circle cx="132" cy="31" r="10" fill="#dc2626" />
      <path d="M127 29h12a3 3 0 0 1 0 6h-12z" fill="#1e293b" />
    </svg>
  );
}

export default function EntregadorDashboardPage() {
  const [token, setToken] = useState("");
  const [data, setData] = useState<CourierDashboardDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [feedback, setFeedback] = useState<string | null>(null);

  // Header dropdown / drawer / notifications
  const [statusMenuOpen, setStatusMenuOpen] = useState(false);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [notificationsOpen, setNotificationsOpen] = useState(false);
  const [seenState, setSeenState] = useState<{
    seenChatIds: string[];
    seenStopIds: string[];
    seenOccIds: string[];
  }>({ seenChatIds: [], seenStopIds: [], seenOccIds: [] });
  const { canPromptInstall, isInstalledStandalone, triggerInstall } = usePwaInstall();

  // GPS tracking & Wake Lock state
  const [gpsEnabled, setGpsEnabled] = useState(false);
  const [gpsPermission, setGpsPermission] = useState<"unknown" | "granted" | "denied">("unknown");
  const [lastCoords, setLastCoords] = useState<{ lat: number; lng: number; accuracy?: number | null; at: string } | null>(null);
  const [offlineQueueCount, setOfflineQueueCount] = useState(0);
  const [pendingActionsCount, setPendingActionsCount] = useState(0);
  const [isOnline, setIsOnline] = useState(() => (typeof navigator !== "undefined" ? navigator.onLine : true));
  const [usingOfflineCache, setUsingOfflineCache] = useState(false);
  const [syncingOffline, setSyncingOffline] = useState(false);
  const [wakeLockDesired, setWakeLockDesired] = useState(true);
  const [wakeLockActive, setWakeLockActive] = useState(false);
  const watchIdRef = useRef<number | null>(null);
  const wakeLockSentinelRef = useRef<{ release: () => Promise<void> } | null>(null);
  const autoOnlineDoneRef = useRef(false);
  const hasLoadedOnceRef = useRef(false);
  const previousRunIdRef = useRef<string | null>(null);

  // Stop interaction states
  const [pins, setPins] = useState<Record<string, string>>({});
  const [photos, setPhotos] = useState<Record<string, string>>({});
  const [confirmNotes, setConfirmNotes] = useState<Record<string, string>>({});
  const [occStopId, setOccStopId] = useState<string | null>(null);
  const [occReason, setOccReason] = useState("1");
  const [occDetails, setOccDetails] = useState("");
  const [busyStopId, setBusyStopId] = useState<string | null>(null);

  // Chat
  const [chatMsg, setChatMsg] = useState("");
  const [sendingChat, setSendingChat] = useState(false);

  // Navigation tabs & history filter
  const [activeTab, setActiveTab] = useState<CourierAppTab>("route");
  const [historyFrom, setHistoryFrom] = useState(() => {
    const dt = new Date();
    dt.setDate(dt.getDate() - 30);
    return formatLocalYmd(dt);
  });
  const [historyTo, setHistoryTo] = useState(() => formatLocalYmd(new Date()));
  const [historyRuns, setHistoryRuns] = useState<CourierRunHistoryDto[] | null>(null);
  const [historyLoading, setHistoryLoading] = useState(false);

  const getCourierUserKey = useCallback(() => {
    const s = loadSession();
    return s?.email || s?.tenantId || "courier-default";
  }, []);

  const readLegacyGpsQueue = (): QueuedGpsPing[] => {
    if (typeof window === "undefined") return [];
    try {
      const raw = window.localStorage.getItem(GPS_QUEUE_KEY);
      return raw ? (JSON.parse(raw) as QueuedGpsPing[]) : [];
    } catch {
      return [];
    }
  };

  const refreshCourierOfflineCounts = useCallback(async () => {
    const userKey = getCourierUserKey();
    const [gpsItems, actionItems] = await Promise.all([
      listQueuedGpsPings(userKey),
      listQueuedCourierActions(userKey)
    ]);
    const legacy = readLegacyGpsQueue();
    setOfflineQueueCount(gpsItems.length + legacy.length);
    setPendingActionsCount(actionItems.length);
    return { gpsItems, actionItems, legacy };
  }, [getCourierUserKey]);

  const applyPendingActionsToDashboard = useCallback(
    async (base: CourierDashboardDto, userKey: string): Promise<CourierDashboardDto> => {
      const actions = await listQueuedCourierActions(userKey);
      if (actions.length === 0 || !base.activeRun) return base;
      let nextRun = { ...base.activeRun, stops: base.activeRun.stops.map((s) => ({ ...s })) };
      for (const act of actions) {
        if (act.kind === "start_run") {
          nextRun = { ...nextRun, status: "InTransit", dispatchedAtUtc: nextRun.dispatchedAtUtc || act.createdAtUtc };
        } else if (act.kind === "confirm_stop") {
          const stopId = String(act.payload?.stopId || "");
          nextRun = {
            ...nextRun,
            stops: nextRun.stops.map((s) =>
              s.id === stopId ? { ...s, status: "Delivered", completedAtUtc: act.createdAtUtc } : s
            )
          };
        } else if (act.kind === "occurrence") {
          const stopId = String(act.payload?.stopId || "");
          nextRun = {
            ...nextRun,
            stops: nextRun.stops.map((s) => (s.id === stopId ? { ...s, status: "Failed" } : s))
          };
        }
      }
      return { ...base, activeRun: nextRun };
    },
    []
  );

  const loadDashboard = useCallback(async () => {
    const session = loadSession();
    if (!session || session.scope !== "Establishment") {
      setLoading(false);
      setErrorMsg("Faça login com sua conta de motoboy em /login ou no portal da loja.");
      return;
    }
    setToken(session.accessToken);
    const userKey = session.email || session.tenantId || "courier-default";
    await refreshCourierOfflineCounts();

    const res = await apiFetch<CourierDashboardDto>("/api/v1/courier/me/dashboard", {}, session.accessToken);
    if (res.ok && res.data) {
      setIsOnline(true);
      setUsingOfflineCache(false);
      const effectiveData = await applyPendingActionsToDashboard(res.data, userKey);
      setData(effectiveData);
      setErrorMsg(null);
      await saveOfflineSnapshot(`courier_dash:${userKey}`, effectiveData);
      const nextRunId = res.data.activeRun?.id ?? null;
      if (hasLoadedOnceRef.current && nextRunId && previousRunIdRef.current !== nextRunId) {
        playGentleDispatchChime();
        setFeedback(`Nova rota ${res.data.activeRun?.runCode || ""} recebida!`);
      }
      previousRunIdRef.current = nextRunId;

      if (res.data.courier.status === "Offline") {
        setGpsEnabled(false);
      }

      if (
        !autoOnlineDoneRef.current &&
        typeof window !== "undefined" &&
        new URLSearchParams(window.location.search).get("online") === "1" &&
        res.data.courier.status === "Offline"
      ) {
        autoOnlineDoneRef.current = true;
        const onRes = await apiFetch<{ status?: string }>(
          "/api/v1/courier/me/status",
          { method: "POST", body: JSON.stringify({ action: "Available" }) },
          session.accessToken
        );
        if (onRes.ok) {
          setData((prev) => (prev ? { ...prev, courier: { ...prev.courier, status: onRes.data?.status || "Available" } } : prev));
          if (typeof navigator !== "undefined" && navigator.permissions?.query) {
            try {
              const perm = await navigator.permissions.query({ name: "geolocation" as PermissionName });
              if (perm.state === "granted") {
                setGpsPermission("granted");
                setGpsEnabled(true);
                setFeedback("Você entrou como DISPONÍVEL e o GPS Real foi ativado!");
              } else {
                if (perm.state === "denied") setGpsPermission("denied");
                setFeedback("Você entrou como DISPONÍVEL! Toque em Ativar GPS Real para transmitir sua localização.");
              }
            } catch {
              setFeedback("Você entrou como DISPONÍVEL! Ative o GPS Real para transmitir sua localização.");
            }
          } else {
            setFeedback("Você entrou como DISPONÍVEL! Ative o GPS Real para transmitir sua localização.");
          }
        }
      } else if (
        typeof navigator !== "undefined" &&
        navigator.permissions?.query &&
        res.data.courier.status !== "Offline" &&
        !hasLoadedOnceRef.current
      ) {
        try {
          const perm = await navigator.permissions.query({ name: "geolocation" as PermissionName });
          if (perm.state === "granted") {
            setGpsPermission("granted");
            setGpsEnabled(true);
          } else if (perm.state === "denied") {
            setGpsPermission("denied");
          }
        } catch {
          // Permissions API unavailable
        }
      }
      if (res.data.courier.lastKnownLatitude != null && res.data.courier.lastKnownLongitude != null) {
        setLastCoords((prev) => ({
          lat: res.data!.courier.lastKnownLatitude!,
          lng: res.data!.courier.lastKnownLongitude!,
          accuracy: prev?.accuracy ?? null,
          at: res.data!.courier.lastLocationAtUtc || new Date().toISOString()
        }));
      }
    } else if (isOfflineOrNetworkFailure(res.status)) {
      setIsOnline(false);
      const cached = await loadOfflineSnapshot<CourierDashboardDto>(`courier_dash:${userKey}`);
      if (cached?.value) {
        const effectiveCached = await applyPendingActionsToDashboard(cached.value, userKey);
        setData(effectiveCached);
        setUsingOfflineCache(true);
        setErrorMsg(null);
      } else if (!hasLoadedOnceRef.current) {
        setErrorMsg(res.errorMessage || "Sem conexão no momento.");
      }
    } else if (!hasLoadedOnceRef.current) {
      setErrorMsg(res.errorMessage || "Não foi possível carregar o painel do entregador.");
    }
    hasLoadedOnceRef.current = true;
    setLoading(false);
  }, [applyPendingActionsToDashboard, refreshCourierOfflineCounts]);

  const realtimeState = usePitakoRealtime(token || null, {
    onOrderUpdated: () => {
      void loadDashboard();
    }
  });

  useEffect(() => {
    void refreshCourierOfflineCounts();
    void loadDashboard();
    const id = setInterval(() => void loadDashboard(), 20000);
    return () => clearInterval(id);
  }, [loadDashboard, refreshCourierOfflineCounts]);

  // Wake Lock API: mantém tela ativa enquanto em rota ou com GPS ligado e Online
  useEffect(() => {
    let cancelled = false;
    const isOnlineCourier = Boolean(data && data.courier.status !== "Offline");
    const shouldHoldLock =
      isOnlineCourier &&
      wakeLockDesired &&
      (gpsEnabled || data?.activeRun?.status === "InTransit") &&
      typeof navigator !== "undefined" &&
      "wakeLock" in navigator;

    async function syncWakeLock() {
      if (!shouldHoldLock) {
        if (wakeLockSentinelRef.current) {
          try {
            await wakeLockSentinelRef.current.release();
          } catch {
            // ignore
          }
          wakeLockSentinelRef.current = null;
        }
        if (!cancelled) setWakeLockActive(false);
        return;
      }
      if (wakeLockSentinelRef.current) {
        if (!cancelled) setWakeLockActive(true);
        return;
      }
      try {
        const nav = navigator as unknown as {
          wakeLock?: { request: (type: "screen") => Promise<{ release: () => Promise<void> }> };
        };
        const sentinel = await nav.wakeLock?.request("screen");
        if (sentinel && !cancelled) {
          wakeLockSentinelRef.current = sentinel;
          setWakeLockActive(true);
        } else if (sentinel) {
          await sentinel.release();
        }
      } catch {
        if (!cancelled) setWakeLockActive(false);
      }
    }

    void syncWakeLock();
    return () => {
      cancelled = true;
    };
  }, [data, gpsEnabled, wakeLockDesired]);

  useEffect(() => {
    return () => {
      if (wakeLockSentinelRef.current) {
        void wakeLockSentinelRef.current.release();
        wakeLockSentinelRef.current = null;
      }
    };
  }, []);

  // Atualiza manifest PWA dinâmico com o nome/slug real da loja atual para instalação mobile
  useEffect(() => {
    if (typeof document === "undefined" || !data?.storeName) return;
    const slug = (data.storeSlug || "").trim();
    const manifestHref = slug
      ? `/api/manifest?slug=${encodeURIComponent(slug)}&name=${encodeURIComponent(data.storeName)}`
      : "/manifest.webmanifest";
    let link = document.querySelector<HTMLLinkElement>('link[rel="manifest"]');
    if (!link) {
      link = document.createElement("link");
      link.rel = "manifest";
      document.head.appendChild(link);
    }
    link.href = manifestHref;
  }, [data?.storeName, data?.storeSlug]);

  const loadHistoryByDate = useCallback(
    async (fromYmd: string, toYmd: string) => {
      if (!token) return;
      setHistoryLoading(true);
      const qs = new URLSearchParams();
      if (fromYmd) qs.set("from", fromYmd);
      if (toYmd) qs.set("to", toYmd);
      const res = await apiFetch<{ runs?: CourierRunHistoryDto[] }>(
        `/api/v1/courier/me/history?${qs.toString()}`,
        {},
        token
      );
      setHistoryLoading(false);
      if (res.ok && res.data?.runs) {
        setHistoryRuns(res.data.runs);
      } else if (res.errorMessage) {
        setFeedback(res.errorMessage);
      }
    },
    [token]
  );

  useEffect(() => {
    if (activeTab === "history" && token) {
      void loadHistoryByDate(historyFrom, historyTo);
    }
  }, [activeTab, token, historyFrom, historyTo, loadHistoryByDate]);

  const flushOfflineQueue = useCallback(
    async (authToken: string) => {
      const { gpsItems, actionItems, legacy } = await refreshCourierOfflineCounts();
      if (gpsItems.length === 0 && actionItems.length === 0 && legacy.length === 0) return;

      setSyncingOffline(true);
      let syncedActions = 0;
      let syncedGps = 0;
      try {
        for (const action of actionItems) {
          const bodyObj =
            action.kind === "start_run"
              ? undefined
              : JSON.stringify(action.payload || {});
          const actRes = await apiFetch(
            action.path,
            bodyObj ? { method: "POST", body: bodyObj } : { method: "POST" },
            authToken
          );
          if (actRes.ok) {
            await removeQueuedCourierAction(action.id);
            syncedActions++;
          } else if (isOfflineOrNetworkFailure(actRes.status)) {
            setIsOnline(false);
            return;
          } else {
            // Rejeição de negócio definitiva (ex.: parada já finalizada ou PIN incorreto) não deve travar o restante da fila.
            await removeQueuedCourierAction(action.id);
            setFeedback(`Ação offline "${action.label}" rejeitada ao sincronizar: ${actRes.errorMessage || `HTTP ${actRes.status}`}`);
          }
        }

        const combinedPings = [
          ...legacy.map((p, idx) => ({
            id: `legacy-${idx}`,
            latitude: p.latitude,
            longitude: p.longitude,
            activeDispatchRunId: p.activeDispatchRunId ?? null,
            speedKmh: p.speedKmh ?? null,
            recordedAtUtc: p.recordedAtUtc
          })),
          ...gpsItems.map((p) => ({
            id: p.id,
            latitude: p.latitude,
            longitude: p.longitude,
            activeDispatchRunId: p.activeDispatchRunId ?? null,
            speedKmh: p.speedKmh ?? null,
            recordedAtUtc: p.recordedAtUtc
          }))
        ];

        if (combinedPings.length > 0) {
          const res = await apiFetch<{ synced: number }>(
            "/api/v1/courier/me/gps-pings/sync",
            {
              method: "POST",
              body: JSON.stringify({
                pings: combinedPings.map((p) => ({
                  latitude: p.latitude,
                  longitude: p.longitude,
                  activeDispatchRunId: p.activeDispatchRunId,
                  speedKmh: p.speedKmh,
                  recordedAtUtc: p.recordedAtUtc
                }))
              })
            },
            authToken
          );
          if (res.ok) {
            if (typeof window !== "undefined") window.localStorage.removeItem(GPS_QUEUE_KEY);
            await removeQueuedGpsPings(gpsItems.map((p) => p.id));
            syncedGps = res.data?.synced ?? combinedPings.length;
          }
        }

        await refreshCourierOfflineCounts();
        if (syncedActions > 0 || syncedGps > 0) {
          setIsOnline(true);
          setFeedback(
            syncedActions > 0
              ? `Sincronizadas ${syncedActions} ação(ões) de entrega e ${syncedGps} ponto(s) GPS offline!`
              : `Sincronizado(s) ${syncedGps} ponto(s) GPS que estavam em fila offline.`
          );
          await loadDashboard();
        }
      } finally {
        setSyncingOffline(false);
      }
    },
    [refreshCourierOfflineCounts, loadDashboard]
  );

  const sendOrQueueGpsPing = useCallback(
    async (lat: number, lng: number, speedMps: number | null, accuracyMeters?: number | null) => {
      if (!token) return;
      const nowIso = new Date().toISOString();
      const runId = data?.activeRun?.id ?? null;
      const speedKmh = speedMps != null && speedMps >= 0 ? Number((speedMps * 3.6).toFixed(1)) : null;
      const userKey = getCourierUserKey();

      setLastCoords({ lat, lng, accuracy: accuracyMeters ?? null, at: nowIso });

      if (typeof navigator !== "undefined" && !navigator.onLine) {
        setIsOnline(false);
        await enqueueOfflineGpsPing({
          id: createOfflineId("gps"),
          userKey,
          latitude: lat,
          longitude: lng,
          activeDispatchRunId: runId,
          speedKmh,
          recordedAtUtc: nowIso
        });
        await refreshCourierOfflineCounts();
        return;
      }

      const res = await apiFetch(
        "/api/v1/courier/me/gps-ping",
        {
          method: "POST",
          body: JSON.stringify({ latitude: lat, longitude: lng, activeDispatchRunId: runId, speedKmh })
        },
        token
      );

      if (!res.ok && isOfflineOrNetworkFailure(res.status)) {
        setIsOnline(false);
        await enqueueOfflineGpsPing({
          id: createOfflineId("gps"),
          userKey,
          latitude: lat,
          longitude: lng,
          activeDispatchRunId: runId,
          speedKmh,
          recordedAtUtc: nowIso
        });
        await refreshCourierOfflineCounts();
      } else if (res.ok) {
        setIsOnline(true);
        await flushOfflineQueue(token);
      }
    },
    [token, data?.activeRun?.id, flushOfflineQueue, getCourierUserKey, refreshCourierOfflineCounts]
  );

  useEffect(() => {
    if (!token) return;
    if (typeof navigator !== "undefined" && navigator.onLine) {
      void flushOfflineQueue(token);
    }
    const onOnline = () => {
      setIsOnline(true);
      void flushOfflineQueue(token);
    };
    const onOffline = () => {
      setIsOnline(false);
      setFeedback("Sem sinal 4G: suas entregas, ocorrências e GPS serão salvos offline para envio depois.");
    };
    window.addEventListener("online", onOnline);
    window.addEventListener("offline", onOffline);
    return () => {
      window.removeEventListener("online", onOnline);
      window.removeEventListener("offline", onOffline);
    };
  }, [token, flushOfflineQueue]);

  useEffect(() => {
    if (!gpsEnabled || !token || typeof navigator === "undefined" || !("geolocation" in navigator)) {
      if (watchIdRef.current !== null && typeof navigator !== "undefined" && "geolocation" in navigator) {
        navigator.geolocation.clearWatch(watchIdRef.current);
        watchIdRef.current = null;
      }
      return;
    }

    const pushPos = (pos: GeolocationPosition) => {
      setGpsPermission("granted");
      void sendOrQueueGpsPing(pos.coords.latitude, pos.coords.longitude, pos.coords.speed, pos.coords.accuracy);
    };

    const onErr = (err: GeolocationPositionError) => {
      if (err.code === err.PERMISSION_DENIED) {
        setGpsPermission("denied");
        setGpsEnabled(false);
        setFeedback("Permissão de localização negada pelo aparelho. Ative o GPS nas configurações do navegador.");
      }
    };

    navigator.geolocation.getCurrentPosition(pushPos, onErr, { enableHighAccuracy: true, timeout: 10000 });
    watchIdRef.current = navigator.geolocation.watchPosition(pushPos, onErr, {
      enableHighAccuracy: true,
      maximumAge: 8000,
      timeout: 12000
    });

    const interval = setInterval(() => {
      navigator.geolocation.getCurrentPosition(pushPos, onErr, { enableHighAccuracy: true, timeout: 10000 });
    }, 15000);

    return () => {
      clearInterval(interval);
      if (watchIdRef.current !== null) {
        navigator.geolocation.clearWatch(watchIdRef.current);
        watchIdRef.current = null;
      }
    };
  }, [gpsEnabled, token, sendOrQueueGpsPing]);

  async function toggleAvailability(nextStatus: "Available" | "Offline") {
    const res = await apiFetch(
      "/api/v1/courier/me/status",
      { method: "POST", body: JSON.stringify({ action: nextStatus }) },
      token
    );
    if (res.ok) {
      setStatusMenuOpen(false);
      setFeedback(nextStatus === "Available" ? "Você está DISPONÍVEL para novas rotas!" : "Expediente encerrado (Offline).");
      if (nextStatus === "Offline") setGpsEnabled(false);
      await loadDashboard();
    } else {
      setFeedback(res.errorMessage || "Não foi possível alterar sua disponibilidade.");
    }
  }

  async function handleStartRun() {
    const path = "/api/v1/courier/me/start-run";
    const res = await apiFetch(path, { method: "POST" }, token);
    if (res.ok) {
      setGpsEnabled(true);
      setFeedback("Saída iniciada! GPS ativo e cliente notificado.");
      await loadDashboard();
    } else if (isOfflineOrNetworkFailure(res.status)) {
      const userKey = getCourierUserKey();
      const nowIso = new Date().toISOString();
      await enqueueOfflineCourierAction({
        id: createOfflineId("run"),
        userKey,
        kind: "start_run",
        path,
        label: `Iniciar rota ${data?.activeRun?.runCode || ""}`.trim(),
        createdAtUtc: nowIso,
        attempts: 0
      });
      await refreshCourierOfflineCounts();
      setIsOnline(false);
      setGpsEnabled(true);
      if (data?.activeRun) {
        const updated: CourierDashboardDto = {
          ...data,
          activeRun: { ...data.activeRun, status: "InTransit", dispatchedAtUtc: nowIso }
        };
        setData(updated);
        await saveOfflineSnapshot(`courier_dash:${userKey}`, updated);
      }
      setFeedback("Sem sinal: início da rota salvo offline e será sincronizado automaticamente!");
    } else {
      setFeedback(res.errorMessage || "Erro ao iniciar rota.");
    }
  }

  async function handleConfirmStop(stop: CourierStopDto) {
    setBusyStopId(stop.id);
    const path = `/api/v1/courier/me/stops/${stop.id}/confirm`;
    const bodyPayload = {
      stopId: stop.id,
      pinCode: (pins[stop.id] || "").trim() || null,
      photoUrl: photos[stop.id] || null,
      latitude: lastCoords?.lat ?? null,
      longitude: lastCoords?.lng ?? null,
      notes: (confirmNotes[stop.id] || "").trim() || "Entrega confirmada pelo motoboy"
    };
    const res = await apiFetch(
      path,
      {
        method: "POST",
        body: JSON.stringify(bodyPayload)
      },
      token
    );
    setBusyStopId(null);
    if (res.ok) {
      setFeedback(`Entrega ${stop.orderNumber} confirmada com sucesso!`);
      await loadDashboard();
    } else if (isOfflineOrNetworkFailure(res.status)) {
      const userKey = getCourierUserKey();
      const nowIso = new Date().toISOString();
      await enqueueOfflineCourierAction({
        id: createOfflineId("stop"),
        userKey,
        kind: "confirm_stop",
        path,
        label: `Entrega ${stop.orderNumber}`,
        payload: bodyPayload,
        createdAtUtc: nowIso,
        attempts: 0
      });
      await refreshCourierOfflineCounts();
      setIsOnline(false);
      if (data?.activeRun) {
        const updated: CourierDashboardDto = {
          ...data,
          activeRun: {
            ...data.activeRun,
            stops: data.activeRun.stops.map((s) =>
              s.id === stop.id ? { ...s, status: "Delivered", completedAtUtc: nowIso } : s
            )
          }
        };
        setData(updated);
        await saveOfflineSnapshot(`courier_dash:${userKey}`, updated);
      }
      setFeedback(`Sem sinal: entrega ${stop.orderNumber} salva na fila offline e será enviada ao reconectar!`);
    } else {
      setFeedback(res.errorMessage || "PIN incorreto ou dados obrigatórios ausentes.");
    }
  }

  async function handleReportOccurrence(stop: CourierStopDto) {
    setBusyStopId(stop.id);
    const path = `/api/v1/courier/me/stops/${stop.id}/occurrence`;
    const bodyPayload = {
      stopId: stop.id,
      reasonCode: Number(occReason),
      details: occDetails.trim() || null,
      latitude: lastCoords?.lat ?? null,
      longitude: lastCoords?.lng ?? null
    };
    const res = await apiFetch(
      path,
      {
        method: "POST",
        body: JSON.stringify(bodyPayload)
      },
      token
    );
    setBusyStopId(null);
    if (res.ok) {
      setOccStopId(null);
      setOccDetails("");
      setFeedback(`Ocorrência registrada para ${stop.orderNumber}. A loja foi avisada!`);
      await loadDashboard();
    } else if (isOfflineOrNetworkFailure(res.status)) {
      const userKey = getCourierUserKey();
      const nowIso = new Date().toISOString();
      await enqueueOfflineCourierAction({
        id: createOfflineId("occ"),
        userKey,
        kind: "occurrence",
        path,
        label: `Ocorrência ${stop.orderNumber}`,
        payload: bodyPayload,
        createdAtUtc: nowIso,
        attempts: 0
      });
      await refreshCourierOfflineCounts();
      setIsOnline(false);
      setOccStopId(null);
      setOccDetails("");
      if (data?.activeRun) {
        const updated: CourierDashboardDto = {
          ...data,
          activeRun: {
            ...data.activeRun,
            stops: data.activeRun.stops.map((s) => (s.id === stop.id ? { ...s, status: "Failed" } : s))
          }
        };
        setData(updated);
        await saveOfflineSnapshot(`courier_dash:${userKey}`, updated);
      }
      setFeedback(`Sem sinal: ocorrência ${stop.orderNumber} salva offline e será enviada ao reconectar!`);
    } else {
      setFeedback(res.errorMessage || "Erro ao registrar ocorrência.");
    }
  }

  async function handleSendChat(e: React.FormEvent) {
    e.preventDefault();
    if (!chatMsg.trim() || !data) return;
    setSendingChat(true);
    const res = await apiFetch(
      "/api/v1/delivery/hub-ops/chat",
      {
        method: "POST",
        body: JSON.stringify({
          courierId: data.courier.id,
          courierName: data.courier.fullName,
          senderRole: "Motoboy",
          orderNumber: data.activeRun?.stops.find((s) => s.status === "Pending")?.orderNumber || null,
          message: chatMsg.trim()
        })
      },
      token
    );
    setSendingChat(false);
    if (res.ok) {
      setChatMsg("");
      await loadDashboard();
    } else {
      setFeedback(res.errorMessage || "Erro ao enviar mensagem.");
    }
  }

  async function handleLogout() {
    const s = loadSession();
    const targetSlug = (data?.storeSlug || s?.storeSlug || "").trim();
    await logoutSession();
    window.location.href = targetSlug ? `/portal/${encodeURIComponent(targetSlug)}?online=1` : "/login";
  }

  async function handleInstallAsApp() {
    const res = await triggerInstall();
    setFeedback(res.hint);
    setDrawerOpen(false);
  }

  const activeRun = data?.activeRun ?? null;

  useEffect(() => {
    if (typeof window === "undefined" || !data?.courier.id) return;
    const key = `pitako_courier_seen_${data.courier.id}`;
    try {
      const raw = window.localStorage.getItem(key);
      if (raw) {
        const parsed = JSON.parse(raw) as Partial<typeof seenState>;
        setSeenState({
          seenChatIds: Array.isArray(parsed.seenChatIds) ? parsed.seenChatIds : [],
          seenStopIds: Array.isArray(parsed.seenStopIds) ? parsed.seenStopIds : [],
          seenOccIds: Array.isArray(parsed.seenOccIds) ? parsed.seenOccIds : []
        });
      }
    } catch {
      // ignore invalid stored state
    }
  }, [data?.courier.id]);

  const persistSeenState = useCallback(
    (next: { seenChatIds: string[]; seenStopIds: string[]; seenOccIds: string[] }) => {
      setSeenState(next);
      if (typeof window !== "undefined" && data?.courier.id) {
        window.localStorage.setItem(
          `pitako_courier_seen_${data.courier.id}`,
          JSON.stringify({
            seenChatIds: next.seenChatIds.slice(-120),
            seenStopIds: next.seenStopIds.slice(-120),
            seenOccIds: next.seenOccIds.slice(-120)
          })
        );
      }
    },
    [data?.courier.id]
  );

  // Marca mensagens como visualizadas ao abrir a aba Conversas
  useEffect(() => {
    if (activeTab !== "chat" || !data?.chatMessages.length) return;
    const allIds = data.chatMessages.map((m) => m.id);
    const hasUnseen = allIds.some((id) => !seenState.seenChatIds.includes(id));
    if (!hasUnseen) return;
    const merged = Array.from(new Set([...seenState.seenChatIds, ...allIds]));
    persistSeenState({ ...seenState, seenChatIds: merged });
  }, [activeTab, data?.chatMessages, seenState, persistSeenState]);

  // Marca ocorrências como visualizadas ao abrir a aba Ocorrências
  useEffect(() => {
    if (activeTab !== "occurrences" || !data?.occurrences.length) return;
    const allOccIds = data.occurrences.map((o) => o.id);
    const hasUnseen = allOccIds.some((id) => !seenState.seenOccIds.includes(id));
    if (!hasUnseen) return;
    const merged = Array.from(new Set([...seenState.seenOccIds, ...allOccIds]));
    persistSeenState({ ...seenState, seenOccIds: merged });
  }, [activeTab, data?.occurrences, seenState, persistSeenState]);
  function buildStopTarget(stop: CourierStopDto, originLat: number, originLng: number) {
    const hasDistinctCoords =
      typeof stop.destinationLatitude === "number" &&
      typeof stop.destinationLongitude === "number" &&
      Number.isFinite(stop.destinationLatitude) &&
      Number.isFinite(stop.destinationLongitude) &&
      (Math.abs(stop.destinationLatitude - originLat) > 0.00005 ||
        Math.abs(stop.destinationLongitude - originLng) > 0.00005);

    const coordPair = hasDistinctCoords
      ? `${stop.destinationLatitude},${stop.destinationLongitude}`
      : null;

    return {
      mapsWaypoint: coordPair ?? encodeURIComponent(stop.destinationAddress),
      googleMapsUrl: `https://www.google.com/maps/dir/?api=1&destination=${coordPair ?? encodeURIComponent(stop.destinationAddress)}`,
      wazeUrl: coordPair
        ? `https://waze.com/ul?ll=${coordPair}&navigate=yes`
        : `https://waze.com/ul?q=${encodeURIComponent(stop.destinationAddress)}&navigate=yes`
    };
  }

  const nextPendingStop = activeRun?.stops.find((s) => s.status === "Pending") ?? null;

  const fullMapsUrl =
    activeRun && data
      ? `https://www.google.com/maps/dir/${data.originLatitude},${data.originLongitude}/${activeRun.stops
          .filter((s) => s.status === "Pending")
          .map((s) => buildStopTarget(s, data.originLatitude, data.originLongitude).mapsWaypoint)
          .join("/")}`
      : "#";

  const displayedHistoryRuns = useMemo(() => {
    const source = historyRuns ?? data?.recentRuns ?? [];
    return source.filter((r) => {
      const ymd = formatLocalYmd(new Date(r.assignedAtUtc));
      if (historyFrom && ymd < historyFrom) return false;
      if (historyTo && ymd > historyTo) return false;
      return true;
    });
  }, [historyRuns, data?.recentRuns, historyFrom, historyTo]);

  const historyTotals = useMemo(() => {
    return {
      runs: displayedHistoryRuns.length,
      delivered: displayedHistoryRuns.reduce((s, r) => s + r.deliveredStops, 0),
      km: displayedHistoryRuns.reduce((s, r) => s + r.totalEstimatedDistanceKm, 0),
      commission: displayedHistoryRuns.reduce((s, r) => s + r.commission, 0)
    };
  }, [displayedHistoryRuns]);

  const unseenChatCount = useMemo(() => {
    if (!data?.chatMessages.length) return 0;
    return data.chatMessages.filter(
      (m) => m.senderRole !== "Motoboy" && !seenState.seenChatIds.includes(m.id)
    ).length;
  }, [data?.chatMessages, seenState.seenChatIds]);

  const unseenStopsCount = useMemo(() => {
    if (!activeRun?.stops.length) return 0;
    return activeRun.stops.filter(
      (s) => s.status === "Pending" && !seenState.seenStopIds.includes(s.id)
    ).length;
  }, [activeRun?.stops, seenState.seenStopIds]);

  const unseenOccCount = useMemo(() => {
    if (!data?.occurrences.length) return 0;
    return data.occurrences.filter(
      (o) => o.status === "Pending" && !seenState.seenOccIds.includes(o.id)
    ).length;
  }, [data?.occurrences, seenState.seenOccIds]);

  const unseenBellCount = unseenChatCount + unseenStopsCount + unseenOccCount;

  function handleMarkAllNotificationsViewed() {
    if (!data) return;
    const nextChatIds = Array.from(new Set([...seenState.seenChatIds, ...data.chatMessages.map((m) => m.id)]));
    const nextStopIds = Array.from(
      new Set([...seenState.seenStopIds, ...(activeRun?.stops.map((s) => s.id) ?? [])])
    );
    const nextOccIds = Array.from(new Set([...seenState.seenOccIds, ...data.occurrences.map((o) => o.id)]));
    persistSeenState({
      seenChatIds: nextChatIds,
      seenStopIds: nextStopIds,
      seenOccIds: nextOccIds
    });
  }

  const isAvailable = data?.courier.status === "Available";
  const isOnRoute = data?.courier.status === "OnRoute";
  const isOffline = data?.courier.status === "Offline";
  const isInsecureContext = typeof window !== "undefined" && !window.isSecureContext;
  const wakeLockSupported = typeof navigator !== "undefined" && "wakeLock" in navigator;

  const todayStats = useMemo(() => {
    const todayYmd = formatLocalYmd(new Date());
    const todayRuns = (data?.recentRuns ?? []).filter((r) => formatLocalYmd(new Date(r.assignedAtUtc)) === todayYmd);
    return {
      runs: todayRuns.length,
      delivered: todayRuns.reduce((sum, r) => sum + r.deliveredStops, 0),
      commission: todayRuns.reduce((sum, r) => sum + r.commission, 0)
    };
  }, [data?.recentRuns]);

  const lastUpdateTimeLabel = lastCoords?.at
    ? new Date(lastCoords.at).toLocaleTimeString("pt-BR", { hour: "2-digit", minute: "2-digit" })
    : "--:--";

  return (
    <div className="min-h-screen bg-slate-100 pb-24 text-slate-900">
      {/* Header App Red Style */}
      <header className="relative bg-gradient-to-b from-red-700 via-red-600 to-red-600 px-4 pb-4 pt-4 text-white shadow-md">
        <div className="mx-auto flex max-w-lg items-center justify-between gap-2">
          <div className="flex min-w-0 items-center gap-2.5">
            {/* Ícone fixo de motoqueiro no cabeçalho (sem depender de URL externa quebrada) */}
            <div
              className="flex h-11 w-11 shrink-0 items-center justify-center rounded-full border-2 border-white/90 bg-white text-red-600 shadow"
              aria-hidden="true"
            >
              <svg viewBox="0 0 36 36" className="h-7 w-7">
                <circle cx="10.5" cy="24.5" r="4.2" fill="none" stroke="currentColor" strokeWidth="2.4" />
                <circle cx="25.5" cy="24.5" r="4.2" fill="none" stroke="currentColor" strokeWidth="2.4" />
                <path d="M9 21h9l3.5-6.5H16l-2 3.5H10z" fill="currentColor" />
                <rect x="6" y="13" width="7.5" height="5.5" rx="1.2" fill="currentColor" />
                <circle cx="20.5" cy="9.5" r="2.8" fill="currentColor" />
                <path d="M17.5 12.5l4.2 2.2 2.8 6.8" fill="none" stroke="currentColor" strokeWidth="2.3" strokeLinecap="round" strokeLinejoin="round" />
              </svg>
            </div>
            <div className="min-w-0">
              <h1 className="truncate text-base font-extrabold leading-tight">
                {data?.storeName || "App do Entregador"}
              </h1>
              <p className="truncate text-[11px] font-medium text-red-100">
                {data?.storeCnpj ? `CNPJ ${data.storeCnpj}` : data?.courier.fullName || "Frota Própria"}
              </p>
            </div>
          </div>

          <div className="relative flex shrink-0 items-center gap-2">
            {data && (
              <button
                type="button"
                onClick={() => {
                  setStatusMenuOpen((v) => !v);
                  setNotificationsOpen(false);
                  setDrawerOpen(false);
                }}
                className={`inline-flex items-center gap-1.5 rounded-full px-3 py-1.5 text-xs font-extrabold shadow ${
                  isAvailable
                    ? "bg-emerald-700 text-white"
                    : isOnRoute
                      ? "bg-sky-700 text-white"
                      : "bg-slate-800 text-slate-100"
                }`}
              >
                <span
                  className={`h-2 w-2 rounded-full ${
                    isAvailable ? "bg-emerald-300" : isOnRoute ? "bg-sky-300" : "bg-rose-400"
                  }`}
                />
                {isAvailable ? "Disponível" : isOnRoute ? "Em Rota" : "Offline"}
                <ChevronDown className="h-3.5 w-3.5 opacity-80" />
              </button>
            )}

            <button
              type="button"
              onClick={() => {
                const opening = !notificationsOpen;
                setNotificationsOpen(opening);
                setStatusMenuOpen(false);
                setDrawerOpen(false);
                if (opening) handleMarkAllNotificationsViewed();
              }}
              className="relative rounded-full p-1.5 text-white hover:bg-white/15"
              aria-label="Notificações não visualizadas"
            >
              <Bell className="h-5 w-5" />
              {unseenBellCount > 0 && (
                <span
                  data-unread-bell-badge
                  className="absolute -right-0.5 -top-0.5 flex h-4 min-w-[16px] items-center justify-center rounded-full bg-red-950 px-1 text-[10px] font-black text-white ring-2 ring-red-600"
                >
                  {unseenBellCount}
                </span>
              )}
            </button>

            <button
              type="button"
              onClick={() => {
                setDrawerOpen((v) => !v);
                setNotificationsOpen(false);
                setStatusMenuOpen(false);
              }}
              className="rounded-full p-1.5 text-white hover:bg-white/15"
              aria-label="Menu do aplicativo"
            >
              <Menu className="h-5 w-5" />
            </button>

            {notificationsOpen && (
              <div className="absolute right-8 top-11 z-40 w-64 rounded-2xl border border-slate-200 bg-white p-3 text-xs text-slate-800 shadow-2xl">
                <div className="flex items-center justify-between border-b border-slate-100 pb-2">
                  <span className="font-extrabold text-slate-900">Notificações</span>
                  <button type="button" onClick={() => setNotificationsOpen(false)} className="text-slate-400 hover:text-slate-700">
                    <X className="h-4 w-4" />
                  </button>
                </div>
                <div className="mt-2 space-y-1.5">
                  {activeRun ? (
                    <button
                      type="button"
                      onClick={() => {
                        setNotificationsOpen(false);
                        setActiveTab("route");
                      }}
                      className="block w-full rounded-xl bg-slate-50 px-2.5 py-2 text-left hover:bg-slate-100"
                    >
                      <span className="font-extrabold text-slate-900">Rota ativa: {activeRun.runCode}</span>
                      <span className="block text-[10px] text-slate-500">
                        {activeRun.stops.filter((s) => s.status === "Pending").length} parada(s) pendente(s)
                      </span>
                    </button>
                  ) : null}
                  {(data?.chatMessages.length ?? 0) > 0 && (
                    <button
                      type="button"
                      onClick={() => {
                        setNotificationsOpen(false);
                        setActiveTab("chat");
                      }}
                      className="block w-full rounded-xl bg-slate-50 px-2.5 py-2 text-left hover:bg-slate-100"
                    >
                      <span className="font-extrabold text-slate-900">Chat com a Loja</span>
                      <span className="block text-[10px] text-slate-500">
                        Última: {data?.chatMessages[data.chatMessages.length - 1]?.message}
                      </span>
                    </button>
                  )}
                  {(data?.occurrences.length ?? 0) > 0 && (
                    <button
                      type="button"
                      onClick={() => {
                        setNotificationsOpen(false);
                        setActiveTab("occurrences");
                      }}
                      className="block w-full rounded-xl bg-slate-50 px-2.5 py-2 text-left hover:bg-slate-100"
                    >
                      <span className="font-extrabold text-slate-900">Ocorrências ({data?.occurrences.length})</span>
                    </button>
                  )}
                  {!activeRun && !(data?.chatMessages.length) && !(data?.occurrences.length) && (
                    <p className="py-2 text-center text-[11px] text-slate-500">Nenhuma notificação recente.</p>
                  )}
                </div>
              </div>
            )}

            {statusMenuOpen && data && (
              <div className="absolute right-12 top-11 z-40 w-44 rounded-xl border border-slate-200 bg-white p-1.5 text-xs text-slate-800 shadow-xl">
                <button
                  type="button"
                  onClick={() => void toggleAvailability("Available")}
                  className="flex w-full items-center gap-2 rounded-lg px-3 py-2 text-left font-bold hover:bg-emerald-50"
                >
                  <span className="h-2.5 w-2.5 rounded-full bg-emerald-600" /> Ficar Disponível
                </button>
                {!isOnRoute && (
                  <button
                    type="button"
                    onClick={() => void toggleAvailability("Offline")}
                    className="flex w-full items-center gap-2 rounded-lg px-3 py-2 text-left font-bold text-rose-700 hover:bg-rose-50"
                  >
                    <span className="h-2.5 w-2.5 rounded-full bg-rose-600" /> Ficar Offline
                  </button>
                )}
              </div>
            )}

            {drawerOpen && (
              <div className="absolute right-0 top-11 z-40 w-56 rounded-2xl border border-slate-200 bg-white p-2 text-xs text-slate-800 shadow-2xl">
                <div className="flex items-center justify-between border-b border-slate-100 px-2.5 py-2">
                  <span className="font-extrabold text-slate-900">{data?.courier.fullName || "Entregador"}</span>
                  <button type="button" onClick={() => setDrawerOpen(false)} className="text-slate-400 hover:text-slate-700">
                    <X className="h-4 w-4" />
                  </button>
                </div>
                <button
                  type="button"
                  onClick={() => {
                    setDrawerOpen(false);
                    void loadDashboard();
                  }}
                  className="mt-1 flex w-full items-center gap-2 rounded-xl px-2.5 py-2 text-left font-bold hover:bg-slate-100"
                >
                  <RefreshCw className="h-3.5 w-3.5 text-sky-600" /> Atualizar Painel
                </button>
                {!isInstalledStandalone && (
                  <button
                    type="button"
                    onClick={() => void handleInstallAsApp()}
                    className="flex w-full items-center gap-2 rounded-xl px-2.5 py-2 text-left font-bold text-red-700 hover:bg-red-50"
                  >
                    <Download className="h-3.5 w-3.5" /> {canPromptInstall ? "Instalar como App" : "Adicionar à Tela Inicial"}
                  </button>
                )}
                <button
                  type="button"
                  onClick={handleLogout}
                  className="flex w-full items-center gap-2 rounded-xl px-2.5 py-2 text-left font-bold text-rose-700 hover:bg-rose-50"
                >
                  <LogOut className="h-3.5 w-3.5" /> Sair da Sessão
                </button>
              </div>
            )}
          </div>
        </div>
      </header>

      <main className="mx-auto max-w-lg space-y-3 px-3 pt-3">
        {loading && (
          <div className="rounded-2xl border border-slate-200 bg-white p-6 text-center text-sm font-semibold text-slate-500 shadow-sm">
            Carregando painel do entregador...
          </div>
        )}

        {errorMsg && (
          <div className="space-y-3 rounded-2xl border border-rose-200 bg-rose-50 p-5 text-sm font-bold text-rose-900 shadow-sm">
            <p>{errorMsg}</p>
            <div className="flex flex-wrap gap-2 pt-1 text-xs">
              <button
                type="button"
                onClick={handleLogout}
                className="rounded-xl bg-slate-900 px-3.5 py-2 font-extrabold text-white hover:bg-slate-800"
              >
                Trocar de Conta (Entrar como Motoboy)
              </button>
              <a href="/pedidos" className="rounded-xl border border-slate-300 bg-white px-3.5 py-2 font-bold text-slate-700 hover:bg-slate-100">
                Voltar para Pedidos
              </a>
            </div>
          </div>
        )}

        {feedback && (
          <div className="flex items-center justify-between gap-2 rounded-2xl border border-emerald-200 bg-emerald-50 px-4 py-3 text-xs font-bold text-emerald-900 shadow-sm">
            <span>{feedback}</span>
            <button type="button" onClick={() => setFeedback(null)} className="shrink-0 underline">
              Ok
            </button>
          </div>
        )}

        {data && (
          <>
            {/* GPS Status Bar + SignalR + Wake Lock + LGPD */}
            <div
              className={`space-y-2 rounded-2xl border px-3.5 py-2.5 shadow-sm ${
                gpsEnabled && !isOffline
                  ? "border-emerald-200 bg-emerald-50 text-emerald-950"
                  : "border-slate-200 bg-white text-slate-700"
              }`}
            >
              <div className="flex items-center justify-between gap-2">
                <div className="flex min-w-0 items-center gap-2.5">
                  <MapPin className={`h-6 w-6 shrink-0 ${gpsEnabled && !isOffline ? "text-emerald-700" : "text-slate-400"}`} />
                  <div className="min-w-0">
                    <div className="flex items-center gap-2">
                      <p className="text-sm font-extrabold leading-tight">
                        {isOffline ? "Offline · GPS Desligado" : gpsEnabled ? "GPS Real Ativo" : "GPS Pausado"}
                      </p>
                      <span
                        data-testid="courier-realtime-badge"
                        className={`inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-[10px] font-bold ${
                          realtimeState === "connected"
                            ? "bg-emerald-600/15 text-emerald-800"
                            : "bg-slate-200 text-slate-700"
                        }`}
                      >
                        <span className={`h-1.5 w-1.5 rounded-full ${realtimeState === "connected" ? "bg-emerald-600" : "bg-amber-500"}`} />
                        {realtimeState === "connected" ? "Ao Vivo" : "Sincronizando"}
                      </span>
                    </div>
                    <p className="truncate text-[11px] text-slate-600">
                      {isOffline
                        ? "LGPD: localização interrompida enquanto você está Offline."
                        : gpsEnabled
                          ? `${lastCoords?.accuracy ? `Precisão: ± ${Math.round(lastCoords.accuracy)} m · ` : ""}Último envio: ${lastUpdateTimeLabel}`
                          : gpsPermission === "denied"
                            ? "Permissão GPS bloqueada no aparelho"
                            : lastCoords
                              ? `Último envio: ${lastUpdateTimeLabel}`
                              : "Toque em Ativar GPS Real para transmitir sua posição"}
                    </p>
                  </div>
                </div>

                <div className="flex shrink-0 items-center gap-2">
                  {(offlineQueueCount > 0 || pendingActionsCount > 0 || !isOnline || usingOfflineCache) && (
                    <span
                      data-testid="courier-offline-status-pill"
                      className="inline-flex items-center gap-1 rounded-full bg-amber-100 px-2.5 py-0.5 text-[10px] font-extrabold text-amber-900"
                    >
                      <WifiOff className="h-3 w-3" />
                      {!isOnline || usingOfflineCache ? "Offline" : "Fila"}
                      {(pendingActionsCount > 0 || offlineQueueCount > 0) &&
                        ` · ${pendingActionsCount > 0 ? `${pendingActionsCount} ação ` : ""}${offlineQueueCount > 0 ? `${offlineQueueCount} GPS` : ""}`.trim()}
                    </span>
                  )}
                  {(pendingActionsCount > 0 || offlineQueueCount > 0) && isOnline && (
                    <button
                      type="button"
                      disabled={syncingOffline}
                      onClick={() => void flushOfflineQueue(token)}
                      className="inline-flex items-center gap-1 rounded-full bg-slate-900 px-2 py-0.5 text-[10px] font-bold text-white hover:bg-slate-800 disabled:opacity-50"
                      title="Sincronizar entregas e GPS pendentes"
                    >
                      <CloudUpload className="h-3 w-3" />
                      {syncingOffline ? "..." : "Sync"}
                    </button>
                  )}
                  <Signal className={`h-6 w-6 ${gpsEnabled && !isOffline ? "text-emerald-600" : "text-slate-300"}`} />
                </div>
              </div>

              <div className="flex flex-wrap items-center justify-between gap-2 border-t border-black/5 pt-2 text-[11px]">
                <div className="flex flex-wrap items-center gap-2 font-bold text-slate-700">
                  <span>Hoje: {todayStats.delivered} entrega(s)</span>
                  <span className="text-slate-300">•</span>
                  <span className="font-mono text-emerald-700">R$ {todayStats.commission.toFixed(2)}</span>
                </div>
                {wakeLockSupported && (
                  <button
                    type="button"
                    data-testid="courier-wakelock-toggle"
                    onClick={() => setWakeLockDesired((v) => !v)}
                    className={`inline-flex items-center gap-1 rounded-full px-2.5 py-0.5 text-[10px] font-extrabold transition ${
                      wakeLockDesired && wakeLockActive
                        ? "bg-amber-200 text-amber-950"
                        : wakeLockDesired
                          ? "bg-slate-200 text-slate-700"
                          : "bg-slate-100 text-slate-500"
                    }`}
                    title="Impede a tela do celular de apagar durante as entregas"
                  >
                    <Sun className="h-3 w-3" />
                    {wakeLockDesired ? (wakeLockActive ? "Tela Ligada: Ativa" : "Tela Ligada: Pronta") : "Tela Ligada: Off"}
                  </button>
                )}
              </div>

              {isInsecureContext && (
                <div className="rounded-xl border border-amber-300 bg-amber-50 px-2.5 py-1.5 text-[10px] font-semibold text-amber-900">
                  ⚠ Navegadores bloqueiam o GPS fora de HTTPS (exceto localhost). Use HTTPS em produção.
                </div>
              )}
            </div>

            {/* Dual Main Action Buttons */}
            <div className="grid grid-cols-2 gap-2.5">
              <button
                type="button"
                disabled={isOffline}
                onClick={() => setGpsEnabled((g) => !g)}
                title={isOffline ? "Fique Online antes de transmitir o GPS" : "Alternar envio de GPS real"}
                className="flex items-center justify-center gap-2 rounded-xl border border-slate-200 bg-white py-3 text-sm font-extrabold text-slate-800 shadow-sm hover:bg-slate-50 disabled:cursor-not-allowed disabled:opacity-50"
              >
                {gpsEnabled && !isOffline ? <Pause className="h-4 w-4" /> : <Play className="h-4 w-4 text-emerald-600" />}
                {gpsEnabled && !isOffline ? "Pausar GPS" : "Ativar GPS Real"}
              </button>

              {data.courier.status === "Offline" ? (
                <button
                  type="button"
                  onClick={async () => {
                    await toggleAvailability("Available");
                    setGpsEnabled(true);
                  }}
                  className="flex items-center justify-center gap-2 rounded-xl bg-emerald-600 py-3 text-sm font-extrabold text-white shadow-sm hover:bg-emerald-700"
                >
                  <Power className="h-4 w-4" /> Ficar Online + GPS
                </button>
              ) : (
                <button
                  type="button"
                  disabled={isOnRoute}
                  onClick={() => void toggleAvailability("Offline")}
                  className="flex items-center justify-center gap-2 rounded-xl bg-red-600 py-3 text-sm font-extrabold text-white shadow-sm hover:bg-red-700 disabled:opacity-50"
                  title={isOnRoute ? "Finalize sua rota em andamento antes de ficar offline" : "Ficar Offline"}
                >
                  <Ban className="h-4 w-4" /> Ficar Offline
                </button>
              )}
            </div>

            {/* ABA ROTAS */}
            {activeTab === "route" && (
              activeRun ? (
                <div className="space-y-3">
                  <div className="rounded-2xl border border-red-200 bg-slate-900 p-4 text-white shadow">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <div>
                        <span className="font-mono text-sm font-black text-amber-300">{activeRun.runCode}</span>
                        <span className="ml-2 rounded-full bg-white/15 px-2.5 py-0.5 text-[11px] font-bold">{activeRun.status}</span>
                        <p className="mt-1 text-xs text-slate-300">
                          {activeRun.stops.length} parada(s) · {activeRun.totalEstimatedDistanceKm.toFixed(1)} km · Comissão est. R$ {activeRun.estimatedCommission.toFixed(2)}
                        </p>
                      </div>
                      <div className="flex flex-wrap gap-2">
                        {activeRun.status === "Assigned" && (
                          <button type="button" onClick={() => void handleStartRun()} className="inline-flex items-center gap-1 rounded-xl bg-emerald-500 px-3.5 py-2 text-xs font-extrabold text-slate-950 hover:bg-emerald-400">
                            <Play className="h-3.5 w-3.5" /> Iniciar Saída
                          </button>
                        )}
                        <a href={fullMapsUrl} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1 rounded-xl bg-white/15 px-3 py-2 text-xs font-bold text-white hover:bg-white/25">
                          <Navigation className="h-3.5 w-3.5" /> Rota Completa Maps
                        </a>
                      </div>
                    </div>
                  </div>

                  {nextPendingStop && (() => {
                    const nextNav = buildStopTarget(nextPendingStop, data.originLatitude, data.originLongitude);
                    return (
                      <div
                        data-testid="courier-next-stop-card"
                        className="rounded-2xl border-2 border-amber-400 bg-amber-50 p-4 shadow-sm"
                      >
                        <div className="flex flex-wrap items-center justify-between gap-2">
                          <span className="inline-flex items-center gap-1.5 rounded-full bg-amber-400 px-2.5 py-0.5 text-[11px] font-black uppercase tracking-wide text-slate-950">
                            <Navigation className="h-3 w-3" /> Próxima Parada #{nextPendingStop.stopSequence}
                          </span>
                          <span className={`text-xs font-extrabold ${nextPendingStop.isPaymentConfirmed ? "text-emerald-700" : "text-rose-700"}`}>
                            {nextPendingStop.isPaymentConfirmed
                              ? "Pago Online"
                              : `COBRAR R$ ${nextPendingStop.totalAmount.toFixed(2)} (${nextPendingStop.paymentMethod || "Combinado"})`}
                          </span>
                        </div>
                        <p className="mt-2 text-base font-extrabold text-slate-950">
                          {nextPendingStop.orderNumber} · {nextPendingStop.customerName}
                        </p>
                        <p className="mt-0.5 flex items-start gap-1 text-xs font-medium text-slate-700">
                          <MapPin className="mt-0.5 h-3.5 w-3.5 shrink-0 text-rose-600" />
                          {nextPendingStop.destinationAddress}
                        </p>
                        <div className="mt-3 flex flex-wrap gap-2 text-xs">
                          <a
                            href={nextNav.wazeUrl}
                            target="_blank"
                            rel="noreferrer"
                            className="inline-flex items-center gap-1.5 rounded-xl bg-cyan-600 px-3.5 py-2 font-extrabold text-white shadow-xs hover:bg-cyan-700"
                          >
                            <Navigation className="h-3.5 w-3.5" /> Navegar Waze
                          </a>
                          <a
                            href={nextNav.googleMapsUrl}
                            target="_blank"
                            rel="noreferrer"
                            className="inline-flex items-center gap-1.5 rounded-xl bg-sky-600 px-3.5 py-2 font-extrabold text-white shadow-xs hover:bg-sky-700"
                          >
                            <Navigation className="h-3.5 w-3.5" /> Google Maps
                          </a>
                          {nextPendingStop.customerPhone && (() => {
                            const waUrl = buildWhatsAppCustomerUrl(
                              nextPendingStop.customerPhone,
                              nextPendingStop.orderNumber,
                              nextPendingStop.customerName
                            );
                            return (
                              <>
                                {waUrl && (
                                  <a
                                    href={waUrl}
                                    target="_blank"
                                    rel="noreferrer"
                                    className="inline-flex items-center gap-1.5 rounded-xl bg-emerald-600 px-3 py-2 font-extrabold text-white shadow-xs hover:bg-emerald-700"
                                  >
                                    <MessageSquare className="h-3.5 w-3.5" /> WhatsApp
                                  </a>
                                )}
                                <a
                                  href={`tel:${nextPendingStop.customerPhone.replace(/\D/g, "")}`}
                                  className="inline-flex items-center gap-1.5 rounded-xl border border-slate-300 bg-white px-3 py-2 font-bold text-slate-800 hover:bg-slate-100"
                                >
                                  <Phone className="h-3.5 w-3.5" /> Ligar
                                </a>
                              </>
                            );
                          })()}
                        </div>
                      </div>
                    );
                  })()}

                  {activeRun.stops.map((stop) => {
                    const isPending = stop.status === "Pending";
                    const isNextStop = nextPendingStop?.id === stop.id;
                    const stopNav = buildStopTarget(stop, data.originLatitude, data.originLongitude);
                    return (
                      <div key={stop.id} className={`space-y-3 rounded-2xl border bg-white p-4 shadow-sm ${isNextStop ? "border-amber-400 ring-2 ring-amber-200" : isPending ? "border-slate-200" : "border-emerald-200 opacity-85"}`}>
                        <div className="flex flex-wrap items-start justify-between gap-2">
                          <div>
                            <div className="flex flex-wrap items-center gap-2">
                              <span className="rounded-lg bg-slate-900 px-2 py-0.5 font-mono text-xs font-extrabold text-white">Parada #{stop.stopSequence}</span>
                              <span className="font-mono text-sm font-extrabold text-slate-900">{stop.orderNumber}</span>
                              <span className={`rounded-full px-2 py-0.5 text-[10px] font-extrabold ${isPending ? "bg-amber-100 text-amber-900" : stop.status === "Delivered" ? "bg-emerald-100 text-emerald-800" : "bg-rose-100 text-rose-800"}`}>
                                {stop.status === "Pending" ? "Pendente" : stop.status === "Delivered" ? "Entregue ✓" : stop.status}
                              </span>
                            </div>
                            <p className="mt-1 text-sm font-bold text-slate-900">{stop.customerName}</p>
                            <p className="flex items-start gap-1 text-xs text-slate-600">
                              <MapPin className="mt-0.5 h-3.5 w-3.5 shrink-0 text-rose-500" />
                              {stop.destinationAddress}
                            </p>
                          </div>
                          <div className="text-right text-xs">
                            <p className="font-mono font-extrabold text-slate-900">R$ {stop.totalAmount.toFixed(2)}</p>
                            <p className={`text-[11px] font-extrabold ${stop.isPaymentConfirmed ? "text-emerald-700" : "text-amber-700"}`}>
                              {stop.isPaymentConfirmed ? "Pago Online" : `COBRAR NA ENTREGA (${stop.paymentMethod || "Combinado"})`}
                            </p>
                          </div>
                        </div>

                        <div className="flex flex-wrap gap-2 text-xs">
                          <a href={stopNav.wazeUrl} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1 rounded-xl bg-cyan-600 px-3 py-1.5 font-extrabold text-white hover:bg-cyan-700">
                            <Navigation className="h-3.5 w-3.5" /> Waze
                          </a>
                          <a href={stopNav.googleMapsUrl} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1 rounded-xl bg-sky-600 px-3 py-1.5 font-extrabold text-white hover:bg-sky-700">
                            <Navigation className="h-3.5 w-3.5" /> Google Maps
                          </a>
                          {stop.customerPhone && (() => {
                            const waUrl = buildWhatsAppCustomerUrl(
                              stop.customerPhone,
                              stop.orderNumber,
                              stop.customerName
                            );
                            return (
                              <>
                                {waUrl && (
                                  <a
                                    href={waUrl}
                                    target="_blank"
                                    rel="noreferrer"
                                    className="inline-flex items-center gap-1 rounded-xl bg-emerald-600 px-3 py-1.5 font-extrabold text-white hover:bg-emerald-700"
                                  >
                                    <MessageSquare className="h-3.5 w-3.5" /> WhatsApp
                                  </a>
                                )}
                                <a href={`tel:${stop.customerPhone.replace(/\D/g, "")}`} className="inline-flex items-center gap-1 rounded-xl border border-slate-300 bg-white px-3 py-1.5 font-bold text-slate-700 hover:bg-slate-50">
                                  <Phone className="h-3.5 w-3.5" /> Ligar Cliente
                                </a>
                              </>
                            );
                          })()}
                        </div>

                        {isPending && (
                          <div className="space-y-2.5 border-t border-slate-100 pt-3 text-xs">
                            <div className="grid gap-2 sm:grid-cols-2">
                              {data.requireDeliveryPin && (
                                <input
                                  value={pins[stop.id] || ""}
                                  onChange={(e) => setPins({ ...pins, [stop.id]: e.target.value })}
                                  placeholder="PIN de 4 dígitos do cliente *"
                                  inputMode="numeric"
                                  className="rounded-xl border border-indigo-300 bg-indigo-50/40 px-3 py-2 font-mono text-sm font-bold text-slate-900"
                                />
                              )}
                              <input
                                value={confirmNotes[stop.id] || ""}
                                onChange={(e) => setConfirmNotes({ ...confirmNotes, [stop.id]: e.target.value })}
                                placeholder="Obs. recebimento (ex: Portaria)"
                                className="rounded-xl border border-slate-200 px-3 py-2"
                              />
                            </div>

                            {data.requireDeliveryPhoto && (
                              <label className="flex cursor-pointer items-center gap-2 rounded-xl border border-dashed border-slate-300 bg-slate-50 px-3 py-2 font-bold text-slate-700">
                                <Camera className="h-4 w-4 text-slate-500" />
                                <span>{photos[stop.id] ? "Foto anexada ✓" : "Anexar foto comprovante"}</span>
                                <input
                                  type="file"
                                  accept="image/*"
                                  capture="environment"
                                  className="hidden"
                                  onChange={async (e) => {
                                    const f = e.target.files?.[0];
                                    if (!f) return;
                                    const url = await compressImageFileToDataUrl(f, 720, 0.7);
                                    setPhotos({ ...photos, [stop.id]: url });
                                  }}
                                />
                              </label>
                            )}

                            <div className="flex flex-wrap gap-2">
                              <button
                                type="button"
                                disabled={busyStopId === stop.id}
                                onClick={() => void handleConfirmStop(stop)}
                                className="inline-flex flex-1 items-center justify-center gap-1.5 rounded-xl bg-emerald-600 px-4 py-2.5 font-extrabold text-white shadow hover:bg-emerald-700 disabled:opacity-50"
                              >
                                <CheckCircle2 className="h-4 w-4" /> Confirmar Entrega
                              </button>
                              <button
                                type="button"
                                onClick={() => setOccStopId(occStopId === stop.id ? null : stop.id)}
                                className="inline-flex items-center gap-1 rounded-xl border border-rose-300 bg-rose-50 px-3 py-2.5 font-bold text-rose-800 hover:bg-rose-100"
                              >
                                <AlertTriangle className="h-3.5 w-3.5" /> Ocorrência
                              </button>
                            </div>

                            {occStopId === stop.id && (
                              <div className="space-y-2 rounded-xl border border-rose-200 bg-rose-50/70 p-3">
                                <select value={occReason} onChange={(e) => setOccReason(e.target.value)} className="w-full rounded-lg border border-rose-200 bg-white px-2.5 py-1.5 font-bold">
                                  <option value="1">Cliente ausente</option>
                                  <option value="2">Endereço incorreto</option>
                                  <option value="3">Cliente não informou o PIN</option>
                                  <option value="4">Pedido recusado</option>
                                  <option value="5">Problema com veículo</option>
                                  <option value="6">Problema de acesso ao endereço</option>
                                  <option value="7">Falha de comunicação</option>
                                  <option value="8">Outro motivo</option>
                                </select>
                                <input value={occDetails} onChange={(e) => setOccDetails(e.target.value)} placeholder="Detalhes para a loja..." className="w-full rounded-lg border border-rose-200 bg-white px-2.5 py-1.5" />
                                <button type="button" disabled={busyStopId === stop.id} onClick={() => void handleReportOccurrence(stop)} className="w-full rounded-lg bg-rose-600 py-2 font-extrabold text-white hover:bg-rose-700">
                                  Registrar Ocorrência e Avisar Loja
                                </button>
                              </div>
                            )}
                          </div>
                        )}
                      </div>
                    );
                  })}
                </div>
              ) : (
                <div className="rounded-2xl border border-slate-200 bg-white px-6 py-7 text-center shadow-sm">
                  <CourierEmptyBikeIllustration />
                  <h2 className="mt-2 text-lg font-extrabold text-slate-900">Nenhuma entrega atribuída</h2>
                  <p className="mt-1 text-xs leading-relaxed text-slate-500">
                    Você receberá uma notificação quando a loja atribuir uma nova entrega.
                  </p>
                </div>
              )
            )}

            {/* Quick 4-button grid below empty/route state (matching visual) */}
            {activeTab === "route" && (
              <div className="grid grid-cols-4 gap-2">
                <button
                  type="button"
                  onClick={() => setActiveTab("chat")}
                  className="flex flex-col items-center justify-center gap-1.5 rounded-2xl border border-slate-200 bg-white px-1 py-3 text-center shadow-sm hover:bg-slate-50"
                >
                  <MessageSquare className="h-6 w-6 text-blue-900" />
                  <span className="text-[11px] font-bold leading-tight text-slate-800">Chat com a Loja</span>
                </button>
                <button
                  type="button"
                  onClick={() => {
                    if (activeRun && fullMapsUrl !== "#") {
                      window.open(fullMapsUrl, "_blank", "noopener,noreferrer");
                    } else {
                      void loadDashboard();
                      setFeedback(activeRun ? "Abrindo rotas..." : "Nenhuma rota ativa no momento.");
                    }
                  }}
                  className="flex flex-col items-center justify-center gap-1.5 rounded-2xl border border-slate-200 bg-white px-1 py-3 text-center shadow-sm hover:bg-slate-50"
                >
                  <Navigation className="h-6 w-6 text-blue-600" />
                  <span className="text-[11px] font-bold leading-tight text-slate-800">Ver Rotas</span>
                </button>
                <button
                  type="button"
                  onClick={() => setActiveTab("occurrences")}
                  className="flex flex-col items-center justify-center gap-1.5 rounded-2xl border border-slate-200 bg-white px-1 py-3 text-center shadow-sm hover:bg-slate-50"
                >
                  <AlertTriangle className="h-6 w-6 text-red-600" />
                  <span className="text-[11px] font-bold leading-tight text-slate-800">Ocorrências</span>
                </button>
                <button
                  type="button"
                  disabled={isOnRoute}
                  onClick={() => void toggleAvailability("Offline")}
                  className="flex flex-col items-center justify-center gap-1.5 rounded-2xl border border-slate-200 bg-white px-1 py-3 text-center shadow-sm hover:bg-slate-50 disabled:opacity-50"
                >
                  <Clock className="h-6 w-6 text-blue-900" />
                  <span className="text-[11px] font-bold leading-tight text-slate-800">Encerrar Expediente</span>
                </button>
              </div>
            )}

            {/* ABA CONVERSAS / CHAT */}
            {activeTab === "chat" && (
              <div className="space-y-3 rounded-2xl border border-slate-200 bg-white p-4 text-xs shadow-sm">
                <h2 className="text-sm font-extrabold text-slate-900">Chat com a Loja / Despacho</h2>
                <div className="max-h-72 space-y-2 overflow-y-auto rounded-xl bg-slate-50 p-3">
                  {data.chatMessages.length === 0 ? (
                    <p className="text-center text-slate-400">Sem mensagens ainda.</p>
                  ) : (
                    data.chatMessages.map((m) => (
                      <div key={m.id} className={`rounded-xl p-2.5 ${m.senderRole === "Motoboy" ? "ml-6 bg-red-600 text-white" : "mr-6 border border-slate-200 bg-white text-slate-900"}`}>
                        <div className="flex items-center justify-between text-[10px] opacity-80">
                          <span className="font-bold">{m.senderRole}</span>
                          <span>{new Date(m.sentAtUtc).toLocaleTimeString("pt-BR")}</span>
                        </div>
                        <p className="mt-1">{m.message}</p>
                      </div>
                    ))
                  )}
                </div>
                <form onSubmit={handleSendChat} className="flex gap-2">
                  <input value={chatMsg} onChange={(e) => setChatMsg(e.target.value)} placeholder="Enviar mensagem para a loja..." className="flex-1 rounded-xl border border-slate-300 px-3 py-2" />
                  <button type="submit" disabled={sendingChat} className="inline-flex items-center gap-1 rounded-xl bg-red-600 px-4 py-2 font-extrabold text-white hover:bg-red-700">
                    <Send className="h-3.5 w-3.5" /> Enviar
                  </button>
                </form>
              </div>
            )}

            {/* ABA HISTÓRICO COM FILTRO POR DATA E DOWNLOAD PDF */}
            {activeTab === "history" && (
              <div className="space-y-3 rounded-2xl border border-slate-200 bg-white p-4 text-xs shadow-sm">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <h2 className="text-sm font-extrabold text-slate-900">Histórico de Corridas & Ganhos</h2>
                  <button
                    type="button"
                    onClick={() =>
                      downloadCourierHistoryPdf({
                        storeName: data.storeName,
                        storeCnpj: data.storeCnpj,
                        courierName: data.courier.fullName,
                        fromDate: historyFrom,
                        toDate: historyTo,
                        runs: displayedHistoryRuns
                      })
                    }
                    className="inline-flex items-center gap-1.5 rounded-xl bg-red-600 px-3 py-2 text-xs font-extrabold text-white shadow hover:bg-red-700"
                  >
                    <FileDown className="h-4 w-4" /> Baixar PDF
                  </button>
                </div>

                {/* Filtros de Data + Atalhos */}
                <div className="space-y-2 rounded-xl border border-slate-200 bg-slate-50 p-3">
                  <div className="grid grid-cols-2 gap-2">
                    <label className="block">
                      <span className="text-[10px] font-bold uppercase text-slate-500">De</span>
                      <input
                        type="date"
                        value={historyFrom}
                        onChange={(e) => setHistoryFrom(e.target.value)}
                        className="mt-0.5 w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-xs font-bold text-slate-900"
                      />
                    </label>
                    <label className="block">
                      <span className="text-[10px] font-bold uppercase text-slate-500">Até</span>
                      <input
                        type="date"
                        value={historyTo}
                        onChange={(e) => setHistoryTo(e.target.value)}
                        className="mt-0.5 w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-xs font-bold text-slate-900"
                      />
                    </label>
                  </div>
                  <div className="flex flex-wrap gap-1.5">
                    {[
                      { label: "Hoje", days: 0 },
                      { label: "7 dias", days: 7 },
                      { label: "30 dias", days: 30 },
                      { label: "90 dias", days: 90 }
                    ].map((preset) => (
                      <button
                        key={preset.label}
                        type="button"
                        onClick={() => {
                          const end = new Date();
                          const start = new Date();
                          start.setDate(end.getDate() - preset.days);
                          setHistoryFrom(formatLocalYmd(start));
                          setHistoryTo(formatLocalYmd(end));
                        }}
                        className="rounded-lg border border-slate-300 bg-white px-2.5 py-1 text-[11px] font-bold text-slate-700 hover:bg-slate-100"
                      >
                        {preset.label}
                      </button>
                    ))}
                  </div>
                </div>

                {/* Resumo do período */}
                <div className="grid grid-cols-3 gap-2 rounded-xl bg-slate-900 p-3 text-white">
                  <div>
                    <div className="text-[10px] text-slate-300">Corridas / Entregas</div>
                    <div className="text-sm font-black">{historyTotals.runs} / {historyTotals.delivered}</div>
                  </div>
                  <div>
                    <div className="text-[10px] text-slate-300">Distância</div>
                    <div className="text-sm font-black">{historyTotals.km.toFixed(1)} km</div>
                  </div>
                  <div className="text-right">
                    <div className="text-[10px] text-slate-300">Total Ganho</div>
                    <div className="text-sm font-black text-emerald-400">R$ {historyTotals.commission.toFixed(2)}</div>
                  </div>
                </div>

                {historyLoading ? (
                  <p className="py-4 text-center text-slate-500">Filtrando corridas por data...</p>
                ) : displayedHistoryRuns.length === 0 ? (
                  <p className="py-4 text-center text-slate-500">Nenhuma corrida registrada no período selecionado.</p>
                ) : (
                  <div className="space-y-2">
                    {displayedHistoryRuns.map((r) => (
                      <div key={r.id} className="flex items-center justify-between rounded-xl border border-slate-100 bg-slate-50 px-3 py-2.5">
                        <div>
                          <p className="font-mono font-extrabold text-slate-900">{r.runCode} · {r.status}</p>
                          <p className="text-[11px] text-slate-500">
                            {new Date(r.assignedAtUtc).toLocaleString("pt-BR")} · {r.deliveredStops} entregue(s) · {r.totalEstimatedDistanceKm.toFixed(1)} km
                          </p>
                        </div>
                        <span className="font-mono text-sm font-extrabold text-emerald-700">
                          R$ {r.commission.toFixed(2)}
                        </span>
                      </div>
                    ))}
                  </div>
                )}
              </div>
            )}

            {/* ABA OCORRÊNCIAS */}
            {activeTab === "occurrences" && (
              <div className="space-y-3 rounded-2xl border border-slate-200 bg-white p-4 text-xs shadow-sm">
                <div className="flex items-center justify-between">
                  <h2 className="text-sm font-extrabold text-slate-900">Minhas Ocorrências ({data.occurrences.length})</h2>
                  <button type="button" onClick={() => setActiveTab("route")} className="font-bold text-red-600 underline">
                    Voltar às Rotas
                  </button>
                </div>
                {data.occurrences.length === 0 ? (
                  <p className="py-4 text-center text-slate-500">Nenhuma ocorrência registrada.</p>
                ) : (
                  <div className="space-y-2">
                    {data.occurrences.map((occ) => (
                      <div key={occ.id} className="rounded-xl border border-slate-200 bg-slate-50 p-3">
                        <div className="flex items-center justify-between">
                          <span className="font-mono font-extrabold text-slate-900">{occ.orderNumber}</span>
                          <span className="rounded-full bg-amber-100 px-2 py-0.5 text-[10px] font-bold text-amber-900">{occ.status}</span>
                        </div>
                        <p className="mt-1 font-bold text-slate-800">{occ.reasonLabel}</p>
                        {occ.details && <p className="text-[11px] text-slate-600">{occ.details}</p>}
                        <p className="mt-1 text-[10px] text-slate-400">{new Date(occ.occurredAtUtc).toLocaleString("pt-BR")}</p>
                      </div>
                    ))}
                  </div>
                )}
              </div>
            )}

            {/* ABA PERFIL */}
            {activeTab === "profile" && (
              <div className="space-y-3 rounded-2xl border border-slate-200 bg-white p-4 text-xs shadow-sm">
                <div className="flex items-center gap-3">
                  <div className="flex h-12 w-12 items-center justify-center rounded-full bg-red-100 text-red-700">
                    <User className="h-6 w-6" />
                  </div>
                  <div>
                    <h2 className="text-base font-extrabold text-slate-900">{data.courier.fullName}</h2>
                    <p className="text-[11px] text-slate-500">{data.storeName} · Frota Própria</p>
                  </div>
                </div>

                <div className="grid grid-cols-2 gap-2 rounded-xl bg-slate-50 p-3">
                  <div>
                    <span className="text-[10px] font-bold uppercase text-slate-400">Telefone</span>
                    <p className="font-bold text-slate-800">{data.courier.phone || "-"}</p>
                  </div>
                  <div>
                    <span className="text-[10px] font-bold uppercase text-slate-400">Veículo / Placa</span>
                    <p className="font-bold text-slate-800">
                      {data.courier.vehicleType} {data.courier.licensePlate ? `· ${data.courier.licensePlate}` : ""}
                    </p>
                  </div>
                </div>

                {!isInstalledStandalone && (
                  <button
                    type="button"
                    onClick={() => void handleInstallAsApp()}
                    className="flex w-full items-center justify-center gap-2 rounded-xl bg-slate-900 py-2.5 text-xs font-extrabold text-white hover:bg-slate-800"
                  >
                    <Download className="h-4 w-4" /> {canPromptInstall ? "Instalar App no Celular" : "Como Instalar como App"}
                  </button>
                )}

                <button
                  type="button"
                  onClick={handleLogout}
                  className="flex w-full items-center justify-center gap-2 rounded-xl border border-rose-300 bg-rose-50 py-2.5 text-xs font-extrabold text-rose-800 hover:bg-rose-100"
                >
                  <LogOut className="h-4 w-4" /> Sair da Sessão
                </button>
              </div>
            )}
          </>
        )}
      </main>

      {/* Bottom Fixed App Navigation Bar */}
      <nav className="fixed bottom-0 left-0 right-0 z-30 border-t border-slate-200 bg-white px-2 py-1.5 shadow-[0_-4px_16px_rgba(0,0,0,0.06)]">
        <div className="mx-auto grid max-w-lg grid-cols-4 gap-1">
          <button
            type="button"
            onClick={() => setActiveTab("route")}
            className={`flex flex-col items-center justify-center gap-0.5 rounded-2xl py-2 text-[11px] font-extrabold transition ${
              activeTab === "route" || activeTab === "occurrences"
                ? "bg-red-600 text-white shadow-sm"
                : "text-slate-600 hover:bg-slate-100"
            }`}
          >
            <Truck className="h-5 w-5" />
            <span>Rotas</span>
          </button>

          <button
            type="button"
            onClick={() => setActiveTab("chat")}
            className={`relative flex flex-col items-center justify-center gap-0.5 rounded-2xl py-2 text-[11px] font-extrabold transition ${
              activeTab === "chat"
                ? "bg-red-600 text-white shadow-sm"
                : "text-slate-600 hover:bg-slate-100"
            }`}
          >
            <MessageSquare className="h-5 w-5" />
            <span>Conversas</span>
            {unseenChatCount > 0 && activeTab !== "chat" && (
              <span className="absolute right-5 top-1 flex h-4 min-w-[16px] items-center justify-center rounded-full bg-red-600 px-1 text-[9px] font-black text-white">
                {unseenChatCount}
              </span>
            )}
          </button>

          <button
            type="button"
            onClick={() => setActiveTab("history")}
            className={`flex flex-col items-center justify-center gap-0.5 rounded-2xl py-2 text-[11px] font-extrabold transition ${
              activeTab === "history"
                ? "bg-red-600 text-white shadow-sm"
                : "text-slate-600 hover:bg-slate-100"
            }`}
          >
            <History className="h-5 w-5" />
            <span>Histórico</span>
          </button>

          <button
            type="button"
            onClick={() => setActiveTab("profile")}
            className={`flex flex-col items-center justify-center gap-0.5 rounded-2xl py-2 text-[11px] font-extrabold transition ${
              activeTab === "profile"
                ? "bg-red-600 text-white shadow-sm"
                : "text-slate-600 hover:bg-slate-100"
            }`}
          >
            <User className="h-5 w-5" />
            <span>Perfil</span>
          </button>
        </div>
      </nav>
    </div>
  );
}
