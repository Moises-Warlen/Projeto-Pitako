"use client";

import {
  ArrowRightLeft,
  Banknote,
  Bell,
  CalendarClock,
  Check,
  CreditCard,
  ExternalLink,
  Pencil,
  Percent,
  Plus,
  QrCode,
  RefreshCw,
  Split,
  Trash2,
  UtensilsCrossed,
  Wallet,
  X
} from "lucide-react";
import { useCallback, useEffect, useRef, useState } from "react";
import { QrCodeMatrix } from "@/components/QrCodeMatrix";
import { readCachedStoreBrandTheme, StoreBrandShell } from "@/components/StoreBrandShell";
import { StorePageHeader } from "@/components/StorePageHeader";
import { apiFetch, loadSession, resolveMediaUrl } from "@/lib/api";

interface SectorDto {
  id: string;
  name: string;
  displayOrder: number;
}
interface TableDto {
  id: string;
  sectorId: string;
  tableCode: string;
  capacity: number;
  qrCodeToken: string;
  status: string;
  currentTabId?: string | null;
}
interface TabItemDto {
  id: string;
  itemTitle: string;
  customizationSummary: string;
  unitPrice: number;
  quantity: number;
  lineSubtotal: number;
}
interface TabDto {
  id: string;
  tabCode: string;
  diningTableId?: string | null;
  customerName: string;
  guestCount: number;
  serviceChargePercent: number;
  status: string;
  itemsSubtotal: number;
  serviceChargeAmount: number;
  totalAmount: number;
  paidAmount: number;
  remainingBalance: number;
  items: TabItemDto[];
}
interface WaiterCallDto {
  id: string;
  diningTableId: string;
  tableCode: string;
  callType: string;
  status: string;
  customerNotes?: string | null;
  requestedAtUtc: string;
}
interface CatalogSimpleProd {
  id: string;
  name: string;
  basePrice: number;
}

export default function DiningHallPage() {
  const [token, setToken] = useState("");
  const [slug, setSlug] = useState("acai-demo");
  const [isDetached, setIsDetached] = useState(false);
  const [sectors, setSectors] = useState<SectorDto[]>([]);
  const [tables, setTables] = useState<TableDto[]>([]);
  const [openTabs, setOpenTabs] = useState<TabDto[]>([]);
  const [waiterCalls, setWaiterCalls] = useState<WaiterCallDto[]>([]);
  const [catalogProds, setCatalogProds] = useState<CatalogSimpleProd[]>([]);
  const [storeBrandMeta, setStoreBrandMeta] = useState<{ storeName?: string; logoUrl?: string | null } | null>(null);
  const [isStoreAdmin, setIsStoreAdmin] = useState(false);
  const [msg, setMsg] = useState<string | null>(null);

  const [selectedTabId, setSelectedTabId] = useState<string>("");
  const [comandaModalOpen, setComandaModalOpen] = useState<boolean>(false);
  const [qrPreviewTable, setQrPreviewTable] = useState<TableDto | null>(null);
  const [editingTable, setEditingTable] = useState<TableDto | null>(null);
  const [editTableCode, setEditTableCode] = useState("");
  const [editTableCap, setEditTableCap] = useState("4");
  const [editTableSectorId, setEditTableSectorId] = useState("");
  const [editTableActive, setEditTableActive] = useState(true);
  const [deleteConfirmTable, setDeleteConfirmTable] = useState<TableDto | null>(null);

  // Waiter call config (enable/disable & custom label per store)
  const [waiterCallEnabled, setWaiterCallEnabled] = useState(true);
  const [waiterCallStaffLabel, setWaiterCallStaffLabel] = useState("Garçom");
  const [savingWaiterCfg, setSavingWaiterCfg] = useState(false);
  const waiterCfgInitializedRef = useRef(false);

  // Service charge / tip ("gorjeta") optional config per store
  const [serviceChargeEnabled, setServiceChargeEnabled] = useState(false);
  const [serviceChargePercent, setServiceChargePercent] = useState("10");
  const [savingServiceCfg, setSavingServiceCfg] = useState(false);
  const serviceCfgInitializedRef = useRef(false);

  // Forms
  const [newSectorName, setNewSectorName] = useState("");
  const [newTableCode, setNewTableCode] = useState("");
  const [newTableCap, setNewTableCap] = useState("4");
  const [newTableSectorId, setNewTableSectorId] = useState("");

  const [openTabTableId, setOpenTabTableId] = useState("");
  const [openTabCustomer, setOpenTabCustomer] = useState("");
  const [addProdId, setAddProdId] = useState("");
  const [addCustomTitle, setAddCustomTitle] = useState("");
  const [addCustomPrice, setAddCustomPrice] = useState("19.90");
  const [addQty, setAddQty] = useState("1");

  const [transferTargetTableId, setTransferTargetTableId] = useState("");
  const [splitPayers, setSplitPayers] = useState("2");
  const [splitShares, setSplitShares] = useState<Array<{ payerIndex: number; amount: number }>>([]);
  const [payAmount, setPayAmount] = useState("");
  const [payMethod, setPayMethod] = useState<number>(2); // 2=PIX, 1=Dinheiro, 4=Crédito, 3=Débito, 5=Vale
  const [payCashTendered, setPayCashTendered] = useState("");
  const [payApplyTip, setPayApplyTip] = useState<boolean | null>(null);
  const [payingTab, setPayingTab] = useState(false);
  const [hasMercadoPagoPoint, setHasMercadoPagoPoint] = useState(false);
  const [pointTabCharge, setPointTabCharge] = useState<{ intentId: string; amount: number; statusText: string } | null>(null);
  const [sendingPointTab, setSendingPointTab] = useState(false);

  const [resTableId, setResTableId] = useState("");
  const [resName, setResName] = useState("");
  const [resPhone, setResPhone] = useState("");
  const [resSize, setResSize] = useState("4");
  const [resWhen, setResWhen] = useState(() => new Date(Date.now() + 3600000).toISOString().slice(0, 16));

  const reloadAll = useCallback(async () => {
    const session = loadSession();
    if (!session || session.scope !== "Establishment") {
      setMsg("Faça login em /login como estabelecimento para operar o Salão.");
      return;
    }
    setToken(session.accessToken);
    if (session.storeSlug) setSlug(session.storeSlug);

      const ovResPromise = apiFetch<{
        sectors: SectorDto[];
        tables: TableDto[];
        openTabs: TabDto[];
        waiterCalls: WaiterCallDto[];
        waiterCallConfig?: { enabled: boolean; staffLabel: string };
        serviceChargeConfig?: { enabled: boolean; percent: number };
        storeSlug?: string | null;
        storeBranding?: { storeName?: string; logoUrl?: string | null } | null;
      }>("/api/v1/dining/overview", {}, session.accessToken);
      const [ovRes, catRes, meRes, opsRes] = await Promise.all([
        ovResPromise,
        apiFetch<{ products: CatalogSimpleProd[] }>("/api/v1/catalog/products", {}, session.accessToken),
        apiFetch<{ establishmentRole?: number | string }>("/api/v1/auth/me", {}, session.accessToken),
        apiFetch<{ hasMercadoPagoToken?: boolean; mercadoPagoPointDeviceId?: string | null }>("/api/v1/store/operational-settings", {}, session.accessToken)
      ]);
      if (opsRes.ok && opsRes.data) {
        setHasMercadoPagoPoint(Boolean(opsRes.data.hasMercadoPagoToken && opsRes.data.mercadoPagoPointDeviceId));
      }
      if (meRes.ok && meRes.data) {
        const rv = meRes.data.establishmentRole;
        setIsStoreAdmin(rv === 1 || String(rv ?? "").toLowerCase() === "administrator");
      }

      if (ovRes.ok && ovRes.data) {
        if (ovRes.data.storeSlug) setSlug(ovRes.data.storeSlug);
        if (ovRes.data.storeBranding) {
          setStoreBrandMeta({
            storeName: ovRes.data.storeBranding.storeName,
            logoUrl: ovRes.data.storeBranding.logoUrl ?? null
          });
        }
        setSectors(ovRes.data.sectors);
        setTables(ovRes.data.tables);
        setOpenTabs(ovRes.data.openTabs);
        setWaiterCalls(ovRes.data.waiterCalls);
        if (ovRes.data.waiterCallConfig && !waiterCfgInitializedRef.current) {
          waiterCfgInitializedRef.current = true;
          setWaiterCallEnabled(ovRes.data.waiterCallConfig.enabled);
          setWaiterCallStaffLabel(ovRes.data.waiterCallConfig.staffLabel || "Garçom");
        }
        if (ovRes.data.serviceChargeConfig && !serviceCfgInitializedRef.current) {
          serviceCfgInitializedRef.current = true;
          setServiceChargeEnabled(ovRes.data.serviceChargeConfig.enabled);
          setServiceChargePercent(String(ovRes.data.serviceChargeConfig.percent ?? 10));
        }
      if (ovRes.data.sectors[0]) setNewTableSectorId((p) => p || ovRes.data!.sectors[0].id);
      if (ovRes.data.tables[0]) {
        setResTableId((p) => p || ovRes.data!.tables[0].id);
        setOpenTabTableId((p) => p || ovRes.data!.tables[0].id);
      }
      if (ovRes.data.openTabs[0]) {
        setSelectedTabId((prev) => (prev && ovRes.data!.openTabs.some((t) => t.id === prev) ? prev : ovRes.data!.openTabs[0].id));
      } else {
        setSelectedTabId("");
      }
    } else {
      setMsg(ovRes.errorMessage || "Erro ao carregar dados do salão.");
    }

    if (catRes.ok && catRes.data) setCatalogProds(catRes.data.products || []);
  }, []);

  useEffect(() => {
    if (typeof window === "undefined") return;
    const sp = new URLSearchParams(window.location.search);
    setIsDetached(sp.get("detached") === "1");
  }, []);

  useEffect(() => {
    void reloadAll();
    const id = setInterval(() => void reloadAll(), 3000);
    return () => clearInterval(id);
  }, [reloadAll]);

  useEffect(() => {
    if (!msg) return;
    const t = setTimeout(() => setMsg(null), 2500);
    return () => clearTimeout(t);
  }, [msg]);

  const activeTab = openTabs.find((t) => t.id === selectedTabId) ?? null;

  async function handleSaveWaiterCallConfig(e: React.FormEvent) {
    e.preventDefault();
    if (!token) return;
    setSavingWaiterCfg(true);
    try {
      const res = await apiFetch<{ enabled: boolean; staffLabel: string }>(
        "/api/v1/dining/waiter-call-config",
        {
          method: "PUT",
          body: JSON.stringify({
            enabled: waiterCallEnabled,
            staffLabel: waiterCallStaffLabel.trim() || "Garçom"
          })
        },
        token
      );
      if (res.ok && res.data) {
        setWaiterCallEnabled(res.data.enabled);
        setWaiterCallStaffLabel(res.data.staffLabel);
        waiterCfgInitializedRef.current = true;
        setMsg(
          res.data.enabled
            ? `Botão na mesa atualizado para "Chamar ${res.data.staffLabel}".`
            : "Chamado de atendimento nas mesas foi desabilitado."
        );
      } else {
        setMsg(res.errorMessage || "Erro ao salvar configuração de chamado.");
      }
    } finally {
      setSavingWaiterCfg(false);
    }
  }

  function openComandaModal(tabId: string) {
    setSelectedTabId(tabId);
    setSplitShares([]);
    setPayAmount("");
    setPayCashTendered("");
    setPayApplyTip(null);
    setComandaModalOpen(true);
  }

  async function handleSaveServiceChargeConfig(e: React.FormEvent) {
    e.preventDefault();
    if (!token) return;
    setSavingServiceCfg(true);
    try {
      const pct = Math.max(0, Math.min(30, Number(serviceChargePercent.replace(",", ".")) || 0));
      const res = await apiFetch<{ enabled: boolean; percent: number }>(
        "/api/v1/dining/service-charge-config",
        {
          method: "PUT",
          body: JSON.stringify({ enabled: serviceChargeEnabled, percent: pct })
        },
        token
      );
      if (res.ok && res.data) {
        setServiceChargeEnabled(res.data.enabled);
        setServiceChargePercent(String(res.data.percent));
        serviceCfgInitializedRef.current = true;
        setMsg(
          res.data.enabled
            ? `Gorjeta / Taxa de Serviço ativada em ${res.data.percent}% para as mesas!`
            : "Cobrança automática de gorjeta desabilitada."
        );
        await reloadAll();
      } else {
        setMsg(res.errorMessage || "Erro ao salvar taxa de serviço.");
      }
    } finally {
      setSavingServiceCfg(false);
    }
  }

  async function handleUpdateTable(e: React.FormEvent) {
    e.preventDefault();
    if (!editingTable) return;
    const res = await apiFetch(
      `/api/v1/dining/tables/${editingTable.id}`,
      {
        method: "PUT",
        body: JSON.stringify({
          sectorId: editTableSectorId || editingTable.sectorId,
          tableCode: editTableCode.trim(),
          capacity: Number(editTableCap) || 4,
          isActive: editTableActive
        })
      },
      token
    );
    if (res.ok) {
      setEditingTable(null);
      setMsg("Mesa atualizada com sucesso!");
      await reloadAll();
    } else {
      setMsg(res.errorMessage || "Não foi possível atualizar a mesa.");
    }
  }

  async function handleDeleteTable(table: TableDto) {
    const res = await apiFetch(`/api/v1/dining/tables/${table.id}`, { method: "DELETE" }, token);
    if (res.ok) {
      setDeleteConfirmTable(null);
      setMsg(`Mesa ${table.tableCode} excluída!`);
      await reloadAll();
    } else {
      setMsg(res.errorMessage || "Não foi possível excluir a mesa.");
    }
  }

  async function handleQuickOpenTableTab(table: TableDto) {
    if (!token) return;
    const pct = serviceChargeEnabled ? Math.max(0, Math.min(30, Number(serviceChargePercent.replace(",", ".")) || 0)) : 0;
    const res = await apiFetch<TabDto>(
      "/api/v1/dining/tabs",
      {
        method: "POST",
        body: JSON.stringify({
          customerName: `Mesa ${table.tableCode}`,
          guestCount: Math.max(1, table.capacity),
          diningTableId: table.id,
          serviceChargePercent: pct
        })
      },
      token
    );
    if (res.ok && res.data) {
      setMsg(`Comanda ${res.data.tabCode} aberta na Mesa ${table.tableCode}!`);
      await reloadAll();
      openComandaModal(res.data.id);
    } else {
      setMsg(res.errorMessage || "Erro ao abrir comanda da mesa.");
    }
  }

  async function handleReleaseEmptyTable(tableId: string, tableCode: string, tabId?: string) {
    const res = await apiFetch<{ releasedTableId?: string }>(
      `/api/v1/dining/tables/${tableId}/release`,
      { method: "POST" },
      token
    );
    if (res.ok) {
      setMsg(`Mesa ${tableCode} liberada para Livre (sem consumo)!`);
      if (tabId && selectedTabId === tabId) {
        setComandaModalOpen(false);
        setSelectedTabId("");
      }
      await reloadAll();
    } else {
      setMsg(res.errorMessage || "Não foi possível liberar a mesa.");
    }
  }

  async function handleCreateSector(e: React.FormEvent) {
    e.preventDefault();
    const res = await apiFetch("/api/v1/dining/sectors", { method: "POST", body: JSON.stringify({ name: newSectorName, displayOrder: sectors.length + 1 }) }, token);
    if (res.ok) {
      setNewSectorName("");
      setMsg("Setor criado!");
      await reloadAll();
    } else setMsg(res.errorMessage || "Erro ao criar setor.");
  }

  async function handleCreateTable(e: React.FormEvent) {
    e.preventDefault();
    const sid = newTableSectorId || sectors[0]?.id;
    if (!sid) return setMsg("Crie um setor antes de criar mesas.");
    const res = await apiFetch("/api/v1/dining/tables", { method: "POST", body: JSON.stringify({ sectorId: sid, tableCode: newTableCode, capacity: Number(newTableCap) || 4 }) }, token);
    if (res.ok) {
      setNewTableCode("");
      setMsg("Mesa cadastrada com QR Code exclusivo!");
      await reloadAll();
    } else setMsg(res.errorMessage || "Erro ao criar mesa.");
  }

  async function handleOpenTab(e: React.FormEvent) {
    e.preventDefault();
    const pct = serviceChargeEnabled ? Math.max(0, Math.min(30, Number(serviceChargePercent.replace(",", ".")) || 0)) : 0;
    const res = await apiFetch<TabDto>(
      "/api/v1/dining/tabs",
      {
        method: "POST",
        body: JSON.stringify({
          customerName: openTabCustomer,
          guestCount: 2,
          diningTableId: openTabTableId || null,
          serviceChargePercent: pct
        })
      },
      token
    );
    if (res.ok && res.data) {
      setOpenTabCustomer("");
      setMsg(`Comanda ${res.data.tabCode} aberta!`);
      await reloadAll();
      openComandaModal(res.data.id);
    } else setMsg(res.errorMessage || "Erro ao abrir comanda.");
  }

  async function handleAddTabItem(e: React.FormEvent) {
    e.preventDefault();
    if (!activeTab) return;
    const chosenProd = catalogProds.find((p) => p.id === addProdId);
    const title = chosenProd ? chosenProd.name : addCustomTitle;
    const price = chosenProd ? chosenProd.basePrice : Number(addCustomPrice);
    if (!title.trim()) return;

    const res = await apiFetch(
      `/api/v1/dining/tabs/${activeTab.id}/items`,
      { method: "POST", body: JSON.stringify({ productId: chosenProd?.id || null, itemTitle: title, unitPrice: price, quantity: Number(addQty) || 1 }) },
      token
    );
    if (res.ok) {
      setAddCustomTitle("");
      await reloadAll();
    } else setMsg(res.errorMessage || "Erro ao lançar item.");
  }

  async function handleCancelItem(itemId: string) {
    if (!activeTab) return;
    await apiFetch(`/api/v1/dining/tabs/${activeTab.id}/items/${itemId}`, { method: "DELETE" }, token);
    await reloadAll();
  }

  async function handleTransferTab() {
    if (!activeTab || !transferTargetTableId) return;
    const res = await apiFetch(`/api/v1/dining/tabs/${activeTab.id}/transfer`, { method: "POST", body: JSON.stringify({ targetTableId: transferTargetTableId }) }, token);
    if (res.ok) {
      setMsg("Comanda transferida de mesa!");
      await reloadAll();
    } else setMsg(res.errorMessage || "Não foi possível transferir.");
  }

  async function handleSplitBill() {
    if (!activeTab) return;
    const res = await apiFetch<Array<{ payerIndex: number; amount: number }>>(
      `/api/v1/dining/tabs/${activeTab.id}/split/${Math.max(1, Number(splitPayers) || 2)}`,
      {},
      token
    );
    if (res.ok && res.data) setSplitShares(res.data);
  }

  const storeTipPctNum = serviceChargeEnabled ? Math.max(0, Math.min(30, Number(serviceChargePercent.replace(",", ".")) || 0)) : 0;
  const activeTabEffectiveTipEnabled = activeTab
    ? payApplyTip !== null
      ? payApplyTip
      : activeTab.serviceChargePercent > 0
    : false;
  const activeTabEffectiveTipPct = activeTab
    ? activeTab.paidAmount > 0
      ? activeTab.serviceChargePercent
      : activeTabEffectiveTipEnabled
        ? activeTab.serviceChargePercent > 0
          ? activeTab.serviceChargePercent
          : storeTipPctNum > 0
            ? storeTipPctNum
            : 10
        : 0
    : 0;
  const activeTabPreviewTipAmount = activeTab
    ? Number(((activeTab.itemsSubtotal * activeTabEffectiveTipPct) / 100).toFixed(2))
    : 0;
  const activeTabPreviewTotal = activeTab
    ? activeTab.paidAmount > 0
      ? activeTab.totalAmount
      : Number((activeTab.itemsSubtotal + activeTabPreviewTipAmount).toFixed(2))
    : 0;
  const activeTabPreviewRemaining = activeTab
    ? Math.max(0, Number((activeTabPreviewTotal - activeTab.paidAmount).toFixed(2)))
    : 0;

  async function handlePayTab(e: React.FormEvent) {
    e.preventDefault();
    if (!activeTab || payingTab) return;
    const rawPay = Number(payAmount.replace(",", "."));
    const amt = payAmount.trim() && Number.isFinite(rawPay) && rawPay > 0 ? rawPay : activeTabPreviewRemaining;
    if (amt <= 0) {
      setMsg("Informe um valor válido maior que R$ 0,00 para receber.");
      return;
    }
    const rawTendered = Number(payCashTendered.replace(",", "."));
    const hasTendered = payMethod === 1 && payCashTendered.trim().length > 0 && Number.isFinite(rawTendered);
    if (hasTendered && rawTendered < amt) {
      setMsg("O valor em dinheiro entregue pelo cliente está menor que o valor a receber.");
      return;
    }

    setPayingTab(true);
    try {
      const payload: Record<string, unknown> = {
        amount: Number(amt.toFixed(2)),
        paymentMethod: payMethod,
        tenderedAmount: hasTendered ? Number(rawTendered.toFixed(2)) : undefined
      };
      if (activeTab.paidAmount === 0 && payApplyTip !== null) {
        payload.applyServiceCharge = payApplyTip;
        if (payApplyTip) {
          payload.customServiceChargePercent = activeTabEffectiveTipPct;
        }
      }
      const res = await apiFetch<TabDto>(
        `/api/v1/dining/tabs/${activeTab.id}/pay`,
        { method: "POST", body: JSON.stringify(payload) },
        token
      );
      if (res.ok && res.data) {
        setPayAmount("");
        setPayCashTendered("");
        setPayApplyTip(null);
        setSplitShares([]);
        if (res.data.status === "Closed" || res.data.remainingBalance <= 0) {
          setComandaModalOpen(false);
          setMsg("Conta quitada! Baixa de estoque, Histórico de Vendas e Kanban atualizados.");
        } else {
          setMsg(`Recebimento de R$ ${amt.toFixed(2)} registrado! Restante: R$ ${res.data.remainingBalance.toFixed(2)}.`);
        }
        if (typeof window !== "undefined") window.dispatchEvent(new Event("pitako:refresh-alerts"));
        await reloadAll();
      } else {
        setMsg(res.errorMessage || "Erro ao registrar pagamento.");
      }
    } finally {
      setPayingTab(false);
    }
  }

  async function handleSendTabToPoint() {
    if (!activeTab || sendingPointTab || !token) return;
    const rawPay = Number(payAmount.replace(",", "."));
    const amt = payAmount.trim() && Number.isFinite(rawPay) && rawPay > 0 ? rawPay : activeTabPreviewRemaining;
    if (amt <= 0) {
      setMsg("Informe um valor válido maior que R$ 0,00 para cobrar na maquininha Point.");
      return;
    }
    const paymentType = payMethod === 3 ? "debit_card" : payMethod === 2 ? "qr" : "credit_card";
    setSendingPointTab(true);
    try {
      const res = await apiFetch<{ ok: boolean; intentId?: string; errorMessage?: string }>(
        "/api/v1/payments/point/intent",
        {
          method: "POST",
          body: JSON.stringify({
            amount: Number(amt.toFixed(2)),
            paymentType,
            kind: "tab",
            tabId: activeTab.id,
            description: `Comanda ${activeTab.tabCode}`
          })
        },
        token
      );
      if (res.ok && res.data?.intentId) {
        setPointTabCharge({
          intentId: res.data.intentId,
          amount: amt,
          statusText: "Cobrança enviada para a maquininha Point! Aguardando cliente..."
        });
      } else {
        setMsg(res.errorMessage || "Não foi possível enviar cobrança à maquininha Point.");
      }
    } finally {
      setSendingPointTab(false);
    }
  }

  useEffect(() => {
    if (!pointTabCharge?.intentId || !token) return;
    let active = true;
    const timer = window.setInterval(async () => {
      const res = await apiFetch<{
        state: string;
        isApproved: boolean;
        isTerminalFailure: boolean;
        errorMessage?: string | null;
      }>(`/api/v1/payments/point/intent/${encodeURIComponent(pointTabCharge.intentId)}`, {}, token);
      if (!active || !res.ok || !res.data) return;
      if (res.data.isApproved) {
        window.clearInterval(timer);
        setPointTabCharge(null);
        setPayAmount("");
        setComandaModalOpen(false);
        setMsg(`Cobrança de R$ ${pointTabCharge.amount.toFixed(2)} APROVADA na Point! Comanda baixada automaticamente.`);
        if (typeof window !== "undefined") window.dispatchEvent(new Event("pitako:refresh-alerts"));
        await reloadAll();
      } else if (res.data.isTerminalFailure) {
        window.clearInterval(timer);
        setPointTabCharge(null);
        setMsg(res.data.errorMessage || `Transação Point encerrada: ${res.data.state}`);
      } else {
        setPointTabCharge((prev) =>
          prev ? { ...prev, statusText: `Status na Point: ${res.data?.state}...` } : prev
        );
      }
    }, 2000);
    return () => {
      active = false;
      window.clearInterval(timer);
    };
  }, [pointTabCharge?.intentId, token]); // eslint-disable-line react-hooks/exhaustive-deps

  async function handleReservation(e: React.FormEvent) {
    e.preventDefault();
    const res = await apiFetch(
      "/api/v1/dining/reservations",
      {
        method: "POST",
        body: JSON.stringify({
          tableId: resTableId,
          customerName: resName,
          customerPhone: resPhone,
          partySize: Number(resSize) || 2,
          reservedForUtc: new Date(resWhen).toISOString(),
          durationMinutes: 90
        })
      },
      token
    );
    if (res.ok) {
      setResName("");
      setResPhone("");
      setMsg("Reserva confirmada sem conflito de horário!");
      await reloadAll();
    } else setMsg(res.errorMessage || "Conflito de reserva detectado.");
  }

  async function handleWaiterCall(id: string, action: "acknowledge" | "complete") {
    await apiFetch(`/api/v1/dining/waiter-calls/${id}/${action}`, { method: "POST" }, token);
    if (typeof window !== "undefined") window.dispatchEvent(new Event("pitako:refresh-alerts"));
    await reloadAll();
  }

  const originUrl = typeof window !== "undefined" ? window.location.origin : "http://localhost:3000";

  return (
    <StoreBrandShell activeSection="/salao" wideLayout hideTopHeader={isDetached}>
      <StorePageHeader
        icon={<UtensilsCrossed className="h-6 w-6" />}
        title="Mesas | Comandas"
        subtitle="Reservas sem conflito, transferência de mesas, divisão exata em centavos e autoatendimento por QR Code."
        rightSlot={
          <div className="flex flex-wrap items-center gap-2">
            {isDetached && (
              <button
                type="button"
                data-testid="salao-detached-exit-btn"
                onClick={() => {
                  if (typeof window !== "undefined") {
                    const url = new URL(window.location.href);
                    url.searchParams.delete("detached");
                    window.location.href = url.toString();
                  }
                }}
                className="inline-flex items-center gap-1.5 rounded-full border border-slate-300 bg-white px-3.5 py-2 text-xs font-bold text-slate-700 hover:bg-slate-50"
              >
                Exibir Menu Completo
              </button>
            )}
            <button
              type="button"
              onClick={reloadAll}
              style={{ backgroundColor: "var(--store-primary)" }}
              className="inline-flex items-center gap-1.5 rounded-full px-4 py-2 text-xs font-bold text-white shadow-sm"
            >
              <RefreshCw className="h-3.5 w-3.5" /> Atualizar Mesas
            </button>
          </div>
        }
      />

      {msg && (
        <div className="mb-5 flex items-center justify-between rounded-2xl border border-slate-300 bg-white px-4 py-3 text-xs font-semibold text-slate-800">
          <span>{msg}</span>
          <button type="button" onClick={() => setMsg(null)} className="underline">Fechar</button>
        </div>
      )}

      {/* Chamados de Mesas Pendentes (Destacado até resolver) */}
      {waiterCalls.length > 0 && (
        <section
          data-testid="salao-pending-calls-banner"
          className="mb-6 rounded-2xl border-2 border-amber-400 bg-amber-50 p-4 shadow-md"
        >
          <h2 className="mb-2.5 flex items-center gap-2 text-sm font-extrabold text-amber-950">
            <Bell className="h-4 w-4 animate-bounce text-amber-700" />
            Notificações Pendentes nas Mesas ({waiterCalls.length})
          </h2>
          <div className="grid gap-2.5 sm:grid-cols-2 lg:grid-cols-3 text-xs">
            {waiterCalls.map((wc) => {
              const linkedTab = openTabs.find((x) => x.diningTableId === wc.diningTableId);
              return (
                <div key={wc.id} className="flex flex-col justify-between gap-2 rounded-xl border border-amber-200 bg-white p-3.5 shadow-sm">
                  <div>
                    <div className="flex items-center justify-between gap-2">
                      <p className="font-extrabold text-slate-900">
                        Mesa {wc.tableCode} · {wc.callType === "RequestBill" ? "Pedir a Conta" : `Chamar ${waiterCallStaffLabel}`}
                      </p>
                      <span className={`rounded-full px-2 py-0.5 text-[10px] font-bold ${wc.status === "Pending" ? "bg-rose-100 text-rose-700" : "bg-amber-100 text-amber-800"}`}>
                        {wc.status === "Pending" ? "Novo" : "Em atendimento"}
                      </span>
                    </div>
                    {wc.customerNotes && (
                      <p className="mt-1 rounded-lg bg-slate-50 px-2 py-1 font-medium text-slate-700">
                        {wc.customerNotes}
                      </p>
                    )}
                  </div>
                  <div className="flex flex-wrap items-center justify-end gap-1.5">
                    {linkedTab && (
                      <button
                        type="button"
                        onClick={() => openComandaModal(linkedTab.id)}
                        className="rounded-lg border border-violet-300 bg-violet-50 px-2.5 py-1 font-bold text-violet-900 hover:bg-violet-100"
                      >
                        Abrir Comanda
                      </button>
                    )}
                    {wc.status === "Pending" && (
                      <button
                        type="button"
                        onClick={() => handleWaiterCall(wc.id, "acknowledge")}
                        className="rounded-lg bg-amber-500 px-2.5 py-1 font-bold text-white hover:bg-amber-600"
                      >
                        Atender
                      </button>
                    )}
                    <button
                      type="button"
                      onClick={() => handleWaiterCall(wc.id, "complete")}
                      className="inline-flex items-center gap-1 rounded-lg bg-emerald-600 px-2.5 py-1 font-bold text-white hover:bg-emerald-700"
                    >
                      <Check className="h-3.5 w-3.5" /> Concluir
                    </button>
                  </div>
                </div>
              );
            })}
          </div>
        </section>
      )}

      <div className="grid gap-6 lg:grid-cols-3">
        {/* Mesas + Setores */}
        <div className="space-y-6 lg:col-span-2">
          <section className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
            <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
              <h2 className="text-base font-extrabold text-slate-900">Mapa de Mesas ({tables.length})</h2>
              {sectors.length > 0 && (
                <div className="flex flex-wrap gap-1.5 text-[11px]">
                  {sectors.map((sec) => (
                    <span key={sec.id} className="rounded-full border border-slate-200 bg-slate-100 px-2.5 py-0.5 font-semibold text-slate-700">
                      {sec.name}
                    </span>
                  ))}
                </div>
              )}
            </div>
            <div className="grid gap-3 sm:grid-cols-2 md:grid-cols-3 2xl:grid-cols-4 min-[1920px]:grid-cols-6">
              {tables.map((t) => {
                const tab = openTabs.find((x) => x.id === t.currentTabId || x.diningTableId === t.id);
                const occupied = Boolean(tab) || t.status === "Occupied" || t.status === "AwaitingPayment";
                const canReleaseWithoutConsumption =
                  (tab && tab.itemsSubtotal <= 0 && tab.paidAmount <= 0 && tab.items.length === 0) ||
                  (!tab && t.status !== "Available" && t.status !== "Inactive");
                const tableCalls = waiterCalls.filter((w) => w.diningTableId === t.id);
                const hasCall = tableCalls.length > 0;
                const isInactive = t.status === "Inactive";
                return (
                  <div
                    key={t.id}
                    data-testid={`salao-table-card-${t.tableCode}`}
                    className={`rounded-2xl border p-4 transition ${
                      hasCall
                        ? "border-2 border-amber-400 bg-amber-50 shadow-md"
                        : occupied
                          ? "border-amber-300 bg-amber-50/50"
                          : isInactive
                            ? "border-slate-200 bg-slate-100/80 opacity-75"
                            : "border-slate-200 bg-slate-50/60"
                    }`}
                  >
                    <div className="flex items-start justify-between gap-2">
                      <div>
                        <span className="text-base font-extrabold text-slate-900">Mesa {t.tableCode}</span>
                        <p className="text-[11px] text-slate-500">{t.capacity} lugares</p>
                      </div>
                      <div className="flex items-center gap-1">
                        <span
                          className={`rounded-full px-2 py-0.5 text-[10px] font-bold ${
                            hasCall
                              ? "animate-pulse bg-amber-500 text-white"
                              : occupied
                                ? "bg-amber-200 text-amber-900"
                                : isInactive
                                  ? "bg-slate-300 text-slate-700"
                                  : "bg-emerald-100 text-emerald-800"
                          }`}
                        >
                          {hasCall ? "Chamado!" : occupied ? "Ocupada" : isInactive ? "Inativa" : "Livre"}
                        </span>
                        <button
                          type="button"
                          data-testid={`salao-edit-table-${t.tableCode}`}
                          onClick={() => {
                            setEditingTable(t);
                            setEditTableCode(t.tableCode);
                            setEditTableCap(String(t.capacity));
                            setEditTableSectorId(t.sectorId);
                            setEditTableActive(t.status !== "Inactive");
                          }}
                          title={`Editar Mesa ${t.tableCode}`}
                          className="rounded-lg p-1 text-slate-500 hover:bg-white hover:text-slate-900"
                        >
                          <Pencil className="h-3.5 w-3.5" />
                        </button>
                        <button
                          type="button"
                          data-testid={`salao-delete-table-${t.tableCode}`}
                          onClick={() => setDeleteConfirmTable(t)}
                          title={`Excluir Mesa ${t.tableCode}`}
                          className="rounded-lg p-1 text-slate-400 hover:bg-rose-50 hover:text-rose-600"
                        >
                          <Trash2 className="h-3.5 w-3.5" />
                        </button>
                      </div>
                    </div>

                    {tab && (
                      <p className="mt-1.5 text-xs font-bold text-slate-800">
                        {tab.tabCode} · <span className="font-mono text-emerald-800">R$ {tab.remainingBalance.toFixed(2)}</span>
                      </p>
                    )}

                    <div className="mt-3 flex flex-wrap gap-1.5 text-xs">
                      {tab ? (
                        <button
                          type="button"
                          data-testid={`salao-manage-tab-${t.tableCode}`}
                          onClick={() => openComandaModal(tab.id)}
                          className="rounded-lg bg-slate-900 px-2.5 py-1.5 font-bold text-white shadow-xs transition hover:bg-violet-800"
                        >
                          Gerenciar Comanda
                        </button>
                      ) : (
                        <button
                          type="button"
                          data-testid={`salao-open-table-tab-${t.tableCode}`}
                          disabled={isInactive}
                          onClick={() => void handleQuickOpenTableTab(t)}
                          className="rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 font-semibold text-slate-800 hover:border-violet-400 hover:bg-violet-50 disabled:opacity-50"
                        >
                          + Abrir Comanda
                        </button>
                      )}
                      {canReleaseWithoutConsumption && (
                        <button
                          type="button"
                          data-testid={`salao-release-table-${t.tableCode}`}
                          onClick={() => void handleReleaseEmptyTable(t.id, t.tableCode, tab?.id)}
                          title="Cliente foi embora sem consumir? Liberar mesa agora"
                          className="rounded-lg border border-emerald-300 bg-emerald-50 px-2.5 py-1.5 font-bold text-emerald-800 hover:bg-emerald-100"
                        >
                          Liberar Mesa
                        </button>
                      )}
                      <button
                        type="button"
                        onClick={() => setQrPreviewTable(t)}
                        className="inline-flex items-center gap-1 rounded-lg border border-indigo-200 bg-white px-2 py-1.5 font-semibold text-indigo-700 hover:bg-indigo-50"
                      >
                        <QrCode className="h-3.5 w-3.5" /> QR
                      </button>
                    </div>
                  </div>
                );
              })}
            </div>
          </section>

          {/* Comanda Selecionada (Resumo Inline + Botão Abrir Modal Completo) */}
          {activeTab && (
            <section className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm space-y-4">
              <div className="flex flex-wrap items-center justify-between gap-2 border-b pb-3">
                <div>
                  <h2 className="flex items-center gap-2 text-base font-extrabold text-slate-900">
                    <UtensilsCrossed className="h-4 w-4 text-violet-700" /> Comanda {activeTab.tabCode} · {activeTab.customerName}
                  </h2>
                  <p className="text-xs text-slate-500">
                    Consumo: R$ {activeTab.itemsSubtotal.toFixed(2)} · Gorjeta ({activeTab.serviceChargePercent}%): R$ {activeTab.serviceChargeAmount.toFixed(2)} · Total:{" "}
                    <strong>R$ {activeTab.totalAmount.toFixed(2)}</strong> · Pago: R$ {activeTab.paidAmount.toFixed(2)} ·{" "}
                    <strong className="text-rose-700">Restante: R$ {activeTab.remainingBalance.toFixed(2)}</strong>
                  </p>
                </div>
                <div className="flex flex-wrap items-center gap-2">
                  <select value={selectedTabId} onChange={(e) => setSelectedTabId(e.target.value)} className="rounded-xl border px-3 py-1.5 text-xs font-bold">
                    {openTabs.map((t) => <option key={t.id} value={t.id}>{t.tabCode} ({t.customerName})</option>)}
                  </select>
                  <button
                    type="button"
                    onClick={() => openComandaModal(activeTab.id)}
                    className="inline-flex items-center gap-1.5 rounded-xl bg-emerald-600 px-3.5 py-2 text-xs font-extrabold text-white hover:bg-emerald-700"
                  >
                    <Wallet className="h-3.5 w-3.5" /> Receber / Gerenciar
                  </button>
                </div>
              </div>

              <div className="space-y-1.5 text-xs">
                {activeTab.items.length === 0 ? (
                  <p className="text-slate-500">Nenhum item lançado ainda nesta comanda. Clique em &quot;Receber / Gerenciar&quot; para lançar produtos.</p>
                ) : (
                  activeTab.items.map((it) => (
                    <div key={it.id} className="flex items-center justify-between rounded-xl bg-slate-50 px-3 py-2">
                      <span><strong>{it.quantity}x {it.itemTitle}</strong></span>
                      <div className="flex items-center gap-3">
                        <span className="font-mono font-bold">R$ {it.lineSubtotal.toFixed(2)}</span>
                        <button type="button" onClick={() => handleCancelItem(it.id)} className="text-rose-600"><Trash2 className="h-3.5 w-3.5" /></button>
                      </div>
                    </div>
                  ))
                )}
              </div>
            </section>
          )}
        </div>

        {/* Coluna Lateral: Chamado Mesa (Admin), Gorjeta Opcional (Admin), Abrir Comanda, Setor, Mesa, Reserva */}
        <div className="space-y-5 text-xs">
          {isStoreAdmin && (
          <>
          <form onSubmit={handleSaveWaiterCallConfig} className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm space-y-3">
            <div className="flex items-center justify-between gap-2">
              <h3 className="flex items-center gap-1.5 text-sm font-extrabold text-slate-900">
                <Bell className="h-4 w-4 text-amber-600" /> Chamado nas Mesas (QR Code)
              </h3>
              <span className={`rounded-full px-2.5 py-0.5 text-[10px] font-bold ${waiterCallEnabled ? "bg-emerald-100 text-emerald-800" : "bg-slate-100 text-slate-600"}`}>
                {waiterCallEnabled ? "Habilitado" : "Desabilitado"}
              </span>
            </div>

            <label className="flex cursor-pointer items-center justify-between gap-2 rounded-xl border border-slate-200 bg-slate-50 px-3 py-2.5">
              <span className="font-semibold text-slate-800">Permitir cliente chamar atendimento na mesa</span>
              <input
                type="checkbox"
                data-testid="salao-waiter-toggle"
                checked={waiterCallEnabled}
                onChange={(e) => setWaiterCallEnabled(e.target.checked)}
                className="h-4 w-4 accent-indigo-700"
              />
            </label>

            <label className="block">
              <span className="mb-1 block font-semibold text-slate-700">Nome exibido no botão (ex: Garçom, Atendente)</span>
              <input
                data-testid="salao-waiter-label-input"
                value={waiterCallStaffLabel}
                onChange={(e) => setWaiterCallStaffLabel(e.target.value)}
                disabled={!waiterCallEnabled}
                maxLength={40}
                placeholder="Garçom"
                className="w-full rounded-xl border border-slate-300 px-3 py-2 text-sm disabled:bg-slate-100 disabled:text-slate-400"
              />
            </label>

            <p className="text-[11px] text-slate-500">
              {waiterCallEnabled
                ? `Na tela da mesa aparecerá: "Chamar ${waiterCallStaffLabel.trim() || "Garçom"}".`
                : "O botão de chamado ficará oculto para os clientes na mesa."}
            </p>

            <button
              type="submit"
              data-testid="salao-waiter-save-btn"
              disabled={savingWaiterCfg}
              className="w-full rounded-xl bg-slate-900 py-2 font-bold text-white hover:bg-slate-800 disabled:opacity-50"
            >
              {savingWaiterCfg ? "Salvando..." : "Salvar Configuração do Chamado"}
            </button>
          </form>

          {/* Gorjeta / Taxa de Serviço Opcional */}
          <form onSubmit={handleSaveServiceChargeConfig} data-testid="salao-tip-config-card" className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm space-y-3">
            <div className="flex items-center justify-between gap-2">
              <h3 className="flex items-center gap-1.5 text-sm font-extrabold text-slate-900">
                <Percent className="h-4 w-4 text-emerald-600" /> Gorjeta / Taxa de Serviço
              </h3>
              <span className={`rounded-full px-2.5 py-0.5 text-[10px] font-bold ${serviceChargeEnabled ? "bg-emerald-100 text-emerald-800" : "bg-slate-100 text-slate-600"}`}>
                {serviceChargeEnabled ? `${serviceChargePercent}% Ativo` : "Opcional (Desativado)"}
              </span>
            </div>

            <label className="flex cursor-pointer items-center justify-between gap-2 rounded-xl border border-slate-200 bg-slate-50 px-3 py-2.5">
              <span className="font-semibold text-slate-800">Cobrar gorjeta nas mesas</span>
              <input
                type="checkbox"
                data-testid="salao-tip-toggle"
                checked={serviceChargeEnabled}
                onChange={(e) => setServiceChargeEnabled(e.target.checked)}
                className="h-4 w-4 accent-emerald-600"
              />
            </label>

            <label className="block">
              <span className="mb-1 block font-semibold text-slate-700">Percentual da gorjeta (%)</span>
              <input
                type="number"
                min="0"
                max="30"
                step="0.5"
                data-testid="salao-tip-percent-input"
                value={serviceChargePercent}
                onChange={(e) => setServiceChargePercent(e.target.value)}
                disabled={!serviceChargeEnabled}
                className="w-full rounded-xl border border-slate-300 px-3 py-2 text-sm font-mono font-bold disabled:bg-slate-100 disabled:text-slate-400"
              />
            </label>

            <button
              type="submit"
              data-testid="salao-tip-save-btn"
              disabled={savingServiceCfg}
              className="w-full rounded-xl bg-emerald-700 py-2 font-bold text-white hover:bg-emerald-800 disabled:opacity-50"
            >
              {savingServiceCfg ? "Salvando..." : "Salvar Regra de Gorjeta"}
            </button>
          </form>
          </>
          )}

          <form onSubmit={handleOpenTab} className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm space-y-2.5">
            <h3 className="flex items-center gap-1.5 text-sm font-extrabold text-slate-900"><Plus className="h-4 w-4" /> Abrir Nova Comanda</h3>
            <select value={openTabTableId} onChange={(e) => setOpenTabTableId(e.target.value)} className="w-full rounded-xl border px-3 py-2">
              <option value="">Balcão / Sem mesa</option>
              {tables.map((t) => <option key={t.id} value={t.id}>Mesa {t.tableCode}</option>)}
            </select>
            <input value={openTabCustomer} onChange={(e) => setOpenTabCustomer(e.target.value)} required placeholder="Nome do cliente / referência" className="w-full rounded-xl border px-3 py-2 text-sm" />
            <button type="submit" style={{ backgroundColor: "var(--store-primary)" }} className="w-full rounded-xl py-2.5 text-sm font-bold text-white">Abrir Comanda</button>
          </form>

          <form onSubmit={handleReservation} className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm space-y-2.5">
            <h3 className="flex items-center gap-1.5 text-sm font-extrabold text-slate-900"><CalendarClock className="h-4 w-4" /> Nova Reserva</h3>
            <select value={resTableId} onChange={(e) => setResTableId(e.target.value)} className="w-full rounded-xl border px-3 py-2">
              {tables.map((t) => <option key={t.id} value={t.id}>Mesa {t.tableCode} ({t.capacity} lug.)</option>)}
            </select>
            <input value={resName} onChange={(e) => setResName(e.target.value)} required placeholder="Nome do cliente" className="w-full rounded-xl border px-3 py-2" />
            <input value={resPhone} onChange={(e) => setResPhone(e.target.value)} required placeholder="Telefone" className="w-full rounded-xl border px-3 py-2" />
            <div className="grid grid-cols-2 gap-2">
              <input type="number" min="1" value={resSize} onChange={(e) => setResSize(e.target.value)} placeholder="Pessoas" className="rounded-xl border px-3 py-2" />
              <input type="datetime-local" value={resWhen} onChange={(e) => setResWhen(e.target.value)} className="rounded-xl border px-2 py-2" />
            </div>
            <button type="submit" className="w-full rounded-xl bg-slate-900 py-2 font-bold text-white">Confirmar Reserva</button>
          </form>

          <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm space-y-3">
            <h3 className="text-sm font-extrabold text-slate-900">Cadastrar Setor | Mesa</h3>
            <form onSubmit={handleCreateSector} className="flex gap-2">
              <input value={newSectorName} onChange={(e) => setNewSectorName(e.target.value)} required placeholder="Novo setor (ex: Varanda)" className="flex-1 rounded-xl border px-3 py-1.5" />
              <button type="submit" className="rounded-xl bg-slate-800 px-3 py-1.5 font-bold text-white">+</button>
            </form>
            <form onSubmit={handleCreateTable} className="space-y-2">
              {sectors.length > 0 && (
                <select value={newTableSectorId} onChange={(e) => setNewTableSectorId(e.target.value)} className="w-full rounded-xl border px-2.5 py-1.5">
                  {sectors.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
                </select>
              )}
              <div className="grid grid-cols-3 gap-2">
                <input value={newTableCode} onChange={(e) => setNewTableCode(e.target.value)} required placeholder="M03" className="rounded-xl border px-2.5 py-1.5" />
                <input type="number" min="1" value={newTableCap} onChange={(e) => setNewTableCap(e.target.value)} placeholder="Lug." className="rounded-xl border px-2.5 py-1.5" />
                <button type="submit" style={{ backgroundColor: "var(--store-accent)" }} className="rounded-xl font-bold text-white">+ Mesa</button>
              </div>
            </form>
          </div>
        </div>
      </div>

      {/* Modal Gerenciar Comanda & Recebimento Claro */}
      {comandaModalOpen && activeTab && (
        <div
          role="dialog"
          aria-modal="true"
          data-testid="salao-comanda-modal"
          className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/65 p-4 backdrop-blur-xs"
        >
          <div className="max-h-[92vh] w-full max-w-3xl overflow-y-auto rounded-3xl bg-white shadow-2xl">
            <div className="sticky top-0 z-10 flex items-center justify-between border-b border-slate-200 bg-slate-50 px-6 py-4">
              <div>
                <h3 className="flex items-center gap-2 text-base font-extrabold text-slate-900">
                  <UtensilsCrossed className="h-4 w-4 text-violet-700" />
                  Comanda {activeTab.tabCode} · {activeTab.customerName}
                </h3>
                <p className="text-xs text-slate-500">
                  Lance produtos, divida a conta ou finalize o pagamento com baixa automática no estoque e Kanban.
                </p>
              </div>
              <button
                type="button"
                aria-label="Fechar comanda"
                onClick={() => setComandaModalOpen(false)}
                className="rounded-xl p-1.5 text-slate-500 hover:bg-slate-200 hover:text-slate-900"
              >
                <X className="h-5 w-5" />
              </button>
            </div>

            <div className="space-y-5 p-6 text-xs">
              {/* Itens da Comanda */}
              <div className="space-y-2">
                <div className="flex items-center justify-between">
                  <span className="font-extrabold text-slate-800">Itens Consumidos ({activeTab.items.length})</span>
                  <span className="font-mono font-bold text-slate-700">Subtotal: R$ {activeTab.itemsSubtotal.toFixed(2)}</span>
                </div>
                {activeTab.items.length === 0 ? (
                  <p className="rounded-xl border border-dashed border-slate-200 bg-slate-50 p-4 text-center text-slate-500">
                    Nenhum item lançado ainda nesta comanda. Adicione produtos abaixo.
                  </p>
                ) : (
                  <div className="max-h-48 space-y-1.5 overflow-y-auto pr-1">
                    {activeTab.items.map((it) => (
                      <div key={it.id} className="flex items-center justify-between rounded-xl border border-slate-200/70 bg-slate-50 px-3 py-2">
                        <div>
                          <span className="font-bold text-slate-900">{it.quantity}x {it.itemTitle}</span>
                          {it.customizationSummary && it.customizationSummary !== "Padrão" && (
                            <p className="text-[11px] text-slate-500">{it.customizationSummary}</p>
                          )}
                        </div>
                        <div className="flex items-center gap-3">
                          <span className="font-mono font-extrabold text-slate-900">R$ {it.lineSubtotal.toFixed(2)}</span>
                          <button type="button" onClick={() => handleCancelItem(it.id)} className="rounded p-1 text-rose-600 hover:bg-rose-50" title="Cancelar item">
                            <Trash2 className="h-3.5 w-3.5" />
                          </button>
                        </div>
                      </div>
                    ))}
                  </div>
                )}

                {/* Lançar produto rápido */}
                <form onSubmit={handleAddTabItem} className="grid gap-2 pt-2 sm:grid-cols-5">
                  <select value={addProdId} onChange={(e) => setAddProdId(e.target.value)} className="rounded-xl border border-slate-300 px-2.5 py-2 sm:col-span-2">
                    <option value="">-- Item avulso / digitar --</option>
                    {catalogProds.map((p) => <option key={p.id} value={p.id}>{p.name} (R$ {p.basePrice.toFixed(2)})</option>)}
                  </select>
                  {!addProdId && (
                    <>
                      <input value={addCustomTitle} onChange={(e) => setAddCustomTitle(e.target.value)} required placeholder="Nome do item" className="rounded-xl border border-slate-300 px-2.5 py-2" />
                      <input type="number" step="0.01" value={addCustomPrice} onChange={(e) => setAddCustomPrice(e.target.value)} className="rounded-xl border border-slate-300 px-2.5 py-2 font-mono" />
                    </>
                  )}
                  <input type="number" min="1" value={addQty} onChange={(e) => setAddQty(e.target.value)} className="rounded-xl border border-slate-300 px-2.5 py-2 font-mono" />
                  <button type="submit" style={{ backgroundColor: "var(--store-primary)" }} className="rounded-xl px-3 py-2 font-bold text-white">
                    + Lançar
                  </button>
                </form>
              </div>

              {/* Transferir + Dividir Conta */}
              <div className="grid gap-3 border-t border-slate-200 pt-4 sm:grid-cols-2">
                <div className="space-y-2 rounded-2xl border border-slate-200 bg-slate-50 p-3.5">
                  <p className="font-extrabold text-slate-800"><ArrowRightLeft className="mr-1 inline h-3.5 w-3.5" /> Transferir Mesa</p>
                  <div className="flex gap-2">
                    <select value={transferTargetTableId} onChange={(e) => setTransferTargetTableId(e.target.value)} className="flex-1 rounded-xl border bg-white px-2.5 py-2">
                      <option value="">Escolher mesa destino...</option>
                      {tables.filter((t) => t.id !== activeTab.diningTableId && t.status !== "Inactive").map((t) => (
                        <option key={t.id} value={t.id}>Mesa {t.tableCode}</option>
                      ))}
                    </select>
                    <button type="button" onClick={handleTransferTab} className="rounded-xl bg-slate-900 px-3.5 py-2 font-bold text-white">Transferir</button>
                  </div>
                </div>

                <div className="space-y-2 rounded-2xl border border-slate-200 bg-slate-50 p-3.5">
                  <p className="font-extrabold text-slate-800"><Split className="mr-1 inline h-3.5 w-3.5" /> Dividir Conta (clique para usar valor)</p>
                  <div className="flex gap-2">
                    <input type="number" min="2" value={splitPayers} onChange={(e) => setSplitPayers(e.target.value)} className="w-16 rounded-xl border bg-white px-2.5 py-2 text-center font-mono font-bold" />
                    <button type="button" onClick={handleSplitBill} className="flex-1 rounded-xl bg-indigo-700 py-2 font-bold text-white hover:bg-indigo-800">Calcular Divisão</button>
                  </div>
                  {splitShares.length > 0 && (
                    <div className="flex flex-wrap gap-1.5 pt-1">
                      {splitShares.map((s) => (
                        <button
                          key={s.payerIndex}
                          type="button"
                          onClick={() => setPayAmount(s.amount.toFixed(2))}
                          className="rounded-lg border border-indigo-200 bg-white px-2 py-1 font-mono text-[11px] font-bold text-indigo-800 hover:bg-indigo-50"
                        >
                          P{s.payerIndex}: R$ {s.amount.toFixed(2)}
                        </button>
                      ))}
                    </div>
                  )}
                </div>
              </div>

              {/* Receber / Fechar Conta (Redesenhado e Claro) */}
              <form onSubmit={handlePayTab} data-testid="salao-checkout-form" className="rounded-2xl border-2 border-emerald-200 bg-emerald-50/60 p-4 space-y-4">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <h4 className="flex items-center gap-2 text-sm font-extrabold text-emerald-950">
                    <Wallet className="h-4 w-4 text-emerald-700" /> Receber / Fechar Conta da Mesa
                  </h4>
                  {activeTab.paidAmount === 0 && (
                    <label className="inline-flex cursor-pointer items-center gap-1.5 rounded-full border border-emerald-300 bg-white px-3 py-1 text-[11px] font-bold text-emerald-900">
                      <input
                        type="checkbox"
                        data-testid="salao-checkout-tip-checkbox"
                        checked={activeTabEffectiveTipEnabled}
                        onChange={(e) => setPayApplyTip(e.target.checked)}
                        className="h-3.5 w-3.5 accent-emerald-600"
                      />
                      <span>
                        Incluir Gorjeta ({activeTabEffectiveTipEnabled ? `${activeTabEffectiveTipPct}%` : "0%"})
                      </span>
                    </label>
                  )}
                </div>

                {/* Resumo Financeiro da Conta */}
                <div className="grid grid-cols-2 gap-2 rounded-xl border border-emerald-200 bg-white p-3 sm:grid-cols-4">
                  <div>
                    <div className="text-[10px] font-semibold text-slate-500">Consumo</div>
                    <div className="font-mono text-sm font-bold text-slate-900">R$ {activeTab.itemsSubtotal.toFixed(2)}</div>
                  </div>
                  <div>
                    <div className="text-[10px] font-semibold text-slate-500">Gorjeta ({activeTabEffectiveTipPct}%)</div>
                    <div className="font-mono text-sm font-bold text-slate-900">R$ {activeTabPreviewTipAmount.toFixed(2)}</div>
                  </div>
                  <div>
                    <div className="text-[10px] font-semibold text-slate-500">Já Pago</div>
                    <div className="font-mono text-sm font-bold text-emerald-700">R$ {activeTab.paidAmount.toFixed(2)}</div>
                  </div>
                  <div>
                    <div className="text-[10px] font-semibold text-emerald-800">Restante a Receber</div>
                    <div data-testid="salao-checkout-remaining" className="font-mono text-base font-black text-emerald-700">
                      R$ {activeTabPreviewRemaining.toFixed(2)}
                    </div>
                  </div>
                </div>

                {/* Forma de Pagamento */}
                <div>
                  <span className="mb-1.5 block font-bold text-slate-800">Forma de Pagamento</span>
                  <div className="grid grid-cols-2 gap-2 sm:grid-cols-5">
                    {[
                      { id: 2, label: "PIX", icon: <QrCode className="h-3.5 w-3.5" /> },
                      { id: 1, label: "Dinheiro", icon: <Banknote className="h-3.5 w-3.5" /> },
                      { id: 4, label: "Crédito", icon: <CreditCard className="h-3.5 w-3.5" /> },
                      { id: 3, label: "Débito", icon: <CreditCard className="h-3.5 w-3.5" /> },
                      { id: 5, label: "Vale Ref.", icon: <Wallet className="h-3.5 w-3.5" /> }
                    ].map((pm) => (
                      <button
                        key={pm.id}
                        type="button"
                        data-testid={`salao-pay-method-${pm.id}`}
                        onClick={() => {
                          setPayMethod(pm.id);
                          if (pm.id !== 1) setPayCashTendered("");
                        }}
                        className={`inline-flex items-center justify-center gap-1.5 rounded-xl border px-2.5 py-2.5 font-bold transition ${
                          payMethod === pm.id
                            ? "border-emerald-700 bg-emerald-700 text-white shadow-xs"
                            : "border-slate-200 bg-white text-slate-700 hover:bg-slate-50"
                        }`}
                      >
                        {pm.icon}
                        <span>{pm.label}</span>
                      </button>
                    ))}
                  </div>
                </div>

                <div className="grid gap-3 sm:grid-cols-2">
                  <label className="block">
                    <span className="mb-1 block font-bold text-slate-800">Valor a Receber Agora (R$)</span>
                    <div className="flex gap-1.5">
                      <input
                        type="number"
                        step="0.01"
                        data-testid="salao-pay-amount-input"
                        value={payAmount}
                        onChange={(e) => setPayAmount(e.target.value)}
                        placeholder={activeTabPreviewRemaining.toFixed(2)}
                        className="flex-1 rounded-xl border border-slate-300 bg-white px-3 py-2 font-mono text-sm font-bold"
                      />
                      <button
                        type="button"
                        onClick={() => setPayAmount(activeTabPreviewRemaining.toFixed(2))}
                        className="rounded-xl border border-emerald-300 bg-white px-3 py-2 text-[11px] font-bold text-emerald-800 hover:bg-emerald-50"
                      >
                        Total
                      </button>
                    </div>
                  </label>

                  {payMethod === 1 && (
                    <div className="space-y-1.5">
                      <label className="block">
                        <span className="mb-1 block font-bold text-slate-800">Valor Entregue em Dinheiro (Troco para R$)</span>
                        <input
                          type="number"
                          step="0.01"
                          data-testid="salao-cash-tendered-input"
                          value={payCashTendered}
                          onChange={(e) => setPayCashTendered(e.target.value)}
                          placeholder={`R$ ${(Number(payAmount.replace(",", ".")) || activeTabPreviewRemaining).toFixed(2)}`}
                          className="w-full rounded-xl border border-slate-300 bg-white px-3 py-2 font-mono text-sm font-bold"
                        />
                      </label>
                      {(() => {
                        const effectiveAmt = Number(payAmount.replace(",", ".")) || activeTabPreviewRemaining;
                        const tenderedNum = Number(payCashTendered.replace(",", "."));
                        const hasInput = payCashTendered.trim().length > 0 && Number.isFinite(tenderedNum);
                        const troco = hasInput ? Number((tenderedNum - effectiveAmt).toFixed(2)) : 0;
                        const insufficient = hasInput && tenderedNum < effectiveAmt;
                        return (
                          <div
                            data-testid="salao-cash-change-display"
                            className={`rounded-lg px-2.5 py-1 font-mono text-[11px] font-extrabold ${
                              insufficient
                                ? "bg-rose-100 text-rose-700"
                                : troco > 0
                                  ? "bg-emerald-100 text-emerald-900"
                                  : "bg-white text-slate-600"
                            }`}
                          >
                            {insufficient ? "Valor entregue menor que o valor cobrado" : `Troco a devolver: R$ ${Math.max(0, troco).toFixed(2)}`}
                          </div>
                        );
                      })()}
                    </div>
                  )}
                </div>

                <div className="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between">
                  <p className="text-[11px] font-medium text-emerald-900">
                    Ao quitar: baixa automática de estoque, registro no Histórico de Vendas e status Pago no Kanban.
                  </p>
                  <div className="flex flex-wrap items-center gap-2">
                    {activeTab.items.length === 0 && activeTab.paidAmount <= 0 && activeTab.totalAmount <= 0 && activeTab.diningTableId && (
                      <button
                        type="button"
                        data-testid="salao-modal-release-btn"
                        onClick={() => {
                          const linkedT = tables.find((tbl) => tbl.id === activeTab.diningTableId);
                          void handleReleaseEmptyTable(
                            activeTab.diningTableId!,
                            linkedT?.tableCode || activeTab.tabCode,
                            activeTab.id
                          );
                        }}
                        className="rounded-xl border border-amber-300 bg-amber-50 px-4 py-3 text-xs font-extrabold text-amber-900 hover:bg-amber-100"
                      >
                        Liberar Mesa (Sem Consumo)
                      </button>
                    )}
                    <button
                      type="submit"
                      data-testid="salao-confirm-pay-btn"
                      disabled={payingTab || activeTabPreviewRemaining <= 0}
                      className="rounded-xl bg-emerald-700 px-6 py-3 text-xs font-extrabold text-white shadow-sm transition hover:bg-emerald-800 disabled:cursor-not-allowed disabled:opacity-50"
                    >
                      {payingTab ? "Recebendo..." : "Confirmar Recebimento"}
                    </button>
                    {hasMercadoPagoPoint && (payMethod === 2 || payMethod === 3 || payMethod === 4) && (
                      <button
                        type="button"
                        data-testid="salao-send-point-btn"
                        disabled={payingTab || sendingPointTab || activeTabPreviewRemaining <= 0 || Boolean(pointTabCharge)}
                        onClick={() => void handleSendTabToPoint()}
                        className="rounded-xl bg-sky-600 px-5 py-3 text-xs font-extrabold text-white shadow-sm transition hover:bg-sky-700 disabled:opacity-50"
                      >
                        {sendingPointTab ? "Enviando p/ Point..." : "Enviar Valor p/ Maquininha Point"}
                      </button>
                    )}
                  </div>
                </div>
                {pointTabCharge && (
                  <div className="mt-2 rounded-xl border border-sky-300 bg-sky-50 p-3 text-xs text-sky-950">
                    <div className="flex items-center justify-between">
                      <span className="font-extrabold">Point Ativa · R$ {pointTabCharge.amount.toFixed(2)}</span>
                      <button
                        type="button"
                        onClick={() => setPointTabCharge(null)}
                        className="rounded border border-sky-300 bg-white px-2 py-0.5 text-[11px] font-bold text-sky-800"
                      >
                        Cancelar
                      </button>
                    </div>
                    <p className="mt-1 text-[11px] text-sky-800">{pointTabCharge.statusText}</p>
                  </div>
                )}
              </form>
            </div>
          </div>
        </div>
      )}

      {/* Modal Editar Mesa */}
      {editingTable && (
        <div role="dialog" aria-modal="true" data-testid="salao-edit-table-modal" className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4 backdrop-blur-xs">
          <form onSubmit={handleUpdateTable} className="w-full max-w-md space-y-4 rounded-3xl bg-white p-6 shadow-2xl text-xs">
            <div className="flex items-center justify-between">
              <h3 className="text-base font-extrabold text-slate-900">Editar Mesa {editingTable.tableCode}</h3>
              <button type="button" onClick={() => setEditingTable(null)} className="rounded-lg p-1 text-slate-400 hover:bg-slate-100">
                <X className="h-4 w-4" />
              </button>
            </div>
            <div className="space-y-3">
              <label className="block">
                <span className="mb-1 block font-bold text-slate-700">Setor</span>
                <select value={editTableSectorId} onChange={(e) => setEditTableSectorId(e.target.value)} className="w-full rounded-xl border border-slate-300 px-3 py-2">
                  {sectors.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
                </select>
              </label>
              <div className="grid grid-cols-2 gap-3">
                <label className="block">
                  <span className="mb-1 block font-bold text-slate-700">Número / Código</span>
                  <input
                    data-testid="salao-edit-table-code-input"
                    value={editTableCode}
                    onChange={(e) => setEditTableCode(e.target.value)}
                    required
                    className="w-full rounded-xl border border-slate-300 px-3 py-2 font-bold"
                  />
                </label>
                <label className="block">
                  <span className="mb-1 block font-bold text-slate-700">Lugares (Capacidade)</span>
                  <input
                    type="number"
                    min="1"
                    data-testid="salao-edit-table-cap-input"
                    value={editTableCap}
                    onChange={(e) => setEditTableCap(e.target.value)}
                    required
                    className="w-full rounded-xl border border-slate-300 px-3 py-2 font-mono font-bold"
                  />
                </label>
              </div>
              <label className="flex cursor-pointer items-center justify-between rounded-xl border border-slate-200 bg-slate-50 px-3 py-2.5">
                <span className="font-semibold text-slate-800">Mesa Ativa para Atendimento</span>
                <input type="checkbox" checked={editTableActive} onChange={(e) => setEditTableActive(e.target.checked)} className="h-4 w-4 accent-violet-700" />
              </label>
            </div>
            <div className="flex justify-end gap-2 pt-2">
              <button type="button" onClick={() => setEditingTable(null)} className="rounded-xl border px-4 py-2 font-bold text-slate-700">Cancelar</button>
              <button type="submit" data-testid="salao-edit-table-save-btn" className="rounded-xl bg-slate-900 px-5 py-2 font-bold text-white hover:bg-violet-800">Salvar Alterações</button>
            </div>
          </form>
        </div>
      )}

      {/* Modal Excluir Mesa */}
      {deleteConfirmTable && (
        <div role="dialog" aria-modal="true" data-testid="salao-delete-table-modal" className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4 backdrop-blur-xs">
          <div className="w-full max-w-sm space-y-4 rounded-3xl bg-white p-6 shadow-2xl text-xs">
            <h3 className="text-base font-extrabold text-slate-900">Excluir Mesa {deleteConfirmTable.tableCode}?</h3>
            <p className="text-slate-600">
              Esta ação remove a mesa do mapa do salão. Mesas com comanda aberta precisam ser fechadas antes.
            </p>
            <div className="flex justify-end gap-2">
              <button type="button" onClick={() => setDeleteConfirmTable(null)} className="rounded-xl border px-4 py-2 font-bold text-slate-700">Cancelar</button>
              <button
                type="button"
                data-testid="salao-delete-table-confirm-btn"
                onClick={() => void handleDeleteTable(deleteConfirmTable)}
                className="rounded-xl bg-rose-600 px-4 py-2 font-bold text-white hover:bg-rose-700"
              >
                Excluir Mesa
              </button>
            </div>
          </div>
        </div>
      )}

      {/* Modal QR Code da Mesa */}
      {qrPreviewTable && (() => {
        const cachedBrand = readCachedStoreBrandTheme();
        const activeSlug = loadSession()?.storeSlug || slug;
        const activeLogoUrl = storeBrandMeta?.logoUrl || cachedBrand?.logoUrl || null;
        const activeStoreName = storeBrandMeta?.storeName || cachedBrand?.tradeName || "Cardápio da Loja";
        const resolvedLogo = resolveMediaUrl(activeLogoUrl);
        const mesaUrl = `${originUrl}/mesa/${activeSlug}/${qrPreviewTable.qrCodeToken}`;
        return (
        <div role="dialog" aria-modal="true" data-testid="salao-qr-modal" className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4 backdrop-blur-sm">
          <div className="w-full max-w-sm rounded-3xl bg-white p-6 text-center shadow-2xl">
            {resolvedLogo && (
              <div className="mb-3 flex items-center justify-center gap-2">
                <img
                  src={resolvedLogo}
                  alt={`Logo ${activeStoreName}`}
                  data-testid="salao-qr-store-logo"
                  className="h-9 w-9 rounded-lg border border-slate-200 bg-white object-contain p-0.5"
                />
                <span className="text-sm font-extrabold text-slate-800">{activeStoreName}</span>
              </div>
            )}
            <h3 className="text-lg font-extrabold text-slate-900">QR Code · Mesa {qrPreviewTable.tableCode}</h3>
            <p className="mt-1 text-xs text-slate-500">O cliente escaneia para abrir o cardápio de {activeStoreName}, pedir itens ou chamar atendimento.</p>
            <div className="my-5 flex justify-center">
              <QrCodeMatrix
                value={mesaUrl}
                size={200}
                alt={`QR Mesa ${qrPreviewTable.tableCode}`}
                logoUrl={activeLogoUrl}
                logoAlt={`Logo ${activeStoreName}`}
              />
            </div>
            <div className="flex gap-2">
              <a
                href={`/mesa/${activeSlug}/${qrPreviewTable.qrCodeToken}`}
                target="_blank"
                rel="noopener noreferrer"
                data-testid="salao-qr-open-link"
                style={{ backgroundColor: "var(--store-primary)" }}
                className="inline-flex flex-1 items-center justify-center gap-1.5 rounded-xl px-3 py-2.5 text-xs font-bold text-white shadow-sm hover:opacity-95"
              >
                <ExternalLink className="h-3.5 w-3.5" /> Abrir Mesa
              </a>
              <button
                type="button"
                data-testid="salao-qr-close-btn"
                onClick={() => setQrPreviewTable(null)}
                className="flex-1 rounded-xl border border-slate-300 py-2.5 text-xs font-bold text-slate-700 hover:bg-slate-50"
              >
                Fechar
              </button>
            </div>
          </div>
        </div>
        );
      })()}
    </StoreBrandShell>
  );
}
