"use client";

import { ExternalLink, LayoutDashboard, Pause, Play } from "lucide-react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useCallback, useEffect, useLayoutEffect, useState } from "react";
import { StoreBrandShell, StoreBrandTheme, readCachedStoreBrandTheme, seedStoreShellCache } from "@/components/StoreBrandShell";
import { StorePageHeader } from "@/components/StorePageHeader";
import { AdminAcaiConfigDto, AdminAcaiTab, AdminTeamTab } from "@/components/admin/AdminAcaiAndTeamTabs";
import { AdminComboExportDto } from "@/components/admin/AdminCatalogAndSheetsExportModal";
import { AdminCategoryDto, AdminCatalogTab, AdminProductDto } from "@/components/admin/AdminCatalogTab";
import { AdminBrandingAndStoreTab, AdminCouponDto } from "@/components/admin/AdminCommercialAndStoreTab";
import { AdminSupplyDto } from "@/components/admin/AdminInventoryTab";
import { AdminModifierGroupDto, AdminModifiersTab } from "@/components/admin/AdminModifiersTab";
import { AdminCustomerChatPanel, AdminWhatsAppBotPanel } from "@/components/admin/AdminChatAndBotPanel";
import {
  AdminCouponsPanel,
  AdminOperationalSettingsPanel,
  AdminPrintersPanel,
  AdminSecurityFirewallPanel
} from "@/components/admin/AdminOpsPrintersCouponsSecurityPanel";
import { AdminReportsAndSettlementPanel } from "@/components/admin/AdminReportsAndSettlementPanel";
import { AdminSegmentBuilderTab } from "@/components/admin/AdminSegmentBuilderTab";
import { AdminStoreDataImportCleanupPanel } from "@/components/admin/AdminStoreDataImportCleanupPanel";
import { AdminTechSheetPdfModal, TechnicalSheetSummaryItem } from "@/components/admin/AdminTechSheetPdfModal";
import { apiFetch, loadSession, saveSession } from "@/lib/api";
import { ManagedUserDto } from "@/lib/permissionsCatalog";
import { StoreBannerSnapshot, StoreOperatingHoursEntry } from "@/types/menu";

const DEFAULT_HOURS: StoreOperatingHoursEntry[] = [
  { dayOfWeek: 0, isOpen: true, openTime: "13:00", closeTime: "23:00" },
  { dayOfWeek: 1, isOpen: true, openTime: "11:00", closeTime: "23:00" },
  { dayOfWeek: 2, isOpen: true, openTime: "11:00", closeTime: "23:00" },
  { dayOfWeek: 3, isOpen: true, openTime: "11:00", closeTime: "23:00" },
  { dayOfWeek: 4, isOpen: true, openTime: "11:00", closeTime: "23:00" },
  { dayOfWeek: 5, isOpen: true, openTime: "11:00", closeTime: "23:30" },
  { dayOfWeek: 6, isOpen: true, openTime: "11:00", closeTime: "23:30" }
];

interface AdminSegmentProfileDto {
  code: string;
  displayName: string;
  supportsAcaiBuilder: boolean;
  supportsPizzaBuilder?: boolean;
  supportsBurgerBuilder?: boolean;
  supportsSnackBuilder?: boolean;
}

type AdminTabKey =
  | "catalog"
  | "chat"
  | "whatsapp"
  | "reports"
  | "modifiers"
  | "acai"
  | "builder"
  | "coupons"
  | "printers"
  | "settings"
  | "branding"
  | "data"
  | "security"
  | "team";

const ADMIN_TOAST_KEY = "pitako_admin_toast";
const ADMIN_TAB_KEY = "pitako_admin_active_tab";
const ADMIN_TOAST_DURATION_MS = 3000;

export default function AdminStorePage() {
  const router = useRouter();
  const [token, setToken] = useState("");
  const [slug, setSlug] = useState("");
  const [segmentCode, setSegmentCode] = useState("acaiteria");
  const [brandThemeLoaded, setBrandThemeLoaded] = useState<boolean>(() => Boolean(readCachedStoreBrandTheme({ memoryOnly: true })));
  const [theme, setTheme] = useState<StoreBrandTheme>(() => {
    const cached = readCachedStoreBrandTheme({ memoryOnly: true });
    return (
      cached ?? {
        tradeName: "Administração da Loja",
        primaryColorHex: "#1e293b",
        secondaryColorHex: "#f8fafc",
        accentColorHex: "#0f766e"
      }
    );
  });

  useLayoutEffect(() => {
    const cached = readCachedStoreBrandTheme();
    if (cached) {
      setTheme(cached);
      setBrandThemeLoaded(true);
    }
  }, []);
  const [tab, setTab] = useState<AdminTabKey>("catalog");
  const [msg, setMsg] = useState<string | null>(null);
  const [toastNonce, setToastNonce] = useState(0);
  const [toastDurationMs, setToastDurationMs] = useState(ADMIN_TOAST_DURATION_MS);
  const [isPaused, setIsPaused] = useState(false);

  const notifyAdmin = useCallback((nextMessage: string) => {
    setMsg(nextMessage);
    setToastDurationMs(ADMIN_TOAST_DURATION_MS);
    setToastNonce((prev) => prev + 1);
    if (typeof window !== "undefined") {
      try {
        window.sessionStorage.setItem(
          ADMIN_TOAST_KEY,
          JSON.stringify({ message: nextMessage, expiresAt: Date.now() + ADMIN_TOAST_DURATION_MS })
        );
      } catch {
        // Ignora falha de storage
      }
    }
  }, []);

  function changeTab(next: AdminTabKey) {
    setTab(next);
    if (typeof window !== "undefined") {
      try {
        window.sessionStorage.setItem(ADMIN_TAB_KEY, next);
      } catch {
        // Ignora falha de storage
      }
    }
  }

  useEffect(() => {
    if (typeof window === "undefined") return;
    try {
      const searchParams = new URLSearchParams(window.location.search);
      const urlTab = searchParams.get("tab") as AdminTabKey | null;
      const urlConv = searchParams.get("conv");
      const savedTab = window.sessionStorage.getItem(ADMIN_TAB_KEY) as AdminTabKey | null;
      if (urlTab) {
        setTab(urlTab);
        window.sessionStorage.setItem(ADMIN_TAB_KEY, urlTab);
      } else if (savedTab) {
        setTab(savedTab);
      }
      if (urlConv) setChatConvId(urlConv);

      const rawToast = window.sessionStorage.getItem(ADMIN_TOAST_KEY);
      if (rawToast) {
        const parsed = JSON.parse(rawToast) as { message?: string; expiresAt?: number };
        const remaining = (parsed.expiresAt ?? 0) - Date.now();
        if (parsed.message && remaining > 50) {
          setMsg(parsed.message);
          setToastDurationMs(Math.min(ADMIN_TOAST_DURATION_MS, remaining));
          setToastNonce((prev) => prev + 1);
        } else {
          window.sessionStorage.removeItem(ADMIN_TOAST_KEY);
        }
      }
    } catch {
      // Ignora JSON inválido
    }
  }, []);

  useEffect(() => {
    if (typeof window === "undefined") return;
    const handler = (ev: Event) => {
      const custom = ev as CustomEvent<{ conversationId?: string }>;
      changeTab("chat");
      if (custom.detail?.conversationId) setChatConvId(custom.detail.conversationId);
    };
    window.addEventListener("pitako:open-chat", handler);
    return () => window.removeEventListener("pitako:open-chat", handler);
  }, []);

  useEffect(() => {
    if (!msg) return;
    const t = setTimeout(() => {
      setMsg(null);
      if (typeof window !== "undefined") window.sessionStorage.removeItem(ADMIN_TOAST_KEY);
    }, toastDurationMs);
    return () => clearTimeout(t);
  }, [msg, toastNonce, toastDurationMs]);

  const [categories, setCategories] = useState<AdminCategoryDto[]>([]);
  const [products, setProducts] = useState<AdminProductDto[]>([]);
  const [modifierGroups, setModifierGroups] = useState<AdminModifierGroupDto[]>([]);
  const [acai, setAcai] = useState<AdminAcaiConfigDto>({ cupSizes: [], baseFlavors: [], freeToppings: [], paidAddons: [] });
  const [supplies, setSupplies] = useState<AdminSupplyDto[]>([]);
  const [techSheetSummaries, setTechSheetSummaries] = useState<TechnicalSheetSummaryItem[]>([]);
  const [combos, setCombos] = useState<AdminComboExportDto[]>([]);
  const [formattedCnpj, setFormattedCnpj] = useState<string>("");
  const [pdfSheetModal, setPdfSheetModal] = useState<TechnicalSheetSummaryItem | null>(null);
  const [chatPrefill, setChatPrefill] = useState<string | null>(null);
  const [chatConvId, setChatConvId] = useState<string | null>(null);
  const [coupons, setCoupons] = useState<AdminCouponDto[]>([]);
  const [team, setTeam] = useState<ManagedUserDto[]>([]);
  const [userAllowedModules, setUserAllowedModules] = useState<string[] | null>(null);
  const [isStoreAdmin, setIsStoreAdmin] = useState(false);
  const [launchingTestMode, setLaunchingTestMode] = useState(false);
  const [segmentProfiles, setSegmentProfiles] = useState<AdminSegmentProfileDto[]>([]);

  const [storeProfile, setStoreProfile] = useState({
    legalName: "",
    tradeName: "",
    address: "",
    contactPhone: "",
    contactEmail: ""
  });
  const [brandingData, setBrandingData] = useState({
    logoUrl: "",
    coverImageUrl: "",
    slogan: "",
    primaryColorHex: "#1e293b",
    secondaryColorHex: "#f8fafc",
    accentColorHex: "#0f766e",
    announcementText: "",
    whatsAppNumber: "",
    instagramHandle: "",
    banners: [] as StoreBannerSnapshot[],
    schedule: DEFAULT_HOURS
  });

  const refreshStoreData = useCallback(async () => {
    const session = loadSession();
    if (!session || session.scope !== "Establishment") {
      router.replace(session?.storeSlug ? `/portal/${encodeURIComponent(session.storeSlug)}` : "/login");
      return;
    }
    setToken(session.accessToken);
    if (session.storeSlug) setSlug(session.storeSlug);

    const [meRes, brandRes, catRes, acaiRes, supRes, sheetSummaryRes, couponRes, userRes, comboRes, segRes] = await Promise.all([
      apiFetch<{ effectiveModules?: string[]; establishmentRole?: number | string; storeSlug?: string }>("/api/v1/auth/me", {}, session.accessToken),
      apiFetch<{
        legalName?: string;
        tradeName?: string;
        slug?: string;
        segmentCode?: string;
        cnpj?: string;
        address?: string;
        contactPhone?: string;
        contactEmail?: string;
        storeStatusMode?: "open" | "paused" | "closed";
        draft: {
          logoUrl?: string;
          coverImageUrl?: string;
          slogan?: string;
          primaryColorHex: string;
          secondaryColorHex: string;
          accentColorHex: string;
          announcementText?: string;
          whatsAppNumber?: string;
          instagramHandle?: string;
          operatingHoursJson?: string;
          isTemporarilyPaused?: boolean;
          banners?: StoreBannerSnapshot[];
        };
      }>("/api/v1/store/branding", {}, session.accessToken),
      apiFetch<{ categories: AdminCategoryDto[]; products: AdminProductDto[]; modifierGroups: AdminModifierGroupDto[] }>(
        "/api/v1/catalog/products",
        {},
        session.accessToken
      ),
      apiFetch<AdminAcaiConfigDto>("/api/v1/acai/config", {}, session.accessToken),
      apiFetch<AdminSupplyDto[]>("/api/v1/inventory/supplies", {}, session.accessToken),
      apiFetch<TechnicalSheetSummaryItem[]>("/api/v1/inventory/technical-sheets/summary", {}, session.accessToken),
      apiFetch<AdminCouponDto[]>("/api/v1/coupons", {}, session.accessToken),
      apiFetch<ManagedUserDto[]>("/api/v1/store/users", {}, session.accessToken),
      apiFetch<AdminComboExportDto[]>("/api/v1/catalog/combos", {}, session.accessToken),
      apiFetch<AdminSegmentProfileDto[]>("/api/v1/store/segments", {}, session.accessToken)
    ]);

    if (meRes.ok && meRes.data) {
      if (Array.isArray(meRes.data.effectiveModules)) {
        setUserAllowedModules(meRes.data.effectiveModules);
      }
      if (meRes.data.storeSlug) {
        setSlug(meRes.data.storeSlug);
        if (meRes.data.storeSlug !== session.storeSlug) {
          saveSession({ ...session, storeSlug: meRes.data.storeSlug });
        }
      }
      const roleVal = meRes.data.establishmentRole;
      setIsStoreAdmin(roleVal === 1 || String(roleVal).toLowerCase() === "administrator");
    }

    if (brandRes.ok && brandRes.data) {
      const d = brandRes.data.draft;
      const resolvedTheme: StoreBrandTheme = {
        tradeName: brandRes.data.tradeName || session.email,
        formattedCnpj: brandRes.data.cnpj || "",
        logoUrl: d.logoUrl,
        primaryColorHex: d.primaryColorHex,
        secondaryColorHex: d.secondaryColorHex,
        accentColorHex: d.accentColorHex
      };
      setTheme(resolvedTheme);
      setBrandThemeLoaded(true);
      seedStoreShellCache({
        theme: resolvedTheme,
        isPaused: Boolean(d.isTemporarilyPaused),
        statusMode: brandRes.data.storeStatusMode ?? (d.isTemporarilyPaused ? "paused" : "open"),
        statusKnown: true
      });
      if (brandRes.data.cnpj) setFormattedCnpj(brandRes.data.cnpj);
      if (brandRes.data.slug) setSlug(brandRes.data.slug);
      if (brandRes.data.segmentCode) setSegmentCode(brandRes.data.segmentCode);
      setIsPaused(Boolean(d.isTemporarilyPaused));
      setStoreProfile({
        legalName: brandRes.data.legalName || brandRes.data.tradeName || "",
        tradeName: brandRes.data.tradeName || "",
        address: brandRes.data.address || "",
        contactPhone: brandRes.data.contactPhone || "",
        contactEmail: brandRes.data.contactEmail || ""
      });

      let parsedSchedule = DEFAULT_HOURS;
      try {
        if (d.operatingHoursJson) {
          const arr = JSON.parse(d.operatingHoursJson) as StoreOperatingHoursEntry[];
          if (Array.isArray(arr) && arr.length > 0) parsedSchedule = arr;
        }
      } catch {
        // Mantém padrão semanal
      }

      setBrandingData({
        logoUrl: d.logoUrl || "",
        coverImageUrl: d.coverImageUrl || "",
        slogan: d.slogan || "",
        primaryColorHex: d.primaryColorHex,
        secondaryColorHex: d.secondaryColorHex,
        accentColorHex: d.accentColorHex,
        announcementText: d.announcementText || "",
        whatsAppNumber: d.whatsAppNumber || "",
        instagramHandle: d.instagramHandle || "",
        banners: d.banners || [],
        schedule: parsedSchedule
      });
    }

    if (catRes.ok && catRes.data) {
      setCategories(catRes.data.categories || []);
      setProducts(catRes.data.products || []);
      setModifierGroups(catRes.data.modifierGroups || []);
    }
    if (acaiRes.ok && acaiRes.data) setAcai(acaiRes.data);
    if (supRes.ok && supRes.data) setSupplies(supRes.data);
    if (sheetSummaryRes.ok && sheetSummaryRes.data) setTechSheetSummaries(sheetSummaryRes.data);
    if (couponRes.ok && couponRes.data) setCoupons(couponRes.data);
    if (userRes.ok && userRes.data) setTeam(userRes.data);
    if (comboRes.ok && comboRes.data) setCombos(comboRes.data);
    if (segRes.ok && Array.isArray(segRes.data)) setSegmentProfiles(segRes.data);
  }, []);

  useEffect(() => {
    void refreshStoreData();
  }, [refreshStoreData]);

  const handleReloadStoreData = useCallback(async () => {
    await refreshStoreData();
    router.refresh();
  }, [refreshStoreData, router]);

  async function launchAdminTestMode(target: "storefront" | "totem") {
    if (!token || !isStoreAdmin) return;
    setLaunchingTestMode(true);
    const res = await apiFetch<{ testModeToken: string }>("/api/v1/store/test-mode/token", { method: "POST" }, token);
    setLaunchingTestMode(false);
    if (!res.ok || !res.data?.testModeToken) {
      notifyAdmin(res.errorMessage || "Apenas o Administrador pode abrir o Modo Pedido Teste.");
      return;
    }
    const url =
      target === "totem"
        ? `/totem?slug=${encodeURIComponent(slug)}&testeToken=${encodeURIComponent(res.data.testModeToken)}`
        : `/loja/${encodeURIComponent(slug)}?testeToken=${encodeURIComponent(res.data.testModeToken)}`;
    if (typeof window !== "undefined") {
      window.open(url, "_blank", "noopener,noreferrer");
    }
  }

  async function toggleStoreOpenPause() {
    if (!token) return;
    const nextPaused = !isPaused;
    const res = await apiFetch(
      "/api/v1/store/pause",
      {
        method: "POST",
        body: JSON.stringify({
          isPaused: nextPaused,
          statusMode: nextPaused ? "paused" : "open",
          reason: nextPaused ? "Pausada temporariamente pelo gestor" : null
        })
      },
      token
    );
    if (res.ok) {
      setIsPaused(nextPaused);
      notifyAdmin(nextPaused ? "Loja pausada no cardápio digital." : "Loja reaberta para receber pedidos!");
      await handleReloadStoreData();
    }
  }

  const segLower = (segmentCode || "").toLowerCase();
  const activeSegProfile = segmentProfiles.find((s) => s.code.toLowerCase() === segLower);
  const supportsAcai = activeSegProfile ? activeSegProfile.supportsAcaiBuilder : segLower === "acaiteria" || segLower === "sorveteria";
  const supportsPizza = activeSegProfile ? Boolean(activeSegProfile.supportsPizzaBuilder) : segLower === "pizzaria";
  const supportsBurger = activeSegProfile ? Boolean(activeSegProfile.supportsBurgerBuilder) : segLower === "hamburgueria";
  const supportsSnack = activeSegProfile ? Boolean(activeSegProfile.supportsSnackBuilder) : segLower === "lanchonete";

  const modalityBuilderTab: { key: "acai" | "builder"; label: string } | null = supportsAcai
    ? { key: "acai", label: "Montador Açaí" }
    : supportsPizza
      ? { key: "builder", label: "Montador Pizza" }
      : supportsBurger
        ? { key: "builder", label: "Montador Hambúrguer" }
        : supportsSnack
          ? { key: "builder", label: "Montador Lanche" }
          : null;

  useEffect(() => {
    if (tab === "acai" && !supportsAcai) setTab("catalog");
    else if (tab === "builder" && !(supportsPizza || supportsBurger || supportsSnack)) setTab("catalog");
  }, [tab, supportsAcai, supportsPizza, supportsBurger, supportsSnack]);

  const allAdminTabs: Array<{ key: AdminTabKey; label: string; moduleCode: string }> = [
    { key: "catalog", label: "Cardápio", moduleCode: "catalog" },
    { key: "chat", label: "Chat de Clientes", moduleCode: "whatsapp" },
    { key: "whatsapp", label: "Bot WhatsApp & IA", moduleCode: "whatsapp" },
    { key: "reports", label: "Relatórios & Motoboys", moduleCode: "reports" },
    { key: "modifiers", label: "Grupos & Adicionais", moduleCode: "catalog" },
    ...(modalityBuilderTab ? [{ ...modalityBuilderTab, moduleCode: modalityBuilderTab.key === "acai" ? "acai" : "catalog" }] : []),
    { key: "coupons", label: "Cupons", moduleCode: "coupons" },
    { key: "printers", label: "Impressoras", moduleCode: "printing" },
    { key: "settings", label: "Configurações & PIX", moduleCode: "tenants" },
    { key: "branding", label: "Visual & Vitrine", moduleCode: "tenants" },
    { key: "data", label: "Importação & Limpeza", moduleCode: "data_lifecycle" },
    { key: "security", label: "Segurança / Firewall", moduleCode: "security" },
    { key: "team", label: "Equipe & Permissões", moduleCode: "security" }
  ];

  const adminTabs = userAllowedModules
    ? allAdminTabs.filter((t) => userAllowedModules.includes(t.moduleCode))
    : allAdminTabs;

  useEffect(() => {
    if (adminTabs.length > 0 && !adminTabs.some((t) => t.key === tab)) {
      setTab(adminTabs[0].key);
    } else if (userAllowedModules && adminTabs.length === 0) {
      if (userAllowedModules.includes("pdv")) router.replace("/pdv");
      else if (userAllowedModules.includes("orders")) router.replace("/pedidos");
      else if (userAllowedModules.includes("dining_hall")) router.replace("/salao");
      else if (userAllowedModules.includes("finance")) router.replace("/financeiro");
    }
  }, [tab, adminTabs, userAllowedModules, router]);

  return (
    <StoreBrandShell
      theme={brandThemeLoaded ? theme : undefined}
      activeSection="/admin"
      wideLayout
      onStoreStatusChanged={(paused) => setIsPaused(paused)}
    >
      {/* Cabeçalho Administrativo */}
      <StorePageHeader
        icon={<LayoutDashboard className="h-6 w-6" />}
        title="Painel do Estabelecimento"
        subtitle="Gerencie cardápio multi-segmento, grupos de personalização, estoque com perdas, promoções, entrega e visual da loja."
        badge={
          brandThemeLoaded && theme.tradeName ? (
            <span className="rounded-full border border-slate-200 bg-slate-100 px-3 py-0.5 text-xs font-bold text-slate-700">
              {theme.tradeName}
            </span>
          ) : undefined
        }
        rightSlot={
          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              onClick={toggleStoreOpenPause}
              className={`inline-flex items-center gap-1.5 rounded-full px-3.5 py-2 text-xs font-bold transition ${
                isPaused ? "bg-emerald-600 text-white hover:bg-emerald-700" : "bg-rose-100 text-rose-800 hover:bg-rose-200"
              }`}
            >
              {isPaused ? <Play className="h-3.5 w-3.5" /> : <Pause className="h-3.5 w-3.5" />}
              {isPaused ? "Reabrir Cardápio" : "Pausar Cardápio"}
            </button>

            <Link
              href={`/loja/${slug}`}
              target="_blank"
              style={{ backgroundColor: "var(--store-accent)" }}
              className="inline-flex items-center gap-1.5 rounded-full px-4 py-2 text-xs font-bold text-white shadow-sm"
            >
              Cardápio (/loja/{slug}) <ExternalLink className="h-3.5 w-3.5" />
            </Link>

            <Link
              href={`/totem?slug=${slug}`}
              target="_blank"
              className="inline-flex items-center gap-1.5 rounded-full border border-slate-200 bg-white px-3.5 py-2 text-xs font-bold text-slate-800 shadow-sm hover:bg-slate-50"
            >
              Totem <ExternalLink className="h-3.5 w-3.5" />
            </Link>

            {isStoreAdmin && (
              <>
                <button
                  type="button"
                  disabled={launchingTestMode}
                  onClick={() => void launchAdminTestMode("storefront")}
                  className="inline-flex items-center gap-1.5 rounded-full border border-amber-300 bg-amber-50 px-3.5 py-2 text-xs font-extrabold text-amber-950 shadow-sm hover:bg-amber-100 disabled:opacity-50"
                >
                  Pedido Teste (Cardápio)
                </button>
                <button
                  type="button"
                  disabled={launchingTestMode}
                  onClick={() => void launchAdminTestMode("totem")}
                  className="inline-flex items-center gap-1.5 rounded-full border border-amber-300 bg-amber-50 px-3.5 py-2 text-xs font-extrabold text-amber-950 shadow-sm hover:bg-amber-100 disabled:opacity-50"
                >
                  Pedido Teste (Totem)
                </button>
              </>
            )}

            <Link
              href="/integracoes"
              className="inline-flex items-center gap-1.5 rounded-full bg-slate-900 px-3.5 py-2 text-xs font-bold text-white shadow-sm hover:bg-slate-800"
            >
              Marketplaces (iFood / 99Food)
            </Link>
          </div>
        }
      />

      {msg && (
        <div className="mb-5 flex items-center justify-between rounded-2xl border border-emerald-200 bg-emerald-50 px-4 py-3 text-xs font-bold text-emerald-900 print:hidden">
          <span>{msg}</span>
          <button type="button" onClick={() => setMsg(null)} className="underline">Fechar</button>
        </div>
      )}

      {/* Abas filtradas estritamente pela modalidade ativa da loja */}
      <div className="mb-6 flex flex-wrap gap-2 print:hidden">
        {adminTabs.map((t) => (
          <button
            key={t.key}
            type="button"
            onClick={() => changeTab(t.key)}
            style={tab === t.key ? { backgroundColor: "var(--store-primary)", color: "#fff" } : undefined}
            className={`rounded-full border px-4 py-2 text-xs font-bold transition ${
              tab === t.key ? "border-transparent shadow-md" : "border-slate-200 bg-white text-slate-700 hover:border-slate-300 hover:bg-slate-50"
            }`}
          >
            {t.label}
          </button>
        ))}
      </div>

      {tab === "catalog" && (
        <AdminCatalogTab
          token={token}
          slug={slug}
          segmentCode={segmentCode}
          storeTradeName={theme.tradeName}
          logoUrl={brandingData.logoUrl}
          slogan={brandingData.slogan}
          primaryColorHex={brandingData.primaryColorHex}
          accentColorHex={brandingData.accentColorHex}
          formattedCnpj={formattedCnpj}
          storeAddress={storeProfile.address}
          whatsAppNumber={brandingData.whatsAppNumber || storeProfile.contactPhone}
          instagramHandle={brandingData.instagramHandle}
          categories={categories}
          products={products}
          modifierGroups={modifierGroups}
          techSheetSummaries={techSheetSummaries}
          combos={combos}
          onOpenTechSheetPdf={(s) => setPdfSheetModal(s)}
          onNotify={notifyAdmin}
          onReload={handleReloadStoreData}
        />
      )}

      {tab === "chat" && (
        <AdminCustomerChatPanel
          token={token}
          storeTradeName={theme.tradeName}
          prefillMessage={chatPrefill}
          initialConversationId={chatConvId}
          onNotify={notifyAdmin}
        />
      )}

      {tab === "whatsapp" && (
        <AdminWhatsAppBotPanel token={token} storeTradeName={theme.tradeName} onNotify={notifyAdmin} />
      )}

      {tab === "reports" && (
        <AdminReportsAndSettlementPanel
          token={token}
          storeTradeName={theme.tradeName}
          logoUrl={theme.logoUrl}
          formattedCnpj={formattedCnpj}
        />
      )}

      {tab === "coupons" && (
        <AdminCouponsPanel
          token={token}
          coupons={coupons}
          onSendInChat={(txt) => {
            setChatPrefill(txt);
            changeTab("chat");
          }}
          onNotify={notifyAdmin}
          onReload={handleReloadStoreData}
        />
      )}

      {tab === "printers" && <AdminPrintersPanel token={token} onNotify={notifyAdmin} />}

      {tab === "settings" && (
        <AdminOperationalSettingsPanel token={token} onNotify={notifyAdmin} onReload={handleReloadStoreData} />
      )}

      {tab === "security" && <AdminSecurityFirewallPanel token={token} />}

      {tab === "modifiers" && (
        <AdminModifiersTab
          token={token}
          groups={modifierGroups}
          supplies={supplies.map((s) => ({ id: s.id, name: s.name, contentUnitCode: s.contentUnitCode }))}
          onNotify={notifyAdmin}
          onReload={handleReloadStoreData}
        />
      )}

      {tab === "acai" && supportsAcai && (
        <AdminAcaiTab token={token} acai={acai} onNotify={notifyAdmin} onReload={handleReloadStoreData} />
      )}

      {tab === "builder" && (supportsPizza || supportsBurger || supportsSnack) && (
        <AdminSegmentBuilderTab
          token={token}
          segmentCode={segLower}
          categories={categories}
          products={products}
          modifierGroups={modifierGroups}
          onNotify={notifyAdmin}
          onReload={handleReloadStoreData}
          onOpenCatalog={() => changeTab("catalog")}
        />
      )}

      {tab === "branding" && (
        <AdminBrandingAndStoreTab
          token={token}
          slug={slug}
          initialProfile={storeProfile}
          initialBranding={brandingData}
          onNotify={notifyAdmin}
          onReload={handleReloadStoreData}
        />
      )}

      {tab === "data" && (
        <AdminStoreDataImportCleanupPanel
          token={token}
          storeTradeName={theme.tradeName}
          onNotify={notifyAdmin}
          onReload={handleReloadStoreData}
          onOpenCatalogTab={() => changeTab("catalog")}
        />
      )}

      {tab === "team" && (
        <AdminTeamTab token={token} team={team} onNotify={notifyAdmin} onReload={handleReloadStoreData} />
      )}

      <AdminTechSheetPdfModal
        token={token}
        sheet={pdfSheetModal}
        product={products.find((p) => p.id === pdfSheetModal?.productId)}
        supplies={supplies.map((s) => ({
          id: s.id,
          name: s.name,
          contentUnitCode: s.contentUnitCode,
          costPerContentUnit: s.costPerContentUnit
        }))}
        storeTradeName={theme.tradeName}
        logoUrl={theme.logoUrl}
        onSaved={handleReloadStoreData}
        onNotify={notifyAdmin}
        onClose={() => setPdfSheetModal(null)}
      />

      {msg && (
        <div
          role="status"
          aria-live="polite"
          className={`fixed bottom-5 right-5 z-50 flex max-w-md items-center gap-3 rounded-2xl border px-5 py-3.5 text-xs font-extrabold shadow-2xl print:hidden ${
            /erro|falh|inválid/i.test(msg)
              ? "border-rose-300 bg-rose-900 text-rose-50"
              : "border-emerald-300 bg-emerald-900 text-emerald-50"
          }`}
        >
          <span>{msg}</span>
          <button
            type="button"
            onClick={() => {
              setMsg(null);
              if (typeof window !== "undefined") window.sessionStorage.removeItem(ADMIN_TOAST_KEY);
            }}
            className="rounded px-1.5 py-0.5 text-xs opacity-75 hover:opacity-100"
            aria-label="Fechar notificação"
          >
            ✕
          </button>
        </div>
      )}
    </StoreBrandShell>
  );
}
