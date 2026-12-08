"use client";

import { useEffect, useRef, useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  AlertTriangle,
  BarChart3,
  Calendar,
  CheckCircle2,
  ChevronLeft,
  ChevronRight,
  Copy,
  CreditCard,
  DollarSign,
  ExternalLink,
  Headphones,
  LayoutGrid,
  Mail,
  Pencil,
  PlusCircle,
  Search,
  ShieldAlert,
  Star,
  Store,
  Trash2,
  UserCog,
  Users,
  Utensils,
  Wallet
} from "lucide-react";
import { PitakoBrandShell, type MasterBellNotification } from "@/components/PitakoBrandShell";
import { ConfirmActionModal } from "@/components/ConfirmActionModal";
import { SecurityAlertRulesCard } from "@/components/SecurityAlertRulesCard";
import { MasterSaasUsersTab, MasterStoreUsersModal } from "@/components/master/MasterUsersAndStoreAccess";
import { MasterBillingTab, MasterTicketsTab } from "@/components/master/MasterBillingAndTicketsTabs";
import { MasterAuditAndLgpdTab, MasterBiAndReportsTab, MasterSaasFinanceTab } from "@/components/master/MasterFinanceAndBiTabs";
import { apiFetch, clearSession, loadSession, resolveMediaUrl } from "@/lib/api";
import { getStoreRoleDefaultModules, STORE_PERMISSION_MODULES, STORE_ROLES } from "@/lib/permissionsCatalog";

const MASTER_TOAST_KEY = "pitako_master_toast";
const MASTER_TAB_KEY = "pitako_master_active_tab";
const TOAST_DURATION_MS = 3000;

interface FloatingToast {
  id: number;
  message: string;
  kind: "success" | "error";
  durationMs: number;
}

interface PlanItem {
  id: string;
  code: string;
  name: string;
  price: number;
  billingCycle?: string | number;
  trialDays?: number;
  isActive: boolean;
  unlimitedEstablishments: boolean;
  maxEstablishments: number | null;
  modules: string[];
}

interface CustomerRow {
  id: string;
  customerName: string;
  document: string;
  billingEmail: string;
  phone?: string;
  status: string;
  planId?: string;
  planName: string;
  billingCycle?: string;
  subscriptionId?: string;
  subscriptionStatus: string;
  dueDateUtc?: string | null;
  trialEndsAtUtc?: string | null;
  daysUntilDue?: number;
  isTrial?: boolean;
  isDelinquent?: boolean;
  suspensionReason?: string | null;
  billingPaymentMode?: string;
  recurringCardLast4?: string | null;
  recurringCardBrand?: string | null;
  gatewayCustomerId?: string | null;
}

interface EstablishmentRow {
  id: string;
  customerAccountId?: string;
  customerName?: string | null;
  tradeName: string;
  legalName: string;
  slug: string;
  segmentCode: string;
  cnpj: string;
  cnpjDigits: string;
  status: string;
  hasCustomAiKey?: boolean;
  logoUrl?: string | null;
  primaryColorHex?: string;
}

interface PagedResponse<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

interface SegmentOption {
  code: string;
  displayName: string;
  supportsAcaiBuilder: boolean;
  supportsWeightScale: boolean;
  supportsTableService: boolean;
  supportsFractionalItems: boolean;
  supportsPizzaBuilder?: boolean;
  supportsBurgerBuilder?: boolean;
  supportsSnackBuilder?: boolean;
}

interface MasterOverviewResponse {
  customers: CustomerRow[];
  establishments: EstablishmentRow[];
  segments: SegmentOption[];
}

interface MasterIndicatorsDto {
  totalCustomers: number;
  activeSubscriptions: number;
  trialingSubscriptions: number;
  pastDueSubscriptions: number;
  suspendedSubscriptions: number;
  monthlyRecurringRevenueEstimate: number;
  paidRevenueTotal: number;
  overdueInvoicesCount: number;
  openSupportTicketsCount: number;
  totalEstablishments?: number;
  periodPreset?: string | null;
  periodStartUtc?: string | null;
  periodEndUtc?: string | null;
}

const KPI_PERIOD_OPTIONS = [
  { key: "all", label: "Todo o período" },
  { key: "today", label: "Hoje" },
  { key: "last_7_days", label: "Últimos 7 dias" },
  { key: "this_month", label: "Este mês" },
  { key: "last_month", label: "Mês anterior" },
  { key: "last_3_months", label: "Últimos 3 meses" },
  { key: "last_6_months", label: "Últimos 6 meses" },
  { key: "this_year", label: "Este ano" },
  { key: "last_year", label: "Ano anterior" },
  { key: "custom", label: "Período personalizado" }
] as const;

const ALL_MODULES = [
  { code: "tenants", label: "Identidade | Lojas" },
  { code: "catalog", label: "Cardápio | Produtos" },
  { code: "acai", label: "Montador de Açaí" },
  { code: "weighing", label: "Balança por Quilo" },
  { code: "inventory", label: "Estoque | Insumos" },
  { code: "coupons", label: "Cupons de Desconto" },
  { code: "orders", label: "Pedidos | Kanban" },
  { code: "pdv", label: "PDV | Caixa" },
  { code: "dining_hall", label: "Salão, Mesas, QR | Totem" },
  { code: "delivery", label: "Delivery | Entregadores" },
  { code: "marketplaces", label: "Marketplaces (iFood, Rappi...)" },
  { code: "printing", label: "Impressoras Térmicas" },
  { code: "whatsapp", label: "WhatsApp Bot | IA" },
  { code: "reports", label: "Relatórios PDF/Excel/CSV" },
  { code: "finance", label: "Financeiro | DRE" },
  { code: "security", label: "Usuários | Segurança" },
  { code: "data_lifecycle", label: "Backup, Migração | LGPD" }
];

export default function MasterPanelPage() {
  const router = useRouter();
  const [plans, setPlans] = useState<PlanItem[]>([]);
  const [overview, setOverview] = useState<MasterOverviewResponse>({
    customers: [],
    establishments: [],
    segments: []
  });
  const [indicators, setIndicators] = useState<MasterIndicatorsDto | null>(null);
  const [sweepingBilling, setSweepingBilling] = useState(false);
  const [submittingForm, setSubmittingForm] = useState(false);
  const submitLockRef = useRef(false);
  const [feedback, setFeedback] = useState<string | null>(null);
  const [quickToast, setQuickToast] = useState<FloatingToast | null>(null);
  const [portalCreatedSlug, setPortalCreatedSlug] = useState<string | null>(null);
  const [activeTab, setActiveTab] = useState<
    "stores" | "segments" | "customers" | "plans" | "emails" | "users" | "billing" | "tickets" | "saas_finance" | "bi" | "audit"
  >("stores");
  const [saasToken, setSaasToken] = useState("");
  const [saasAllowedModules, setSaasAllowedModules] = useState<string[] | null>(null);
  const [managingUsersStore, setManagingUsersStore] = useState<EstablishmentRow | null>(null);

  // Paginação e filtros server-side: 1. Lojas e 3. Clientes / Donos
  const [storesPage, setStoresPage] = useState(1);
  const [storesPageSize, setStoresPageSize] = useState(10);
  const [storesSearch, setStoresSearch] = useState("");
  const [storesStatusFilter, setStoresStatusFilter] = useState("");
  const [storesSegmentFilter, setStoresSegmentFilter] = useState("");
  const [storesAiFilter, setStoresAiFilter] = useState("");
  const [pagedStores, setPagedStores] = useState<EstablishmentRow[]>([]);
  const [storesTotalCount, setStoresTotalCount] = useState(0);
  const [storesTotalPages, setStoresTotalPages] = useState(1);
  const [loadingStores, setLoadingStores] = useState(false);

  const [customersPage, setCustomersPage] = useState(1);
  const [customersPageSize, setCustomersPageSize] = useState(10);
  const [customersSearch, setCustomersSearch] = useState("");
  const [customersStatusFilter, setCustomersStatusFilter] = useState("");
  const [customersPlanFilter, setCustomersPlanFilter] = useState("");
  const [customersDelinquencyFilter, setCustomersDelinquencyFilter] = useState("");
  const [pagedCustomers, setPagedCustomers] = useState<CustomerRow[]>([]);
  const [customersTotalCount, setCustomersTotalCount] = useState(0);
  const [customersTotalPages, setCustomersTotalPages] = useState(1);
  const [loadingCustomers, setLoadingCustomers] = useState(false);

  // Paginação e busca da Aba 2. Modalidades
  const [segmentsPage, setSegmentsPage] = useState(1);
  const [segmentsPageSize, setSegmentsPageSize] = useState(10);
  const [segmentsSearch, setSegmentsSearch] = useState("");
  const [pagedSegments, setPagedSegments] = useState<SegmentOption[]>([]);
  const [segmentsTotalCount, setSegmentsTotalCount] = useState(0);
  const [segmentsTotalPages, setSegmentsTotalPages] = useState(1);
  const [loadingSegments, setLoadingSegments] = useState(false);

  // Central de notificações no cabeçalho Master + filtros de destino
  const [bellNotifications, setBellNotifications] = useState<{ unreadCount: number; items: MasterBellNotification[] }>({
    unreadCount: 0,
    items: []
  });
  const [billingTargetFilter, setBillingTargetFilter] = useState<string | null>(null);
  const [ticketsTargetFilter, setTicketsTargetFilter] = useState<string | null>(null);

  // Filtro de período dos indicadores superiores (KPI cards)
  const [kpiPeriodPreset, setKpiPeriodPreset] = useState<string>("all");
  const [kpiCustomStart, setKpiCustomStart] = useState<string>(() => {
    const d = new Date();
    d.setDate(1);
    return d.toISOString().slice(0, 10);
  });
  const [kpiCustomEnd, setKpiCustomEnd] = useState<string>(() => new Date().toISOString().slice(0, 10));
  const [loadingIndicators, setLoadingIndicators] = useState(false);

  // 5. E-mail & SMTP
  const [smtpHost, setSmtpHost] = useState("");
  const [smtpPort, setSmtpPort] = useState("587");
  const [smtpSsl, setSmtpSsl] = useState(true);
  const [smtpUser, setSmtpUser] = useState("");
  const [smtpPass, setSmtpPass] = useState("");
  const [smtpFromEmail, setSmtpFromEmail] = useState("noreply@pitako.com.br");
  const [smtpFromName, setSmtpFromName] = useState("Plataforma PITAKO");
  const [smtpWebBase, setSmtpWebBase] = useState("http://localhost:3000");
  const [emailProviderMode, setEmailProviderMode] = useState("Smtp");
  const [emailHttpKeyOrUrl, setEmailHttpKeyOrUrl] = useState("");
  const [emailHttpMasked, setEmailHttpMasked] = useState<string | null>(null);
  const [smtpTestEmail, setSmtpTestEmail] = useState("");
  const [testingSmtp, setTestingSmtp] = useState(false);
  const [emailOutbox, setEmailOutbox] = useState<Array<{ id: string; sentAtUtc: string; toEmail: string; subject: string; bodyText: string; kind: string; deliveryStatus: string; errorDetail?: string | null }>>([]);

  const [confirmDialog, setConfirmDialog] = useState<{
    title: string;
    message: string;
    confirmLabel: string;
    onConfirm: () => Promise<void>;
  } | null>(null);
  const [confirmBusy, setConfirmBusy] = useState(false);

  function notifyAction(message: string, kind: "success" | "error" = "success") {
    setFeedback(message);
    setQuickToast({ id: Date.now(), message, kind, durationMs: TOAST_DURATION_MS });
    if (typeof window !== "undefined") {
      try {
        window.sessionStorage.setItem(
          MASTER_TOAST_KEY,
          JSON.stringify({ message, kind, expiresAt: Date.now() + TOAST_DURATION_MS })
        );
      } catch {
        // Ignora falha de storage
      }
    }
  }

  function changeActiveTab(
    next: "stores" | "segments" | "customers" | "plans" | "emails" | "users" | "billing" | "tickets" | "saas_finance" | "bi" | "audit"
  ) {
    setActiveTab(next);
    if (typeof window !== "undefined") {
      try {
        window.sessionStorage.setItem(MASTER_TAB_KEY, next);
      } catch {
        // Ignora falha de storage
      }
    }
  }

  useEffect(() => {
    if (typeof window === "undefined") return;
    try {
      const savedTab = window.sessionStorage.getItem(MASTER_TAB_KEY);
      if (
        savedTab === "stores" ||
        savedTab === "segments" ||
        savedTab === "customers" ||
        savedTab === "plans" ||
        savedTab === "emails" ||
        savedTab === "users" ||
        savedTab === "billing" ||
        savedTab === "tickets" ||
        savedTab === "saas_finance" ||
        savedTab === "bi" ||
        savedTab === "audit"
      ) {
        setActiveTab(savedTab);
      }
      const rawToast = window.sessionStorage.getItem(MASTER_TOAST_KEY);
      if (rawToast) {
        const parsed = JSON.parse(rawToast) as { message?: string; kind?: "success" | "error"; expiresAt?: number };
        const remaining = (parsed.expiresAt ?? 0) - Date.now();
        if (parsed.message && remaining > 50) {
          const kind = parsed.kind === "error" ? "error" : "success";
          setFeedback(parsed.message);
          setQuickToast({ id: Date.now(), message: parsed.message, kind, durationMs: Math.min(TOAST_DURATION_MS, remaining) });
        } else {
          window.sessionStorage.removeItem(MASTER_TOAST_KEY);
        }
      }
    } catch {
      // Ignora JSON inválido
    }
  }, []);

  useEffect(() => {
    if (!quickToast) return;
    const t = setTimeout(() => {
      setQuickToast(null);
      setFeedback(null);
      if (typeof window !== "undefined") {
        window.sessionStorage.removeItem(MASTER_TOAST_KEY);
      }
    }, quickToast.durationMs);
    return () => clearTimeout(t);
  }, [quickToast]);

  useEffect(() => {
    if (!feedback || quickToast) return;
    const t = setTimeout(() => setFeedback(null), TOAST_DURATION_MS);
    return () => clearTimeout(t);
  }, [feedback, quickToast]);

  function copyPortalLink(slug: string) {
    const url = typeof window !== "undefined" ? `${window.location.origin}/portal/${slug}` : `/portal/${slug}`;
    if (typeof navigator !== "undefined" && navigator.clipboard) {
      navigator.clipboard.writeText(url).then(() => {
        setFeedback(`Link do Portal copiado: ${url}`);
      });
    } else {
      setFeedback(`Link do Portal: ${url}`);
    }
  }

  // 1. Lojas (Criar / Editar)
  const [editingStoreId, setEditingStoreId] = useState<string | null>(null);
  const [storeCustomerId, setStoreCustomerId] = useState("");
  const [storeLegalName, setStoreLegalName] = useState("");
  const [storeTradeName, setStoreTradeName] = useState("");
  const [storeSlug, setStoreSlug] = useState("");
  const [storeCnpj, setStoreCnpj] = useState("");
  const [storeSegment, setStoreSegment] = useState("acaiteria");
  const [storeStatus, setStoreStatus] = useState("2");
  const [storeAdminName, setStoreAdminName] = useState("");
  const [storeAdminEmail, setStoreAdminEmail] = useState("");
  const [storeAdminPassword, setStoreAdminPassword] = useState("Loja@12345");
  const [storeAdminRole, setStoreAdminRole] = useState("1");
  const [storeAdminModules, setStoreAdminModules] = useState<string[]>(getStoreRoleDefaultModules(1));
  const [showStoreAdminPerms, setShowStoreAdminPerms] = useState(false);
  const [storeAiMode, setStoreAiMode] = useState<"global" | "custom">("global");
  const [storeAiApiKey, setStoreAiApiKey] = useState("");

  // 2. Modalidades (Criar / Editar)
  const [editingSegCode, setEditingSegCode] = useState<string | null>(null);
  const [segCode, setSegCode] = useState("");
  const [segName, setSegName] = useState("");
  const [segCodeTouched, setSegCodeTouched] = useState(false);
  const [segAcai, setSegAcai] = useState(false);
  const [segWeight, setSegWeight] = useState(false);
  const [segTables, setSegTables] = useState(true);
  const [segFractional, setSegFractional] = useState(false);
  const [segPizza, setSegPizza] = useState(false);
  const [segBurger, setSegBurger] = useState(false);
  const [segSnack, setSegSnack] = useState(false);
  const segNameInputRef = useRef<HTMLInputElement | null>(null);

  // 3. Clientes / Donos (Criar / Editar)
  const [editingCustomerId, setEditingCustomerId] = useState<string | null>(null);
  const [customerName, setCustomerName] = useState("");
  const [customerDoc, setCustomerDoc] = useState("");
  const [customerEmail, setCustomerEmail] = useState("");
  const [customerPhone, setCustomerPhone] = useState("11999998888");
  const [customerPlanId, setCustomerPlanId] = useState("");
  const [customerStatus, setCustomerStatus] = useState("1");
  const [customerStartWithTrial, setCustomerStartWithTrial] = useState(false);
  const [editingDueCustomerId, setEditingDueCustomerId] = useState<string | null>(null);
  const [dueDateInput, setDueDateInput] = useState("");

  // 4. Planos & Módulos (Criar / Editar)
  const [editingPlanId, setEditingPlanId] = useState<string | null>(null);
  const [planCode, setPlanCode] = useState("");
  const [planName, setPlanName] = useState("");
  const [planPrice, setPlanPrice] = useState("299.90");
  const [planBillingCycle, setPlanBillingCycle] = useState("1");
  const [planTrialDays, setPlanTrialDays] = useState("7");
  const [planActive, setPlanActive] = useState(true);
  const [isUnlimited, setIsUnlimited] = useState(true);
  const [maxStores, setMaxStores] = useState("1");
  const [selectedModules, setSelectedModules] = useState<string[]>(ALL_MODULES.map((m) => m.code));
  const [globalAiKeyInput, setGlobalAiKeyInput] = useState("");
  const [globalAiMasked, setGlobalAiMasked] = useState<string | null>(null);
  const [globalWaBridgeUrl, setGlobalWaBridgeUrl] = useState("");
  const [globalWaBridgeKey, setGlobalWaBridgeKey] = useState("");
  const [globalWaBridgeMasked, setGlobalWaBridgeMasked] = useState<string | null>(null);
  const [globalWaBridgeActive, setGlobalWaBridgeActive] = useState(false);
  const [mapsKeyInput, setMapsKeyInput] = useState("");
  const [mapsProviderMode, setMapsProviderMode] = useState("GoogleWithOsmFallback");
  const [mapsMasked, setMapsMasked] = useState<string | null>(null);
  const [mapsConfigured, setMapsConfigured] = useState(false);
  const [globalIfoodClientId, setGlobalIfoodClientId] = useState("");
  const [globalIfoodSecret, setGlobalIfoodSecret] = useState("");
  const [globalIfoodMasked, setGlobalIfoodMasked] = useState<string | null>(null);
  const [globalIfoodLabel, setGlobalIfoodLabel] = useState("App Centralizado iFood (Pitako)");
  const [globalIfoodMode, setGlobalIfoodMode] = useState<"TEST" | "PRODUCTION">("TEST");
  const [globalIfoodConfigured, setGlobalIfoodConfigured] = useState(false);
  const [globalIfoodWebhookUrl, setGlobalIfoodWebhookUrl] = useState("");
  const [globalIfoodMerchants, setGlobalIfoodMerchants] = useState<Array<{ id: string; name: string; corporateName?: string | null; status?: string | null; boundStoreName?: string | null; boundStoreSlug?: string | null }>>([]);
  const [globalIfoodTestMsg, setGlobalIfoodTestMsg] = useState<string | null>(null);
  const [testingIfood, setTestingIfood] = useState(false);

  async function fetchStoresPage(
    pageOverride = storesPage,
    pageSizeOverride = storesPageSize,
    searchOverride = storesSearch,
    statusOverride = storesStatusFilter,
    segmentOverride = storesSegmentFilter,
    aiOverride = storesAiFilter
  ) {
    const session = loadSession();
    if (!session || session.scope !== "Saas") return;

    setLoadingStores(true);
    try {
      const qs = new URLSearchParams();
      qs.set("page", String(pageOverride));
      qs.set("pageSize", String(pageSizeOverride));
      if (searchOverride.trim()) qs.set("search", searchOverride.trim());
      if (statusOverride) qs.set("status", statusOverride);
      if (segmentOverride) qs.set("segmentCode", segmentOverride);
      if (aiOverride) qs.set("aiMode", aiOverride);

      const res = await apiFetch<PagedResponse<EstablishmentRow>>(
        `/api/v1/master/establishments?${qs.toString()}`,
        {},
        session.accessToken
      );
      if (res.ok && res.data) {
        setPagedStores(res.data.items);
        setStoresTotalCount(res.data.totalCount);
        setStoresTotalPages(res.data.totalPages);
        if (res.data.page !== storesPage) setStoresPage(res.data.page);
      }
    } finally {
      setLoadingStores(false);
    }
  }

  async function fetchCustomersPage(
    pageOverride = customersPage,
    pageSizeOverride = customersPageSize,
    searchOverride = customersSearch,
    statusOverride = customersStatusFilter,
    planOverride = customersPlanFilter,
    delinqOverride = customersDelinquencyFilter
  ) {
    const session = loadSession();
    if (!session || session.scope !== "Saas") return;

    setLoadingCustomers(true);
    try {
      const qs = new URLSearchParams();
      qs.set("page", String(pageOverride));
      qs.set("pageSize", String(pageSizeOverride));
      if (searchOverride.trim()) qs.set("search", searchOverride.trim());
      if (statusOverride) qs.set("status", statusOverride);
      if (planOverride) qs.set("planId", planOverride);
      if (delinqOverride) qs.set("delinquencyStatus", delinqOverride);

      const res = await apiFetch<PagedResponse<CustomerRow>>(
        `/api/v1/master/customers?${qs.toString()}`,
        {},
        session.accessToken
      );
      if (res.ok && res.data) {
        setPagedCustomers(res.data.items);
        setCustomersTotalCount(res.data.totalCount);
        setCustomersTotalPages(res.data.totalPages);
        if (res.data.page !== customersPage) setCustomersPage(res.data.page);
      }
    } finally {
      setLoadingCustomers(false);
    }
  }

  async function fetchSegmentsPage(
    pageOverride = segmentsPage,
    pageSizeOverride = segmentsPageSize,
    searchOverride = segmentsSearch
  ) {
    const session = loadSession();
    if (!session || session.scope !== "Saas") return;

    setLoadingSegments(true);
    try {
      const qs = new URLSearchParams();
      qs.set("page", String(pageOverride));
      qs.set("pageSize", String(pageSizeOverride));
      if (searchOverride.trim()) qs.set("search", searchOverride.trim());
      const res = await apiFetch<PagedResponse<SegmentOption>>(
        `/api/v1/master/segments?${qs.toString()}`,
        {},
        session.accessToken
      );
      if (res.ok && res.data) {
        setPagedSegments(res.data.items);
        setSegmentsTotalCount(res.data.totalCount);
        setSegmentsTotalPages(res.data.totalPages);
        if (res.data.page !== segmentsPage) setSegmentsPage(res.data.page);
      }
    } finally {
      setLoadingSegments(false);
    }
  }

  async function fetchBellNotifications() {
    const session = loadSession();
    if (!session || session.scope !== "Saas") return;
    const res = await apiFetch<{ unreadCount: number; items: MasterBellNotification[] }>(
      "/api/v1/master/notification-center",
      {},
      session.accessToken
    );
    if (res.ok && res.data) {
      setBellNotifications({ unreadCount: res.data.unreadCount, items: res.data.items });
    }
  }

  async function handleSelectBellNotification(item: MasterBellNotification) {
    const session = loadSession();
    if (session && item.notificationRecordId && !item.isRead) {
      await apiFetch(`/api/v1/master/notifications/${item.notificationRecordId}/read`, { method: "POST" }, session.accessToken);
      setBellNotifications((prev) => ({
        unreadCount: Math.max(0, prev.unreadCount - 1),
        items: prev.items.map((x) => (x.id === item.id ? { ...x, isRead: true } : x))
      }));
    }

    if (item.targetTab === "billing") {
      setBillingTargetFilter(item.targetFilter ?? null);
      changeActiveTab("billing");
    } else if (item.targetTab === "tickets") {
      setTicketsTargetFilter(item.targetFilter ?? null);
      changeActiveTab("tickets");
    } else if (item.targetTab === "customers") {
      if (item.targetFilter) {
        setCustomersPage(1);
        setCustomersDelinquencyFilter(item.targetFilter);
      }
      changeActiveTab("customers");
    } else if (item.targetTab === "audit") {
      changeActiveTab("audit");
    } else {
      changeActiveTab("stores");
    }
  }

  async function handleMarkAllNotificationsRead() {
    const session = loadSession();
    if (!session) return;
    await apiFetch("/api/v1/master/notifications/read-all", { method: "POST" }, session.accessToken);
    await fetchBellNotifications();
  }

  function buildIndicatorsQuery(preset: string, customStart: string, customEnd: string) {
    const params = new URLSearchParams();
    params.set("periodPreset", preset);
    if (preset === "custom" && customStart && customEnd) {
      params.set("startUtc", `${customStart}T00:00:00-03:00`);
      params.set("endUtc", `${customEnd}T00:00:00-03:00`);
    }
    return `/api/v1/master/overview-indicators?${params.toString()}`;
  }

  async function fetchIndicatorsForPeriod(preset = kpiPeriodPreset, customStart = kpiCustomStart, customEnd = kpiCustomEnd) {
    const session = loadSession();
    if (!session || session.scope !== "Saas") return;
    if (preset === "custom" && (!customStart || !customEnd)) return;
    setLoadingIndicators(true);
    const res = await apiFetch<MasterIndicatorsDto>(
      buildIndicatorsQuery(preset, customStart, customEnd),
      {},
      session.accessToken
    );
    setLoadingIndicators(false);
    if (res.ok && res.data) {
      setIndicators(res.data);
    }
  }

  async function refreshAll() {
    const session = loadSession();
    if (!session || session.scope !== "Saas") {
      setFeedback("Entre como Administrador Master SaaS em /login para criar, editar e excluir lojas, modalidades, clientes e planos.");
      router.replace("/login");
      return;
    }
    setSaasToken(session.accessToken);

    const [meRes, plansRes, custRes, indRes, smtpRes, outboxRes, aiRes, waBridgeRes, mapsRes, ifoodRes] = await Promise.all([
      apiFetch<{ effectiveModules?: string[] }>("/api/v1/auth/me", {}, session.accessToken),
      apiFetch<PlanItem[]>("/api/v1/master/plans", {}, session.accessToken),
      apiFetch<MasterOverviewResponse>("/api/v1/master/customers", {}, session.accessToken),
      apiFetch<MasterIndicatorsDto>(buildIndicatorsQuery(kpiPeriodPreset, kpiCustomStart, kpiCustomEnd), {}, session.accessToken),
      apiFetch<{ host: string; port: number; useSsl: boolean; username: string; fromEmail: string; fromName: string; publicWebBaseUrl: string; providerMode?: string; maskedHttpApiKeyOrUrl?: string | null }>("/api/v1/master/email-settings", {}, session.accessToken),
      apiFetch<{ id: string; sentAtUtc: string; toEmail: string; subject: string; bodyText: string; kind: string; deliveryStatus: string; errorDetail?: string | null }[]>("/api/v1/master/email-outbox", {}, session.accessToken),
      apiFetch<{ hasGlobalAiKey: boolean; maskedKey?: string | null }>("/api/v1/master/ai-settings", {}, session.accessToken),
      apiFetch<{ isConfigured: boolean; bridgeUrl?: string; maskedApiKey?: string | null }>("/api/v1/master/wa-bridge-settings", {}, session.accessToken),
      apiFetch<{ isConfigured: boolean; providerMode?: string; maskedApiKey?: string | null }>("/api/v1/master/maps-settings", {}, session.accessToken),
      apiFetch<{ configured: boolean; clientId?: string; maskedSecret?: string | null; accountLabel?: string; mode?: string; centralizedWebhookUrl?: string }>("/api/v1/master/marketplaces/ifood", {}, session.accessToken)
    ]);

    void fetchStoresPage();
    void fetchCustomersPage();
    void fetchSegmentsPage();
    void fetchBellNotifications();

    if (meRes.ok && Array.isArray(meRes.data?.effectiveModules)) {
      setSaasAllowedModules(meRes.data.effectiveModules);
    } else if (meRes.status === 401 || meRes.status === 403) {
      clearSession();
      router.replace("/login");
      return;
    }

    if (aiRes.ok && aiRes.data) {
      setGlobalAiMasked(aiRes.data.maskedKey || null);
    }

    if (waBridgeRes.ok && waBridgeRes.data) {
      setGlobalWaBridgeActive(Boolean(waBridgeRes.data.isConfigured));
      setGlobalWaBridgeUrl(waBridgeRes.data.bridgeUrl || "");
      setGlobalWaBridgeMasked(waBridgeRes.data.maskedApiKey || null);
    }

    if (mapsRes.ok && mapsRes.data) {
      setMapsConfigured(Boolean(mapsRes.data.isConfigured));
      setMapsProviderMode(mapsRes.data.providerMode || "GoogleWithOsmFallback");
      setMapsMasked(mapsRes.data.maskedApiKey || null);
    }

    if (ifoodRes.ok && ifoodRes.data) {
      setGlobalIfoodConfigured(Boolean(ifoodRes.data.configured));
      setGlobalIfoodClientId(ifoodRes.data.clientId || "");
      setGlobalIfoodMasked(ifoodRes.data.maskedSecret || null);
      setGlobalIfoodLabel(ifoodRes.data.accountLabel || "App Centralizado iFood (Pitako)");
      setGlobalIfoodMode(ifoodRes.data.mode === "PRODUCTION" ? "PRODUCTION" : "TEST");
      setGlobalIfoodWebhookUrl(ifoodRes.data.centralizedWebhookUrl || "");
    }

    if (indRes.ok && indRes.data) {
      setIndicators(indRes.data);
    }

    if (smtpRes.ok && smtpRes.data) {
      setSmtpHost(smtpRes.data.host || "");
      setSmtpPort(String(smtpRes.data.port || 587));
      setSmtpSsl(Boolean(smtpRes.data.useSsl));
      setSmtpUser(smtpRes.data.username || "");
      setSmtpFromEmail(smtpRes.data.fromEmail || "noreply@pitako.com.br");
      setSmtpFromName(smtpRes.data.fromName || "Plataforma PITAKO");
      setSmtpWebBase(smtpRes.data.publicWebBaseUrl || "http://localhost:3000");
      setEmailProviderMode(smtpRes.data.providerMode || "Smtp");
      setEmailHttpMasked(smtpRes.data.maskedHttpApiKeyOrUrl || null);
      if (smtpRes.data.providerMode === "Webhook" && smtpRes.data.maskedHttpApiKeyOrUrl) {
        setEmailHttpKeyOrUrl(smtpRes.data.maskedHttpApiKeyOrUrl);
      }
    }
    if (outboxRes.ok && Array.isArray(outboxRes.data)) {
      setEmailOutbox(outboxRes.data);
    }

    if (plansRes.ok && plansRes.data) {
      const latestPlans = plansRes.data;
      setPlans(latestPlans);
      setCustomerPlanId((prev) =>
        latestPlans.some((p) => p.id === prev)
          ? prev
          : (latestPlans.find((p) => p.isActive)?.id ?? latestPlans[0]?.id ?? "")
      );
    }
    if (custRes.ok && custRes.data) {
      const latestOverview = custRes.data;
      setOverview(latestOverview);
      setStoreCustomerId((prev) =>
        latestOverview.customers.some((c) => c.id === prev)
          ? prev
          : (latestOverview.customers[0]?.id ?? "")
      );
      setStoreSegment((prev) =>
        latestOverview.segments.some((s) => s.code === prev)
          ? prev
          : (latestOverview.segments[0]?.code ?? "")
      );
    }
    if (!plansRes.ok) {
      setFeedback(plansRes.errorMessage || "Erro ao carregar Painel Master.");
    }
  }

  useEffect(() => {
    refreshAll();
  }, []);

  useEffect(() => {
    const timer = setTimeout(() => {
      void fetchStoresPage(storesPage, storesPageSize, storesSearch, storesStatusFilter, storesSegmentFilter, storesAiFilter);
    }, 220);
    return () => clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [storesPage, storesPageSize, storesSearch, storesStatusFilter, storesSegmentFilter, storesAiFilter]);

  useEffect(() => {
    const timer = setTimeout(() => {
      void fetchCustomersPage(customersPage, customersPageSize, customersSearch, customersStatusFilter, customersPlanFilter, customersDelinquencyFilter);
    }, 220);
    return () => clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [customersPage, customersPageSize, customersSearch, customersStatusFilter, customersPlanFilter, customersDelinquencyFilter]);

  useEffect(() => {
    const timer = setTimeout(() => {
      void fetchSegmentsPage(segmentsPage, segmentsPageSize, segmentsSearch);
    }, 220);
    return () => clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [segmentsPage, segmentsPageSize, segmentsSearch]);

  useEffect(() => {
    const timer = setInterval(() => void fetchBellNotifications(), 45000);
    return () => clearInterval(timer);
  }, []);

  useEffect(() => {
    void fetchIndicatorsForPeriod(kpiPeriodPreset, kpiCustomStart, kpiCustomEnd);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [kpiPeriodPreset, kpiCustomStart, kpiCustomEnd]);

  function toggleModule(code: string) {
    setSelectedModules((prev) => (prev.includes(code) ? prev.filter((c) => c !== code) : [...prev, code]));
  }

  // --- Ações Lojas ---
  function startEditStore(est: EstablishmentRow) {
    setEditingStoreId(est.id);
    setStoreTradeName(est.tradeName);
    setStoreLegalName(est.legalName);
    setStoreSlug(est.slug);
    setStoreCnpj(est.cnpjDigits);
    setStoreSegment(est.segmentCode);
    setStoreStatus(est.status === "Trial" ? "1" : est.status === "Suspended" ? "3" : "2");
    setStoreAiMode(est.hasCustomAiKey ? "custom" : "global");
    setStoreAiApiKey("");
    changeActiveTab("stores");
  }

  function resetStoreForm() {
    setEditingStoreId(null);
    setStoreLegalName("");
    setStoreTradeName("");
    setStoreSlug("");
    setStoreCnpj("");
    setStoreStatus("2");
    setStoreAdminName("");
    setStoreAdminEmail("");
    setStoreAiMode("global");
    setStoreAiApiKey("");
  }

  async function withSubmitLock(task: () => Promise<void>) {
    if (submitLockRef.current) return;
    submitLockRef.current = true;
    setSubmittingForm(true);
    try {
      await task();
    } finally {
      submitLockRef.current = false;
      setSubmittingForm(false);
    }
  }

  async function handleSubmitStore(e: React.FormEvent) {
    e.preventDefault();
    await withSubmitLock(async () => {
      const session = loadSession();
      if (!session) return;

    const cleanSlug = storeSlug.trim().toLowerCase().replace(/[^a-z0-9-]/g, "-");
    const cleanCnpj = storeCnpj.replace(/\D/g, "");
    const cleanTrade = storeTradeName.trim().toLowerCase();

    const dupStore = overview.establishments.find(
      (est) =>
        est.id !== editingStoreId &&
        (est.slug.toLowerCase() === cleanSlug ||
          (cleanCnpj.length > 0 && est.cnpjDigits === cleanCnpj) ||
          est.tradeName.trim().toLowerCase() === cleanTrade)
    );
    if (dupStore) {
      notifyAction(
        `A loja '${dupStore.tradeName}' já está cadastrada com este nome, slug ou CNPJ. Exclua-a antes de criar novamente.`,
        "error"
      );
      return;
    }

    if (editingStoreId) {
      const res = await apiFetch(
        `/api/v1/master/establishments/${editingStoreId}`,
        {
          method: "PUT",
          body: JSON.stringify({
            legalName: storeLegalName,
            tradeName: storeTradeName,
            slug: cleanSlug,
            cnpj: storeCnpj,
            segmentCode: storeSegment,
            status: Number(storeStatus)
          })
        },
        session.accessToken
      );
      if (!res.ok) {
        notifyAction(res.errorMessage || "Erro ao atualizar loja.", "error");
        return;
      }

      const prevEst = overview.establishments.find((x) => x.id === editingStoreId);
      if (storeAiMode === "custom" && storeAiApiKey.trim()) {
        await apiFetch(
          `/api/v1/master/establishments/${editingStoreId}/ai-settings`,
          { method: "PUT", body: JSON.stringify({ apiKey: storeAiApiKey.trim() }) },
          session.accessToken
        );
      } else if (storeAiMode === "global" && prevEst?.hasCustomAiKey) {
        await apiFetch(
          `/api/v1/master/establishments/${editingStoreId}/ai-settings`,
          { method: "PUT", body: JSON.stringify({ apiKey: "" }) },
          session.accessToken
        );
      }

      if (storeAdminEmail.trim() && storeAdminPassword.trim()) {
        const adminRes = await apiFetch(
          `/api/v1/master/establishments/${editingStoreId}/users`,
          {
            method: "POST",
            body: JSON.stringify({
              fullName: storeAdminName || `Admin ${storeTradeName}`,
              email: storeAdminEmail.trim(),
              password: storeAdminPassword,
              role: Number(storeAdminRole),
              allowedModules: storeAdminModules
            })
          },
          session.accessToken
        );
        if (!adminRes.ok) {
          await refreshAll();
          router.refresh();
          notifyAction(`Loja '${storeTradeName}' atualizada, mas erro ao criar usuário: ${adminRes.errorMessage}`, "error");
          return;
        }
        setPortalCreatedSlug(cleanSlug);
        resetStoreForm();
        await refreshAll();
        router.refresh();
        notifyAction(`Loja '${storeTradeName}' atualizada e usuário '${storeAdminEmail}' criado! Portal: /portal/${cleanSlug}`);
        return;
      } else {
        setPortalCreatedSlug(cleanSlug);
        resetStoreForm();
        await refreshAll();
        router.refresh();
        notifyAction(`Loja '${storeTradeName}' atualizada! Portal: /portal/${cleanSlug}`);
        return;
      }
    }

    const effectiveCustomerId = overview.customers.some((c) => c.id === storeCustomerId)
      ? storeCustomerId
      : (overview.customers[0]?.id ?? "");
    const effectiveSegment = overview.segments.some((s) => s.code === storeSegment)
      ? storeSegment
      : (overview.segments[0]?.code ?? "acaiteria");

    if (!effectiveCustomerId) {
      notifyAction("Cadastre um Cliente/Dono primeiro na aba 3. Clientes / Donos.", "error");
      return;
    }

    const estRes = await apiFetch<{ tenant: { id: string } }>(
      "/api/v1/store/establishments",
      {
        method: "POST",
        body: JSON.stringify({
          customerAccountId: effectiveCustomerId,
          legalName: storeLegalName,
          tradeName: storeTradeName,
          slug: cleanSlug,
          cnpj: storeCnpj,
          segmentCode: effectiveSegment
        })
      },
      session.accessToken
    );

    if (!estRes.ok || !estRes.data) {
      notifyAction(estRes.errorMessage || "Erro ao criar loja.", "error");
      return;
    }

    if (storeAiMode === "custom" && storeAiApiKey.trim()) {
      await apiFetch(
        `/api/v1/master/establishments/${estRes.data.tenant.id}/ai-settings`,
        { method: "PUT", body: JSON.stringify({ apiKey: storeAiApiKey.trim() }) },
        session.accessToken
      );
    }

    if (storeAdminEmail && storeAdminPassword) {
      const adminRes = await apiFetch(
        `/api/v1/master/establishments/${estRes.data.tenant.id}/users`,
        {
          method: "POST",
          body: JSON.stringify({
            fullName: storeAdminName || `Admin ${storeTradeName}`,
            email: storeAdminEmail,
            password: storeAdminPassword,
            role: Number(storeAdminRole),
            allowedModules: storeAdminModules
          })
        },
        session.accessToken
      );
      if (!adminRes.ok) {
        setPortalCreatedSlug(cleanSlug);
        resetStoreForm();
        await refreshAll();
        router.refresh();
        notifyAction(
          `Loja '${cleanSlug}' criada, mas o login '${storeAdminEmail}' falhou: ${adminRes.errorMessage}. Clique em Editar na loja para criar o usuário.`,
          "error"
        );
        return;
      }
    }

    setPortalCreatedSlug(cleanSlug);
    resetStoreForm();
    await refreshAll();
    router.refresh();
    notifyAction(`Loja '${cleanSlug}' e login '${storeAdminEmail}' criados! Link do Portal do Cliente: /portal/${cleanSlug}`);
    });
  }

  function handleDeleteStore(est: EstablishmentRow) {
    setConfirmDialog({
      title: "Excluir Loja",
      message: `Tem certeza que deseja excluir a loja "${est.tradeName}" (${est.slug})?`,
      confirmLabel: "Excluir Loja",
      onConfirm: async () => {
        const session = loadSession();
        if (!session) return;
        const res = await apiFetch(`/api/v1/master/establishments/${est.id}`, { method: "DELETE" }, session.accessToken);
        if (res.ok) {
          if (editingStoreId === est.id) resetStoreForm();
          await refreshAll();
          router.refresh();
          notifyAction(`Loja '${est.tradeName}' excluída com sucesso!`);
        } else {
          notifyAction(res.errorMessage || "Erro ao excluir loja.", "error");
        }
      }
    });
  }

  async function handleEnsureDefaultPlans(targetCode?: string, goToCustomers = false) {
    const session = loadSession();
    if (!session) return;
    await withSubmitLock(async () => {
      const res = await apiFetch<PlanItem[]>(
        "/api/v1/master/plans/seed-defaults",
        { method: "POST" },
        session.accessToken
      );
      if (!res.ok || !Array.isArray(res.data)) {
        notifyAction(res.errorMessage || "Erro ao gerar planos padrão.", "error");
        return;
      }
      setPlans(res.data);
      if (targetCode) {
        const matched = res.data.find((p) => p.code.toLowerCase() === targetCode.toLowerCase());
        if (matched) {
          setCustomerPlanId(matched.id);
          if (goToCustomers) {
            setActiveTab("customers");
            notifyAction(`Plano '${matched.name}' selecionado para vincular ao cliente!`);
            return;
          }
        }
      }
      notifyAction(`Catálogo sincronizado (${res.data.length} planos disponíveis para edição e vínculo)!`);
    });
  }

  // --- Ações Modalidades ---
  function slugifySegmentCode(value: string): string {
    return value
      .normalize("NFD")
      .replace(/[\u0300-\u036f]/g, "")
      .trim()
      .toLowerCase()
      .replace(/[^a-z0-9]+/g, "_")
      .replace(/^_+|_+$/g, "");
  }

  function startEditSegment(seg: SegmentOption) {
    setEditingSegCode(seg.code);
    setSegCode(seg.code);
    setSegName(seg.displayName);
    setSegCodeTouched(true);
    setSegAcai(seg.supportsAcaiBuilder);
    setSegWeight(seg.supportsWeightScale);
    setSegTables(seg.supportsTableService);
    setSegFractional(seg.supportsFractionalItems);
    setSegPizza(Boolean(seg.supportsPizzaBuilder));
    setSegBurger(Boolean(seg.supportsBurgerBuilder));
    setSegSnack(Boolean(seg.supportsSnackBuilder));
    changeActiveTab("segments");
    setTimeout(() => segNameInputRef.current?.focus(), 40);
  }

  function resetSegmentForm() {
    setEditingSegCode(null);
    setSegCode("");
    setSegName("");
    setSegCodeTouched(false);
    setSegAcai(false);
    setSegWeight(false);
    setSegTables(true);
    setSegFractional(false);
    setSegPizza(false);
    setSegBurger(false);
    setSegSnack(false);
  }

  function startNewSegment() {
    resetSegmentForm();
    changeActiveTab("segments");
    setTimeout(() => segNameInputRef.current?.focus(), 40);
  }

  async function handleSubmitSegment(e: React.FormEvent) {
    e.preventDefault();
    await withSubmitLock(async () => {
    const session = loadSession();
    if (!session) return;

    const cleanCode = (editingSegCode || segCode).trim().toLowerCase().replace(/[^a-z0-9_-]/g, "_");
    const cleanSegName = segName.trim().toLowerCase();
    const dupSegment = overview.segments.find((s) =>
      editingSegCode
        ? s.code !== editingSegCode && s.displayName.trim().toLowerCase() === cleanSegName
        : s.code.toLowerCase() === cleanCode || s.displayName.trim().toLowerCase() === cleanSegName
    );
    if (dupSegment) {
      notifyAction(
        `A modalidade '${dupSegment.displayName}' já existe. Exclua-a antes de criar novamente.`,
        "error"
      );
      return;
    }

    const method = editingSegCode ? "PUT" : "POST";
    const url = editingSegCode ? `/api/v1/master/segments/${encodeURIComponent(cleanCode)}` : "/api/v1/master/segments";

    const res = await apiFetch(
      url,
      {
        method,
        body: JSON.stringify({
          code: cleanCode,
          displayName: segName,
          supportsAcaiBuilder: segAcai,
          supportsWeightScale: segWeight,
          supportsTableService: segTables,
          supportsFractionalItems: segFractional,
          supportsPizzaBuilder: segPizza,
          supportsBurgerBuilder: segBurger,
          supportsSnackBuilder: segSnack
        })
      },
      session.accessToken
    );

    if (res.ok) {
      const savedName = segName;
      const wasEdit = Boolean(editingSegCode);
      resetSegmentForm();
      await refreshAll();
      router.refresh();
      notifyAction(wasEdit ? `Modalidade '${savedName}' atualizada!` : `Modalidade '${savedName}' criada!`);
    } else {
      notifyAction(res.errorMessage || "Erro ao salvar modalidade.", "error");
    }
    });
  }

  function handleDeleteSegment(seg: SegmentOption) {
    setConfirmDialog({
      title: "Remover Modalidade",
      message: `Deseja realmente excluir a modalidade "${seg.displayName}"?`,
      confirmLabel: "Remover Modalidade",
      onConfirm: async () => {
        const session = loadSession();
        if (!session) return;
        const res = await apiFetch(`/api/v1/master/segments/${encodeURIComponent(seg.code)}`, { method: "DELETE" }, session.accessToken);
        if (res.ok) {
          if (editingSegCode === seg.code) resetSegmentForm();
          await refreshAll();
          router.refresh();
          notifyAction(`Modalidade '${seg.displayName}' removida!`);
        } else {
          notifyAction(res.errorMessage || "Erro ao excluir modalidade.", "error");
        }
      }
    });
  }

  // --- Ações Clientes / Donos ---
  function startEditCustomer(c: CustomerRow) {
    setEditingCustomerId(c.id);
    setCustomerName(c.customerName);
    setCustomerDoc(c.document);
    setCustomerEmail(c.billingEmail);
    setCustomerPhone(c.phone || "");
    if (c.planId) setCustomerPlanId(c.planId);
    setCustomerStatus(c.status === "Suspended" ? "2" : c.status === "Cancelled" ? "3" : "1");
    changeActiveTab("customers");
  }

  function resetCustomerForm() {
    setEditingCustomerId(null);
    setCustomerName("");
    setCustomerDoc("");
    setCustomerEmail("");
    setCustomerPhone("");
    setCustomerStatus("1");
  }

  async function handleSubmitCustomer(e: React.FormEvent) {
    e.preventDefault();
    await withSubmitLock(async () => {
    const session = loadSession();
    if (!session) return;

    const effectivePlanId = plans.some((p) => p.id === customerPlanId)
      ? customerPlanId
      : (plans.find((p) => p.isActive)?.id ?? plans[0]?.id ?? "");

    const cleanCustName = customerName.trim().toLowerCase();
    const cleanCustDoc = customerDoc.replace(/\D/g, "");
    const cleanCustEmail = customerEmail.trim().toLowerCase();
    const dupCustomer = overview.customers.find(
      (c) =>
        c.id !== editingCustomerId &&
        (c.customerName.trim().toLowerCase() === cleanCustName ||
          (cleanCustDoc.length > 0 && c.document.replace(/\D/g, "") === cleanCustDoc) ||
          c.billingEmail.trim().toLowerCase() === cleanCustEmail)
    );
    if (dupCustomer) {
      notifyAction(
        `O cliente/dono '${dupCustomer.customerName}' já está cadastrado com este nome, CPF/CNPJ ou e-mail. Exclua-o antes de criar novamente.`,
        "error"
      );
      return;
    }

    if (editingCustomerId) {
      const res = await apiFetch(
        `/api/v1/master/customers/${editingCustomerId}`,
        {
          method: "PUT",
          body: JSON.stringify({
            customerName,
            documentNumber: customerDoc,
            billingEmail: customerEmail,
            phone: customerPhone,
            status: Number(customerStatus),
            planId: effectivePlanId || null
          })
        },
        session.accessToken
      );
      if (res.ok) {
        const savedName = customerName;
        resetCustomerForm();
        await refreshAll();
        router.refresh();
        notifyAction(`Cliente / Dono '${savedName}' atualizado!`);
      } else {
        notifyAction(res.errorMessage || "Erro ao editar cliente.", "error");
      }
      return;
    }

    if (!effectivePlanId) {
      notifyAction("Crie um plano ativo na aba 4. Planos | Módulos antes de cadastrar o cliente.", "error");
      return;
    }

    const res = await apiFetch<{
      customerId: string;
      welcomeEmailSent?: boolean;
      welcomeEmailStatus?: string;
      welcomeEmailError?: string | null;
    }>(
      "/api/v1/master/customers-subscriptions",
      {
        method: "POST",
        body: JSON.stringify({
          customerName,
          documentNumber: customerDoc,
          billingEmail: customerEmail,
          phone: customerPhone,
          planId: effectivePlanId,
          startWithTrial: customerStartWithTrial
        })
      },
      session.accessToken
    );

    if (res.ok && res.data) {
      const savedName = customerName;
      setStoreCustomerId(res.data.customerId);
      resetCustomerForm();
      await refreshAll();
      router.refresh();
      if (res.data.welcomeEmailSent) {
        notifyAction(`Cliente / Dono '${savedName}' cadastrado e e-mail enviado via SMTP!`);
      } else if (res.data.welcomeEmailError) {
        notifyAction(`Cliente '${savedName}' cadastrado! Porém o SMTP falhou: ${res.data.welcomeEmailError}`, "error");
      } else {
        notifyAction(`Cliente / Dono '${savedName}' cadastrado (e-mail salvo na Caixa de Saída).`);
      }
    } else {
      await refreshAll();
      notifyAction(res.errorMessage || "Erro ao cadastrar cliente.", "error");
    }
    });
  }

  function handleDeleteCustomer(c: CustomerRow) {
    setConfirmDialog({
      title: "Excluir Cliente / Dono",
      message: `Deseja realmente excluir o cliente "${c.customerName}"?`,
      confirmLabel: "Excluir Cliente",
      onConfirm: async () => {
        const session = loadSession();
        if (!session) return;
        const res = await apiFetch(`/api/v1/master/customers/${c.id}`, { method: "DELETE" }, session.accessToken);
        if (res.ok) {
          if (editingCustomerId === c.id) resetCustomerForm();
          await refreshAll();
          router.refresh();
          notifyAction(`Cliente / Dono '${c.customerName}' excluído!`);
        } else {
          notifyAction(res.errorMessage || "Erro ao excluir cliente.", "error");
        }
      }
    });
  }

  // --- Ações Planos & Módulos ---
  function mapBillingCycleToStr(val?: string | number) {
    if (val === 3 || String(val).toLowerCase() === "semiannual") return "3";
    if (val === 4 || String(val).toLowerCase() === "annual") return "4";
    if (val === 2 || String(val).toLowerCase() === "quarterly") return "2";
    return "1";
  }

  function startEditPlan(p: PlanItem) {
    setEditingPlanId(p.id);
    setPlanCode(p.code);
    setPlanName(p.name);
    setPlanPrice(String(p.price));
    setPlanBillingCycle(mapBillingCycleToStr(p.billingCycle));
    setPlanTrialDays(String(p.trialDays ?? 7));
    setPlanActive(p.isActive);
    setIsUnlimited(p.unlimitedEstablishments);
    setMaxStores(String(p.maxEstablishments ?? 1));
    setSelectedModules(p.modules);
    changeActiveTab("plans");
  }

  function resetPlanForm() {
    setEditingPlanId(null);
    setPlanCode("");
    setPlanName("");
    setPlanPrice("299.90");
    setPlanBillingCycle("1");
    setPlanTrialDays("7");
    setPlanActive(true);
    setIsUnlimited(true);
    setMaxStores("1");
    setSelectedModules(ALL_MODULES.map((m) => m.code));
  }

  async function handleSubmitPlan(e: React.FormEvent) {
    e.preventDefault();
    await withSubmitLock(async () => {
    const session = loadSession();
    if (!session) return;

    const cleanPlanCode = planCode.trim().toLowerCase();
    const cleanPlanName = planName.trim().toLowerCase();
    const dupPlan = plans.find((p) =>
      editingPlanId
        ? p.id !== editingPlanId && p.name.trim().toLowerCase() === cleanPlanName
        : p.code.toLowerCase() === cleanPlanCode || p.name.trim().toLowerCase() === cleanPlanName
    );
    if (dupPlan) {
      notifyAction(
        `O plano '${dupPlan.name}' já existe. Exclua-o antes de criar novamente.`,
        "error"
      );
      return;
    }

    const payload = {
      code: planCode,
      name: planName,
      priceAmount: Number(planPrice),
      billingCycle: Number(planBillingCycle) || 1,
      trialDays: Math.max(0, Number(planTrialDays) || 0),
      isUnlimited,
      maxEstablishments: isUnlimited ? null : Number(maxStores),
      enabledModules: selectedModules,
      isActive: planActive
    };

    const res = await apiFetch(
      editingPlanId ? `/api/v1/master/plans/${editingPlanId}` : "/api/v1/master/plans",
      { method: editingPlanId ? "PUT" : "POST", body: JSON.stringify(payload) },
      session.accessToken
    );

    if (res.ok) {
      const savedName = planName;
      const wasEdit = Boolean(editingPlanId);
      resetPlanForm();
      await refreshAll();
      router.refresh();
      notifyAction(wasEdit ? `Plano '${savedName}' atualizado!` : `Plano '${savedName}' criado!`);
    } else {
      notifyAction(res.errorMessage || "Erro ao salvar plano.", "error");
    }
    });
  }

  function handleDeletePlan(p: PlanItem) {
    setConfirmDialog({
      title: "Excluir Plano Comercial",
      message: `Excluir o plano "${p.name}"?`,
      confirmLabel: "Excluir Plano",
      onConfirm: async () => {
        const session = loadSession();
        if (!session) return;
        const res = await apiFetch(`/api/v1/master/plans/${p.id}`, { method: "DELETE" }, session.accessToken);
        if (res.ok) {
          if (editingPlanId === p.id) resetPlanForm();
          await refreshAll();
          router.refresh();
          notifyAction(`Plano '${p.name}' excluído!`);
        } else {
          notifyAction(res.errorMessage || "Erro ao excluir plano.", "error");
        }
      }
    });
  }

  async function handleRunDelinquencySweep() {
    const session = loadSession();
    if (!session || session.scope !== "Saas") return;
    setSweepingBilling(true);
    const res = await apiFetch<{
      newlyOverdueInvoices: number;
      warningsSentToday?: number;
      suspendedSubscriptions: number;
      suspendedStores: number;
    }>(
      "/api/v1/master/billing/sweep-delinquency?gracePeriodDays=2&onlyDelinquent=true",
      { method: "POST" },
      session.accessToken
    );
    setSweepingBilling(false);
    if (res.ok && res.data) {
      await refreshAll();
      router.refresh();
      notifyAction(
        `Varredura de inadimplentes concluída: ${res.data.warningsSentToday ?? 0} aviso(s), ${res.data.suspendedSubscriptions} assinatura(s) e ${res.data.suspendedStores} loja(s) inadimplente(s) bloqueada(s).`
      );
    } else {
      notifyAction(res.errorMessage || "Erro ao verificar vencimentos e inadimplência.", "error");
    }
  }

  async function handleConfirmCustomerPaid(c: CustomerRow) {
    const session = loadSession();
    if (!session || session.scope !== "Saas") return;
    const res = await apiFetch<{ nextDueDateUtc?: string }>(
      `/api/v1/master/customers/${c.id}/confirm-paid`,
      { method: "POST", body: JSON.stringify({ paymentMethod: "Confirmação Financeira Master" }) },
      session.accessToken
    );
    if (res.ok) {
      await refreshAll();
      notifyAction(`Pagamento confirmado para '${c.customerName}'! Assinatura e lojas em dia.`);
    } else {
      notifyAction(res.errorMessage || "Erro ao confirmar pagamento.", "error");
    }
  }

  async function handleRenewCustomerTrial(c: CustomerRow) {
    const session = loadSession();
    if (!session || session.scope !== "Saas") return;
    const res = await apiFetch(
      `/api/v1/master/customers/${c.id}/renew-trial`,
      { method: "POST", body: JSON.stringify({ extraDays: 7 }) },
      session.accessToken
    );
    if (res.ok) {
      await refreshAll();
      notifyAction(`Free Teste de '${c.customerName}' renovado por +7 dias pelo Administrador Master!`);
    } else {
      notifyAction(res.errorMessage || "Erro ao renovar teste gratuito.", "error");
    }
  }

  async function handleSaveCustomerDueDate(customerId: string) {
    const session = loadSession();
    if (!session || session.scope !== "Saas" || !dueDateInput) return;
    const iso = new Date(`${dueDateInput}T12:00:00Z`).toISOString();
    const res = await apiFetch(
      `/api/v1/master/customers/${customerId}/due-date`,
      { method: "PUT", body: JSON.stringify({ dueDateUtc: iso }) },
      session.accessToken
    );
    if (res.ok) {
      setEditingDueCustomerId(null);
      await refreshAll();
      notifyAction("Data de vencimento atualizada!");
    } else {
      notifyAction(res.errorMessage || "Erro ao alterar vencimento.", "error");
    }
  }

  return (
    <PitakoBrandShell
      title="Painel Master PITAKO · Lojas, Modalidades, Clientes e Planos"
      subtitle="Gerencie criação, edição e exclusão completa de Lojas, Modalidades, Clientes/Donos e Planos/Módulos."
      showMasterLogoff
      masterNotifications={{
        unreadCount: bellNotifications.unreadCount,
        items: bellNotifications.items,
        onSelectNotification: handleSelectBellNotification,
        onMarkAllRead: handleMarkAllNotificationsRead
      }}
    >
      <div
        data-testid="master-kpi-period-bar"
        className="mb-3 rounded-xl border border-zinc-800 bg-zinc-900/80 px-3.5 py-2.5"
      >
        <div className="flex flex-wrap items-center gap-1.5">
          <span className="mr-1 inline-flex items-center gap-1 whitespace-nowrap text-[11px] font-bold uppercase text-zinc-400">
            <Calendar className={`h-3.5 w-3.5 transition-colors ${loadingIndicators ? "animate-pulse text-amber-400" : "text-red-400"}`} />{" "}
            Período dos Indicadores:
          </span>
          {KPI_PERIOD_OPTIONS.map((opt) => (
            <button
              key={opt.key}
              type="button"
              data-testid={`kpi-period-btn-${opt.key}`}
              onClick={() => setKpiPeriodPreset(opt.key)}
              className={`whitespace-nowrap rounded-lg border px-2.5 py-1 text-xs font-semibold transition-colors ${
                kpiPeriodPreset === opt.key
                  ? "border-red-600 bg-red-600 text-white"
                  : "border-zinc-800 bg-zinc-950 text-zinc-300 hover:bg-zinc-800"
              }`}
            >
              {opt.label}
            </button>
          ))}
        </div>
        {kpiPeriodPreset === "custom" && (
          <div
            data-testid="kpi-custom-date-range"
            className="mt-2.5 flex flex-wrap items-center gap-2 border-t border-zinc-800/80 pt-2.5"
          >
            <input
              type="date"
              aria-label="Data inicial dos indicadores"
              value={kpiCustomStart}
              onChange={(e) => setKpiCustomStart(e.target.value)}
              className="rounded-lg border border-zinc-700 bg-zinc-950 px-2.5 py-1 text-xs text-white"
            />
            <span className="text-xs text-zinc-400">até</span>
            <input
              type="date"
              aria-label="Data final dos indicadores"
              value={kpiCustomEnd}
              onChange={(e) => setKpiCustomEnd(e.target.value)}
              className="rounded-lg border border-zinc-700 bg-zinc-950 px-2.5 py-1 text-xs text-white"
            />
          </div>
        )}
      </div>

      {indicators ? (
        <div
          data-testid="master-kpi-cards-grid"
          className="mb-6 grid gap-3 sm:grid-cols-2 lg:grid-cols-5"
        >
          <div className="flex min-h-[104px] items-center gap-3 rounded-xl border border-zinc-800 bg-zinc-900 p-4">
            <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-xl bg-red-600/15 text-red-400">
              <Store className="h-5 w-5" />
            </div>
            <div className="min-w-0">
              <p className="text-[11px] font-semibold uppercase text-zinc-400">Lojas / Clientes</p>
              <p className="mt-0.5 text-xl font-extrabold tabular-nums text-white">
                {indicators.totalEstablishments ?? overview.establishments.length} lojas · {indicators.totalCustomers} clientes
              </p>
            </div>
          </div>
          <div className="flex min-h-[104px] items-center gap-3 rounded-xl border border-zinc-800 bg-zinc-900 p-4">
            <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-xl bg-emerald-500/15 text-emerald-400">
              <CheckCircle2 className="h-5 w-5" />
            </div>
            <div className="min-w-0">
              <p className="text-[11px] font-semibold uppercase text-zinc-400">Assinaturas Ativas / Trial</p>
              <p className="mt-0.5 text-xl font-extrabold tabular-nums text-emerald-400">
                {indicators.activeSubscriptions} ativas · {indicators.trialingSubscriptions} trial
              </p>
            </div>
          </div>
          <div className="flex min-h-[104px] items-center gap-3 rounded-xl border border-zinc-800 bg-zinc-900 p-4">
            <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-xl bg-red-600/15 text-red-400">
              <DollarSign className="h-5 w-5" />
            </div>
            <div className="min-w-0">
              <p className="text-[11px] font-semibold uppercase text-zinc-400">MRR Estimado</p>
              <p className="mt-0.5 font-mono text-xl font-extrabold tabular-nums text-white">
                R$ {indicators.monthlyRecurringRevenueEstimate.toFixed(2)}
              </p>
              <p className="mt-0.5 whitespace-nowrap text-[11px] tabular-nums text-emerald-400">
                {kpiPeriodPreset === "all" ? "Recebido (total)" : "Recebido"}: R$ {indicators.paidRevenueTotal.toFixed(2)}
              </p>
            </div>
          </div>
          <div className="flex min-h-[104px] items-center gap-3 rounded-xl border border-zinc-800 bg-zinc-900 p-4">
            <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-xl bg-rose-500/15 text-rose-400">
              <AlertTriangle className="h-5 w-5" />
            </div>
            <div className="min-w-0">
              <p className="text-[11px] font-semibold uppercase text-zinc-400">Inadimplência / Suspensas</p>
              <p className="mt-0.5 text-xl font-extrabold tabular-nums text-rose-400">
                {indicators.pastDueSubscriptions} atraso · {indicators.suspendedSubscriptions} susp.
              </p>
            </div>
          </div>
          <div className="flex min-h-[104px] items-center justify-between rounded-xl border border-zinc-800 bg-zinc-900 p-4">
            <button
              type="button"
              disabled={sweepingBilling}
              onClick={() => void handleRunDelinquencySweep()}
              className="w-full rounded-lg bg-amber-500 px-3 py-2 text-xs font-extrabold text-zinc-950 hover:bg-amber-400 disabled:opacity-50"
            >
              {sweepingBilling ? "Verificando..." : "Bloquear Inadimplentes"}
            </button>
          </div>
        </div>
      ) : (
        <div className="mb-6 grid gap-3 sm:grid-cols-2 lg:grid-cols-5">
          {[0, 1, 2, 3, 4].map((idx) => (
            <div key={idx} className="h-[104px] animate-pulse rounded-xl border border-zinc-800 bg-zinc-900/70" />
          ))}
        </div>
      )}
      {feedback && (
        <div
          className={`mb-6 flex flex-wrap items-center justify-between gap-3 rounded-xl border p-4 text-sm font-medium ${
            quickToast?.kind === "error"
              ? "border-rose-500/60 bg-rose-950/60 text-rose-100"
              : "border-emerald-500/60 bg-emerald-950/60 text-emerald-100"
          }`}
        >
          <span>{feedback}</span>
          {portalCreatedSlug && (
            <div className="flex flex-wrap gap-2">
              <Link
                href={`/portal/${portalCreatedSlug}`}
                className="rounded-lg bg-amber-500 px-3 py-1.5 text-xs font-semibold text-zinc-950 hover:bg-amber-400"
              >
                Abrir Portal (/portal/{portalCreatedSlug})
              </Link>
              <button
                type="button"
                onClick={() => copyPortalLink(portalCreatedSlug)}
                className="rounded-lg border border-amber-400/60 px-3 py-1.5 text-xs font-semibold text-amber-100 hover:bg-amber-900/60"
              >
                Copiar Link
              </button>
            </div>
          )}
        </div>
      )}

      <div className="mb-6 flex flex-wrap gap-2">
        {[
          { key: "stores", label: "1. Lojas", moduleCode: "tenants", icon: <Store className="h-4 w-4" /> },
          { key: "segments", label: "2. Modalidades", moduleCode: "tenants", icon: <LayoutGrid className="h-4 w-4" /> },
          { key: "customers", label: "3. Clientes / Donos", moduleCode: "finance", icon: <Users className="h-4 w-4" /> },
          { key: "plans", label: "4. Planos | Módulos", moduleCode: "finance", icon: <Star className="h-4 w-4" /> },
          { key: "emails", label: "5. E-mail | IA Global", moduleCode: "whatsapp", icon: <Mail className="h-4 w-4" /> },
          { key: "users", label: "6. Usuários | Permissões SaaS", moduleCode: "security", icon: <UserCog className="h-4 w-4" /> },
          { key: "billing", label: "7. Faturas | Cobranças", moduleCode: "finance", icon: <CreditCard className="h-4 w-4" /> },
          { key: "tickets", label: "8. Chamados", moduleCode: "tenants", icon: <Headphones className="h-4 w-4" /> },
          { key: "saas_finance", label: "9. Financeiro SaaS", moduleCode: "finance", icon: <Wallet className="h-4 w-4" /> },
          { key: "bi", label: "10. BI | Relatórios", moduleCode: "reports", icon: <BarChart3 className="h-4 w-4" /> },
          { key: "audit", label: "11. Auditoria | LGPD", moduleCode: "security", icon: <ShieldAlert className="h-4 w-4" /> }
        ]
          .filter((t) => !saasAllowedModules || saasAllowedModules.includes("master_panel") || saasAllowedModules.includes(t.moduleCode))
          .map((t) => (
          <button
            key={t.key}
            type="button"
            onClick={() => changeActiveTab(t.key as typeof activeTab)}
            className={`inline-flex items-center gap-2 rounded-lg px-4 py-2 text-sm font-semibold transition ${
              activeTab === t.key ? "bg-red-600 text-white" : "bg-zinc-900 text-zinc-300 hover:bg-zinc-800"
            }`}
          >
            {t.icon}
            <span>{t.label}</span>
          </button>
        ))}
      </div>

      {activeTab === "stores" && (
        <div className="grid gap-8 lg:grid-cols-3">
          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5 lg:col-span-2">
            <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
              <h2 className="inline-flex items-center gap-2 text-lg font-semibold text-white">
                <Store className="h-5 w-5 text-red-400" />
                <span>Lojas Cadastradas</span>
              </h2>
              <span className="text-xs text-zinc-400">
                {loadingStores ? "Atualizando..." : `${storesTotalCount} loja(s) encontrada(s)`}
              </span>
            </div>

            <div className="mb-4 grid gap-2 sm:grid-cols-2 lg:grid-cols-5">
              <div className="relative lg:col-span-2">
                <Search className="pointer-events-none absolute left-3 top-2.5 h-4 w-4 text-zinc-500" />
                <input
                  value={storesSearch}
                  onChange={(e) => {
                    setStoresPage(1);
                    setStoresSearch(e.target.value);
                  }}
                  placeholder="Buscar por nome, slug ou CNPJ..."
                  className="w-full rounded-lg border border-zinc-700 bg-zinc-950 py-2 pl-9 pr-3 text-xs text-white placeholder:text-zinc-500 focus:border-red-500 focus:outline-none"
                />
              </div>
              <select
                value={storesSegmentFilter}
                onChange={(e) => {
                  setStoresPage(1);
                  setStoresSegmentFilter(e.target.value);
                }}
                className="rounded-lg border border-zinc-700 bg-zinc-950 px-2.5 py-2 text-xs text-white"
              >
                <option value="">Todas modalidades</option>
                {overview.segments.map((seg) => (
                  <option key={seg.code} value={seg.code}>
                    {seg.displayName}
                  </option>
                ))}
              </select>
              <select
                value={storesStatusFilter}
                onChange={(e) => {
                  setStoresPage(1);
                  setStoresStatusFilter(e.target.value);
                }}
                className="rounded-lg border border-zinc-700 bg-zinc-950 px-2.5 py-2 text-xs text-white"
              >
                <option value="">Todos status</option>
                <option value="Active">Ativa</option>
                <option value="Trial">Trial</option>
                <option value="Suspended">Suspensa</option>
                <option value="Cancelled">Cancelada</option>
              </select>
              <select
                value={storesAiFilter}
                onChange={(e) => {
                  setStoresPage(1);
                  setStoresAiFilter(e.target.value);
                }}
                className="rounded-lg border border-zinc-700 bg-zinc-950 px-2.5 py-2 text-xs text-white"
              >
                <option value="">Toda IA</option>
                <option value="global">IA Global</option>
                <option value="custom">IA Própria</option>
              </select>
            </div>

            <div className="space-y-3">
              {pagedStores.length === 0 ? (
                <div className="rounded-xl border border-dashed border-zinc-800 bg-zinc-950 p-6 text-center text-xs text-zinc-400">
                  {loadingStores ? "Carregando lojas..." : "Nenhuma loja encontrada com os filtros atuais."}
                </div>
              ) : (
                pagedStores.map((est) => {
                  const logoSrc = resolveMediaUrl(est.logoUrl);
                  const initials = est.tradeName
                    .split(/\s+/)
                    .filter(Boolean)
                    .slice(0, 2)
                    .map((w) => w[0]?.toUpperCase() || "")
                    .join("") || "PT";
                  const statusTone =
                    est.status === "Active"
                      ? "text-emerald-400"
                      : est.status === "Trial"
                        ? "text-amber-400"
                        : "text-rose-400";
                  const statusLabel =
                    est.status === "Active"
                      ? "Ativa"
                      : est.status === "Trial"
                        ? "Trial"
                        : est.status === "Suspended"
                          ? "Suspensa"
                          : est.status;

                  return (
                    <div key={est.id} className="rounded-xl border border-zinc-800 bg-zinc-950 p-4">
                      <div className="flex flex-wrap items-center justify-between gap-3">
                        <div className="flex items-start gap-3">
                          {logoSrc ? (
                            <img
                              src={logoSrc}
                              alt={`Logo ${est.tradeName}`}
                              className="h-12 w-12 shrink-0 rounded-xl border border-zinc-700 bg-zinc-900 object-cover"
                            />
                          ) : (
                            <div
                              style={{ backgroundColor: est.primaryColorHex || "#E11D48" }}
                              className="flex h-12 w-12 shrink-0 items-center justify-center rounded-xl border border-zinc-700 text-xs font-black tracking-tight text-white"
                            >
                              {initials}
                            </div>
                          )}
                          <div>
                            <p className="text-base font-bold text-white">{est.tradeName}</p>
                            <p className="text-xs text-zinc-400">
                              Modalidade: <strong className="uppercase text-red-400">{est.segmentCode}</strong> · Slug:{" "}
                              <code>{est.slug}</code> · CNPJ: {est.cnpj} · Status:{" "}
                              <strong className={statusTone}>{statusLabel}</strong>
                              {est.customerName ? <> · Dono: <span className="text-zinc-200">{est.customerName}</span></> : null}
                            </p>
                            <p className="mt-1 text-xs text-zinc-400">
                              Portal do Cliente (Login da Loja):{" "}
                              <Link href={`/portal/${est.slug}`} className="font-mono text-sky-400 hover:underline">
                                /portal/{est.slug}
                              </Link>
                              {" · "}
                              <span
                                className={`inline-block rounded-full px-2 py-0.5 text-[10px] font-bold ${
                                  est.hasCustomAiKey
                                    ? "bg-violet-500/20 text-violet-300"
                                    : "bg-emerald-500/15 text-emerald-300"
                                }`}
                              >
                                {est.hasCustomAiKey ? "IA Própria (Loja)" : "IA Global (Plataforma)"}
                              </span>
                            </p>
                          </div>
                        </div>
                        <div className="flex flex-wrap gap-2">
                          <Link
                            href={`/portal/${est.slug}`}
                            className="inline-flex items-center gap-1 rounded-lg bg-sky-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-sky-700"
                          >
                            <span>Abrir Portal</span>
                            <ExternalLink className="h-3.5 w-3.5" />
                          </Link>
                          <button
                            type="button"
                            onClick={() => copyPortalLink(est.slug)}
                            className="inline-flex items-center gap-1 rounded-lg border border-sky-500/50 px-3 py-1.5 text-xs font-semibold text-sky-300 hover:bg-sky-950"
                          >
                            <span>Copiar Link Portal</span>
                            <Copy className="h-3.5 w-3.5" />
                          </button>
                          <Link
                            href={`/loja/${est.slug}`}
                            className="inline-flex items-center gap-1 rounded-lg bg-emerald-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-emerald-700"
                          >
                            <span>Abrir Cardápio</span>
                            <Utensils className="h-3.5 w-3.5" />
                          </Link>
                          <button
                            type="button"
                            onClick={() => setManagingUsersStore(est)}
                            className="inline-flex items-center gap-1 rounded-lg bg-amber-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-amber-700"
                          >
                            <span>Usuários | Permissões</span>
                            <Users className="h-3.5 w-3.5" />
                          </button>
                          <button
                            type="button"
                            onClick={() => startEditStore(est)}
                            className="inline-flex items-center gap-1 rounded-lg border border-zinc-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-zinc-800"
                          >
                            <span>Editar</span>
                            <Pencil className="h-3.5 w-3.5" />
                          </button>
                          <button
                            type="button"
                            onClick={() => handleDeleteStore(est)}
                            className="inline-flex items-center gap-1 rounded-lg bg-rose-700 px-3 py-1.5 text-xs font-semibold text-white hover:bg-rose-800"
                          >
                            <span>Excluir</span>
                            <Trash2 className="h-3.5 w-3.5" />
                          </button>
                        </div>
                      </div>
                    </div>
                  );
                })
              )}
            </div>

            <div className="mt-4 flex flex-wrap items-center justify-between gap-3 border-t border-zinc-800 pt-3 text-xs text-zinc-400">
              <div className="flex items-center gap-2">
                <span>
                  Página <strong className="text-white">{storesPage}</strong> de <strong className="text-white">{storesTotalPages}</strong>
                </span>
                <select
                  value={storesPageSize}
                  onChange={(e) => {
                    setStoresPage(1);
                    setStoresPageSize(Number(e.target.value));
                  }}
                  className="rounded border border-zinc-700 bg-zinc-950 px-2 py-1 text-xs text-white"
                >
                  <option value={10}>10 / página</option>
                  <option value={20}>20 / página</option>
                  <option value={50}>50 / página</option>
                </select>
              </div>
              <div className="flex items-center gap-2">
                <button
                  type="button"
                  disabled={storesPage <= 1 || loadingStores}
                  onClick={() => setStoresPage((p) => Math.max(1, p - 1))}
                  className="inline-flex items-center gap-1 rounded-lg border border-zinc-700 px-2.5 py-1 text-xs font-semibold text-zinc-200 hover:bg-zinc-800 disabled:opacity-40"
                >
                  <ChevronLeft className="h-3.5 w-3.5" />
                  <span>Anterior</span>
                </button>
                <button
                  type="button"
                  disabled={storesPage >= storesTotalPages || loadingStores}
                  onClick={() => setStoresPage((p) => Math.min(storesTotalPages, p + 1))}
                  className="inline-flex items-center gap-1 rounded-lg border border-zinc-700 px-2.5 py-1 text-xs font-semibold text-zinc-200 hover:bg-zinc-800 disabled:opacity-40"
                >
                  <span>Próxima</span>
                  <ChevronRight className="h-3.5 w-3.5" />
                </button>
              </div>
            </div>
          </section>

          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
            <div className="mb-3 flex items-center justify-between">
              <h2 className="inline-flex items-center gap-2 text-lg font-semibold text-white">
                <PlusCircle className="h-5 w-5 text-red-500" />
                <span>{editingStoreId ? "Editar Loja" : "Criar Nova Loja"}</span>
              </h2>
              {editingStoreId && (
                <button type="button" onClick={resetStoreForm} className="text-xs text-zinc-400 underline">
                  Cancelar edição
                </button>
              )}
            </div>
            <form onSubmit={handleSubmitStore} className="space-y-3 text-sm">
              {!editingStoreId && (
                <div>
                  <label className="mb-1 block text-xs text-zinc-400">Cliente Dono da Loja</label>
                  <select
                    value={storeCustomerId}
                    onChange={(e) => setStoreCustomerId(e.target.value)}
                    required
                    className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                  >
                    {overview.customers.map((c) => (
                      <option key={c.id} value={c.id}>
                        {c.customerName} ({c.planName})
                      </option>
                    ))}
                  </select>
                </div>
              )}
              <div>
                <label className="mb-1 block text-xs text-zinc-400">Modalidade / Segmento</label>
                <select
                  value={storeSegment}
                  onChange={(e) => setStoreSegment(e.target.value)}
                  className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                >
                  {overview.segments.map((seg) => (
                    <option key={seg.code} value={seg.code}>
                      {seg.displayName}
                    </option>
                  ))}
                </select>
              </div>
              <input value={storeTradeName} onChange={(e) => setStoreTradeName(e.target.value)} required placeholder="Nome Fantasia" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <input value={storeLegalName} onChange={(e) => setStoreLegalName(e.target.value)} required placeholder="Razão Social" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <input value={storeSlug} onChange={(e) => setStoreSlug(e.target.value)} required placeholder="Slug da URL (ex: bela-massa)" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <input value={storeCnpj} onChange={(e) => setStoreCnpj(e.target.value)} required placeholder="CNPJ (14 dígitos)" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />

              {editingStoreId && (
                <select value={storeStatus} onChange={(e) => setStoreStatus(e.target.value)} className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white">
                  <option value="2">Ativa</option>
                  <option value="1">Trial</option>
                  <option value="3">Suspensa</option>
                </select>
              )}

              <div className="border-t border-zinc-800 pt-3">
                <p className="mb-2 text-xs font-semibold text-zinc-300">
                  {editingStoreId
                    ? "Adicionar Novo Usuário / Admin na Loja (opcional)"
                    : "Login Inicial do Usuário da Loja (usará no Portal da Loja)"}
                </p>
                <input value={storeAdminName} onChange={(e) => setStoreAdminName(e.target.value)} placeholder="Nome do Administrador / Usuário" className="mb-2 w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
                <input type="email" value={storeAdminEmail} onChange={(e) => setStoreAdminEmail(e.target.value)} required={!editingStoreId} placeholder="E-mail de acesso" className="mb-2 w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
                <input type="text" value={storeAdminPassword} onChange={(e) => setStoreAdminPassword(e.target.value)} required={!editingStoreId} placeholder="Senha forte (ex: Loja@12345)" className="mb-2 w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
                <select
                  value={storeAdminRole}
                  onChange={(e) => {
                    setStoreAdminRole(e.target.value);
                    setStoreAdminModules(getStoreRoleDefaultModules(Number(e.target.value)));
                  }}
                  className="mb-2 w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-xs text-white"
                >
                  {STORE_ROLES.map((r) => (
                    <option key={r.code} value={String(r.code)}>
                      {r.label}
                    </option>
                  ))}
                </select>
                <button
                  type="button"
                  onClick={() => setShowStoreAdminPerms((prev) => !prev)}
                  className="text-xs font-semibold text-red-400 underline"
                >
                  {showStoreAdminPerms ? "Ocultar escolha de permissões" : `Escolher permissões (${storeAdminModules.length} módulos)`}
                </button>
                {showStoreAdminPerms && (
                  <div className="mt-2 max-h-48 space-y-1 overflow-y-auto rounded-lg border border-zinc-800 bg-zinc-950 p-2.5 text-[11px]">
                    {STORE_PERMISSION_MODULES.map((m) => (
                      <label key={m.code} className="flex items-start gap-2 rounded bg-zinc-900 px-2 py-1 text-zinc-200">
                        <input
                          type="checkbox"
                          checked={storeAdminModules.includes(m.code)}
                          onChange={() =>
                            setStoreAdminModules((prev) =>
                              prev.includes(m.code) ? prev.filter((c) => c !== m.code) : [...prev, m.code]
                            )
                          }
                          className="mt-0.5"
                        />
                        <span>{m.label}</span>
                      </label>
                    ))}
                  </div>
                )}
              </div>

              <div className="rounded-lg border border-zinc-800 bg-zinc-950 p-3 text-xs">
                <p className="mb-1.5 font-semibold text-zinc-200">
                  IA da Loja (Gemini / ChatGPT · Bot WhatsApp)
                </p>
                <p className="mb-2 text-[11px] text-zinc-400">
                  Por padrão todas as lojas usam a IA Global configurada na aba &quot;5. E-mail | IA Global&quot;. Você pode opcionalmente definir uma chave exclusiva só para esta loja:
                </p>
                <select
                  value={storeAiMode}
                  onChange={(e) => setStoreAiMode(e.target.value as "global" | "custom")}
                  className="mb-2 w-full rounded-lg border border-zinc-700 bg-zinc-900 px-2.5 py-1.5 text-white"
                >
                  <option value="global">Usar IA Global da Plataforma (padrão)</option>
                  <option value="custom">Usar chave IA própria desta loja (Gemini / ChatGPT)</option>
                </select>
                {storeAiMode === "custom" && (
                  <input
                    type="password"
                    autoComplete="off"
                    value={storeAiApiKey}
                    onChange={(e) => setStoreAiApiKey(e.target.value)}
                    placeholder={
                      editingStoreId
                        ? "Nova chave AIza... / sk-... (vazio mantém a atual)"
                        : "Cole AIza... (Gemini) ou sk-... (OpenAI)"
                    }
                    className="w-full rounded-lg border border-zinc-700 bg-zinc-900 px-2.5 py-1.5 text-white"
                  />
                )}
              </div>

              <button type="submit" disabled={submittingForm} className="w-full rounded-lg bg-red-600 py-2.5 font-semibold text-white hover:bg-red-700 disabled:opacity-50">
                {submittingForm ? "Processando..." : editingStoreId ? "Salvar Alterações da Loja" : "Criar Loja e Liberar Acesso"}
              </button>
            </form>
          </section>
        </div>
      )}

      {activeTab === "segments" && (
        <div className="grid gap-8 lg:grid-cols-3">
          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5 lg:col-span-2">
            <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
              <div>
                <h2 className="text-lg font-semibold text-white">Modalidades / Segmentos Disponíveis</h2>
                <p className="text-xs text-zinc-400">
                  {loadingSegments
                    ? "Atualizando..."
                    : `${segmentsTotalCount} modalidade(s) disponível(is) para novas lojas e edições.`}
                </p>
              </div>
              <button
                type="button"
                onClick={startNewSegment}
                className="rounded-lg bg-red-600 px-3.5 py-2 text-xs font-bold text-white shadow-sm hover:bg-red-700"
              >
                + Nova Modalidade
              </button>
            </div>
            <div className="mb-4 flex flex-wrap items-center gap-2">
              <div className="relative flex-1 min-w-[220px]">
                <Search className="pointer-events-none absolute left-3 top-2.5 h-4 w-4 text-zinc-500" />
                <input
                  value={segmentsSearch}
                  onChange={(e) => {
                    setSegmentsPage(1);
                    setSegmentsSearch(e.target.value);
                  }}
                  placeholder="Buscar modalidade por nome ou slug..."
                  className="w-full rounded-lg border border-zinc-700 bg-zinc-950 py-2 pl-9 pr-3 text-xs text-white placeholder:text-zinc-500 focus:border-red-500 focus:outline-none"
                />
              </div>
              <select
                aria-label="Itens por página de modalidades"
                value={segmentsPageSize}
                onChange={(e) => {
                  setSegmentsPage(1);
                  setSegmentsPageSize(Number(e.target.value));
                }}
                className="rounded-lg border border-zinc-700 bg-zinc-950 px-2.5 py-2 text-xs text-white"
              >
                <option value={10}>10 / página</option>
                <option value={20}>20 / página</option>
                <option value={50}>50 / página</option>
              </select>
            </div>
            <div className="space-y-3">
              {pagedSegments.length === 0 ? (
                <div className="rounded-xl border border-dashed border-zinc-800 bg-zinc-950 p-6 text-center text-xs text-zinc-400">
                  {loadingSegments ? "Carregando modalidades..." : "Nenhuma modalidade encontrada com a busca atual."}
                </div>
              ) : (
                pagedSegments.map((seg) => (
                <div
                  key={seg.code}
                  className={`flex flex-wrap items-center justify-between gap-2 rounded-lg border p-4 transition-colors ${
                    editingSegCode === seg.code
                      ? "border-red-500 bg-zinc-900/90"
                      : "border-zinc-800 bg-zinc-950"
                  }`}
                >
                  <div>
                    <p className="font-bold text-white">{seg.displayName} <span className="text-xs font-normal text-zinc-400">({seg.code})</span></p>
                    <p className="text-xs text-zinc-400">
                      {[
                        seg.supportsAcaiBuilder ? "Montador Açaí" : null,
                        seg.supportsPizzaBuilder ? "Montador Pizza" : null,
                        seg.supportsBurgerBuilder ? "Montador Hambúrguer" : null,
                        seg.supportsSnackBuilder ? "Montador Lanche" : null,
                        seg.supportsWeightScale ? "Balança" : null,
                        seg.supportsTableService ? "Salão/Mesas" : null,
                        seg.supportsFractionalItems ? "Meia-a-Meia" : null
                      ]
                        .filter(Boolean)
                        .join(" · ") || "Cardápio Padrão"}
                    </p>
                  </div>
                  <div className="flex gap-2">
                    <button type="button" onClick={() => startEditSegment(seg)} className="rounded-lg border border-zinc-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-zinc-800">Editar</button>
                    <button type="button" onClick={() => handleDeleteSegment(seg)} className="rounded-lg bg-rose-700 px-3 py-1.5 text-xs font-semibold text-white hover:bg-rose-800">Remover</button>
                  </div>
                </div>
                ))
              )}
            </div>
            <div className="mt-4 flex flex-wrap items-center justify-between gap-3 border-t border-zinc-800 pt-3 text-xs text-zinc-400">
              <span>
                Página <strong className="text-white">{segmentsPage}</strong> de <strong className="text-white">{segmentsTotalPages}</strong> · Total: {segmentsTotalCount}
              </span>
              <div className="flex items-center gap-2">
                <button
                  type="button"
                  disabled={segmentsPage <= 1 || loadingSegments}
                  onClick={() => setSegmentsPage((p) => Math.max(1, p - 1))}
                  className="inline-flex items-center gap-1 rounded-lg border border-zinc-700 px-3 py-1.5 font-semibold text-zinc-200 hover:bg-zinc-800 disabled:opacity-40"
                >
                  <ChevronLeft className="h-3.5 w-3.5" /> Anterior
                </button>
                <button
                  type="button"
                  disabled={segmentsPage >= segmentsTotalPages || loadingSegments}
                  onClick={() => setSegmentsPage((p) => Math.min(segmentsTotalPages, p + 1))}
                  className="inline-flex items-center gap-1 rounded-lg border border-zinc-700 px-3 py-1.5 font-semibold text-zinc-200 hover:bg-zinc-800 disabled:opacity-40"
                >
                  Próxima <ChevronRight className="h-3.5 w-3.5" />
                </button>
              </div>
            </div>
          </section>

          <section className="order-first h-fit rounded-xl border border-zinc-800 bg-zinc-900 p-5 lg:order-last lg:sticky lg:top-4">
            <div className="mb-3 flex items-center justify-between">
              <h2 className="text-lg font-semibold text-white">{editingSegCode ? "Editar Modalidade" : "Nova Modalidade"}</h2>
              {editingSegCode && <button type="button" onClick={resetSegmentForm} className="text-xs text-zinc-400 underline">Cancelar</button>}
            </div>
            <form onSubmit={handleSubmitSegment} className="space-y-3 text-sm">
              <div>
                <label className="mb-1 block text-xs text-zinc-400">Nome da Modalidade</label>
                <input
                  ref={segNameInputRef}
                  value={segName}
                  onChange={(e) => {
                    const next = e.target.value;
                    setSegName(next);
                    if (!editingSegCode && !segCodeTouched) {
                      setSegCode(slugifySegmentCode(next));
                    }
                  }}
                  required
                  placeholder="Ex: Rotisseria, Marmitex, Sushi Bar..."
                  className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                />
              </div>
              <div>
                <label className="mb-1 block text-xs text-zinc-400">Código único (slug)</label>
                <input
                  value={segCode}
                  onChange={(e) => {
                    setSegCodeTouched(true);
                    setSegCode(e.target.value);
                  }}
                  disabled={!!editingSegCode}
                  required
                  placeholder="Ex: rotisseria, marmitex, sushi"
                  className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white disabled:opacity-50"
                />
              </div>
              <label className="flex items-center gap-2 text-xs text-zinc-200"><input type="checkbox" checked={segAcai} onChange={(e) => setSegAcai(e.target.checked)} /> Usa Montador de Açaí</label>
              <label className="flex items-center gap-2 text-xs text-zinc-200"><input type="checkbox" checked={segPizza} onChange={(e) => setSegPizza(e.target.checked)} /> Usa Montador de Pizza</label>
              <label className="flex items-center gap-2 text-xs text-zinc-200"><input type="checkbox" checked={segBurger} onChange={(e) => setSegBurger(e.target.checked)} /> Usa Montador de Hambúrguer</label>
              <label className="flex items-center gap-2 text-xs text-zinc-200"><input type="checkbox" checked={segSnack} onChange={(e) => setSegSnack(e.target.checked)} /> Usa Montador de Lanche</label>
              <label className="flex items-center gap-2 text-xs text-zinc-200"><input type="checkbox" checked={segWeight} onChange={(e) => setSegWeight(e.target.checked)} /> Usa Balança por Quilo</label>
              <label className="flex items-center gap-2 text-xs text-zinc-200"><input type="checkbox" checked={segTables} onChange={(e) => setSegTables(e.target.checked)} /> Usa Salão / Mesas</label>
              <label className="flex items-center gap-2 text-xs text-zinc-200"><input type="checkbox" checked={segFractional} onChange={(e) => setSegFractional(e.target.checked)} /> Permite Fracionado (Meia-a-Meia)</label>
              <button type="submit" disabled={submittingForm} className="w-full rounded-lg bg-red-600 py-2 font-semibold text-white hover:bg-red-700 disabled:opacity-50">
                {submittingForm ? "Processando..." : editingSegCode ? "Salvar Modalidade" : "Criar Modalidade"}
              </button>
            </form>
          </section>
        </div>
      )}

      {activeTab === "customers" && (
        <div className="grid gap-8 lg:grid-cols-3">
          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5 lg:col-span-2">
            <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
              <h2 className="inline-flex items-center gap-2 text-lg font-semibold text-white">
                <Users className="h-5 w-5 text-red-400" />
                <span>Clientes / Donos Contratantes</span>
              </h2>
              <span className="text-xs text-zinc-400">
                {loadingCustomers ? "Atualizando..." : `${customersTotalCount} cliente(s) encontrado(s)`}
              </span>
            </div>

            <div className="mb-4 grid gap-2 sm:grid-cols-2 lg:grid-cols-5">
              <div className="relative lg:col-span-2">
                <Search className="pointer-events-none absolute left-3 top-2.5 h-4 w-4 text-zinc-500" />
                <input
                  value={customersSearch}
                  onChange={(e) => {
                    setCustomersPage(1);
                    setCustomersSearch(e.target.value);
                  }}
                  placeholder="Buscar por nome, CPF/CNPJ ou e-mail..."
                  className="w-full rounded-lg border border-zinc-700 bg-zinc-950 py-2 pl-9 pr-3 text-xs text-white placeholder:text-zinc-500 focus:border-red-500 focus:outline-none"
                />
              </div>
              <select
                value={customersPlanFilter}
                onChange={(e) => {
                  setCustomersPage(1);
                  setCustomersPlanFilter(e.target.value);
                }}
                className="rounded-lg border border-zinc-700 bg-zinc-950 px-2.5 py-2 text-xs text-white"
              >
                <option value="">Todos os planos</option>
                {plans.map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.name}
                  </option>
                ))}
              </select>
              <select
                value={customersStatusFilter}
                onChange={(e) => {
                  setCustomersPage(1);
                  setCustomersStatusFilter(e.target.value);
                }}
                className="rounded-lg border border-zinc-700 bg-zinc-950 px-2.5 py-2 text-xs text-white"
              >
                <option value="">Todos status</option>
                <option value="Active">Ativo</option>
                <option value="Suspended">Suspenso</option>
                <option value="Cancelled">Cancelado</option>
              </select>
              <select
                value={customersDelinquencyFilter}
                onChange={(e) => {
                  setCustomersPage(1);
                  setCustomersDelinquencyFilter(e.target.value);
                }}
                className="rounded-lg border border-zinc-700 bg-zinc-950 px-2.5 py-2 text-xs text-white"
              >
                <option value="">Qualquer situação</option>
                <option value="ok">Em dia</option>
                <option value="trial">Free Teste</option>
                <option value="expiring">Vence em até 7d</option>
                <option value="delinquent">Inadimplente / Vencido</option>
                <option value="suspended">Bloqueado / Suspenso</option>
              </select>
            </div>

            <div className="space-y-3">
              {pagedCustomers.length === 0 ? (
                <div className="rounded-xl border border-dashed border-zinc-800 bg-zinc-950 p-6 text-center text-xs text-zinc-400">
                  {loadingCustomers ? "Carregando clientes..." : "Nenhum cliente encontrado com os filtros atuais."}
                </div>
              ) : (
                pagedCustomers.map((c) => {
                const dueStr = c.dueDateUtc ? new Date(c.dueDateUtc).toLocaleDateString("pt-BR") : "—";
                const days = c.daysUntilDue ?? 0;
                const badgeCls = c.isDelinquent
                  ? "bg-rose-500/20 text-rose-300 border-rose-500/40"
                  : days <= 7
                    ? "bg-amber-500/20 text-amber-300 border-amber-500/40"
                    : "bg-emerald-500/20 text-emerald-300 border-emerald-500/40";
                const badgeText =
                  c.subscriptionStatus === "Suspended"
                    ? "Bloqueado / Suspenso"
                    : c.isDelinquent
                      ? `Vencido há ${Math.abs(days)}d`
                      : c.isTrial
                        ? `Free Teste (${Math.max(0, days)}d restantes)`
                        : days <= 7
                          ? `Vence em ${Math.max(0, days)}d`
                          : "Pago / Em dia";

                return (
                <div key={c.id} className="space-y-2 rounded-lg border border-zinc-800 bg-zinc-950 p-4 text-sm">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <div>
                      <div className="flex flex-wrap items-center gap-2">
                        <p className="font-bold text-white">{c.customerName}</p>
                        <span className={`rounded-full border px-2.5 py-0.5 text-[10px] font-bold ${badgeCls}`}>
                          {badgeText}
                        </span>
                      </div>
                      <p className="text-xs text-zinc-400">
                        Doc: {c.document} · E-mail: {c.billingEmail} · Plano: <strong className="text-red-400">{c.planName}</strong> ({c.billingCycle || "Monthly"}) · Vencimento: <strong className="text-zinc-200">{dueStr}</strong>
                      </p>
                      {c.suspensionReason && (
                        <p className="mt-1 text-[11px] text-rose-400">Motivo bloqueio: {c.suspensionReason}</p>
                      )}
                    </div>
                    <div className="flex flex-wrap gap-1.5">
                      <button
                        type="button"
                        onClick={() => void handleConfirmCustomerPaid(c)}
                        className="rounded-lg bg-emerald-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-emerald-700"
                      >
                        Confirmar Pago | Renovar
                      </button>
                      {(c.isTrial || c.subscriptionStatus === "Suspended") && (
                        <button
                          type="button"
                          onClick={() => void handleRenewCustomerTrial(c)}
                          className="rounded-lg bg-amber-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-amber-700"
                        >
                          Renovar Teste (+7d)
                        </button>
                      )}
                      <button
                        type="button"
                        onClick={() => {
                          setEditingDueCustomerId(editingDueCustomerId === c.id ? null : c.id);
                          setDueDateInput(c.dueDateUtc ? c.dueDateUtc.slice(0, 10) : new Date().toISOString().slice(0, 10));
                        }}
                        className="rounded-lg border border-zinc-700 px-3 py-1.5 text-xs font-semibold text-zinc-200 hover:bg-zinc-800"
                      >
                        Vencimento
                      </button>
                      <button type="button" onClick={() => startEditCustomer(c)} className="rounded-lg border border-zinc-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-zinc-800">Editar</button>
                      <button type="button" onClick={() => handleDeleteCustomer(c)} className="rounded-lg bg-rose-700 px-3 py-1.5 text-xs font-semibold text-white hover:bg-rose-800">Excluir</button>
                    </div>
                  </div>
                  {editingDueCustomerId === c.id && (
                    <div className="flex flex-wrap items-center gap-2 border-t border-zinc-800 pt-2 text-xs">
                      <span className="text-zinc-400">Nova data de vencimento / fim de teste:</span>
                      <input
                        type="date"
                        value={dueDateInput}
                        onChange={(e) => setDueDateInput(e.target.value)}
                        className="rounded border border-zinc-700 bg-zinc-900 px-2.5 py-1 text-white"
                      />
                      <button
                        type="button"
                        onClick={() => void handleSaveCustomerDueDate(c.id)}
                        className="rounded bg-sky-600 px-3 py-1 font-bold text-white hover:bg-sky-700"
                      >
                        Salvar Data
                      </button>
                    </div>
                  )}
                </div>
                );
              })
              )}
            </div>

            <div className="mt-4 flex flex-wrap items-center justify-between gap-3 border-t border-zinc-800 pt-3 text-xs text-zinc-400">
              <div className="flex items-center gap-2">
                <span>
                  Página <strong className="text-white">{customersPage}</strong> de <strong className="text-white">{customersTotalPages}</strong>
                </span>
                <select
                  value={customersPageSize}
                  onChange={(e) => {
                    setCustomersPage(1);
                    setCustomersPageSize(Number(e.target.value));
                  }}
                  className="rounded border border-zinc-700 bg-zinc-950 px-2 py-1 text-xs text-white"
                >
                  <option value={10}>10 / página</option>
                  <option value={20}>20 / página</option>
                  <option value={50}>50 / página</option>
                </select>
              </div>
              <div className="flex items-center gap-2">
                <button
                  type="button"
                  disabled={customersPage <= 1 || loadingCustomers}
                  onClick={() => setCustomersPage((p) => Math.max(1, p - 1))}
                  className="inline-flex items-center gap-1 rounded-lg border border-zinc-700 px-2.5 py-1 text-xs font-semibold text-zinc-200 hover:bg-zinc-800 disabled:opacity-40"
                >
                  <ChevronLeft className="h-3.5 w-3.5" />
                  <span>Anterior</span>
                </button>
                <button
                  type="button"
                  disabled={customersPage >= customersTotalPages || loadingCustomers}
                  onClick={() => setCustomersPage((p) => Math.min(customersTotalPages, p + 1))}
                  className="inline-flex items-center gap-1 rounded-lg border border-zinc-700 px-2.5 py-1 text-xs font-semibold text-zinc-200 hover:bg-zinc-800 disabled:opacity-40"
                >
                  <span>Próxima</span>
                  <ChevronRight className="h-3.5 w-3.5" />
                </button>
              </div>
            </div>
          </section>

          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
            <div className="mb-3 flex items-center justify-between">
              <h2 className="text-lg font-semibold text-white">{editingCustomerId ? "Editar Cliente / Dono" : "Novo Cliente + Assinatura"}</h2>
              {editingCustomerId && <button type="button" onClick={resetCustomerForm} className="text-xs text-zinc-400 underline">Cancelar</button>}
            </div>
            <form onSubmit={handleSubmitCustomer} className="space-y-3 text-sm">
              <input value={customerName} onChange={(e) => setCustomerName(e.target.value)} required placeholder="Nome / Empresa Cliente" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <input value={customerDoc} onChange={(e) => setCustomerDoc(e.target.value)} required placeholder="CPF ou CNPJ" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <input type="email" value={customerEmail} onChange={(e) => setCustomerEmail(e.target.value)} required placeholder="E-mail" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <input value={customerPhone} onChange={(e) => setCustomerPhone(e.target.value)} placeholder="Telefone" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              {editingCustomerId && (
                <select value={customerStatus} onChange={(e) => setCustomerStatus(e.target.value)} className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white">
                  <option value="1">Ativo</option>
                  <option value="2">Suspenso</option>
                  <option value="3">Cancelado</option>
                </select>
              )}
              <div>
                <label className="mb-1 block text-xs text-zinc-400">Plano Contratado</label>
                <select value={customerPlanId} onChange={(e) => setCustomerPlanId(e.target.value)} required className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white">
                  {plans.map((p) => (
                    <option key={p.id} value={p.id}>{p.name} (R$ {p.price.toFixed(2)})</option>
                  ))}
                </select>
              </div>
              {!editingCustomerId && (
                <label className="flex items-center gap-2 text-xs text-zinc-200">
                  <input type="checkbox" checked={customerStartWithTrial} onChange={(e) => setCustomerStartWithTrial(e.target.checked)} />
                  Iniciar em Free Teste (7 dias liberado; bloqueia após vencer)
                </label>
              )}

              <button type="submit" disabled={submittingForm} className="w-full rounded-lg bg-red-600 py-2.5 font-semibold text-white hover:bg-red-700 disabled:opacity-50">
                {submittingForm ? "Processando..." : editingCustomerId ? "Salvar Cliente" : "Cadastrar Cliente"}
              </button>
            </form>
          </section>
        </div>
      )}

      {activeTab === "plans" && (
        <div className="space-y-8">
          {/* Vitrine Comparativa de Planos de Assinatura (Food Delivery + Frota + Ilimitado) */}
          <section className="rounded-2xl border border-zinc-800 bg-zinc-900 p-5">
            <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
              <div>
                <h2 className="text-lg font-extrabold text-white">Planos de Assinatura | Logística (Completos + Só Logística)</h2>
                <p className="text-xs text-zinc-400">
                  4 planos completos (Sistema + Logística) e 4 planos separados Só Logística. Todos editáveis abaixo e prontos para vincular a qualquer cliente.
                </p>
              </div>
              <button
                type="button"
                disabled={submittingForm}
                onClick={() => handleEnsureDefaultPlans()}
                className="rounded-full bg-red-600 px-3.5 py-1.5 text-xs font-bold text-white shadow hover:bg-red-700 disabled:opacity-50"
              >
                {submittingForm ? "Sincronizando..." : "+ Gerar / Restaurar Planos Padrão"}
              </button>
            </div>
            <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-4">
              {[
                {
                  code: "pro",
                  soloCode: "logistica-pro",
                  headerBg: "bg-red-800",
                  title: "Profissional",
                  subtitle: "Para delivery com frota própria",
                  pricePrefix: "A partir de",
                  priceText: "R$ 152,30",
                  unitText: "/mês*",
                  footnote: "*contratando o plano mensalizado",
                  features: ["Faturamento pré-pago", "Monitoramento de entregador GPS", "Integrações PDV | Marketplaces", "Despacho Automático de entregas", "API de integração | Webhooks", "Relatórios | Dashboards", "Controle de taxas por distância", "Hub Logístico | Escalas/Diárias", "Mapa de Calor"]
                },
                {
                  code: "central-entregas",
                  soloCode: "logistica-central",
                  headerBg: "bg-rose-600",
                  title: "Central de Entregas",
                  subtitle: "Para redes com múltiplos estabelecimentos",
                  pricePrefix: "A partir de",
                  priceText: "R$ 319,00",
                  unitText: "/mês",
                  footnote: "Até 10 estabelecimentos integrados",
                  features: ["Faturamento pré-pago", "Multi estabelecimentos", "Monitoramento de entregador GPS", "Integrações | Cardápio Digital", "Despacho Automático inteligente", "API de integração | Webhooks", "Suporte técnico e CS dedicado", "Controle de taxas | Escalas/Diárias", "Mapa de Calor"]
                },
                {
                  code: "enterprise-frota",
                  soloCode: "logistica-enterprise",
                  headerBg: "bg-zinc-950 border-b border-zinc-700",
                  title: "Enterprise",
                  subtitle: "Para empresas de motoboys | operações",
                  pricePrefix: "Taxa de setup R$ 2.497,00",
                  priceText: "R$ 0,35",
                  unitText: "/entrega*",
                  footnote: "*plano possui valor mínimo mensal",
                  features: ["Faturamento pós-pago", "Aplicativo personalizado (white-label)", "Multi estabelecimentos ilimitados", "Monitoramento | Chat de entregadores", "Integrações + API | Webhooks", "Despacho Automático | Roteirizador", "Relatórios financeiros | Dashboards", "Controle de Escalas, Diárias e Taxas", "Contas pré-pagas para clientes"]
                },
                {
                  code: "ilimitado",
                  soloCode: "logistica-ilimitado",
                  headerBg: "bg-violet-800",
                  title: "Plano Ilimitado",
                  subtitle: "SaaS Completo White-Label sem limites",
                  pricePrefix: "Mensalidade fixa",
                  priceText: "R$ 499,90",
                  unitText: "/mês",
                  footnote: "Lojas, usuários e pedidos ilimitados",
                  features: ["Estabelecimentos ilimitados", "Pedidos e dispositivos ilimitados", "Todos os 12+ módulos do PITAKO", "Hub Logístico + WhatsApp Bot IA", "Totem Autoatendimento + Mesas QR", "Sync offline + API White-Label"]
                }
              ].map((card) => {
                const livePlan = plans.find((p) => p.code.toLowerCase() === card.code);
                const liveSoloPlan = plans.find((p) => p.code.toLowerCase() === card.soloCode);
                return (
                  <div key={card.code} className="flex flex-col overflow-hidden rounded-2xl border border-zinc-700 bg-white text-slate-900 shadow-lg">
                    <div className={`${card.headerBg} px-4 py-3 text-center text-white`}>
                      <h3 className="text-base font-extrabold">{livePlan?.name || card.title}</h3>
                      <p className="text-[11px] opacity-90">{card.subtitle}</p>
                    </div>
                    <div className="flex flex-1 flex-col p-4">
                      <div className="border-b border-slate-200 pb-3 text-center">
                        <p className="text-[10px] font-semibold text-slate-500">{card.pricePrefix}</p>
                        <p className="mt-0.5 text-2xl font-black text-red-700">
                          {card.code === "enterprise-frota" ? card.priceText : `R$ ${(livePlan?.price ?? Number(card.priceText.replace("R$ ", "").replace(",", "."))).toFixed(2).replace(".", ",")}`}
                          <span className="text-xs font-bold text-red-600">{card.unitText}</span>
                        </p>
                        <p className="mt-0.5 text-[10px] font-medium text-red-500">{card.footnote}</p>
                      </div>
                      <ul className="my-3 flex-1 space-y-1.5 text-[11px] font-medium text-slate-700">
                        {card.features.map((f) => (
                          <li key={f} className="flex items-start gap-1.5">
                            <span className="mt-0.5 inline-flex h-3.5 w-3.5 shrink-0 items-center justify-center rounded-full bg-emerald-500 text-[9px] font-bold text-white">✓</span>
                            <span>{f}</span>
                          </li>
                        ))}
                      </ul>
                      <div className="mt-2 space-y-1.5">
                        <button
                          type="button"
                          onClick={() => {
                            if (livePlan) {
                              setCustomerPlanId(livePlan.id);
                              setActiveTab("customers");
                            } else {
                              void handleEnsureDefaultPlans(card.code, true);
                            }
                          }}
                          className="w-full rounded-full bg-rose-600 py-2 text-xs font-extrabold text-white shadow hover:bg-rose-700"
                        >
                          Vincular Completo (Sistema + Logística)
                        </button>
                        <button
                          type="button"
                          onClick={() => {
                            if (liveSoloPlan) {
                              setCustomerPlanId(liveSoloPlan.id);
                              setActiveTab("customers");
                            } else {
                              void handleEnsureDefaultPlans(card.soloCode, true);
                            }
                          }}
                          className="w-full rounded-full border border-slate-300 bg-slate-100 py-1.5 text-[11px] font-bold text-slate-800 hover:bg-slate-200"
                        >
                          Vincular Só Logística ({card.title})
                        </button>
                        {(livePlan || liveSoloPlan) && (
                          <div className="flex items-center justify-center gap-2 pt-0.5 text-[10px] font-semibold text-slate-500">
                            {livePlan && (
                              <button type="button" onClick={() => startEditPlan(livePlan)} className="underline hover:text-slate-800">
                                Editar Completo
                              </button>
                            )}
                            {liveSoloPlan && (
                              <button type="button" onClick={() => startEditPlan(liveSoloPlan)} className="underline hover:text-slate-800">
                                Editar Só Logística
                              </button>
                            )}
                          </div>
                        )}
                      </div>
                    </div>
                  </div>
                );
              })}
            </div>
          </section>

        <div className="grid gap-8 lg:grid-cols-3">
          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5 lg:col-span-2">
            <h2 className="mb-4 text-lg font-semibold text-white">Planos | Módulos</h2>
            <div className="space-y-3">
              {plans.map((p) => (
                <div key={p.id} className="rounded-lg border border-zinc-800 bg-zinc-950 p-4">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <div>
                      <span className="text-base font-bold text-white">{p.name}</span>{" "}
                      <span className="text-xs text-zinc-400">({p.code}) · {p.isActive ? "Ativo" : "Inativo"}</span>
                    </div>
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="rounded-full bg-red-600/20 px-3 py-1 text-xs font-semibold text-red-400">R$ {p.price.toFixed(2)}</span>
                      <button type="button" onClick={() => startEditPlan(p)} className="rounded-lg border border-zinc-600 px-3 py-1 text-xs font-semibold text-white hover:bg-zinc-800">Editar</button>
                      <button type="button" onClick={() => handleDeletePlan(p)} className="rounded-lg bg-rose-700 px-3 py-1 text-xs font-semibold text-white hover:bg-rose-800">Excluir</button>
                    </div>
                  </div>
                  <p className="mt-2 text-xs text-zinc-300">
                    Limite Lojas: <strong>{p.unlimitedEstablishments ? "Ilimitado" : `${p.maxEstablishments}`}</strong> · Módulos: {p.modules.join(", ")}
                  </p>
                </div>
              ))}
            </div>
          </section>

          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
            <div className="mb-3 flex items-center justify-between">
              <h2 className="text-lg font-semibold text-white">{editingPlanId ? "Editar Plano" : "Criar Plano | Módulos"}</h2>
              {editingPlanId && <button type="button" onClick={resetPlanForm} className="text-xs text-zinc-400 underline">Cancelar</button>}
            </div>
            <form onSubmit={handleSubmitPlan} className="space-y-3 text-sm">
              <input value={planCode} onChange={(e) => setPlanCode(e.target.value)} disabled={!!editingPlanId} required placeholder="Código (ex: pizzaria-plus)" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white disabled:opacity-50" />
              <input value={planName} onChange={(e) => setPlanName(e.target.value)} required placeholder="Nome comercial" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <div className="grid grid-cols-2 gap-2">
                <div>
                  <label className="mb-1 block text-[11px] text-zinc-400">Valor (R$)</label>
                  <input type="number" step="0.01" value={planPrice} onChange={(e) => setPlanPrice(e.target.value)} required className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
                </div>
                <div>
                  <label className="mb-1 block text-[11px] text-zinc-400">Ciclo de Cobrança</label>
                  <select value={planBillingCycle} onChange={(e) => setPlanBillingCycle(e.target.value)} className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-xs text-white">
                    <option value="1">Mensal (30d)</option>
                    <option value="3">Semestral (6 meses)</option>
                    <option value="4">Anual (12 meses)</option>
                  </select>
                </div>
              </div>
              <div>
                <label className="mb-1 block text-[11px] text-zinc-400">Dias de Free Teste</label>
                <input type="number" min={0} max={60} value={planTrialDays} onChange={(e) => setPlanTrialDays(e.target.value)} className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              </div>
              {editingPlanId && (
                <label className="flex items-center gap-2 text-xs text-zinc-200"><input type="checkbox" checked={planActive} onChange={(e) => setPlanActive(e.target.checked)} /> Plano Ativo</label>
              )}
              <label className="flex items-center gap-2 text-xs text-zinc-200"><input type="checkbox" checked={isUnlimited} onChange={(e) => setIsUnlimited(e.target.checked)} /> Plano Ilimitado Real</label>
              {!isUnlimited && (
                <input type="number" min={1} value={maxStores} onChange={(e) => setMaxStores(e.target.value)} placeholder="Máximo de lojas" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              )}
              <div className="max-h-52 space-y-1.5 overflow-y-auto rounded-lg border border-zinc-800 bg-zinc-950 p-3">
                <p className="text-xs font-semibold text-zinc-300">Módulos Liberados neste Plano:</p>
                {ALL_MODULES.map((m) => (
                  <label key={m.code} className="flex items-center gap-2 text-xs text-zinc-300">
                    <input type="checkbox" checked={selectedModules.includes(m.code)} onChange={() => toggleModule(m.code)} />
                    {m.label}
                  </label>
                ))}
              </div>
              <button type="submit" disabled={submittingForm} className="w-full rounded-lg bg-red-600 py-2 font-semibold text-white hover:bg-red-700 disabled:opacity-50">
                {submittingForm ? "Processando..." : editingPlanId ? "Salvar Alterações do Plano" : "Salvar Plano"}
              </button>
            </form>
          </section>
        </div>
        </div>
      )}
      {activeTab === "emails" && (
        <div className="grid gap-8 lg:grid-cols-3">
          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5 lg:col-span-2">
            <h2 className="mb-4 text-lg font-semibold text-white">Caixa de Saída (Boas-vindas, Acessos | Recuperação de Senha)</h2>
            <div className="space-y-3">
              {emailOutbox.length === 0 ? (
                <p className="text-xs text-zinc-400">Nenhum e-mail registrado ainda.</p>
              ) : (
                emailOutbox.map((mail) => (
                  <div key={mail.id} className="rounded-lg border border-zinc-800 bg-zinc-950 p-4 text-xs">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <span className="font-bold text-white">{mail.subject}</span>
                      <span
                        className={`rounded-full px-2.5 py-0.5 text-[10px] font-bold ${
                          mail.deliveryStatus.startsWith("Sent")
                            ? "bg-emerald-500/20 text-emerald-300"
                            : mail.deliveryStatus === "QueuedOutboxFallback"
                              ? "bg-rose-500/20 text-rose-300"
                              : "bg-zinc-700/60 text-zinc-200"
                        }`}
                      >
                        {mail.deliveryStatus}
                      </span>
                    </div>
                    <p className="mt-1 text-zinc-400">
                      Para: <strong className="text-zinc-200">{mail.toEmail}</strong> · {new Date(mail.sentAtUtc).toLocaleString("pt-BR")}
                    </p>
                    {mail.errorDetail && (
                      <p className="mt-1 rounded bg-rose-950/60 px-2 py-1 text-[11px] font-semibold text-rose-300">
                        Erro SMTP: {mail.errorDetail}
                      </p>
                    )}
                    <pre className="mt-2 whitespace-pre-wrap rounded bg-zinc-900 p-2.5 font-sans text-[11px] text-zinc-300">
                      {mail.bodyText}
                    </pre>
                  </div>
                ))
              )}
            </div>
          </section>

          <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
            <h2 className="mb-3 text-lg font-semibold text-white">Configurar Envio de E-mail Real</h2>
            <form
              onSubmit={async (e) => {
                e.preventDefault();
                await withSubmitLock(async () => {
                const session = loadSession();
                if (!session) return;
                const res = await apiFetch(
                  "/api/v1/master/email-settings",
                  {
                    method: "PUT",
                    body: JSON.stringify({
                      host: smtpHost,
                      port: Number(smtpPort) || 587,
                      useSsl: smtpSsl,
                      username: smtpUser,
                      password: smtpPass,
                      fromEmail: smtpFromEmail,
                      fromName: smtpFromName,
                      publicWebBaseUrl: smtpWebBase,
                      providerMode: emailProviderMode,
                      httpApiKeyOrUrl: emailHttpKeyOrUrl
                    })
                  },
                  session.accessToken
                );
                if (res.ok) {
                  setEmailHttpKeyOrUrl("");
                  await refreshAll();
                  router.refresh();
                  notifyAction("Configuração de e-mail salva e atualizada!");
                } else {
                  notifyAction(res.errorMessage || "Erro ao salvar configuração de e-mail.", "error");
                }
                });
              }}
              className="space-y-3 text-xs"
            >
              <div>
                <label className="mb-1 block text-[11px] font-semibold text-zinc-300">Modo de Envio</label>
                <select
                  value={emailProviderMode}
                  onChange={(e) => setEmailProviderMode(e.target.value)}
                  className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                >
                  <option value="Webhook">HTTPS Grátis · Google Apps Script (Usa seu Gmail direto no Render Free)</option>
                  <option value="Brevo">HTTPS Grátis · Brevo API (300/dia grátis no Render Free · usa seu Gmail)</option>
                  <option value="Resend">HTTPS Grátis · Resend API (3.000/mês grátis no Render Free)</option>
                  <option value="Smtp">SMTP Tradicional (porta 587/465 — Render Free bloqueia porta 587)</option>
                </select>
                {emailProviderMode === "Smtp" && (
                  <p className="mt-1 text-[10px] text-amber-300">
                    Atenção: o plano Free do Render bloqueia portas SMTP 587/465 (causa &quot;A task was canceled&quot;). Escolha Google Apps Script, Brevo ou Resend acima para enviar via HTTPS porta 443 grátis.
                  </p>
                )}
              </div>

              {emailProviderMode !== "Smtp" && (
                <div className="space-y-2 rounded-lg border border-emerald-700/40 bg-emerald-950/20 p-3">
                  <input
                    type={emailProviderMode === "Webhook" ? "url" : "password"}
                    autoComplete="off"
                    value={emailHttpKeyOrUrl}
                    onChange={(e) => setEmailHttpKeyOrUrl(e.target.value)}
                    placeholder={
                      emailProviderMode === "Webhook"
                        ? "https://script.google.com/macros/s/.../exec"
                        : emailProviderMode === "Brevo"
                          ? (emailHttpMasked ? `API Key Brevo (${emailHttpMasked} · vazio mantém)` : "Cole xkeysib-... (Brevo API Key)")
                          : (emailHttpMasked ? `API Key Resend (${emailHttpMasked} · vazio mantém)` : "Cole re_... (Resend API Key)")
                    }
                    className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                  />
                  {emailProviderMode === "Webhook" && (
                    <details className="text-[10px] text-zinc-300">
                      <summary className="cursor-pointer font-bold text-emerald-300">
                        Como enviar 100% grátis direto pelo seu Gmail (2 min · clique aqui)
                      </summary>
                      <ol className="mt-1.5 list-decimal space-y-1 pl-4 text-zinc-400">
                        <li>Entre em <code>script.google.com</code> logado no seu Gmail (<code>gerenciamentopitako@gmail.com</code>) → <strong>Novo projeto</strong>.</li>
                        <li>Apague o código padrão e cole:</li>
                      </ol>
                      <pre className="mt-1 overflow-x-auto rounded bg-zinc-950 p-2 text-[10px] text-emerald-200">{`function doPost(e) {
  var d = JSON.parse(e.postData.contents);
  MailApp.sendEmail({ to: d.to, subject: d.subject, body: d.text, name: d.fromName || "Plataforma PITAKO" });
  return ContentService.createTextOutput("ok");
}`}</pre>
                      <p className="mt-1 text-zinc-400">
                        3. Clique em <strong>Implantar → Nova implantação → App da Web</strong> (Quem pode acessar: <strong>Qualquer pessoa</strong>) → copie a URL <code>.../exec</code> e cole acima!
                      </p>
                    </details>
                  )}
                </div>
              )}

              {emailProviderMode === "Smtp" && (
                <>
                  <input value={smtpHost} onChange={(e) => setSmtpHost(e.target.value)} placeholder="SMTP Host (ex: smtp.gmail.com)" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
                  <div className="grid grid-cols-2 gap-2">
                    <input value={smtpPort} onChange={(e) => setSmtpPort(e.target.value)} placeholder="Porta (587)" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
                    <label className="flex items-center gap-2 text-zinc-200"><input type="checkbox" checked={smtpSsl} onChange={(e) => setSmtpSsl(e.target.checked)} /> SSL/TLS</label>
                  </div>
                  <input value={smtpUser} onChange={(e) => setSmtpUser(e.target.value)} placeholder="Usuário SMTP (ex: gerenciamentopitako@gmail.com)" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
                  <div>
                    <input type="password" autoComplete="new-password" value={smtpPass} onChange={(e) => setSmtpPass(e.target.value)} placeholder="Senha / App Password (opcional manter)" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
                    <p className="mt-1 text-[10px] text-zinc-400">
                      Gmail: cole a Senha de App com ou sem espaços (<code>hrlv oiaq ncpq wtco</code>); removemos os espaços automaticamente.
                    </p>
                  </div>
                </>
              )}
              <div>
                <input value={smtpFromEmail} onChange={(e) => setSmtpFromEmail(e.target.value)} placeholder="E-mail remetente (ex: gerenciamentopitako@gmail.com)" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              </div>
              <input value={smtpFromName} onChange={(e) => setSmtpFromName(e.target.value)} placeholder="Nome remetente" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />
              <input value={smtpWebBase} onChange={(e) => setSmtpWebBase(e.target.value)} placeholder="URL base do painel (ex: https://app.seudominio.com)" className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white" />

              <button type="submit" disabled={submittingForm} className="w-full rounded-lg bg-red-600 py-2.5 font-semibold text-white hover:bg-red-700 disabled:opacity-50">
                {submittingForm ? "Processando..." : "Salvar Configuração de E-mail"}
              </button>
            </form>

            <form
              onSubmit={async (e) => {
                e.preventDefault();
                const session = loadSession();
                if (!session) return;
                setTestingSmtp(true);
                const res = await apiFetch<{ sentSmtp: boolean; deliveryStatus: string; errorDetail?: string | null; effectiveFromEmail?: string }>(
                  "/api/v1/master/email-test",
                  { method: "POST", body: JSON.stringify({ toEmail: smtpTestEmail.trim() || smtpUser.trim() }) },
                  session.accessToken
                );
                setTestingSmtp(false);
                if (res.ok && res.data) {
                  await refreshAll();
                  if (res.data.sentSmtp) {
                    notifyAction(`E-mail de teste enviado (${res.data.deliveryStatus} · ${res.data.effectiveFromEmail})!`);
                  } else {
                    notifyAction(`Falha no envio: ${res.data.errorDetail || res.data.deliveryStatus}`, "error");
                  }
                } else {
                  notifyAction(res.errorMessage || "Erro ao testar SMTP.", "error");
                }
              }}
              className="mt-4 space-y-2 border-t border-zinc-800 pt-4 text-xs"
            >
              <p className="font-bold text-zinc-200">Testar Envio de E-mail Agora</p>
              <div className="flex gap-2">
                <input
                  type="email"
                  value={smtpTestEmail}
                  onChange={(e) => setSmtpTestEmail(e.target.value)}
                  placeholder={smtpUser || "E-mail destino para teste"}
                  className="flex-1 rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                />
                <button
                  type="submit"
                  disabled={testingSmtp}
                  className="rounded-lg border border-zinc-600 bg-zinc-800 px-3 py-2 font-bold text-white hover:bg-zinc-700 disabled:opacity-50"
                >
                  {testingSmtp ? "Enviando..." : "Testar"}
                </button>
              </div>
            </form>

            <div className="mt-6 border-t border-zinc-800 pt-5">
              <h3 className="mb-1 text-sm font-bold text-white">IA Global (Gemini, ChatGPT, Groq, OpenRouter, Claude ou Grok para Todas as Lojas)</h3>
              <p className="mb-3 text-[11px] text-zinc-400">
                Defina uma chave padrão para todas as lojas existentes e futuras usarem como Funcionário IA lendo todo o cardápio. Cada loja também pode usar a própria chave.
                {globalAiMasked && <span className="ml-1 font-bold text-emerald-400">Ativa: {globalAiMasked}</span>}
              </p>
              <form
                onSubmit={async (e) => {
                  e.preventDefault();
                  await withSubmitLock(async () => {
                    const session = loadSession();
                    if (!session) return;
                    const res = await apiFetch<{ maskedKey?: string | null; hasGlobalAiKey: boolean }>(
                      "/api/v1/master/ai-settings",
                      { method: "PUT", body: JSON.stringify({ apiKey: globalAiKeyInput.trim() }) },
                      session.accessToken
                    );
                    if (res.ok && res.data) {
                      setGlobalAiMasked(res.data.maskedKey || null);
                      setGlobalAiKeyInput("");
                      notifyAction(res.data.hasGlobalAiKey ? "Chave Global de IA salva para todas as lojas!" : "Chave Global de IA removida.");
                    } else {
                      notifyAction(res.errorMessage || "Erro ao salvar chave IA global.", "error");
                    }
                  });
                }}
                className="flex flex-wrap gap-2 text-xs"
              >
                <input
                  type="password"
                  autoComplete="off"
                  value={globalAiKeyInput}
                  onChange={(e) => setGlobalAiKeyInput(e.target.value)}
                  placeholder="Cole AIza.../AQ. (Gemini), sk-... (OpenAI/DeepSeek), gsk_... (Groq), sk-or-... (OpenRouter), sk-ant-... (Claude) ou xai-... (Grok)"
                  className="flex-1 rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                />
                <button type="submit" disabled={submittingForm} className="rounded-lg bg-emerald-600 px-3.5 py-2 font-bold text-white hover:bg-emerald-700 disabled:opacity-50">
                  Salvar IA
                </button>
                {globalAiMasked && (
                  <button
                    type="button"
                    disabled={submittingForm}
                    onClick={async () => {
                      await withSubmitLock(async () => {
                        const session = loadSession();
                        if (!session) return;
                        const res = await apiFetch<{ maskedKey?: string | null; hasGlobalAiKey: boolean }>(
                          "/api/v1/master/ai-settings",
                          { method: "PUT", body: JSON.stringify({ apiKey: "" }) },
                          session.accessToken
                        );
                        if (res.ok) {
                          setGlobalAiMasked(null);
                          setGlobalAiKeyInput("");
                          notifyAction("Chave Global de IA removida! Cole a nova chave acima quando quiser.");
                        } else {
                          notifyAction(res.errorMessage || "Erro ao remover chave IA global.", "error");
                        }
                      });
                    }}
                    className="rounded-lg border border-rose-500/40 bg-rose-950/60 px-3 py-2 font-bold text-rose-300 hover:bg-rose-900/60 disabled:opacity-50"
                  >
                    Remover
                  </button>
                )}
              </form>
            </div>

            <div className="mt-6 border-t border-zinc-800 pt-5">
              <h3 className="mb-1 text-sm font-bold text-white">WhatsApp Bridge Global (Evolution API para Todas as Lojas)</h3>
              <p className="mb-3 text-[11px] text-zinc-400">
                Conecte 1 Evolution API padrão para que todas as lojas existentes e futuras gerem QR Code real por loja (cada loja usa sua própria instância isolada e webhook).
                {globalWaBridgeActive && (
                  <span className="ml-1 font-bold text-emerald-400">
                    Ativa ({globalWaBridgeMasked})
                  </span>
                )}
              </p>
              <form
                onSubmit={async (e) => {
                  e.preventDefault();
                  await withSubmitLock(async () => {
                    const session = loadSession();
                    if (!session) return;
                    const res = await apiFetch<{ isConfigured: boolean; bridgeUrl?: string; maskedApiKey?: string | null }>(
                      "/api/v1/master/wa-bridge-settings",
                      {
                        method: "PUT",
                        body: JSON.stringify({
                          bridgeUrl: globalWaBridgeUrl.trim(),
                          apiKey: globalWaBridgeKey.trim()
                        })
                      },
                      session.accessToken
                    );
                    if (res.ok && res.data) {
                      setGlobalWaBridgeActive(Boolean(res.data.isConfigured));
                      setGlobalWaBridgeUrl(res.data.bridgeUrl || "");
                      setGlobalWaBridgeMasked(res.data.maskedApiKey || null);
                      setGlobalWaBridgeKey("");
                      notifyAction(
                        res.data.isConfigured
                          ? "WhatsApp Bridge Global salva! Agora todas as lojas podem conectar o próprio QR Code."
                          : "WhatsApp Bridge Global removida."
                      );
                    } else {
                      notifyAction(res.errorMessage || "Erro ao salvar WhatsApp Bridge Global.", "error");
                    }
                  });
                }}
                className="space-y-2 text-xs"
              >
                <input
                  value={globalWaBridgeUrl}
                  onChange={(e) => setGlobalWaBridgeUrl(e.target.value)}
                  placeholder="URL da Evolution API (ex: https://evo.seudominio.com.br)"
                  className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                />
                <div className="flex flex-wrap gap-2">
                  <input
                    type="password"
                    autoComplete="off"
                    value={globalWaBridgeKey}
                    onChange={(e) => setGlobalWaBridgeKey(e.target.value)}
                    placeholder={
                      globalWaBridgeMasked
                        ? `Global API Key (${globalWaBridgeMasked} · vazio mantém)`
                        : "Global API Key da Evolution API"
                    }
                    className="flex-1 rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                  />
                  <button
                    type="submit"
                    disabled={submittingForm}
                    className="rounded-lg bg-emerald-600 px-3.5 py-2 font-bold text-white hover:bg-emerald-700 disabled:opacity-50"
                  >
                    Salvar Bridge
                  </button>
                  {globalWaBridgeActive && (
                    <button
                      type="button"
                      onClick={() => {
                        setConfirmDialog({
                          title: "Remover WhatsApp Bridge Global",
                          message: "Remover a URL e chave global da Evolution API? Lojas sem Bridge própria voltarão ao modo sandbox até configurar novamente.",
                          confirmLabel: "Remover Bridge",
                          onConfirm: async () => {
                            const session = loadSession();
                            if (!session) return;
                            const res = await apiFetch(
                              "/api/v1/master/wa-bridge-settings",
                              { method: "PUT", body: JSON.stringify({ bridgeUrl: "", apiKey: "" }) },
                              session.accessToken
                            );
                            if (res.ok) {
                              setGlobalWaBridgeActive(false);
                              setGlobalWaBridgeUrl("");
                              setGlobalWaBridgeMasked(null);
                              setGlobalWaBridgeKey("");
                              notifyAction("WhatsApp Bridge Global removida!");
                            } else {
                              notifyAction(res.errorMessage || "Erro ao remover Bridge.", "error");
                            }
                          }
                        });
                      }}
                      className="rounded-lg border border-rose-500/40 bg-rose-500/10 px-3 py-2 font-bold text-rose-300 hover:bg-rose-500/20"
                    >
                      Remover
                    </button>
                  )}
                </div>
              </form>
            </div>

            <div className="mt-6 border-t border-zinc-800 pt-5">
              <h3 className="mb-1 text-sm font-bold text-white">Google Maps | Geocodificação Global (Rotas | GPS)</h3>
              <p className="mb-3 text-[11px] text-zinc-400">
                Configure a chave global da API do Google Maps/Geocoding para converter endereços de entregas em coordenadas reais para todas as lojas (com fallback automático OpenStreetMap Nominatim).
                {mapsConfigured && mapsMasked && (
                  <span className="ml-1 font-bold text-emerald-400">Ativa ({mapsMasked})</span>
                )}
              </p>
              <form
                onSubmit={async (e) => {
                  e.preventDefault();
                  await withSubmitLock(async () => {
                    const session = loadSession();
                    if (!session) return;
                    const res = await apiFetch<{ isConfigured: boolean; providerMode: string; maskedApiKey?: string | null }>(
                      "/api/v1/master/maps-settings",
                      {
                        method: "PUT",
                        body: JSON.stringify({
                          googleMapsApiKey: mapsKeyInput.trim() || null,
                          providerMode: mapsProviderMode
                        })
                      },
                      session.accessToken
                    );
                    if (res.ok && res.data) {
                      setMapsConfigured(Boolean(res.data.isConfigured));
                      setMapsProviderMode(res.data.providerMode || "GoogleWithOsmFallback");
                      setMapsMasked(res.data.maskedApiKey || null);
                      setMapsKeyInput("");
                      notifyAction("Configurações globais de Mapas | Geocodificação salvas!");
                    } else {
                      notifyAction(res.errorMessage || "Erro ao salvar configurações do Google Maps.", "error");
                    }
                  });
                }}
                className="space-y-2 text-xs"
              >
                <div className="flex flex-wrap gap-2">
                  <select
                    value={mapsProviderMode}
                    onChange={(e) => setMapsProviderMode(e.target.value)}
                    aria-label="Modo do provedor de mapas"
                    className="rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                  >
                    <option value="GoogleWithOsmFallback">Google Maps + Fallback OpenStreetMap</option>
                    <option value="OsmOnly">Somente OpenStreetMap Nominatim</option>
                  </select>
                  <input
                    type="password"
                    autoComplete="off"
                    value={mapsKeyInput}
                    onChange={(e) => setMapsKeyInput(e.target.value)}
                    placeholder={mapsMasked ? `Google Maps Key (${mapsMasked} · vazio mantém)` : "Google Maps API Key (AIza...)"}
                    className="flex-1 rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                  />
                  <button
                    type="submit"
                    disabled={submittingForm}
                    className="rounded-lg bg-sky-600 px-3.5 py-2 font-bold text-white hover:bg-sky-700 disabled:opacity-50"
                  >
                    Salvar Mapas
                  </button>
                  {mapsConfigured && (
                    <button
                      type="button"
                      onClick={async () => {
                        const session = loadSession();
                        if (!session) return;
                        const res = await apiFetch<{ isConfigured: boolean; providerMode: string; maskedApiKey?: string | null }>(
                          "/api/v1/master/maps-settings",
                          { method: "PUT", body: JSON.stringify({ googleMapsApiKey: "", providerMode: "OsmOnly" }) },
                          session.accessToken
                        );
                        if (res.ok) {
                          setMapsConfigured(false);
                          setMapsMasked(null);
                          setMapsKeyInput("");
                          setMapsProviderMode("OsmOnly");
                          notifyAction("Chave Google Maps removida (usando OpenStreetMap Nominatim).");
                        }
                      }}
                      className="rounded-lg border border-rose-500/40 bg-rose-500/10 px-3 py-2 font-bold text-rose-300 hover:bg-rose-500/20"
                    >
                      Remover
                    </button>
                  )}
                </div>
              </form>
            </div>

            <div className="mt-6 border-t border-zinc-800 pt-5">
              <h3 className="mb-1 text-sm font-bold text-white">
                iFood Global (Aplicativo Centralizado — Herança Automática para Todas as Lojas)
              </h3>
              <p className="mb-3 text-[11px] text-zinc-400">
                Configure uma única vez o Client ID e Client Secret do Aplicativo iFood (Teste/Homologação ou Produção).
                Todas as lojas atuais e todas as novas lojas criadas herdarão esta integração automaticamente em /integracoes.
                {globalIfoodConfigured && (
                  <span className="ml-1 font-bold text-emerald-400">
                    Ativo ({globalIfoodMode === "PRODUCTION" ? "Produção" : "Teste"} · {globalIfoodMasked || "Salvo"})
                  </span>
                )}
              </p>

              {globalIfoodWebhookUrl && (
                <div className="mb-3 flex flex-wrap items-center justify-between gap-2 rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-[11px]">
                  <div className="min-w-0 flex-1">
                    <span className="font-bold text-rose-400">URL Única do Webhook (iFood Developer): </span>
                    <code className="break-all font-mono text-zinc-200">{globalIfoodWebhookUrl}</code>
                  </div>
                  <button
                    type="button"
                    onClick={() => {
                      void navigator.clipboard?.writeText(globalIfoodWebhookUrl);
                      notifyAction("URL do Webhook iFood copiada!");
                    }}
                    className="rounded border border-zinc-600 px-2.5 py-1 text-[10px] font-bold text-white hover:bg-zinc-800"
                  >
                    Copiar URL
                  </button>
                </div>
              )}

              <form
                onSubmit={async (e) => {
                  e.preventDefault();
                  await withSubmitLock(async () => {
                    const session = loadSession();
                    if (!session) return;
                    const res = await apiFetch<{
                      configured: boolean;
                      clientId?: string;
                      maskedSecret?: string | null;
                      accountLabel?: string;
                      mode?: string;
                      backfilledStoresCount?: number;
                      oauthConnected?: boolean | null;
                      oauthMessage?: string | null;
                      merchants?: Array<{ id: string; name: string; corporateName?: string | null; status?: string | null }>;
                      centralizedWebhookUrl?: string;
                    }>(
                      "/api/v1/master/marketplaces/ifood",
                      {
                        method: "PUT",
                        body: JSON.stringify({
                          clientId: globalIfoodClientId.trim(),
                          clientSecret: globalIfoodSecret.trim() || null,
                          accountLabel: globalIfoodLabel.trim(),
                          mode: globalIfoodMode,
                          applyToExistingStores: true
                        })
                      },
                      session.accessToken
                    );
                    if (res.ok && res.data) {
                      setGlobalIfoodConfigured(Boolean(res.data.configured));
                      setGlobalIfoodClientId(res.data.clientId || "");
                      setGlobalIfoodMasked(res.data.maskedSecret || null);
                      setGlobalIfoodSecret("");
                      if (res.data.centralizedWebhookUrl) setGlobalIfoodWebhookUrl(res.data.centralizedWebhookUrl);
                      setGlobalIfoodMerchants(res.data.merchants ?? []);
                      setGlobalIfoodTestMsg(res.data.oauthMessage || null);
                      notifyAction(
                        `App iFood Global salvo! (${res.data.backfilledStoresCount ?? 0} loja(s) existente(s) herdaram agora)`
                      );
                    } else {
                      notifyAction(res.errorMessage || "Erro ao salvar credencial global do iFood.", "error");
                    }
                  });
                }}
                className="space-y-2 text-xs"
              >
                <div className="grid gap-2 sm:grid-cols-3">
                  <select
                    value={globalIfoodMode}
                    onChange={(e) => setGlobalIfoodMode(e.target.value === "PRODUCTION" ? "PRODUCTION" : "TEST")}
                    aria-label="Modo iFood"
                    className="rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                  >
                    <option value="TEST">Homologação / Loja Teste (TEST)</option>
                    <option value="PRODUCTION">Produção Real (PRODUCTION)</option>
                  </select>
                  <input
                    required
                    value={globalIfoodClientId}
                    onChange={(e) => setGlobalIfoodClientId(e.target.value)}
                    placeholder="iFood Client ID (UUID)"
                    className="rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 font-mono text-white"
                  />
                  <input
                    type="password"
                    autoComplete="off"
                    value={globalIfoodSecret}
                    onChange={(e) => setGlobalIfoodSecret(e.target.value)}
                    placeholder={globalIfoodMasked ? `Client Secret (${globalIfoodMasked} · vazio mantém)` : "iFood Client Secret"}
                    className="rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 font-mono text-white"
                  />
                </div>
                <div className="flex flex-wrap gap-2">
                  <input
                    value={globalIfoodLabel}
                    onChange={(e) => setGlobalIfoodLabel(e.target.value)}
                    placeholder="Apelido (ex: App Centralizado iFood)"
                    className="flex-1 rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-white"
                  />
                  <button
                    type="submit"
                    disabled={submittingForm}
                    className="rounded-lg bg-rose-600 px-3.5 py-2 font-bold text-white hover:bg-rose-700 disabled:opacity-50"
                  >
                    Salvar | Aplicar às Lojas
                  </button>
                  <button
                    type="button"
                    disabled={testingIfood}
                    onClick={async () => {
                      const session = loadSession();
                      if (!session) return;
                      setTestingIfood(true);
                      const res = await apiFetch<{
                        connected: boolean;
                        message: string;
                        merchants: Array<{ id: string; name: string; corporateName?: string | null; status?: string | null }>;
                      }>(
                        "/api/v1/master/marketplaces/ifood/test",
                        {
                          method: "POST",
                          body: JSON.stringify({
                            clientId: globalIfoodClientId.trim() || null,
                            clientSecret: globalIfoodSecret.trim() || null
                          })
                        },
                        session.accessToken
                      );
                      setTestingIfood(false);
                      if (res.ok && res.data) {
                        setGlobalIfoodTestMsg(res.data.message);
                        setGlobalIfoodMerchants(res.data.merchants ?? []);
                        notifyAction(res.data.message, res.data.connected ? "success" : "error");
                      } else {
                        notifyAction(res.errorMessage || "Erro ao testar OAuth2 iFood.", "error");
                      }
                    }}
                    className="rounded-lg border border-emerald-500/40 bg-emerald-500/10 px-3 py-2 font-bold text-emerald-300 hover:bg-emerald-500/20 disabled:opacity-50"
                  >
                    {testingIfood ? "Testando..." : "Testar OAuth | Ver Lojas"}
                  </button>
                  {globalIfoodConfigured && (
                    <button
                      type="button"
                      onClick={async () => {
                        const session = loadSession();
                        if (!session) return;
                        const res = await apiFetch("/api/v1/master/marketplaces/ifood", { method: "PUT", body: JSON.stringify({ clientId: "" }) }, session.accessToken);
                        if (res.ok) {
                          setGlobalIfoodConfigured(false);
                          setGlobalIfoodClientId("");
                          setGlobalIfoodSecret("");
                          setGlobalIfoodMasked(null);
                          setGlobalIfoodMerchants([]);
                          setGlobalIfoodTestMsg(null);
                          notifyAction("Credencial global iFood removida.");
                        }
                      }}
                      className="rounded-lg border border-rose-500/40 bg-rose-500/10 px-3 py-2 font-bold text-rose-300 hover:bg-rose-500/20"
                    >
                      Remover
                    </button>
                  )}
                </div>
              </form>

              {globalIfoodTestMsg && (
                <p className="mt-2 text-[11px] font-semibold text-emerald-300">{globalIfoodTestMsg}</p>
              )}

              {globalIfoodMerchants.length > 0 && (
                <div className="mt-2 rounded-lg border border-zinc-800 bg-zinc-950 p-2.5 text-[11px]">
                  <p className="mb-1.5 font-bold text-zinc-300">Merchants iFood Autorizados nesta Credencial ({globalIfoodMerchants.length}):</p>
                  <div className="space-y-1">
                    {globalIfoodMerchants.map((m) => (
                      <div key={m.id} className="flex flex-wrap items-center justify-between gap-2 rounded bg-zinc-900 px-2.5 py-1.5">
                        <div className="flex flex-wrap items-center gap-2">
                          <span className="font-semibold text-white">{m.name}</span>
                          {m.boundStoreName ? (
                            <span className="rounded bg-emerald-500/20 px-1.5 py-0.5 text-[10px] font-bold text-emerald-300">
                              Vinculado: {m.boundStoreName} ({m.boundStoreSlug})
                            </span>
                          ) : (
                            <span className="rounded bg-zinc-800 px-1.5 py-0.5 text-[10px] text-zinc-400">
                              Disponível
                            </span>
                          )}
                        </div>
                        <code className="font-mono text-[10px] text-emerald-300">{m.id}</code>
                      </div>
                    ))}
                  </div>
                </div>
              )}
            </div>
          </section>
        </div>
      )}

      {activeTab === "emails" && saasToken && (
        <div className="mt-6">
          <SecurityAlertRulesCard
            token={saasToken}
            endpointPrefix="/api/v1/master/security/alert-rules"
            isMaster
            theme="dark"
            onNotify={(msg, tone) => notifyAction(msg, tone === "error" ? "error" : "success")}
          />
        </div>
      )}

      {activeTab === "users" && (
        <MasterSaasUsersTab accessToken={saasToken} onNotify={notifyAction} />
      )}

      {activeTab === "billing" && (
        <MasterBillingTab
          customers={overview.customers}
          initialStatusFilter={billingTargetFilter}
          onNotify={notifyAction}
          onDataChanged={refreshAll}
        />
      )}

      {activeTab === "tickets" && (
        <MasterTicketsTab
          customers={overview.customers}
          establishments={overview.establishments}
          initialStatusFilter={ticketsTargetFilter}
          onNotify={notifyAction}
          onDataChanged={refreshAll}
        />
      )}

      {activeTab === "saas_finance" && (
        <MasterSaasFinanceTab onNotify={notifyAction} />
      )}

      {activeTab === "bi" && (
        <MasterBiAndReportsTab onNotify={notifyAction} />
      )}

      {activeTab === "audit" && (
        <MasterAuditAndLgpdTab
          customers={overview.customers}
          onNotify={notifyAction}
          onDataChanged={refreshAll}
        />
      )}

      {managingUsersStore && (
        <MasterStoreUsersModal
          store={managingUsersStore}
          accessToken={saasToken}
          onClose={() => setManagingUsersStore(null)}
          onNotify={notifyAction}
        />
      )}

      <ConfirmActionModal
        open={Boolean(confirmDialog)}
        title={confirmDialog?.title || "Confirmar"}
        message={confirmDialog?.message || ""}
        confirmLabel={confirmDialog?.confirmLabel || "Confirmar"}
        tone="danger"
        busy={confirmBusy}
        onCancel={() => {
          if (!confirmBusy) setConfirmDialog(null);
        }}
        onConfirm={async () => {
          if (!confirmDialog) return;
          setConfirmBusy(true);
          try {
            await confirmDialog.onConfirm();
          } finally {
            setConfirmBusy(false);
            setConfirmDialog(null);
          }
        }}
      />

      {quickToast && (
        <div
          role="status"
          aria-live="polite"
          className={`fixed bottom-5 right-5 z-50 flex max-w-md items-center gap-3 rounded-2xl border px-5 py-3.5 text-sm font-bold shadow-2xl transition-all ${
            quickToast.kind === "error"
              ? "border-rose-500/70 bg-rose-950/95 text-rose-100"
              : "border-emerald-500/70 bg-emerald-950/95 text-emerald-100"
          }`}
        >
          <span>{quickToast.message}</span>
          <button
            type="button"
            onClick={() => {
              setQuickToast(null);
              if (typeof window !== "undefined") window.sessionStorage.removeItem(MASTER_TOAST_KEY);
            }}
            className="rounded px-1.5 py-0.5 text-xs opacity-75 hover:opacity-100"
            aria-label="Fechar notificação"
          >
            ✕
          </button>
        </div>
      )}
    </PitakoBrandShell>
  );
}
