"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { Bell, Check, ChevronDown, LogOut, Menu, MessageCircle, Radio, Send, ShieldCheck, Store, UtensilsCrossed, Volume2, VolumeX, X } from "lucide-react";
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { DetachableDragTrigger } from "@/components/DetachableDragTrigger";
import { apiFetch, AuthSession, loadSession, logoutSession, resolveMediaUrl, saveSession } from "@/lib/api";
import { STORE_PERMISSION_MODULES, STORE_ROLES } from "@/lib/permissionsCatalog";
import {
  getOrderAlarmMuted,
  playContinuousOrderRingPulse,
  playNewMessageSound,
  playNewOrderSound,
  playWaiterCallSound,
  primeAlertAudio,
  setOrderAlarmMuted,
  stopContinuousOrderRing,
  subscribeOrderAlarmMute
} from "@/lib/soundAlerts";
import { usePitakoRealtime } from "@/lib/usePitakoRealtime";

export interface StoreBrandTheme {
  tradeName: string;
  formattedCnpj?: string;
  logoUrl?: string | null;
  primaryColorHex: string;
  secondaryColorHex: string;
  accentColorHex: string;
}

const FALLBACK_STORE: StoreBrandTheme = {
  tradeName: "Estabelecimento",
  formattedCnpj: "",
  logoUrl: null,
  primaryColorHex: "#1E293B",
  secondaryColorHex: "#F8FAFC",
  accentColorHex: "#0F766E"
};

export interface CachedHeaderUser {
  id?: string;
  fullName: string;
  normalizedEmail: string;
  establishmentRole?: number | string;
  avatarUrl?: string | null;
  effectiveModules: string[];
  effectiveFeatures?: string[];
}

export type StoreStatusMode = "open" | "paused" | "closed";

interface ShellHeaderCache {
  cacheKey: string;
  theme?: StoreBrandTheme;
  isPaused?: boolean;
  statusMode?: StoreStatusMode;
  statusKnown?: boolean;
  isCourierRole?: boolean;
  currentUser?: CachedHeaderUser | null;
  waiterCallStaffLabel?: string;
}

const SHELL_CACHE_STORAGE_KEY = "pitako_store_shell_cache_v1";
// In-memory cache starts null on fresh page load so SSR hydration matches identically,
// and keeps every SPA navigation instantaneous without flashing FALLBACK_STORE.
let memoryShellCache: ShellHeaderCache | null = null;

function buildSessionCacheKey(session: AuthSession | null): string {
  if (!session || session.scope !== "Establishment") return "";
  return `${session.scope}:${session.tenantId || session.storeSlug || ""}:${session.email || ""}`;
}

function readMemoryShellCacheForActiveSession(): ShellHeaderCache | null {
  if (typeof window === "undefined" || !memoryShellCache) return null;
  const key = buildSessionCacheKey(loadSession());
  if (!key || memoryShellCache.cacheKey !== key) return null;
  return memoryShellCache;
}

function readPersistedShellCacheForActiveSession(): ShellHeaderCache | null {
  if (typeof window === "undefined") return null;
  const key = buildSessionCacheKey(loadSession());
  if (!key) return null;
  if (memoryShellCache && memoryShellCache.cacheKey === key) return memoryShellCache;
  try {
    const raw = window.sessionStorage.getItem(SHELL_CACHE_STORAGE_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as ShellHeaderCache;
    if (parsed && parsed.cacheKey === key) {
      memoryShellCache = parsed;
      return parsed;
    }
  } catch {
  }
  return null;
}

function writeShellCache(partial: Omit<ShellHeaderCache, "cacheKey">) {
  if (typeof window === "undefined") return;
  const key = buildSessionCacheKey(loadSession());
  if (!key) return;
  const base = memoryShellCache && memoryShellCache.cacheKey === key ? memoryShellCache : { cacheKey: key };
  const merged: ShellHeaderCache = { ...base, ...partial, cacheKey: key };
  memoryShellCache = merged;
  try {
    window.sessionStorage.setItem(SHELL_CACHE_STORAGE_KEY, JSON.stringify(merged));
  } catch {
  }
}

function clearShellCache() {
  memoryShellCache = null;
  if (typeof window !== "undefined") {
    try {
      window.sessionStorage.removeItem(SHELL_CACHE_STORAGE_KEY);
    } catch {
    }
  }
}

export function readCachedStoreBrandTheme(options?: { memoryOnly?: boolean }): StoreBrandTheme | null {
  const entry = options?.memoryOnly
    ? readMemoryShellCacheForActiveSession()
    : readPersistedShellCacheForActiveSession();
  return entry?.theme ?? null;
}

export function seedStoreShellCache(partial: {
  theme?: StoreBrandTheme;
  isPaused?: boolean;
  statusMode?: StoreStatusMode;
  statusKnown?: boolean;
  isCourierRole?: boolean;
  currentUser?: CachedHeaderUser | null;
  waiterCallStaffLabel?: string;
}) {
  writeShellCache(partial);
}

function formatUserInitials(fullName?: string): string {
  const parts = (fullName || "").trim().split(/\s+/).filter(Boolean);
  if (parts.length === 0) return "US";
  if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase();
  return `${parts[0][0]}${parts[parts.length - 1][0]}`.toUpperCase();
}

function translateEstablishmentRole(role?: number | string): string {
  if (role === undefined || role === null) return "Operador";
  const matched = STORE_ROLES.find(
    (r) => String(r.code) === String(role) || r.key.toLowerCase() === String(role).toLowerCase()
  );
  return matched?.label || String(role);
}

/**
 * Moldura visual exclusiva do estabelecimento cliente (whitelabel).
 * Aplica exclusivamente cores, logo e CNPJ da loja — zero marca PITAKO.
 */
export function StoreBrandShell({
  theme,
  activeSection,
  hideOpsNav = false,
  hideTopHeader = false,
  hideCnpjInHeader = true,
  showCurrentUserMenu = true,
  wideLayout = false,
  onStoreStatusChanged,
  children
}: {
  theme?: StoreBrandTheme;
  activeSection?: string;
  hideOpsNav?: boolean;
  hideTopHeader?: boolean;
  hideCnpjInHeader?: boolean;
  showCurrentUserMenu?: boolean;
  wideLayout?: boolean;
  onStoreStatusChanged?: (isPaused: boolean) => void;
  children: React.ReactNode;
}) {
  const containerWidthClass = wideLayout
    ? "max-w-[1440px] 2xl:max-w-[1680px] min-[1920px]:max-w-[96%]"
    : "max-w-7xl";
  const router = useRouter();
  const [mobileNavOpen, setMobileNavOpen] = useState(false);
  const [loadedTheme, setLoadedTheme] = useState<StoreBrandTheme | null>(() => {
    if (theme || hideOpsNav) return null;
    return readMemoryShellCacheForActiveSession()?.theme ?? null;
  });
  const [statusMode, setStatusMode] = useState<StoreStatusMode>(() => {
    if (hideOpsNav) return "open";
    const cached = readMemoryShellCacheForActiveSession();
    return cached?.statusMode ?? (cached?.isPaused ? "paused" : "open");
  });
  const [statusMenuOpen, setStatusMenuOpen] = useState(false);
  const [statusUpdating, setStatusUpdating] = useState(false);
  const statusMenuRef = useRef<HTMLDivElement | null>(null);
  const [statusKnown, setStatusKnown] = useState<boolean>(() => {
    if (hideOpsNav) return false;
    return readMemoryShellCacheForActiveSession()?.statusKnown ?? false;
  });
  const [pendingOrdersCount, setPendingOrdersCount] = useState<number>(0);
  const [receivedOrdersCount, setReceivedOrdersCount] = useState<number>(0);
  const [alarmMuted, setAlarmMuted] = useState<boolean>(false);
  const [opsToken, setOpsToken] = useState<string>("");
  const [isCourierRole, setIsCourierRole] = useState<boolean>(() => {
    if (hideOpsNav) return false;
    return readMemoryShellCacheForActiveSession()?.isCourierRole ?? false;
  });
  const [unreadChatCount, setUnreadChatCount] = useState<number>(0);
  const [unreadConversations, setUnreadConversations] = useState<
    Array<{
      id: string;
      customerName: string;
      customerPhone: string;
      status: string;
      unreadCount: number;
      lastMessagePreview: string;
      lastInteractionAtUtc: string;
    }>
  >([]);
  const [chatInboxOpen, setChatInboxOpen] = useState(false);
  const [selectedConvId, setSelectedConvId] = useState<string | null>(null);
  const [chatThread, setChatThread] = useState<{
    id: string;
    customerName: string;
    customerPhone: string;
    status: string;
    messages: Array<{ id: string; direction: string; contentText: string; sentAtUtc: string }>;
  } | null>(null);
  const [chatLoading, setChatLoading] = useState(false);
  const [quickReply, setQuickReply] = useState("");
  const [sendingReply, setSendingReply] = useState(false);
  const [chatFeedback, setChatFeedback] = useState<string | null>(null);
  const chatBoxRef = useRef<HTMLDivElement | null>(null);
  const [currentUser, setCurrentUser] = useState<CachedHeaderUser | null>(() => {
    if (hideOpsNav) return null;
    return readMemoryShellCacheForActiveSession()?.currentUser ?? null;
  });
  const [userMenuOpen, setUserMenuOpen] = useState(false);
  const userMenuRef = useRef<HTMLDivElement | null>(null);
  const [waiterCallStaffLabel, setWaiterCallStaffLabel] = useState<string>(() => {
    if (hideOpsNav) return "Garçom";
    return readMemoryShellCacheForActiveSession()?.waiterCallStaffLabel || "Garçom";
  });
  const [pendingWaiterCalls, setPendingWaiterCalls] = useState<
    Array<{ id: string; tableCode: string; callType: string; customerNotes?: string | null; requestedAtUtc: string }>
  >([]);
  const [liveToast, setLiveToast] = useState<{ kind: "order" | "chat" | "waiter"; title: string; detail: string; href: string } | null>(null);

  useLayoutEffect(() => {
    if (hideOpsNav) return;
    const cached = readPersistedShellCacheForActiveSession();
    if (!cached) return;
    if (!theme && cached.theme) setLoadedTheme(cached.theme);
    if (cached.statusKnown) {
      setStatusKnown(true);
      const resolvedCachedPaused = Boolean(cached.isPaused);
      setStatusMode(cached.statusMode ?? (resolvedCachedPaused ? "paused" : "open"));
    }
    if (cached.isCourierRole !== undefined) setIsCourierRole(cached.isCourierRole);
    if (cached.currentUser) setCurrentUser(cached.currentUser);
    if (cached.waiterCallStaffLabel) setWaiterCallStaffLabel(cached.waiterCallStaffLabel);
  }, [hideOpsNav, theme]);

  const baselineReadyRef = useRef(false);
  const lastOrderCountRef = useRef<number>(0);
  const lastOrderIdRef = useRef<string | null>(null);
  const lastInboundCountRef = useRef<number>(0);
  const lastInboundIdRef = useRef<string | null>(null);
  const lastWaiterIdsRef = useRef<string>("");

  useEffect(() => {
    if (hideOpsNav) return;
    primeAlertAudio();
    setAlarmMuted(getOrderAlarmMuted());
    return subscribeOrderAlarmMute(setAlarmMuted);
  }, [hideOpsNav, isCourierRole]);

  useEffect(() => {
    if (hideOpsNav) return;
    const s = loadSession();
    if (s && s.scope === "Establishment") {
      setOpsToken(s.accessToken);
      void apiFetch<{ establishmentRole?: number | string }>("/api/v1/auth/me", {}, s.accessToken).then((me) => {
        const rv = me.data?.establishmentRole;
        setIsCourierRole(rv === 7 || String(rv ?? "").toLowerCase() === "courier");
      });
    }
  }, [hideOpsNav, isCourierRole]);

  useEffect(() => {
    if (!liveToast) return;
    const t = setTimeout(() => setLiveToast(null), 2800);
    return () => clearTimeout(t);
  }, [liveToast]);

  const pollLiveAlerts = useCallback(async () => {
    if (hideOpsNav || isCourierRole) return;
    const session = loadSession();
    if (!session || session.scope !== "Establishment") return;

    const res = await apiFetch<{
      pendingOrdersCount: number;
      receivedOrdersCount?: number;
      totalOrdersCount: number;
      latestOrderId?: string | null;
      latestOrderNumber?: string | null;
      latestOrderCustomer?: string | null;
      totalInboundChatMessages: number;
      unreadChatCount: number;
      unreadConversations?: Array<{
        id: string;
        customerName: string;
        customerPhone: string;
        status: string;
        unreadCount: number;
        lastMessagePreview: string;
        lastInteractionAtUtc: string;
      }>;
      latestInboundMessageId?: string | null;
      latestInboundCustomer?: string | null;
      latestInboundSnippet?: string | null;
      waiterCallEnabled?: boolean;
      waiterCallStaffLabel?: string | null;
      pendingWaiterCalls: Array<{
        id: string;
        tableCode: string;
        callType: string;
        customerNotes?: string | null;
        requestedAtUtc: string;
      }>;
    }>("/api/v1/store/live-alerts", {}, session.accessToken);

    if (!res.ok || !res.data) return;
    const d = res.data;
    setPendingOrdersCount(d.pendingOrdersCount);
    setReceivedOrdersCount(d.receivedOrdersCount ?? 0);
    setUnreadChatCount(d.unreadChatCount);
    if (Array.isArray(d.unreadConversations)) setUnreadConversations(d.unreadConversations);
    setPendingWaiterCalls(d.pendingWaiterCalls || []);
    const activeStaffLabel = d.waiterCallStaffLabel?.trim() || "Garçom";
    setWaiterCallStaffLabel(activeStaffLabel);
    writeShellCache({ waiterCallStaffLabel: activeStaffLabel });

    const waiterIdsStr = (d.pendingWaiterCalls || []).map((w) => w.id).join(",");

    if (!baselineReadyRef.current) {
      baselineReadyRef.current = true;
      lastOrderCountRef.current = d.totalOrdersCount;
      lastOrderIdRef.current = d.latestOrderId ?? null;
      lastInboundCountRef.current = d.totalInboundChatMessages;
      lastInboundIdRef.current = d.latestInboundMessageId ?? null;
      lastWaiterIdsRef.current = waiterIdsStr;
      return;
    }

    const hasNewWaiter = (d.pendingWaiterCalls || []).some((w) => !lastWaiterIdsRef.current.includes(w.id));
    if (hasNewWaiter && d.pendingWaiterCalls.length > 0) {
      const latestW = d.pendingWaiterCalls[0];
      playWaiterCallSound();
      setLiveToast({
        kind: "waiter",
        title: latestW.callType === "RequestBill" ? `Mesa ${latestW.tableCode} pediu a conta!` : `Mesa ${latestW.tableCode} chamou o ${activeStaffLabel}!`,
        detail: latestW.customerNotes || "Atendimento solicitado no QR Code da mesa.",
        href: "/salao"
      });
    } else if (
      d.totalOrdersCount > lastOrderCountRef.current ||
      (d.latestOrderId && d.latestOrderId !== lastOrderIdRef.current)
    ) {
      playNewOrderSound();
      setLiveToast({
        kind: "order",
        title: `Novo pedido ${d.latestOrderNumber || "recebido"}!`,
        detail: d.latestOrderCustomer ? `Cliente: ${d.latestOrderCustomer}` : "Confira no Kanban de Pedidos.",
        href: "/pedidos"
      });
    } else if (
      d.totalInboundChatMessages > lastInboundCountRef.current ||
      (d.latestInboundMessageId && d.latestInboundMessageId !== lastInboundIdRef.current)
    ) {
      playNewMessageSound();
      setLiveToast({
        kind: "chat",
        title: `Nova mensagem de ${d.latestInboundCustomer || "cliente"}!`,
        detail: d.latestInboundSnippet || "Responda no Chat de Clientes.",
        href: "/admin"
      });
    }

    lastOrderCountRef.current = d.totalOrdersCount;
    lastOrderIdRef.current = d.latestOrderId ?? null;
    lastInboundCountRef.current = d.totalInboundChatMessages;
    lastInboundIdRef.current = d.latestInboundMessageId ?? null;
    lastWaiterIdsRef.current = waiterIdsStr;
  }, [hideOpsNav, isCourierRole]);

  async function resolveWaiterCallFromBanner(id: string) {
    const session = loadSession();
    if (!session) return;
    await apiFetch(`/api/v1/dining/waiter-calls/${id}/complete`, { method: "POST" }, session.accessToken);
    void pollLiveAlerts();
  }

  const openConversationThread = useCallback(async (convId: string, clearFeedback = false) => {
    const session = loadSession();
    if (!session) return;
    setSelectedConvId(convId);
    setChatLoading(true);
    if (clearFeedback) setChatFeedback(null);
    try {
      const res = await apiFetch<{
        id: string;
        customerName: string;
        customerPhone: string;
        status: string;
        messages: Array<{ id: string; direction: string; contentText: string; sentAtUtc: string }>;
      }>(`/api/v1/whatsapp/conversations/${convId}`, {}, session.accessToken);
      if (res.ok && res.data) {
        setChatThread(res.data);
      }
    } finally {
      setChatLoading(false);
    }
  }, []);

  async function handleQuickReplySubmit(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedConvId || !quickReply.trim() || sendingReply) return;
    const session = loadSession();
    if (!session) return;
    setSendingReply(true);
    setChatFeedback(null);
    try {
      const res = await apiFetch(
        `/api/v1/whatsapp/conversations/${selectedConvId}/reply`,
        { method: "POST", body: JSON.stringify({ messageText: quickReply.trim() }) },
        session.accessToken
      );
      if (res.ok) {
        setQuickReply("");
        setChatFeedback("Resposta enviada!");
        await Promise.all([openConversationThread(selectedConvId), pollLiveAlerts()]);
      } else {
        setChatFeedback(res.errorMessage || "Erro ao enviar resposta.");
      }
    } finally {
      setSendingReply(false);
    }
  }

  async function handleQuickResolve(convId: string) {
    const session = loadSession();
    if (!session) return;
    const res = await apiFetch(`/api/v1/whatsapp/conversations/${convId}/resolve`, { method: "POST" }, session.accessToken);
    if (res.ok) {
      setChatFeedback("Conversa resolvida!");
      await Promise.all([openConversationThread(convId), pollLiveAlerts()]);
    }
  }

  function openFullChatTab(convId?: string) {
    setChatInboxOpen(false);
    if (typeof window !== "undefined") {
      window.dispatchEvent(new CustomEvent("pitako:open-chat", { detail: { conversationId: convId } }));
      if (!window.location.pathname.startsWith("/admin")) {
        router.push(convId ? `/admin?tab=chat&conv=${convId}` : "/admin?tab=chat");
      }
    }
  }

  useEffect(() => {
    if (typeof window === "undefined" || hideOpsNav) return;
    window.dispatchEvent(new CustomEvent("pitako:chat-unread-sync", { detail: { unreadCount: unreadChatCount } }));
  }, [unreadChatCount, hideOpsNav]);

  useEffect(() => {
    if (typeof window === "undefined" || hideOpsNav) return;
    const onOpenInbox = () => {
      setChatInboxOpen(true);
      void pollLiveAlerts();
    };
    const onRefreshAlerts = () => {
      void pollLiveAlerts();
    };
    const onOrdersReceivedSync = (ev: Event) => {
      const nextCount = Number((ev as CustomEvent<{ count?: number }>).detail?.count ?? 0);
      setReceivedOrdersCount(nextCount);
      if (nextCount <= 0) {
        stopContinuousOrderRing();
      }
    };
    window.addEventListener("pitako:open-chat-inbox", onOpenInbox);
    window.addEventListener("pitako:refresh-alerts", onRefreshAlerts);
    window.addEventListener("pitako:orders-received-sync", onOrdersReceivedSync);
    return () => {
      window.removeEventListener("pitako:open-chat-inbox", onOpenInbox);
      window.removeEventListener("pitako:refresh-alerts", onRefreshAlerts);
      window.removeEventListener("pitako:orders-received-sync", onOrdersReceivedSync);
    };
  }, [hideOpsNav, pollLiveAlerts]);

  useEffect(() => {
    if (!chatInboxOpen && !userMenuOpen && !statusMenuOpen) return;
    const handleOutside = (ev: MouseEvent) => {
      if (chatInboxOpen && chatBoxRef.current && !chatBoxRef.current.contains(ev.target as Node)) {
        setChatInboxOpen(false);
      }
      if (userMenuOpen && userMenuRef.current && !userMenuRef.current.contains(ev.target as Node)) {
        setUserMenuOpen(false);
      }
      if (statusMenuOpen && statusMenuRef.current && !statusMenuRef.current.contains(ev.target as Node)) {
        setStatusMenuOpen(false);
      }
    };
    document.addEventListener("mousedown", handleOutside);
    return () => document.removeEventListener("mousedown", handleOutside);
  }, [chatInboxOpen, userMenuOpen, statusMenuOpen]);

  const loadHeaderStatus = useCallback(async () => {
    const session = loadSession();
    if (!session || session.scope !== "Establishment") {
      setCurrentUser(null);
      return;
    }

    const meRes = !hideOpsNav
      ? await apiFetch<{
          id?: string;
          fullName?: string;
          normalizedEmail?: string;
          establishmentRole?: number | string;
          storeSlug?: string;
          avatarUrl?: string | null;
          effectiveModules?: string[];
          effectiveFeatures?: string[];
          storeStatusMode?: StoreStatusMode | null;
        }>("/api/v1/auth/me", {}, session.accessToken)
      : {
          ok: false,
          data: null as {
            id?: string;
            fullName?: string;
            normalizedEmail?: string;
            establishmentRole?: number | string;
            storeSlug?: string;
            avatarUrl?: string | null;
            effectiveModules?: string[];
            effectiveFeatures?: string[];
            storeStatusMode?: StoreStatusMode | null;
          } | null
        };
    const rv = meRes.data?.establishmentRole;
    const isCourier = rv === 7 || String(rv ?? "").toLowerCase() === "courier";
    setIsCourierRole(isCourier);

    if (meRes.ok && meRes.data?.fullName) {
      const resolvedUser: CachedHeaderUser = {
        id: meRes.data.id,
        fullName: meRes.data.fullName,
        normalizedEmail: meRes.data.normalizedEmail || session.email,
        establishmentRole: meRes.data.establishmentRole,
        avatarUrl: meRes.data.avatarUrl ?? null,
        effectiveModules: meRes.data.effectiveModules ?? [],
        effectiveFeatures: meRes.data.effectiveFeatures
      };
      setCurrentUser(resolvedUser);
      writeShellCache({ currentUser: resolvedUser, isCourierRole: isCourier });
    } else if (session.email) {
      const fallbackUser: CachedHeaderUser = {
        fullName: session.email,
        normalizedEmail: session.email,
        establishmentRole: undefined,
        avatarUrl: null,
        effectiveModules: []
      };
      setCurrentUser(fallbackUser);
      writeShellCache({ currentUser: fallbackUser, isCourierRole: isCourier });
    }

    const meSlug = meRes.data?.storeSlug?.trim();
    if (meSlug && meSlug !== session.storeSlug) {
      saveSession({ ...session, storeSlug: meSlug });
    }

    if (isCourier) {
      const courierSlug = meSlug || session.storeSlug;
      if (!theme && courierSlug) {
        const pubRes = await apiFetch<{
          tradeName?: string;
          formattedCnpj?: string;
          branding?: { logoUrl?: string | null; primaryColorHex?: string; secondaryColorHex?: string; accentColorHex?: string };
        }>(`/api/v1/public/store/${encodeURIComponent(courierSlug)}`);
        if (pubRes.ok && pubRes.data) {
          const resolvedCourierTheme: StoreBrandTheme = {
            tradeName: pubRes.data.tradeName || "Estabelecimento",
            formattedCnpj: pubRes.data.formattedCnpj || "",
            logoUrl: pubRes.data.branding?.logoUrl ?? null,
            primaryColorHex: pubRes.data.branding?.primaryColorHex || "#1E293B",
            secondaryColorHex: pubRes.data.branding?.secondaryColorHex || "#F8FAFC",
            accentColorHex: pubRes.data.branding?.accentColorHex || "#0F766E"
          };
          setLoadedTheme(resolvedCourierTheme);
          writeShellCache({ theme: resolvedCourierTheme });
        }
      }
      return;
    }

    const meMods = meRes.data?.effectiveModules ?? [];
    const canViewOrders = meRes.ok && meMods.includes("orders");

    const [brandRes, ordersRes] = await Promise.all([
      apiFetch<{
        slug?: string;
        tradeName?: string;
        legalName?: string;
        cnpj?: string;
        storeStatusMode?: StoreStatusMode;
        draft?: {
          logoUrl?: string | null;
          primaryColorHex?: string;
          secondaryColorHex?: string;
          accentColorHex?: string;
          isTemporarilyPaused?: boolean;
          pauseReason?: string | null;
        };
      }>("/api/v1/store/branding", {}, session.accessToken),
      !hideOpsNav && canViewOrders
        ? apiFetch<Array<{ status?: string }>>("/api/v1/orders/kanban", {}, session.accessToken)
        : Promise.resolve({ ok: false, data: null })
    ]);

    if (brandRes.ok && brandRes.data) {
      const d = brandRes.data;
      if (d.slug && d.slug !== (meSlug || session.storeSlug)) {
        saveSession({ ...session, storeSlug: d.slug });
      }
      const nextPaused = Boolean(d.draft?.isTemporarilyPaused);
      const nextMode: StoreStatusMode = !nextPaused
        ? "open"
        : d.storeStatusMode === "closed" || d.storeStatusMode === "paused"
          ? d.storeStatusMode
          : d.draft?.pauseReason?.toLowerCase().includes("fechad")
            ? "closed"
            : "paused";
      if (!theme) {
        const resolvedStoreTheme: StoreBrandTheme = {
          tradeName: d.tradeName || d.legalName || "Estabelecimento",
          formattedCnpj: d.cnpj || "",
          logoUrl: d.draft?.logoUrl ?? null,
          primaryColorHex: d.draft?.primaryColorHex || "#1E293B",
          secondaryColorHex: d.draft?.secondaryColorHex || "#F8FAFC",
          accentColorHex: d.draft?.accentColorHex || "#0F766E"
        };
        setLoadedTheme(resolvedStoreTheme);
        writeShellCache({ theme: resolvedStoreTheme, isPaused: nextPaused, statusMode: nextMode, statusKnown: true });
      } else {
        writeShellCache({ isPaused: nextPaused, statusMode: nextMode, statusKnown: true });
      }
      setStatusMode(nextMode);
      setStatusKnown(true);
    } else if (meRes.ok && meRes.data) {
      const meStatusMode = meRes.data.storeStatusMode;
      const effectiveSlug = meSlug || session.storeSlug;
      let fallbackTheme: StoreBrandTheme | undefined;
      if (!theme && effectiveSlug) {
        const pubRes = await apiFetch<{
          tradeName?: string;
          formattedCnpj?: string;
          branding?: { logoUrl?: string | null; primaryColorHex?: string; secondaryColorHex?: string; accentColorHex?: string };
        }>(`/api/v1/public/store/${encodeURIComponent(effectiveSlug)}`);
        if (pubRes.ok && pubRes.data) {
          fallbackTheme = {
            tradeName: pubRes.data.tradeName || "Estabelecimento",
            formattedCnpj: pubRes.data.formattedCnpj || "",
            logoUrl: pubRes.data.branding?.logoUrl ?? null,
            primaryColorHex: pubRes.data.branding?.primaryColorHex || "#1E293B",
            secondaryColorHex: pubRes.data.branding?.secondaryColorHex || "#F8FAFC",
            accentColorHex: pubRes.data.branding?.accentColorHex || "#0F766E"
          };
          setLoadedTheme(fallbackTheme);
        }
      }
      if (meStatusMode === "open" || meStatusMode === "paused" || meStatusMode === "closed") {
        setStatusMode(meStatusMode);
        setStatusKnown(true);
        writeShellCache({
          ...(fallbackTheme ? { theme: fallbackTheme } : {}),
          isPaused: meStatusMode !== "open",
          statusMode: meStatusMode,
          statusKnown: true
        });
      } else if (fallbackTheme) {
        writeShellCache({ theme: fallbackTheme });
      }
    }

    if (ordersRes.ok && Array.isArray(ordersRes.data)) {
      const pending = ordersRes.data.filter(
        (o) => o.status === "Received" || o.status === "Accepted" || o.status === "InPreparation"
      ).length;
      setPendingOrdersCount(pending);
      setReceivedOrdersCount(ordersRes.data.filter((o) => o.status === "Received").length);
    }
  }, [hideOpsNav, theme]);

  useEffect(() => {
    void loadHeaderStatus();
  }, [loadHeaderStatus]);

  const realtimeState = usePitakoRealtime(!hideOpsNav ? opsToken : null, {
    onOrderUpdated: () => {
      void pollLiveAlerts();
    },
    onWaiterCallUpdated: () => {
      void pollLiveAlerts();
    },
    onWhatsappInboxUpdated: () => {
      void pollLiveAlerts();
    }
  });

  useEffect(() => {
    if (hideOpsNav) return;
    void pollLiveAlerts();
    const id = setInterval(() => void pollLiveAlerts(), 4000);
    return () => clearInterval(id);
  }, [hideOpsNav, pollLiveAlerts]);

  const shouldRingOrderAlarm = !hideOpsNav && receivedOrdersCount > 0 && !alarmMuted;

  useEffect(() => {
    if (!shouldRingOrderAlarm) {
      stopContinuousOrderRing();
      return;
    }
    playContinuousOrderRingPulse();
    const ringId = setInterval(() => {
      playContinuousOrderRingPulse();
    }, 3600);
    return () => {
      clearInterval(ringId);
      stopContinuousOrderRing();
    };
  }, [shouldRingOrderAlarm]);

  async function updateStoreStatusFromHeader(nextMode: StoreStatusMode) {
    const session = loadSession();
    if (!session || session.scope !== "Establishment" || statusUpdating) return;
    const nextPaused = nextMode !== "open";
    const reason =
      nextMode === "open"
        ? null
        : nextMode === "closed"
          ? "Loja fechada manualmente no painel"
          : "Pausada temporariamente no painel";
    setStatusUpdating(true);
    const res = await apiFetch<{ isTemporarilyPaused?: boolean; storeStatusMode?: StoreStatusMode }>(
      "/api/v1/store/pause",
      { method: "POST", body: JSON.stringify({ isPaused: nextPaused, statusMode: nextMode, reason }) },
      session.accessToken
    );
    setStatusUpdating(false);
    if (res.ok) {
      const appliedMode = res.data?.storeStatusMode ?? nextMode;
      const appliedPaused = appliedMode !== "open";
      setStatusMode(appliedMode);
      setStatusKnown(true);
      setStatusMenuOpen(false);
      writeShellCache({ isPaused: appliedPaused, statusMode: appliedMode, statusKnown: true });
      onStoreStatusChanged?.(appliedPaused);
    }
  }

  const resolvedTheme = theme ?? loadedTheme ?? FALLBACK_STORE;

  useEffect(() => {
    if (typeof document !== "undefined" && resolvedTheme.tradeName && resolvedTheme.tradeName !== "Estabelecimento") {
      document.title = resolvedTheme.tradeName;
    }
  }, [resolvedTheme.tradeName]);

  const styleVars = {
    "--store-primary": resolvedTheme.primaryColorHex,
    "--store-secondary": resolvedTheme.secondaryColorHex,
    "--store-accent": resolvedTheme.accentColorHex
  } as React.CSSProperties;

  const navModuleRules: Array<{
    href: string;
    label: string;
    featureCode: string;
    requiredAny: string[];
    detachHref?: string;
  }> = [
    {
      href: "/admin",
      label: "Painel Loja",
      featureCode: "nav:admin",
      requiredAny: ["catalog", "inventory", "whatsapp", "reports", "coupons", "printing", "tenants", "data_lifecycle", "security", "acai"]
    },
    { href: "/pdv", label: "Frente de Caixa", featureCode: "nav:pdv", requiredAny: ["pdv"] },
    {
      href: "/pedidos",
      label: "Pedidos",
      featureCode: "nav:pedidos",
      requiredAny: ["orders"],
      detachHref: "/pedidos?detached=1"
    },
    {
      href: "/salao",
      label: "Mesas | Comandas",
      featureCode: "nav:salao",
      requiredAny: ["dining_hall"],
      detachHref: "/salao?detached=1"
    },
    { href: "/integracoes", label: "Integrações", featureCode: "nav:integracoes", requiredAny: ["marketplaces", "whatsapp"] },
    { href: "/financeiro", label: "Financeiro", featureCode: "nav:financeiro", requiredAny: ["finance"] },
    {
      href: "/pedidos?tv=senhas",
      label: "Painel Senhas TV",
      featureCode: "nav:painel_senhas_tv",
      requiredAny: ["orders"],
      detachHref: "/pedidos?tv=senhas"
    }
  ];

  const isStoreAdmin =
    currentUser?.establishmentRole === 1 || currentUser?.establishmentRole === "Administrator";
  const hasExplicitFeatures = Array.isArray(currentUser?.effectiveFeatures);
  const canSeeStoreStatus =
    !currentUser ||
    isStoreAdmin ||
    !hasExplicitFeatures ||
    currentUser.effectiveFeatures!.includes("header:store_status");

  const navItems = isCourierRole
    ? [{ href: "/entregador", label: "Minhas Entregas", detachHref: undefined as string | undefined }]
    : navModuleRules
        .filter((item) => {
          if (!currentUser || isStoreAdmin) return true;
          if (hasExplicitFeatures) {
            return currentUser.effectiveFeatures!.includes(item.featureCode);
          }
          if (currentUser.effectiveModules.length === 0) return true;
          return item.requiredAny.some((code) => currentUser.effectiveModules.includes(code));
        })
        .map(({ href, label, detachHref }) => ({ href, label, detachHref }));

  return (
    <div style={styleVars} className="min-h-screen w-full max-w-full overflow-x-clip bg-[#F6F7FB] text-slate-900">
      {!hideTopHeader && (
      <header
        style={{
          background:
            "linear-gradient(90deg, var(--store-primary) 0%, color-mix(in srgb, var(--store-primary) 78%, #1e1b4b) 100%)"
        }}
        className="sticky top-0 z-40 w-full text-white shadow-md print:hidden"
      >
        <div className={`mx-auto flex ${containerWidthClass} flex-wrap items-center justify-between gap-3 px-3 py-2.5 sm:gap-4 sm:px-6 sm:py-3`}>
          <div className="order-1 flex min-w-0 items-center gap-3">
            {resolveMediaUrl(resolvedTheme.logoUrl) ? (
              <img
                src={resolveMediaUrl(resolvedTheme.logoUrl)!}
                alt={`Logo ${resolvedTheme.tradeName}`}
                className="h-10 w-10 shrink-0 rounded-lg bg-white/10 object-contain p-1"
              />
            ) : (
              <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg bg-white/15">
                <Store className="h-5 w-5" />
              </div>
            )}
            <div className="min-w-0">
              <div className="flex items-center gap-2">
                <p className="truncate text-base font-bold leading-tight">{resolvedTheme.tradeName}</p>
                {!hideOpsNav && (
                  <span className="shrink-0 rounded-md bg-white/15 px-2 py-0.5 text-[10px] font-extrabold tracking-wider text-white/95">
                    {isCourierRole ? "ENTREGADOR" : "GESTOR PRO"}
                  </span>
                )}
              </div>
              {!hideCnpjInHeader && resolvedTheme.formattedCnpj && (
                <p className="truncate text-xs opacity-80">CNPJ {resolvedTheme.formattedCnpj}</p>
              )}
            </div>
          </div>

          {!hideOpsNav && showCurrentUserMenu && currentUser && (
            <div ref={userMenuRef} className="relative order-2 flex w-full justify-start shrink-0 lg:order-4 lg:ml-0 lg:w-auto lg:justify-normal">
              <button
                type="button"
                data-testid="pdv-user-menu-btn"
                onClick={() => setUserMenuOpen((prev) => !prev)}
                className="inline-flex items-center gap-2 rounded-full border border-white/25 bg-white/10 py-1 pl-1 pr-3 text-left text-xs font-bold text-white transition hover:bg-white/20"
                title="Conta do usuário logado"
              >
                {currentUser.avatarUrl && resolveMediaUrl(currentUser.avatarUrl) ? (
                  <img
                    src={resolveMediaUrl(currentUser.avatarUrl)!}
                    alt={currentUser.fullName}
                    className="h-7 w-7 shrink-0 rounded-full object-cover ring-1 ring-white/40"
                  />
                ) : (
                  <span className="flex h-7 w-7 shrink-0 items-center justify-center rounded-full bg-emerald-500 text-[11px] font-extrabold text-white ring-1 ring-white/40">
                    {formatUserInitials(currentUser.fullName)}
                  </span>
                )}
                <span className="max-w-[140px] truncate">{currentUser.fullName}</span>
                <ChevronDown className="h-3.5 w-3.5 opacity-80" />
              </button>

              {userMenuOpen && (
                <div
                  data-testid="pdv-user-menu-dropdown"
                  className="absolute left-0 top-full z-50 mt-2 w-72 overflow-hidden rounded-xl border border-slate-200 bg-white text-slate-900 shadow-2xl lg:left-auto lg:right-0"
                >
                  <div className="flex items-center gap-3 border-b border-slate-100 bg-slate-50 px-4 py-3">
                    {currentUser.avatarUrl && resolveMediaUrl(currentUser.avatarUrl) ? (
                      <img
                        src={resolveMediaUrl(currentUser.avatarUrl)!}
                        alt={currentUser.fullName}
                        className="h-10 w-10 shrink-0 rounded-full border border-slate-200 object-cover"
                      />
                    ) : (
                      <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-full bg-slate-900 text-xs font-extrabold text-white">
                        {formatUserInitials(currentUser.fullName)}
                      </span>
                    )}
                    <div className="min-w-0 flex-1">
                      <p className="truncate text-xs font-extrabold text-slate-900">{currentUser.fullName}</p>
                      {currentUser.normalizedEmail && (
                        <p className="truncate text-[11px] text-slate-500">{currentUser.normalizedEmail}</p>
                      )}
                      <span className="mt-1 inline-flex items-center gap-1 rounded-full bg-emerald-100 px-2 py-0.5 text-[10px] font-bold text-emerald-800">
                        <ShieldCheck className="h-3 w-3" />
                        {translateEstablishmentRole(currentUser.establishmentRole)}
                      </span>
                    </div>
                  </div>

                  {currentUser.effectiveModules.length > 0 && (
                    <div className="border-b border-slate-100 px-4 py-2.5">
                      <p className="mb-1.5 text-[10px] font-bold uppercase tracking-wider text-slate-400">
                        Permissões da sessão ({currentUser.effectiveModules.length})
                      </p>
                      <div className="flex flex-wrap gap-1">
                        {currentUser.effectiveModules.slice(0, 6).map((mod) => {
                          const meta = STORE_PERMISSION_MODULES.find((m) => m.code === mod);
                          return (
                            <span
                              key={mod}
                              className="rounded bg-slate-100 px-1.5 py-0.5 text-[10px] font-semibold text-slate-700"
                            >
                              {meta?.label || mod}
                            </span>
                          );
                        })}
                        {currentUser.effectiveModules.length > 6 && (
                          <span className="rounded bg-slate-200 px-1.5 py-0.5 text-[10px] font-bold text-slate-700">
                            +{currentUser.effectiveModules.length - 6}
                          </span>
                        )}
                      </div>
                    </div>
                  )}

                  <div className="p-2">
                    <button
                      type="button"
                      onClick={async () => {
                        const currentSession = loadSession();
                        const targetSlug = currentSession?.storeSlug;
                        clearShellCache();
                        await logoutSession();
                        setUserMenuOpen(false);
                        router.push(targetSlug ? `/portal/${targetSlug}` : "/login");
                      }}
                      className="flex w-full items-center justify-center gap-1.5 rounded-lg bg-rose-50 px-3 py-2 text-xs font-bold text-rose-700 transition hover:bg-rose-600 hover:text-white"
                    >
                      <LogOut className="h-3.5 w-3.5" /> Sair da Conta
                    </button>
                  </div>
                </div>
              )}
            </div>
          )}

          {!hideOpsNav && (
            <div className="order-3 flex flex-wrap items-center gap-2.5">
              {statusKnown && !isCourierRole && canSeeStoreStatus && (
                <div ref={statusMenuRef} className="relative">
                  <button
                    type="button"
                    data-testid="store-status-dropdown-trigger"
                    disabled={statusUpdating}
                    onClick={() => setStatusMenuOpen((prev) => !prev)}
                    title="Selecionar status operacional da loja (Aberta, Pausada ou Fechada)"
                    className={`inline-flex items-center gap-1.5 rounded-full border px-3 py-1 text-xs font-bold shadow-sm transition ${
                      statusMode === "open"
                        ? "border-emerald-300/60 bg-white text-slate-800 hover:bg-emerald-50"
                        : statusMode === "paused"
                          ? "border-amber-300 bg-amber-50 text-amber-900 hover:bg-amber-100"
                          : "border-rose-300 bg-rose-50 text-rose-900 hover:bg-rose-100"
                    }`}
                  >
                    <span
                      className={`h-2 w-2 rounded-full ${
                        statusMode === "open"
                          ? "bg-emerald-500"
                          : statusMode === "paused"
                            ? "bg-amber-500"
                            : "bg-rose-500"
                      }`}
                    />
                    <span className="text-[11px] font-semibold text-slate-500">Status da Loja:</span>
                    <span
                      className={`font-extrabold ${
                        statusMode === "open"
                          ? "text-emerald-600"
                          : statusMode === "paused"
                            ? "text-amber-700"
                            : "text-rose-700"
                      }`}
                    >
                      {statusMode === "open" ? "Aberta" : statusMode === "paused" ? "Pausada" : "Fechada"}
                    </span>
                    <ChevronDown className="h-3.5 w-3.5 text-slate-500" />
                  </button>

                  {statusMenuOpen && (
                    <div
                      data-testid="store-status-dropdown-menu"
                      className="absolute left-0 top-full z-50 mt-2 w-52 overflow-hidden rounded-xl border border-slate-200 bg-white py-1 text-slate-900 shadow-2xl"
                    >
                      <div className="border-b border-slate-100 bg-slate-50 px-3 py-1.5 text-[10px] font-bold uppercase tracking-wider text-slate-500">
                        Operação do Cardápio
                      </div>
                      {(
                        [
                          { mode: "open" as StoreStatusMode, label: "Aberta", desc: "Recebendo pedidos", dot: "bg-emerald-500" },
                          { mode: "paused" as StoreStatusMode, label: "Pausada", desc: "Pausa temporária", dot: "bg-amber-500" },
                          { mode: "closed" as StoreStatusMode, label: "Fechada", desc: "Encerrada manualmente", dot: "bg-rose-500" }
                        ]
                      ).map((opt) => {
                        const selected = statusMode === opt.mode;
                        return (
                          <button
                            key={opt.mode}
                            type="button"
                            data-testid={`store-status-option-${opt.mode}`}
                            onClick={() => void updateStoreStatusFromHeader(opt.mode)}
                            className={`flex w-full items-center justify-between px-3 py-2 text-left text-xs transition ${
                              selected ? "bg-violet-50 font-bold text-violet-950" : "hover:bg-slate-50"
                            }`}
                          >
                            <div className="flex items-center gap-2">
                              <span className={`h-2.5 w-2.5 rounded-full ${opt.dot}`} />
                              <div>
                                <div className="font-bold text-slate-900">{opt.label}</div>
                                <div className="text-[10px] font-normal text-slate-500">{opt.desc}</div>
                              </div>
                            </div>
                            {selected && <Check className="h-3.5 w-3.5 text-violet-700" />}
                          </button>
                        );
                      })}
                    </div>
                  )}
                </div>
              )}

              {!isCourierRole && (
                <Link
                  href="/pedidos"
                  title="Pedidos pendentes no Kanban"
                  className={`relative inline-flex h-8 w-8 items-center justify-center rounded-lg text-white transition ${
                    receivedOrdersCount > 0 ? "animate-pulse bg-amber-500 text-slate-950" : "bg-white/15 hover:bg-white/25"
                  }`}
                >
                  <Bell className="h-4 w-4" />
                  {pendingOrdersCount > 0 && (
                    <span className="absolute -right-1 -top-1 flex h-4 min-w-[16px] items-center justify-center rounded-full bg-amber-400 px-1 text-[10px] font-extrabold text-slate-900">
                      {pendingOrdersCount}
                    </span>
                  )}
                </Link>
              )}

              {!isCourierRole && receivedOrdersCount > 0 && (
                <button
                  type="button"
                  onClick={() => setOrderAlarmMuted(!alarmMuted)}
                  title={alarmMuted ? "Reativar alarme sonoro de novos pedidos" : "Silenciar campainha de novos pedidos"}
                  className={`inline-flex items-center gap-1 rounded-full px-2.5 py-1 text-[11px] font-extrabold transition ${
                    alarmMuted ? "bg-slate-800 text-slate-300" : "bg-rose-600 text-white"
                  }`}
                >
                  {alarmMuted ? <VolumeX className="h-3.5 w-3.5" /> : <Volume2 className="h-3.5 w-3.5" />}
                  {receivedOrdersCount} {receivedOrdersCount === 1 ? "Novo" : "Novos"}
                </button>
              )}

              {realtimeState === "connected" && (
                <span
                  title="Conectado em tempo real via SignalR"
                  className="hidden items-center gap-1 rounded-full bg-emerald-500/20 px-2 py-0.5 text-[10px] font-bold text-emerald-100 sm:inline-flex"
                >
                  <Radio className="h-3 w-3" /> Ao Vivo
                </span>
              )}

              {!isCourierRole && (
              <div ref={chatBoxRef} className="relative">
                <button
                  type="button"
                  onClick={() => {
                    const nextOpen = !chatInboxOpen;
                    setChatInboxOpen(nextOpen);
                    if (nextOpen) {
                      void pollLiveAlerts();
                      if (selectedConvId) void openConversationThread(selectedConvId);
                    }
                  }}
                  title="Notificações e mensagens de clientes"
                  aria-label="Abrir notificações de mensagens de clientes"
                  className={`relative inline-flex h-8 w-8 items-center justify-center rounded-lg text-white transition ${
                    unreadChatCount > 0 ? "animate-pulse bg-emerald-500 text-white hover:bg-emerald-400" : "bg-white/15 hover:bg-white/25"
                  }`}
                >
                  <MessageCircle className="h-4 w-4" />
                  {unreadChatCount > 0 && (
                    <span className="absolute -right-1.5 -top-1.5 flex h-4 min-w-[16px] items-center justify-center rounded-full bg-rose-500 px-1 text-[10px] font-extrabold text-white shadow">
                      {unreadChatCount}
                    </span>
                  )}
                </button>

                {chatInboxOpen && (
                  <div className="fixed right-4 top-16 z-50 w-96 max-w-[calc(100vw-2rem)] overflow-hidden rounded-2xl border border-slate-200 bg-white text-slate-900 shadow-2xl">
                    <div className="flex items-center justify-between border-b border-slate-100 bg-slate-50 px-4 py-3">
                      <div className="flex items-center gap-2">
                        <MessageCircle className="h-4 w-4 text-emerald-600" />
                        <span className="text-xs font-extrabold text-slate-900">Mensagens de Clientes</span>
                        <span
                          className={`rounded-full px-2 py-0.5 text-[10px] font-extrabold ${
                            unreadChatCount > 0 ? "bg-rose-100 text-rose-800" : "bg-slate-200 text-slate-700"
                          }`}
                        >
                          {unreadChatCount > 0 ? `${unreadChatCount} nova(s)` : "Em dia"}
                        </span>
                      </div>
                      <div className="flex items-center gap-2">
                        <button
                          type="button"
                          onClick={() => openFullChatTab(selectedConvId || unreadConversations[0]?.id)}
                          className="text-[11px] font-bold text-indigo-700 hover:underline"
                        >
                          Abrir Chat
                        </button>
                        <button
                          type="button"
                          onClick={() => setChatInboxOpen(false)}
                          aria-label="Fechar mensagens"
                          className="rounded p-0.5 text-slate-400 hover:bg-slate-200 hover:text-slate-700"
                        >
                          <X className="h-4 w-4" />
                        </button>
                      </div>
                    </div>

                    {!selectedConvId ? (
                      <div className="max-h-96 divide-y divide-slate-100 overflow-y-auto">
                        {unreadConversations.length === 0 ? (
                          <div className="p-6 text-center text-xs text-slate-500">
                            Nenhuma mensagem de cliente recebida ainda. Quando algum cliente mandar mensagem no cardápio ou WhatsApp, ela aparece aqui para você responder!
                          </div>
                        ) : (
                          unreadConversations.map((c) => (
                            <button
                              key={c.id}
                              type="button"
                              onClick={() => void openConversationThread(c.id, true)}
                              className="flex w-full items-start justify-between gap-3 px-4 py-3 text-left transition hover:bg-slate-50"
                            >
                              <div className="min-w-0 flex-1">
                                <div className="flex items-center gap-2">
                                  <span className="truncate text-xs font-extrabold text-slate-900">{c.customerName}</span>
                                  {c.unreadCount > 0 && (
                                    <span className="rounded-full bg-emerald-600 px-1.5 py-0.5 text-[10px] font-extrabold text-white">
                                      {c.unreadCount}
                                    </span>
                                  )}
                                </div>
                                <p className="text-[10px] text-slate-500">{c.customerPhone}</p>
                                <p className="mt-1 line-clamp-2 text-xs text-slate-700">{c.lastMessagePreview}</p>
                              </div>
                              <span className="shrink-0 rounded-lg bg-slate-900 px-2.5 py-1 text-[10px] font-bold text-white">
                                Responder
                              </span>
                            </button>
                          ))
                        )}
                      </div>
                    ) : (
                      <div className="flex flex-col">
                        <div className="flex items-center justify-between border-b border-slate-100 px-3 py-2 text-xs">
                          <button
                            type="button"
                            onClick={() => {
                              setSelectedConvId(null);
                              setChatThread(null);
                              setChatFeedback(null);
                            }}
                            className="font-bold text-slate-600 hover:text-slate-900"
                          >
                            ← Conversas
                          </button>
                          <div className="min-w-0 truncate px-2 text-center">
                            <span className="font-extrabold text-slate-900">
                              {chatThread?.customerName || unreadConversations.find((u) => u.id === selectedConvId)?.customerName || "Cliente"}
                            </span>
                          </div>
                          {chatThread && chatThread.status !== "Resolved" ? (
                            <button
                              type="button"
                              onClick={() => void handleQuickResolve(chatThread.id)}
                              className="rounded bg-emerald-50 px-2 py-0.5 text-[10px] font-bold text-emerald-700 hover:bg-emerald-100"
                            >
                              Resolver
                            </button>
                          ) : (
                            <span className="text-[10px] text-slate-400">{chatThread?.status || ""}</span>
                          )}
                        </div>

                        <div className="max-h-60 space-y-2 overflow-y-auto bg-slate-50 p-3 text-xs">
                          {chatLoading ? (
                            <p className="py-4 text-center text-slate-500">Carregando mensagens...</p>
                          ) : !chatThread || chatThread.messages.length === 0 ? (
                            <p className="py-4 text-center text-slate-500">Sem mensagens nesta conversa.</p>
                          ) : (
                            chatThread.messages.map((m) => {
                              const isInbound = m.direction === "Inbound";
                              return (
                                <div
                                  key={m.id}
                                  className={`max-w-[85%] rounded-xl px-3 py-2 ${
                                    isInbound
                                      ? "mr-auto border border-slate-200 bg-white text-slate-900"
                                      : "ml-auto bg-emerald-600 text-white"
                                  }`}
                                >
                                  <p>{m.contentText}</p>
                                  <p className={`mt-1 text-[9px] ${isInbound ? "text-slate-400" : "text-emerald-100"}`}>
                                    {new Date(m.sentAtUtc).toLocaleTimeString("pt-BR", { hour: "2-digit", minute: "2-digit" })}
                                  </p>
                                </div>
                              );
                            })
                          )}
                        </div>

                        {chatFeedback && (
                          <div className="border-t border-emerald-100 bg-emerald-50 px-3 py-1.5 text-[11px] font-bold text-emerald-800">
                            {chatFeedback}
                          </div>
                        )}

                        <form onSubmit={handleQuickReplySubmit} className="flex gap-2 border-t border-slate-200 bg-white p-2.5">
                          <input
                            value={quickReply}
                            onChange={(e) => setQuickReply(e.target.value)}
                            placeholder="Responder para o cliente..."
                            className="min-w-0 flex-1 rounded-xl border border-slate-300 px-3 py-1.5 text-xs focus:border-emerald-500 focus:outline-none"
                          />
                          <button
                            type="submit"
                            disabled={sendingReply || !quickReply.trim()}
                            className="inline-flex items-center gap-1 rounded-xl bg-emerald-600 px-3 py-1.5 text-xs font-bold text-white hover:bg-emerald-700 disabled:opacity-50"
                          >
                            <Send className="h-3.5 w-3.5" /> Enviar
                          </button>
                        </form>
                      </div>
                    )}
                  </div>
                )}
              </div>
              )}

              <button
                type="button"
                onClick={() => setMobileNavOpen((prev) => !prev)}
                aria-label="Abrir menu de navegação"
                className="inline-flex h-8 w-8 items-center justify-center rounded-lg bg-white/15 text-white hover:bg-white/25 lg:hidden"
              >
                {mobileNavOpen ? <X className="h-4 w-4" /> : <Menu className="h-4 w-4" />}
              </button>

              <nav className="hidden flex-wrap items-center gap-1 text-xs font-semibold lg:flex">
                {navItems.map((item) => {
                  const isSalaoAlert = item.href === "/salao" && pendingWaiterCalls.length > 0;
                  const linkEl = (
                    <Link
                      key={item.href}
                      href={item.href}
                      draggable={false}
                      data-testid={
                        item.href === "/salao"
                          ? "nav-salao-link"
                          : item.href === "/pedidos"
                            ? "nav-pedidos-link"
                            : item.href === "/pedidos?tv=senhas"
                              ? "nav-tv-senhas-link"
                              : `nav-link-${item.href.replace(/[^a-z0-9]/gi, "")}`
                      }
                      className={`inline-flex items-center gap-1.5 rounded-full px-3.5 py-1.5 transition ${
                        isSalaoAlert
                          ? "animate-pulse bg-amber-400 font-extrabold text-slate-950 shadow-md ring-2 ring-amber-200 hover:bg-amber-300"
                          : activeSection === item.href
                            ? "bg-white/25 font-bold text-white shadow-sm"
                            : "text-white/85 hover:bg-white/15 hover:text-white"
                      }`}
                    >
                      {isSalaoAlert && <Bell className="h-3.5 w-3.5 shrink-0" />}
                      <span>{item.label}</span>
                      {isSalaoAlert && (
                        <span
                          data-testid="nav-salao-alert-badge"
                          className="inline-flex h-4 min-w-[16px] items-center justify-center rounded-full bg-rose-600 px-1 text-[10px] font-black text-white"
                        >
                          {pendingWaiterCalls.length}
                        </span>
                      )}
                    </Link>
                  );
                  return item.detachHref ? (
                    <DetachableDragTrigger
                      key={item.href}
                      detachHref={item.detachHref}
                      detachTitle={item.label}
                      windowKey={`nav_${item.href}`}
                    >
                      {linkEl}
                    </DetachableDragTrigger>
                  ) : (
                    linkEl
                  );
                })}
                <button
                  type="button"
                  onClick={async () => {
                    const currentSession = loadSession();
                    const targetSlug = currentSession?.storeSlug;
                    clearShellCache();
                    await logoutSession();
                    router.push(targetSlug ? `/portal/${targetSlug}` : "/login");
                  }}
                  title="Sair da sessão do estabelecimento"
                  className="ml-1 inline-flex items-center gap-1.5 rounded-full border border-white/25 bg-white/10 px-3.5 py-1.5 text-xs font-bold text-white transition hover:border-rose-500 hover:bg-rose-600"
                >
                  <LogOut className="h-3.5 w-3.5" /> Logoff
                </button>
              </nav>
            </div>
          )}
        </div>

        {!hideOpsNav && mobileNavOpen && (
          <div className="border-t border-white/15 bg-black/15 px-3 py-3 lg:hidden">
            <nav className="flex flex-col gap-1.5 text-sm">
              {navItems.map((item) => {
                const isSalaoAlert = item.href === "/salao" && pendingWaiterCalls.length > 0;
                const mobileLinkEl = (
                  <Link
                    key={item.href}
                    href={item.href}
                    draggable={false}
                    onClick={() => setMobileNavOpen(false)}
                    className={`flex w-full items-center justify-between rounded-lg px-3 py-2 transition ${
                      isSalaoAlert
                        ? "animate-pulse bg-amber-400 font-extrabold text-slate-950"
                        : activeSection === item.href
                          ? "bg-white/25 font-semibold text-white"
                          : "text-white/90 hover:bg-white/15"
                    }`}
                  >
                    <span>{item.label}</span>
                    {isSalaoAlert && (
                      <span className="rounded-full bg-rose-600 px-2 py-0.5 text-[10px] font-black text-white">
                        {pendingWaiterCalls.length} chamado(s)
                      </span>
                    )}
                  </Link>
                );
                return item.detachHref ? (
                  <DetachableDragTrigger
                    key={item.href}
                    detachHref={item.detachHref}
                    detachTitle={item.label}
                    windowKey={`mobile_${item.href}`}
                    className="w-full"
                  >
                    {mobileLinkEl}
                  </DetachableDragTrigger>
                ) : (
                  mobileLinkEl
                );
              })}
              <button
                type="button"
                onClick={async () => {
                  const currentSession = loadSession();
                  const targetSlug = currentSession?.storeSlug;
                  clearShellCache();
                  await logoutSession();
                  router.push(targetSlug ? `/portal/${targetSlug}` : "/login");
                }}
                className="mt-1 inline-flex items-center justify-center gap-1.5 rounded-lg border border-white/25 bg-white/10 px-3 py-2 text-xs font-bold text-white hover:bg-rose-600"
              >
                <LogOut className="h-3.5 w-3.5" /> Sair da Sessão
              </button>
            </nav>
          </div>
        )}
      </header>
      )}

      {!hideOpsNav && !hideTopHeader && pendingWaiterCalls.length > 0 && (
        <div className="border-b border-amber-300 bg-amber-50 px-6 py-2.5 text-xs text-amber-950 shadow-sm print:hidden">
          <div className={`mx-auto flex ${containerWidthClass} flex-wrap items-center justify-between gap-2`}>
            <div className="flex flex-wrap items-center gap-2 font-extrabold">
              <UtensilsCrossed className="h-4 w-4 text-amber-700" />
              <span>Chamados de Mesa Pendentes ({pendingWaiterCalls.length}):</span>
              {pendingWaiterCalls.map((wc) => (
                <span key={wc.id} className="inline-flex flex-wrap items-center gap-1.5 rounded-full border border-amber-300 bg-white px-2.5 py-1 text-[11px]">
                  <strong>Mesa {wc.tableCode}</strong> · {wc.callType === "RequestBill" ? "Pedir Conta" : `Chamar ${waiterCallStaffLabel}`}
                  {wc.customerNotes && <span className="text-slate-600">({wc.customerNotes})</span>}
                  <button
                    type="button"
                    onClick={() => void resolveWaiterCallFromBanner(wc.id)}
                    className="ml-1 inline-flex items-center gap-0.5 rounded bg-emerald-600 px-1.5 py-0.5 text-[10px] font-bold text-white hover:bg-emerald-700"
                  >
                    <Check className="h-3 w-3" /> Atender
                  </button>
                </span>
              ))}
            </div>
          </div>
        </div>
      )}

      {liveToast && (
        <div
          role="alert"
          className="fixed bottom-5 right-5 z-50 flex max-w-sm items-start gap-3 rounded-2xl border border-slate-700 bg-slate-900 px-4 py-3 text-xs text-white shadow-2xl print:hidden"
        >
          <Volume2 className="mt-0.5 h-4 w-4 shrink-0 text-amber-400" />
          <div className="min-w-0 flex-1">
            <p className="font-extrabold">{liveToast.title}</p>
            <p className="mt-0.5 text-slate-300">{liveToast.detail}</p>
            {liveToast.kind === "chat" ? (
              <button
                type="button"
                onClick={() => {
                  setLiveToast(null);
                  setChatInboxOpen(true);
                  if (unreadConversations[0]?.id) {
                    void openConversationThread(unreadConversations[0].id);
                  } else {
                    openFullChatTab();
                  }
                }}
                className="mt-1.5 inline-block font-bold text-amber-300 underline"
              >
                Responder agora
              </button>
            ) : (
              <Link href={liveToast.href} className="mt-1.5 inline-block font-bold text-amber-300 underline">
                Visualizar agora
              </Link>
            )}
          </div>
          <button type="button" onClick={() => setLiveToast(null)} className="text-slate-400 hover:text-white">
            ×
          </button>
        </div>
      )}

      <main className={`mx-auto w-full ${containerWidthClass} px-3 py-4 sm:px-6 sm:py-8`}>{children}</main>
    </div>
  );
}
