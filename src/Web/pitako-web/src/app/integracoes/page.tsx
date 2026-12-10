"use client";

import { CheckCircle2, PlugZap, RefreshCw, Scale, Trash2, WifiOff } from "lucide-react";
import Link from "next/link";
import { useCallback, useEffect, useState } from "react";
import { StoreBrandShell } from "@/components/StoreBrandShell";
import { StorePageHeader } from "@/components/StorePageHeader";
import { API_BASE_URL, apiFetch, loadSession } from "@/lib/api";
import { readScaleViaLocalAgent } from "@/lib/localAgentBridge";

interface CapabilityDto {
  provider: number;
  providerKey: string;
  displayName: string;
  authKind: string;
  supportsOrderConfirmation: boolean;
  supportsOrderDispatch: boolean;
  supportsOrderCancellation: boolean;
  supportsItemPauseToggle: boolean;
  supportsCatalogPriceSync: boolean;
  supportsStoreOpenCloseToggle: boolean;
  supportsWebhookHmacSignature: boolean;
  supportsBulkMenuActions: boolean;
}

interface PartnerAccountDto {
  id: string;
  provider: number;
  providerName: string;
  accountLabel: string;
  clientOrMerchantIdentifier: string;
  isActive: boolean;
  lastHealthCheckUtc?: string | null;
}

interface StoreBindingDto {
  id: string;
  partnerAccountId: string;
  provider: number;
  providerName: string;
  externalMerchantId: string;
  externalStoreName: string;
  status: string;
  statusCode: number;
  autoAcceptOrders: boolean;
  lastSyncUtc?: string | null;
  lastError?: string | null;
}

interface InboundEventDto {
  id: string;
  provider: string;
  externalEventId: string;
  externalOrderId: string;
  externalMerchantId: string;
  eventType: string;
  syncStatus: string;
  signatureVerified: boolean;
  normalizedCustomerName?: string | null;
  normalizedTotal: number;
  internalOrderId?: string | null;
  failureReason?: string | null;
  receivedAtUtc: string;
}

interface CatalogMappingDto {
  id: string;
  storeBindingId: string;
  internalProductId: string;
  internalItemTitle: string;
  externalSkuCode: string;
  lastSyncedPrice: number;
  isPausedExternally: boolean;
}

interface PlatformIFoodDto {
  configured: boolean;
  source: string;
  clientId: string;
  maskedSecret: string;
  accountLabel: string;
  mode: string;
  centralizedWebhookUrl: string;
  storeWebhookUrl: string;
}

interface IFoodMerchantOptionDto {
  id: string;
  name: string;
  corporateName?: string | null;
  status?: string | null;
  alreadyBound?: boolean;
}

interface OverviewDto {
  storeSlug: string;
  storeTradeName: string;
  platformIFood?: PlatformIFoodDto;
  capabilities: CapabilityDto[];
  accounts: PartnerAccountDto[];
  bindings: StoreBindingDto[];
  inboundEvents: InboundEventDto[];
  mappings: CatalogMappingDto[];
}

interface CatalogQuickProduct {
  id: string;
  name: string;
  basePrice: number;
}

interface ScaleDeviceDto {
  id: string;
  name: string;
  manufacturer: string;
  manufacturerCode: number;
  connectionType: string;
  connectionTypeCode: number;
  protocolProfile: string;
  endpointOrPort: string;
  baudRate: number;
  allowManualFallback: boolean;
  isDefault: boolean;
  isActive: boolean;
  connectionStatus: string;
  isConnected: boolean;
  lastCheckedAtUtc?: string | null;
  lastConnectedAtUtc?: string | null;
  lastWeightGrams?: number | null;
  lastStatusMessage?: string | null;
}

interface TarePresetDto {
  id: string;
  name: string;
  tareWeightGrams: number;
  isActive: boolean;
}

function brl(v?: number | null): string {
  return Number(v ?? 0).toLocaleString("pt-BR", { style: "currency", currency: "BRL" });
}

export default function StoreMarketplacesPage() {
  const [token, setToken] = useState("");
  const [overview, setOverview] = useState<OverviewDto | null>(null);
  const [catalogProducts, setCatalogProducts] = useState<CatalogQuickProduct[]>([]);
  const [loading, setLoading] = useState(true);
  const [msg, setMsg] = useState<{ type: "ok" | "err" | "info"; text: string } | null>(null);

  useEffect(() => {
    if (!msg) return;
    const t = setTimeout(() => setMsg(null), 2600);
    return () => clearTimeout(t);
  }, [msg]);

  // Connect Account form
  const [provider, setProvider] = useState<number>(1);
  const [accountLabel, setAccountLabel] = useState("Conta Principal iFood");
  const [clientId, setClientId] = useState("");
  const [rawSecret, setRawSecret] = useState("");

  // Bind external store form
  const [bindAccountId, setBindAccountId] = useState("");
  const [extMerchantId, setExtMerchantId] = useState("");
  const [extStoreName, setExtStoreName] = useState("");
  const [autoAcceptOrders, setAutoAcceptOrders] = useState(true);

  // Catalog SKU mapping form
  const [mapBindingId, setMapBindingId] = useState("");
  const [mapProductId, setMapProductId] = useState("");
  const [mapExternalSku, setMapExternalSku] = useState("");

  // Simulate order customer name
  const [simCustomer, setSimCustomer] = useState("");

  // iFood Live API discovery & sync state
  const [ifoodMerchants, setIfoodMerchants] = useState<IFoodMerchantOptionDto[]>([]);
  const [ifoodDiscoveredAccountId, setIfoodDiscoveredAccountId] = useState<string>("");
  const [ifoodDiscoveryHint, setIfoodDiscoveryHint] = useState<string | null>(null);
  const [ifoodMerchantIdInput, setIfoodMerchantIdInput] = useState("");
  const [ifoodStoreNameInput, setIfoodStoreNameInput] = useState("");
  const [ifoodBusy, setIfoodBusy] = useState(false);

  // Store Scale (Balança) configuration state
  const [scaleDevices, setScaleDevices] = useState<ScaleDeviceDto[]>([]);
  const [tarePresets, setTarePresets] = useState<TarePresetDto[]>([]);
  const [editingScaleId, setEditingScaleId] = useState<string | null>(null);
  const [scaleName, setScaleName] = useState("Balança Balcão Principal");
  const [scaleManufacturer, setScaleManufacturer] = useState<number>(1);
  const [scaleConnType, setScaleConnType] = useState<number>(3);
  const [scaleEndpoint, setScaleEndpoint] = useState("192.168.1.50:4001");
  const [scaleBaudRate, setScaleBaudRate] = useState<number>(9600);
  const [scaleProtocol, setScaleProtocol] = useState("TOLEDO_PRT");
  const [scaleAllowFallback, setScaleAllowFallback] = useState(true);
  const [scaleIsDefault, setScaleIsDefault] = useState(true);
  const [testingScaleId, setTestingScaleId] = useState<string | null>(null);
  const [tareName, setTareName] = useState("");
  const [tareGrams, setTareGrams] = useState("30");

  const loadData = useCallback(async () => {
    const session = loadSession();
    if (!session || session.scope !== "Establishment") {
      setToken("");
      setLoading(false);
      setMsg({
        type: "info",
        text: "Entre com o usuário da loja (/login ou /portal/[slug]) para gerenciar as integrações iFood, 99Food, Rappi, Balança e webhooks desta loja.",
      });
      return;
    }

    try {
      setToken(session.accessToken);
      setLoading(true);
      const [ovRes, catRes, scaleRes] = await Promise.all([
        apiFetch<OverviewDto>("/api/v1/marketplaces/overview", {}, session.accessToken),
        apiFetch<{ products: CatalogQuickProduct[] }>("/api/v1/catalog/products", {}, session.accessToken),
        apiFetch<{ devices: ScaleDeviceDto[]; tarePresets: TarePresetDto[] }>("/api/v1/weighing/devices", {}, session.accessToken),
      ]);

      if (ovRes.ok && ovRes.data) {
        setOverview(ovRes.data);
        if (ovRes.data.accounts.length > 0) {
          setBindAccountId((prev) => prev || ovRes.data!.accounts[0].id);
        }
        if (ovRes.data.bindings.length > 0) {
          setMapBindingId((prev) => prev || ovRes.data!.bindings[0].id);
        }
        setMsg(null);
      } else {
        setMsg({ type: "err", text: ovRes.errorMessage || "Erro ao carregar integrações da loja." });
      }

      if (scaleRes.ok && scaleRes.data) {
        setScaleDevices(scaleRes.data.devices ?? []);
        setTarePresets(scaleRes.data.tarePresets ?? []);
      }

      if (catRes.ok && catRes.data?.products) {
        setCatalogProducts(catRes.data.products);
        if (catRes.data.products.length > 0) {
          setMapProductId((prev) => prev || catRes.data!.products[0].id);
        }
      }
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadData();
  }, [loadData]);

  async function handleConnectAccount(e: React.FormEvent) {
    e.preventDefault();
    const res = await apiFetch<PartnerAccountDto>(
      "/api/v1/marketplaces/accounts",
      {
        method: "POST",
        body: JSON.stringify({
          provider,
          accountLabel: accountLabel.trim(),
          clientOrMerchantIdentifier: clientId.trim(),
          rawSecretPayload: rawSecret.trim(),
        }),
      },
      token
    );
    if (res.ok && res.data) {
      setClientId("");
      setRawSecret("");
      setBindAccountId(res.data.id);
      setMsg({ type: "ok", text: `Credencial ${res.data.providerName} salva e cifrada para esta loja!` });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao conectar conta parceira." });
    }
  }

  async function handleBindStore(e: React.FormEvent) {
    e.preventDefault();
    const res = await apiFetch<StoreBindingDto>(
      "/api/v1/marketplaces/bindings",
      {
        method: "POST",
        body: JSON.stringify({
          partnerAccountId: bindAccountId,
          externalMerchantId: extMerchantId.trim(),
          externalStoreName: extStoreName.trim(),
          autoAcceptOrders,
        }),
      },
      token
    );
    if (res.ok && res.data) {
      setExtMerchantId("");
      setExtStoreName("");
      setMapBindingId(res.data.id);
      setMsg({ type: "ok", text: `Loja '${res.data.externalStoreName}' vinculada com sucesso em ${res.data.providerName}!` });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao vincular loja externa." });
    }
  }

  async function handleMapCatalog(e: React.FormEvent) {
    e.preventDefault();
    const prod = catalogProducts.find((p) => p.id === mapProductId);
    if (!prod || !mapBindingId) return;
    const res = await apiFetch(
      "/api/v1/marketplaces/catalog-mappings",
      {
        method: "POST",
        body: JSON.stringify({
          storeBindingId: mapBindingId,
          internalProductId: prod.id,
          internalItemTitle: prod.name,
          externalSkuCode: mapExternalSku.trim(),
          currentPrice: prod.basePrice,
        }),
      },
      token
    );
    if (res.ok) {
      setMapExternalSku("");
      setMsg({ type: "ok", text: `Produto '${prod.name}' vinculado ao SKU ${mapExternalSku.trim()}.` });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao mapear produto no marketplace." });
    }
  }

  async function handleSimulateOrder(binding: StoreBindingDto) {
    const res = await apiFetch<{ orderNumber: string; provider: string; totalAmount: number }>(
      `/api/v1/marketplaces/bindings/${binding.id}/simulate-order`,
      {
        method: "POST",
        body: JSON.stringify({
          customerName: simCustomer.trim() || `Cliente ${binding.providerName}`,
          itemTitle: catalogProducts[0]?.name || "Açaí Especial 500ml",
          unitPrice: catalogProducts[0]?.basePrice || 26.9,
          deliveryFee: 5.0,
        }),
      },
      token
    );
    if (res.ok && res.data) {
      setMsg({
        type: "ok",
        text: `Pedido ${res.data.orderNumber} (${res.data.provider}) recebido com HMAC válido e enviado ao Kanban /pedidos (${brl(res.data.totalAmount)})!`,
      });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao receber pedido do marketplace." });
    }
  }

  async function handleToggleRemoteStore(binding: StoreBindingDto, pauseStore: boolean) {
    const res = await apiFetch<{ succeededCount?: number; failedCount?: number; errors?: string[] }>(
      `/api/v1/marketplaces/bindings/${binding.id}/toggle-store`,
      {
        method: "POST",
        body: JSON.stringify({ pauseStore, reason: "Ajuste manual no painel da loja" }),
      },
      token
    );
    if (res.ok && (res.data?.succeededCount ?? 0) > 0) {
      setMsg({
        type: "ok",
        text: `${binding.providerName}: loja ${pauseStore ? "pausada" : "reaberta"} com sucesso via API oficial!`,
      });
      await loadData();
    } else if (res.ok) {
      setMsg({
        type: "info",
        text: `Solicitação registrada para ${binding.providerName} (${pauseStore ? "Pausar" : "Abrir"}). Confira o último retorno no cartão da loja.`,
      });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao acionar gateway remoto." });
    }
  }

  async function handleDiscoverIFoodMerchants() {
    setIfoodBusy(true);
    const res = await apiFetch<{
      accountId: string;
      accountLabel: string;
      clientId: string;
      restrictedProductionDiscovery?: boolean;
      discoveryHint?: string | null;
      merchants: IFoodMerchantOptionDto[];
    }>("/api/v1/marketplaces/ifood/merchants", {}, token);
    setIfoodBusy(false);
    if (res.ok && res.data) {
      setIfoodDiscoveredAccountId(res.data.accountId);
      setIfoodMerchants(res.data.merchants ?? []);
      setIfoodDiscoveryHint(res.data.discoveryHint || null);
      setBindAccountId(res.data.accountId);
      setMsg({
        type: "ok",
        text: res.data.restrictedProductionDiscovery
          ? `OAuth2 iFood OK! Modo Produção ativo: cole o Merchant ID oficial da loja abaixo (${res.data.merchants.length} loja(s) visível(is) para este CNPJ).`
          : `OAuth2 iFood conectado! ${res.data.merchants.length} loja(s) disponível(is) encontrada(s).`,
      });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Falha ao consultar lojas no iFood." });
    }
  }

  async function handleBindIFoodByMerchantId(e: React.FormEvent) {
    e.preventDefault();
    if (!ifoodMerchantIdInput.trim()) return;
    setIfoodBusy(true);
    const res = await apiFetch<StoreBindingDto>(
      "/api/v1/marketplaces/ifood/bind-by-merchant-id",
      {
        method: "POST",
        body: JSON.stringify({
          merchantId: ifoodMerchantIdInput.trim(),
          externalStoreName: ifoodStoreNameInput.trim() || null,
          autoAcceptOrders,
        }),
      },
      token
    );
    setIfoodBusy(false);
    if (res.ok && res.data) {
      setIfoodMerchantIdInput("");
      setIfoodStoreNameInput("");
      setMsg({
        type: "ok",
        text: `Loja '${res.data.externalStoreName}' validada e vinculada ao Pitako com sucesso!`,
      });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Não foi possível validar/vincular este Merchant ID no iFood." });
    }
  }

  async function handleUnbindStore(binding: StoreBindingDto) {
    if (typeof window !== "undefined" && !window.confirm(`Desvincular a loja "${binding.externalStoreName}" (${binding.providerName}) deste estabelecimento?`)) {
      return;
    }
    const res = await apiFetch(`/api/v1/marketplaces/bindings/${binding.id}`, { method: "DELETE" }, token);
    if (res.ok) {
      setIfoodMerchants((prev) => prev.map((m) => (m.id === binding.externalMerchantId ? { ...m, alreadyBound: false } : m)));
      setMsg({ type: "ok", text: `Vínculo '${binding.externalStoreName}' removido.` });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao remover vínculo da loja." });
    }
  }

  async function handleRemoveAccount(acc: PartnerAccountDto) {
    if (typeof window !== "undefined" && !window.confirm(`Remover a conta "${acc.accountLabel}" (${acc.providerName})?`)) {
      return;
    }
    const res = await apiFetch(`/api/v1/marketplaces/accounts/${acc.id}`, { method: "DELETE" }, token);
    if (res.ok) {
      setMsg({ type: "ok", text: `Conta '${acc.accountLabel}' removida.` });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao remover conta parceira." });
    }
  }

  async function handleBulkToggleStores(pauseStore: boolean) {
    const res = await apiFetch<{
      totalTargets: number;
      succeededCount: number;
      failedCount: number;
      errors?: string[];
    }>(
      "/api/v1/marketplaces/bindings/bulk-toggle",
      {
        method: "POST",
        body: JSON.stringify({
          bindingIds: null,
          pauseStore,
          reason: pauseStore ? "Pausa em lote pelo painel da loja" : "Reabertura em lote pelo painel da loja",
        }),
      },
      token
    );
    if (res.ok && res.data) {
      const okType = res.data.succeededCount > 0 ? "ok" : "info";
      const errDetail = res.data.errors && res.data.errors.length > 0 ? ` (${res.data.errors[0]})` : "";
      setMsg({
        type: okType,
        text: `${pauseStore ? "Pausa" : "Reabertura"} em lote: ${res.data.succeededCount}/${res.data.totalTargets} loja(s) atualizada(s).${errDetail}`,
      });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao pausar/reabrir lojas em lote." });
    }
  }

  async function handleToggleBindingAutoAccept(binding: StoreBindingDto) {
    const nextVal = !binding.autoAcceptOrders;
    const res = await apiFetch<{ autoAcceptOrders: boolean }>(
      `/api/v1/marketplaces/bindings/${binding.id}/auto-accept`,
      {
        method: "PATCH",
        body: JSON.stringify({ autoAcceptOrders: nextVal }),
      },
      token
    );
    if (res.ok && res.data) {
      setMsg({
        type: "ok",
        text: `${binding.externalStoreName}: Aceite Automático ${res.data.autoAcceptOrders ? "ATIVADO" : "DESATIVADO"}.`,
      });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao alterar Aceite Automático do vínculo." });
    }
  }

  async function handleQuickBindIFoodMerchant(merchant: IFoodMerchantOptionDto) {
    const accId =
      ifoodDiscoveredAccountId ||
      overview?.accounts.find((a) => a.provider === 1 && a.isActive)?.id ||
      bindAccountId;
    if (!accId) {
      setMsg({ type: "err", text: "Conecte ou herde a conta iFood antes de vincular a loja." });
      return;
    }
    setIfoodBusy(true);
    const res = await apiFetch<StoreBindingDto>(
      "/api/v1/marketplaces/bindings",
      {
        method: "POST",
        body: JSON.stringify({
          partnerAccountId: accId,
          externalMerchantId: merchant.id,
          externalStoreName: merchant.name || overview?.storeTradeName || "Loja iFood",
          autoAcceptOrders,
        }),
      },
      token
    );
    setIfoodBusy(false);
    if (res.ok && res.data) {
      setIfoodMerchants((prev) => prev.map((m) => (m.id === merchant.id ? { ...m, alreadyBound: true } : m)));
      setMsg({ type: "ok", text: `Loja '${merchant.name}' vinculada no Pitako e pronta para receber pedidos iFood!` });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao vincular Merchant iFood." });
    }
  }

  async function handleSyncIFoodNow() {
    setIfoodBusy(true);
    const res = await apiFetch<{
      synced: boolean;
      receivedEvents: number;
      createdOrders: number;
      createdOrderNumbers: string[];
    }>("/api/v1/marketplaces/ifood/sync-now", { method: "POST" }, token);
    setIfoodBusy(false);
    if (res.ok && res.data) {
      setMsg({
        type: "ok",
        text:
          res.data.createdOrders > 0
            ? `Polling iFood concluiu: ${res.data.createdOrders} pedido(s) novo(s) enviado(s) ao Kanban (${res.data.createdOrderNumbers.join(", ")})!`
            : `Polling iFood OK (${res.data.receivedEvents} evento(s) verificado(s), nenhum pedido pendente novo).`,
      });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Falha ao executar polling manual no iFood." });
    }
  }

  async function handleSaveScale(e: React.FormEvent) {
    e.preventDefault();
    const path = editingScaleId ? `/api/v1/weighing/devices/${editingScaleId}` : "/api/v1/weighing/devices";
    const method = editingScaleId ? "PUT" : "POST";
    const res = await apiFetch<ScaleDeviceDto>(
      path,
      {
        method,
        body: JSON.stringify({
          name: scaleName.trim(),
          manufacturer: scaleManufacturer,
          connectionType: scaleConnType,
          endpointOrPort: scaleConnType === 4 ? "MANUAL" : scaleEndpoint.trim(),
          protocolProfile: scaleProtocol,
          baudRate: Number(scaleBaudRate) || 9600,
          allowManualFallback: scaleAllowFallback,
          isDefault: scaleIsDefault,
          isActive: true,
        }),
      },
      token
    );
    if (res.ok && res.data) {
      setEditingScaleId(null);
      setMsg({ type: "ok", text: `Balança "${res.data.name}" salva na loja com sucesso.` });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao salvar configuração da balança." });
    }
  }

  async function handleTestScale(scaleId: string) {
    setTestingScaleId(scaleId);
    const res = await apiFetch<{
      connected: boolean;
      connectionStatus: string;
      weightGrams?: number | null;
      message: string;
      device: ScaleDeviceDto;
    }>(`/api/v1/weighing/devices/${scaleId}/test`, { method: "POST" }, token);
    if (res.ok && res.data && !res.data.connected && res.data.device) {
      const localReading = await readScaleViaLocalAgent({
        connectionType: res.data.device.connectionType,
        endpointOrPort: res.data.device.endpointOrPort,
        baudRate: res.data.device.baudRate,
      });
      setTestingScaleId(null);
      if (localReading?.connected) {
        setMsg({ type: "ok", text: `Agente Local conectado! ${localReading.message}` });
        await loadData();
        return;
      }
      setMsg({
        type: "info",
        text: localReading ? `${res.data.message} (${localReading.message})` : res.data.message,
      });
      await loadData();
      return;
    }
    setTestingScaleId(null);
    if (res.ok && res.data) {
      setMsg({
        type: res.data.connected ? "ok" : "info",
        text: res.data.message,
      });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Falha ao testar conexão da balança." });
    }
  }

  async function handleDeleteScale(scaleId: string) {
    const res = await apiFetch(`/api/v1/weighing/devices/${scaleId}`, { method: "DELETE" }, token);
    if (res.ok) {
      if (editingScaleId === scaleId) setEditingScaleId(null);
      setMsg({ type: "ok", text: "Balança removida desta loja." });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao remover balança." });
    }
  }

  async function handleAddTare(e: React.FormEvent) {
    e.preventDefault();
    const res = await apiFetch(
      "/api/v1/weighing/tares",
      {
        method: "POST",
        body: JSON.stringify({
          name: tareName.trim(),
          tareWeightGrams: Number(tareGrams.replace(",", ".")) || 0,
        }),
      },
      token
    );
    if (res.ok) {
      setTareName("");
      setMsg({ type: "ok", text: "Tara cadastrada para o PDV." });
      await loadData();
    } else {
      setMsg({ type: "err", text: res.errorMessage || "Erro ao cadastrar tara." });
    }
  }

  async function handleDeleteTare(tareId: string) {
    const res = await apiFetch(`/api/v1/weighing/tares/${tareId}`, { method: "DELETE" }, token);
    if (res.ok) {
      await loadData();
    }
  }

  function startEditScale(d: ScaleDeviceDto) {
    setEditingScaleId(d.id);
    setScaleName(d.name);
    setScaleManufacturer(d.manufacturerCode || 1);
    setScaleConnType(d.connectionTypeCode || 3);
    setScaleEndpoint(d.endpointOrPort);
    setScaleBaudRate(d.baudRate || 9600);
    setScaleProtocol(d.protocolProfile || "TOLEDO_PRT");
    setScaleAllowFallback(d.allowManualFallback);
    setScaleIsDefault(d.isDefault);
  }

  return (
    <StoreBrandShell activeSection="/integracoes" wideLayout>
      <StorePageHeader
        icon={<PlugZap className="h-6 w-6" />}
        title="Integrações | Marketplaces da Loja"
        subtitle="Credenciais cifradas (AES-GCM), vinculações iFood, 99Food, Rappi, Aiqfome, Delivery Much, Keeta, Food To Save, MenuDino e Delivery Próprio com entrada direta no Kanban."
        badge={
          overview?.storeTradeName ? (
            <span className="rounded-full border border-slate-200 bg-slate-100 px-3 py-0.5 text-xs font-bold text-slate-700">
              {overview.storeTradeName}
            </span>
          ) : undefined
        }
        rightSlot={
          token ? (
            <div className="flex flex-wrap gap-2">
              <Link
                href="/pedidos"
                className="rounded-full border border-slate-200 bg-white px-4 py-2 text-xs font-bold text-slate-800 shadow-sm hover:bg-slate-50"
              >
                Ver Pedidos no Kanban (/pedidos)
              </Link>
              <button
                type="button"
                onClick={() => void loadData()}
                className="inline-flex items-center gap-1.5 rounded-full bg-slate-900 px-4 py-2 text-xs font-bold text-white shadow-sm hover:bg-slate-800"
              >
                <RefreshCw className="h-3.5 w-3.5" /> Atualizar
              </button>
            </div>
          ) : undefined
        }
      />

      {!token && (
        <div className="mb-6 flex flex-wrap items-center justify-between gap-4 rounded-xl border border-amber-300 bg-amber-50 p-4 text-sm text-amber-950">
          <p>{msg?.text}</p>
          <Link href="/login" className="rounded-lg bg-slate-900 px-4 py-2 text-xs font-bold text-white">
            Entrar no Painel da Loja (/login)
          </Link>
        </div>
      )}

      {token && msg && (
        <div
          className={`mb-5 rounded-xl border p-3.5 text-xs font-semibold ${
            msg.type === "ok"
              ? "border-emerald-200 bg-emerald-50 text-emerald-900"
              : msg.type === "err"
                ? "border-rose-200 bg-rose-50 text-rose-900"
                : "border-slate-200 bg-white text-slate-800"
          }`}
        >
          {msg.text}
        </div>
      )}

      {token && (
        <>
          {/* Webhook Endpoint Banner + iFood Live Discovery */}
          <div className="mb-6 space-y-3 rounded-2xl border border-indigo-200 bg-indigo-50/70 p-4 text-xs text-indigo-950">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div>
                <div className="font-bold">Endpoints Webhook desta Loja ({overview?.storeSlug}) | iFood Oficial</div>
                <p className="mt-0.5 text-indigo-800">
                  Suporta <strong>iFood (Aplicativo Centralizado / Loja de Teste / Produção com KEEPALIVE + Polling)</strong>, 99Food, Rappi, MenuDino e site próprio.
                </p>
              </div>
              <div className="flex flex-wrap gap-2">
                <button
                  type="button"
                  disabled={ifoodBusy}
                  onClick={() => void handleDiscoverIFoodMerchants()}
                  className="rounded-lg bg-rose-600 px-3 py-1.5 text-[11px] font-bold text-white shadow-sm hover:bg-rose-700 disabled:opacity-60"
                >
                  {ifoodBusy ? "Consultando iFood..." : "Buscar Lojas Autorizadas no iFood"}
                </button>
                <button
                  type="button"
                  disabled={ifoodBusy}
                  onClick={() => void handleSyncIFoodNow()}
                  className="rounded-lg border border-rose-300 bg-white px-3 py-1.5 text-[11px] font-bold text-rose-700 shadow-sm hover:bg-rose-50 disabled:opacity-60"
                >
                  Sincronizar Pedidos iFood Agora
                </button>
              </div>
            </div>

            {overview?.platformIFood?.configured && (
              <div className="rounded-xl border border-emerald-200 bg-emerald-50 px-3 py-2 text-[11px] text-emerald-950">
                <strong>App Global iFood Herdado pela Plataforma:</strong> {overview.platformIFood.accountLabel} · Modo{" "}
                <span className="font-bold">{overview.platformIFood.mode}</span> · Client ID{" "}
                <code className="font-mono">{overview.platformIFood.clientId}</code>
              </div>
            )}

            {ifoodDiscoveryHint && (
              <div className="rounded-xl border border-amber-200 bg-amber-50 px-3 py-2 text-[11px] text-amber-950">
                {ifoodDiscoveryHint}
              </div>
            )}

            <form
              onSubmit={handleBindIFoodByMerchantId}
              className="flex flex-wrap items-center gap-2 rounded-xl border border-rose-200 bg-white p-3"
            >
              <span className="text-[11px] font-extrabold text-rose-900">Vincular iFood por Merchant ID:</span>
              <input
                required
                value={ifoodMerchantIdInput}
                onChange={(e) => setIfoodMerchantIdInput(e.target.value)}
                placeholder="Cole o Merchant ID (UUID da loja no iFood)"
                className="min-w-[230px] flex-1 rounded-lg border border-slate-300 px-2.5 py-1.5 font-mono text-[11px]"
              />
              <input
                value={ifoodStoreNameInput}
                onChange={(e) => setIfoodStoreNameInput(e.target.value)}
                placeholder="Nome na tela (opcional · busca do iFood)"
                className="w-56 rounded-lg border border-slate-300 px-2.5 py-1.5 text-[11px]"
              />
              <button
                type="submit"
                disabled={ifoodBusy}
                className="rounded-lg bg-slate-900 px-3 py-1.5 text-[11px] font-bold text-white hover:bg-slate-800 disabled:opacity-60"
              >
                {ifoodBusy ? "Validando..." : "Validar | Vincular"}
              </button>
            </form>

            {ifoodMerchants.length > 0 && (
              <div className="rounded-xl border border-rose-200 bg-white p-3">
                <div className="mb-2 text-[11px] font-extrabold text-rose-900">
                  Lojas Encontradas no iFood ({ifoodMerchants.length}) — Vincule em 1 Clique:
                </div>
                <div className="space-y-1.5">
                  {ifoodMerchants.map((m) => (
                    <div key={m.id} className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-slate-200 bg-slate-50 px-3 py-2">
                      <div>
                        <span className="font-bold text-slate-900">{m.name}</span>
                        <div className="font-mono text-[10px] text-slate-500">Merchant ID: {m.id}</div>
                      </div>
                      {m.alreadyBound ? (
                        <span className="rounded-full bg-emerald-100 px-2.5 py-1 text-[10px] font-bold text-emerald-800">
                          Já Vinculada nesta Loja
                        </span>
                      ) : (
                        <button
                          type="button"
                          disabled={ifoodBusy}
                          onClick={() => void handleQuickBindIFoodMerchant(m)}
                          className="rounded-lg bg-slate-900 px-3 py-1.5 text-[11px] font-bold text-white hover:bg-slate-800"
                        >
                          + Vincular esta Loja ao Pitako
                        </button>
                      )}
                    </div>
                  ))}
                </div>
              </div>
            )}

            <div className="grid gap-2 md:grid-cols-2">
              <div className="rounded-xl border border-rose-200 bg-white p-3">
                <p className="text-[10px] font-extrabold uppercase tracking-wide text-rose-700">
                  iFood Webhook Centralizado (Portal iFood Developer — 1 URL p/ todas as lojas)
                </p>
                <code className="mt-1 block overflow-x-auto font-mono text-[11px] text-slate-800">
                  POST {overview?.platformIFood?.centralizedWebhookUrl || `${API_BASE_URL}/api/v1/public/webhooks/marketplaces/ifood`}
                </code>
              </div>
              <div className="rounded-xl border border-indigo-200 bg-white p-3">
                <p className="text-[10px] font-extrabold uppercase tracking-wide text-indigo-700">
                  Webhook Exclusivo por Loja (iFood / MenuDino / Site Próprio)
                </p>
                <code className="mt-1 block overflow-x-auto font-mono text-[11px] text-slate-800">
                  POST {overview?.platformIFood?.storeWebhookUrl || `${API_BASE_URL}/api/v1/public/webhooks/marketplaces/ifood/${overview?.storeSlug || "slug-da-loja"}`}
                </code>
              </div>
            </div>
            <details className="rounded-xl border border-indigo-200 bg-white p-3">
              <summary className="cursor-pointer font-bold text-slate-800">
                Ver cabeçalho e modelo JSON para conectar MenuDino ou site próprio do cliente
              </summary>
              <div className="mt-2 space-y-2 text-[11px] text-slate-700">
                <p>
                  <strong>Cabeçalho HTTP:</strong> <code>X-Api-Key: SUA_CHAVE_SECRETA_CADASTRADA_ABAIXO</code> (ou <code>Authorization: Bearer SUA_CHAVE</code>)
                </p>
                <pre className="overflow-x-auto rounded-lg bg-slate-900 p-3 font-mono text-[10px] text-emerald-300">{`{
  "orderId": "SITE-1042",
  "shortCode": "1042",
  "customerName": "Maria Silva",
  "customerPhone": "16999112233",
  "deliveryAddress": "Rua das Flores, 210 - Centro",
  "deliveryFee": 6.00,
  "totalAmount": 42.90,
  "fulfillment": "STORE_DELIVERY",
  "paymentMethod": "PIX Online",
  "items": [
    { "sku": "ITEM-01", "name": "Açaí 500ml", "quantity": 1, "unitPrice": 36.90, "notes": "Sem granola" }
  ]
}`}</pre>
              </div>
            </details>
          </div>

          {/* Balança Integrada por Loja (Puxa automático no PDV) */}
          <section
            data-testid="integracoes-scale-section"
            className="mb-6 rounded-2xl border border-slate-200 bg-white p-5 shadow-sm"
          >
            <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
              <div className="flex items-center gap-2.5">
                <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-violet-100 text-violet-700">
                  <Scale className="h-5 w-5" />
                </div>
                <div>
                  <h2 className="text-base font-extrabold text-slate-900">
                    Balança da Loja (Leitura Automática no PDV)
                  </h2>
                  <p className="text-xs text-slate-500">
                    Configure a balança desta loja (Toledo, Filizola, Urano ou Genérica). O PDV puxa o status e o peso automaticamente sem precisar exibir configuração manual na frente de caixa.
                  </p>
                </div>
              </div>
              {(() => {
                const defaultScale = scaleDevices.find((s) => s.isDefault) ?? scaleDevices[0];
                if (!defaultScale) {
                  return (
                    <span
                      data-testid="scale-global-status-badge"
                      className="inline-flex items-center gap-1.5 rounded-full border border-slate-200 bg-slate-100 px-3 py-1 text-xs font-bold text-slate-600"
                    >
                      <WifiOff className="h-3.5 w-3.5" /> Nenhuma balança configurada
                    </span>
                  );
                }
                return defaultScale.isConnected ? (
                  <span
                    data-testid="scale-global-status-badge"
                    className="inline-flex items-center gap-1.5 rounded-full border border-emerald-200 bg-emerald-50 px-3 py-1 text-xs font-bold text-emerald-700"
                  >
                    <CheckCircle2 className="h-3.5 w-3.5" /> Balança Conectada ({defaultScale.name})
                  </span>
                ) : (
                  <span
                    data-testid="scale-global-status-badge"
                    className="inline-flex items-center gap-1.5 rounded-full border border-rose-200 bg-rose-50 px-3 py-1 text-xs font-bold text-rose-700"
                  >
                    <WifiOff className="h-3.5 w-3.5" /> Balança Desconectada ({defaultScale.name})
                  </span>
                );
              })()}
            </div>

            <div className="grid gap-5 lg:grid-cols-12">
              <form
                onSubmit={handleSaveScale}
                className="space-y-3 rounded-xl border border-slate-200 bg-slate-50/70 p-4 text-xs lg:col-span-5"
              >
                <div className="flex items-center justify-between">
                  <h3 className="font-extrabold text-slate-900">
                    {editingScaleId ? "Editar Balança da Loja" : "Configurar Nova Balança"}
                  </h3>
                  {editingScaleId && (
                    <button
                      type="button"
                      onClick={() => {
                        setEditingScaleId(null);
                        setScaleName("Balança Balcão Principal");
                        setScaleEndpoint("192.168.1.50:4001");
                      }}
                      className="text-[11px] font-semibold text-slate-600 hover:underline"
                    >
                      Cancelar edição
                    </button>
                  )}
                </div>

                <div className="grid grid-cols-2 gap-2.5">
                  <label className="col-span-2 block">
                    <span className="mb-1 block font-semibold text-slate-700">Nome do Equipamento</span>
                    <input
                      required
                      value={scaleName}
                      onChange={(e) => setScaleName(e.target.value)}
                      placeholder="Ex: Balança Checkout 01"
                      className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2"
                    />
                  </label>
                  <label className="block">
                    <span className="mb-1 block font-semibold text-slate-700">Fabricante</span>
                    <select
                      value={scaleManufacturer}
                      onChange={(e) => setScaleManufacturer(Number(e.target.value))}
                      className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2"
                    >
                      <option value={1}>Toledo (Prix)</option>
                      <option value={2}>Filizola</option>
                      <option value={3}>Urano</option>
                      <option value={9}>Genérica (Serial/TCP)</option>
                    </select>
                  </label>
                  <label className="block">
                    <span className="mb-1 block font-semibold text-slate-700">Tipo de Conexão</span>
                    <select
                      value={scaleConnType}
                      onChange={(e) => setScaleConnType(Number(e.target.value))}
                      className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2"
                    >
                      <option value={3}>TCP/IP (Rede Local / Ponte)</option>
                      <option value={1}>Porta Serial (COM / RS232)</option>
                      <option value={2}>USB HID</option>
                      <option value={4}>Contingência Manual</option>
                    </select>
                  </label>
                  <label className="col-span-2 sm:col-span-1 block">
                    <span className="mb-1 block font-semibold text-slate-700">
                      {scaleConnType === 3 ? "IP : Porta" : "Porta Serial / Dispositivo"}
                    </span>
                    <input
                      required={scaleConnType !== 4}
                      disabled={scaleConnType === 4}
                      value={scaleConnType === 4 ? "MANUAL" : scaleEndpoint}
                      onChange={(e) => setScaleEndpoint(e.target.value)}
                      placeholder={scaleConnType === 3 ? "192.168.1.50:4001" : "COM3"}
                      className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 font-mono disabled:bg-slate-100"
                    />
                  </label>
                  <label className="col-span-2 sm:col-span-1 block">
                    <span className="mb-1 block font-semibold text-slate-700">Baud Rate / Protocolo</span>
                    <div className="flex gap-1.5">
                      <select
                        value={scaleBaudRate}
                        onChange={(e) => setScaleBaudRate(Number(e.target.value))}
                        className="w-24 rounded-lg border border-slate-300 bg-white px-2 py-2 font-mono"
                      >
                        <option value={2400}>2400</option>
                        <option value={4800}>4800</option>
                        <option value={9600}>9600</option>
                        <option value={19200}>19200</option>
                        <option value={115200}>115200</option>
                      </select>
                      <input
                        value={scaleProtocol}
                        onChange={(e) => setScaleProtocol(e.target.value)}
                        className="min-w-0 flex-1 rounded-lg border border-slate-300 bg-white px-2.5 py-2 font-mono"
                      />
                    </div>
                  </label>
                </div>

                <div className="space-y-1.5 pt-1">
                  <label className="flex items-center gap-2 font-medium text-slate-700">
                    <input
                      type="checkbox"
                      checked={scaleIsDefault}
                      onChange={(e) => setScaleIsDefault(e.target.checked)}
                    />
                    Definir como balança principal desta loja (leitura automática no PDV)
                  </label>
                  <label className="flex items-center gap-2 font-medium text-slate-700">
                    <input
                      type="checkbox"
                      checked={scaleAllowFallback}
                      onChange={(e) => setScaleAllowFallback(e.target.checked)}
                    />
                    Permitir venda de itens por peso em contingência se estiver desconectada
                  </label>
                </div>

                <button
                  type="submit"
                  data-testid="save-scale-btn"
                  className="w-full rounded-xl bg-slate-900 py-2.5 text-xs font-bold text-white hover:bg-slate-800"
                >
                  {editingScaleId ? "Atualizar Configuração da Balança" : "Salvar Balança da Loja"}
                </button>
              </form>

              <div className="space-y-4 lg:col-span-7">
                <div>
                  <h3 className="mb-2 text-xs font-extrabold text-slate-800">
                    Balanças Cadastradas ({scaleDevices.length})
                  </h3>
                  {scaleDevices.length === 0 ? (
                    <div className="rounded-xl border border-dashed border-slate-300 bg-slate-50 p-5 text-center text-xs text-slate-500">
                      Nenhuma balança configurada para esta loja. Preencha o formulário ao lado para conectar a balança ao PDV.
                    </div>
                  ) : (
                    <div className="space-y-2.5">
                      {scaleDevices.map((d) => (
                        <div
                          key={d.id}
                          data-testid={`scale-card-${d.id}`}
                          className="rounded-xl border border-slate-200 bg-white p-3.5 text-xs shadow-xs"
                        >
                          <div className="flex flex-wrap items-center justify-between gap-2">
                            <div className="flex flex-wrap items-center gap-2">
                              <span className="font-bold text-slate-900">{d.name}</span>
                              {d.isDefault && (
                                <span className="rounded-full bg-violet-100 px-2 py-0.5 text-[10px] font-bold text-violet-800">
                                  Principal PDV
                                </span>
                              )}
                              <span
                                data-testid="scale-device-status"
                                className={`inline-flex items-center gap-1 rounded-full px-2.5 py-0.5 text-[10px] font-bold ${
                                  d.isConnected
                                    ? "bg-emerald-100 text-emerald-800"
                                    : "bg-rose-100 text-rose-800"
                                }`}
                              >
                                <span
                                  className={`h-1.5 w-1.5 rounded-full ${
                                    d.isConnected ? "bg-emerald-500" : "bg-rose-500"
                                  }`}
                                />
                                {d.isConnected ? "Conectada" : "Desconectada"}
                              </span>
                            </div>

                            <div className="flex items-center gap-1.5">
                              <button
                                type="button"
                                data-testid="test-scale-btn"
                                disabled={testingScaleId === d.id}
                                onClick={() => void handleTestScale(d.id)}
                                className="rounded-lg border border-indigo-200 bg-indigo-50 px-2.5 py-1 text-[11px] font-bold text-indigo-800 hover:bg-indigo-100 disabled:opacity-60"
                              >
                                {testingScaleId === d.id ? "Testando..." : "Testar Conexão"}
                              </button>
                              <button
                                type="button"
                                onClick={() => startEditScale(d)}
                                className="rounded-lg border border-slate-200 px-2.5 py-1 text-[11px] font-semibold text-slate-700 hover:bg-slate-50"
                              >
                                Editar
                              </button>
                              <button
                                type="button"
                                onClick={() => void handleDeleteScale(d.id)}
                                className="rounded-lg border border-rose-200 p-1 text-rose-600 hover:bg-rose-50"
                                title="Remover balança"
                              >
                                <Trash2 className="h-3.5 w-3.5" />
                              </button>
                            </div>
                          </div>

                          <div className="mt-1.5 flex flex-wrap gap-3 font-mono text-[11px] text-slate-600">
                            <span>Fabricante: {d.manufacturer}</span>
                            <span>Tipo: {d.connectionType}</span>
                            <span>Endpoint: {d.endpointOrPort}</span>
                            {d.lastWeightGrams !== null && d.lastWeightGrams !== undefined && (
                              <span className="font-bold text-emerald-700">
                                Último peso: {(d.lastWeightGrams / 1000).toFixed(3)} kg
                              </span>
                            )}
                          </div>
                          {d.lastStatusMessage && (
                            <p className="mt-1 text-[11px] text-slate-500">{d.lastStatusMessage}</p>
                          )}
                        </div>
                      ))}
                    </div>
                  )}
                </div>

                {/* Taras pré-cadastradas */}
                <div className="rounded-xl border border-slate-200 bg-slate-50/70 p-3.5 text-xs">
                  <div className="mb-2 flex flex-wrap items-center justify-between gap-2">
                    <span className="font-bold text-slate-800">
                      Taras Pré-cadastradas para Desconto Automático ({tarePresets.length})
                    </span>
                  </div>
                  <form onSubmit={handleAddTare} className="flex flex-wrap gap-2">
                    <input
                      required
                      value={tareName}
                      onChange={(e) => setTareName(e.target.value)}
                      placeholder="Ex: Pote 500ml"
                      className="min-w-0 flex-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5"
                    />
                    <input
                      required
                      type="number"
                      step="1"
                      value={tareGrams}
                      onChange={(e) => setTareGrams(e.target.value)}
                      placeholder="Peso (g)"
                      className="w-24 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 font-mono"
                    />
                    <button
                      type="submit"
                      className="rounded-lg bg-slate-900 px-3 py-1.5 font-bold text-white hover:bg-slate-800"
                    >
                      + Tara
                    </button>
                  </form>
                  {tarePresets.length > 0 && (
                    <div className="mt-2.5 flex flex-wrap gap-1.5">
                      {tarePresets.map((t) => (
                        <span
                          key={t.id}
                          className="inline-flex items-center gap-1.5 rounded-full border border-slate-200 bg-white px-2.5 py-1 text-[11px] font-medium text-slate-700"
                        >
                          {t.name} ({t.tareWeightGrams}g)
                          <button
                            type="button"
                            onClick={() => void handleDeleteTare(t.id)}
                            className="text-rose-500 hover:text-rose-700"
                            title="Remover tara"
                          >
                            ×
                          </button>
                        </span>
                      ))}
                    </div>
                  )}
                </div>
              </div>
            </div>
          </section>

          {/* Partners Capability Matrix Grid */}
          <section className="mb-6">
            <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
              <h2 className="text-base font-extrabold text-slate-900">Conectores Disponíveis para esta Loja</h2>
              <span className="text-xs text-slate-500">
                Clique em qualquer marketplace abaixo para adicionar uma ou várias contas / lojas vinculadas
              </span>
            </div>
            <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
              {(overview?.capabilities ?? []).map((cap) => {
                const countBindings = (overview?.bindings ?? []).filter((b) => b.provider === cap.provider).length;
                const isSelected = provider === cap.provider;
                return (
                  <button
                    type="button"
                    key={cap.provider}
                    onClick={() => {
                      setProvider(cap.provider);
                      const nextIndex = countBindings + 1;
                      const storeName = overview?.storeTradeName || "Loja";
                      setAccountLabel(`Conta ${cap.displayName} #${nextIndex} — ${storeName}`);
                      setExtMerchantId(
                        `MERCH-${cap.displayName.toUpperCase().replace(/[^A-Z0-9]/g, "")}-${String(nextIndex).padStart(2, "0")}`
                      );
                      setExtStoreName(`${storeName} (${cap.displayName}${nextIndex > 1 ? ` #${nextIndex}` : ""})`);
                      const el = document.getElementById("marketplace-connect-form");
                      el?.scrollIntoView({ behavior: "smooth", block: "center" });
                    }}
                    className={`rounded-2xl border p-4 text-left shadow-sm transition ${
                      isSelected
                        ? "border-slate-900 bg-slate-50 ring-2 ring-slate-900/15"
                        : "border-slate-200 bg-white hover:border-slate-400"
                    }`}
                  >
                    <div className="flex items-center justify-between gap-2">
                      <span className="text-sm font-extrabold text-slate-900">{cap.displayName}</span>
                      <span
                        className={`rounded-full px-2 py-0.5 text-[10px] font-bold ${
                          countBindings > 0 ? "bg-emerald-100 text-emerald-800" : "bg-slate-100 text-slate-600"
                        }`}
                      >
                        {countBindings > 0 ? `${countBindings} loja(s) ativa(s)` : "Disponível"}
                      </span>
                    </div>
                    <p className="mt-1 text-[11px] text-slate-500">Auth: {cap.authKind}</p>
                    <div className="mt-2.5 flex flex-wrap gap-1 text-[10px] font-semibold">
                      {cap.supportsOrderConfirmation && (
                        <span className="rounded bg-slate-100 px-1.5 py-0.5 text-slate-700">Pedidos</span>
                      )}
                      {cap.supportsCatalogPriceSync && (
                        <span className="rounded bg-slate-100 px-1.5 py-0.5 text-slate-700">Preços/Cardápio</span>
                      )}
                      {cap.supportsWebhookHmacSignature && (
                        <span className="rounded bg-emerald-50 px-1.5 py-0.5 text-emerald-700">HMAC-SHA256</span>
                      )}
                    </div>
                    <div className="mt-2.5 text-[11px] font-bold text-indigo-700">
                      {isSelected ? "Selecionado no formulário →" : "+ Adicionar conta / loja"}
                    </div>
                  </button>
                );
              })}
            </div>
          </section>

          {/* Accounts + Bindings Management */}
          <div id="marketplace-connect-form" className="grid gap-6 lg:grid-cols-12">
            {/* Step 1: Partner Credentials */}
            <section className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm lg:col-span-5">
              <h2 className="mb-3 text-base font-extrabold text-slate-900">1. Conectar Credencial de Parceiro</h2>
              <form onSubmit={handleConnectAccount} className="space-y-3 text-xs">
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">Marketplace</label>
                  <select
                    value={provider}
                    onChange={(e) => {
                      const p = Number(e.target.value);
                      setProvider(p);
                      const cap = overview?.capabilities.find((c) => c.provider === p);
                      if (cap) setAccountLabel(`Conta ${cap.displayName} — ${overview?.storeTradeName || "Loja"}`);
                    }}
                    className="w-full rounded-xl border border-slate-300 px-3 py-2 font-semibold"
                  >
                    {(overview?.capabilities ?? []).map((c) => (
                      <option key={c.provider} value={c.provider}>
                        {c.displayName} ({c.authKind})
                      </option>
                    ))}
                  </select>
                </div>
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">Apelido da Conta</label>
                  <input
                    required
                    value={accountLabel}
                    onChange={(e) => setAccountLabel(e.target.value)}
                    className="w-full rounded-xl border border-slate-300 px-3 py-2"
                  />
                </div>
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">Client ID / App ID / Identificador</label>
                  <input
                    required
                    value={clientId}
                    onChange={(e) => setClientId(e.target.value)}
                    placeholder="Ex: ifood-client-uuid-ou-app-id"
                    className="w-full rounded-xl border border-slate-300 px-3 py-2 font-mono"
                  />
                </div>
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">Client Secret / Token / Chave HMAC</label>
                  <input
                    required
                    type="password"
                    autoComplete="off"
                    value={rawSecret}
                    onChange={(e) => setRawSecret(e.target.value)}
                    placeholder="Cifrado em AES-GCM no servidor"
                    className="w-full rounded-xl border border-slate-300 px-3 py-2 font-mono"
                  />
                </div>
                <button
                  type="submit"
                  className="w-full rounded-xl bg-slate-900 py-2.5 text-xs font-bold text-white hover:bg-slate-800"
                >
                  Salvar Credencial Cifrada
                </button>
              </form>

              <div className="mt-5 border-t border-slate-100 pt-3">
                <h3 className="mb-2 text-xs font-bold text-slate-800">
                  Contas Salvas desta Loja ({overview?.accounts.length ?? 0})
                </h3>
                <div className="space-y-1.5 text-xs">
                  {(overview?.accounts ?? []).map((acc) => (
                    <div key={acc.id} className="flex items-center justify-between gap-2 rounded-lg bg-slate-50 px-3 py-2">
                      <div className="min-w-0">
                        <span className="font-bold text-slate-900">{acc.providerName}</span> · {acc.accountLabel}
                        <div className="truncate font-mono text-[10px] text-slate-500">{acc.clientOrMerchantIdentifier}</div>
                      </div>
                      <div className="flex items-center gap-1.5">
                        <span className="rounded-full bg-emerald-100 px-2 py-0.5 text-[10px] font-bold text-emerald-800">
                          {acc.isActive ? "Ativa" : "Inativa"}
                        </span>
                        <button
                          type="button"
                          onClick={() => void handleRemoveAccount(acc)}
                          className="rounded border border-rose-200 p-1 text-rose-600 hover:bg-rose-50"
                          title="Remover conta parceira"
                        >
                          <Trash2 className="h-3.5 w-3.5" />
                        </button>
                      </div>
                    </div>
                  ))}
                </div>
              </div>
            </section>

            {/* Step 2: Store Bindings + Test Order Ingestion */}
            <section className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm lg:col-span-7">
              <h2 className="mb-3 text-base font-extrabold text-slate-900">2. Lojas Vinculadas | Entrada ao Vivo no Kanban</h2>
              <form onSubmit={handleBindStore} className="grid gap-2.5 rounded-xl bg-slate-50 p-3.5 text-xs sm:grid-cols-2">
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">Conta Parceira</label>
                  <select
                    required
                    value={bindAccountId}
                    onChange={(e) => setBindAccountId(e.target.value)}
                    className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2"
                  >
                    {(overview?.accounts ?? []).length === 0 && <option value="">Conecte uma conta primeiro</option>}
                    {(overview?.accounts ?? []).map((acc) => (
                      <option key={acc.id} value={acc.id}>
                        {acc.providerName} — {acc.accountLabel}
                      </option>
                    ))}
                  </select>
                </div>
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">Merchant ID no Marketplace</label>
                  <input
                    required
                    value={extMerchantId}
                    onChange={(e) => setExtMerchantId(e.target.value)}
                    placeholder="Ex: MERCH-99FOOD-01"
                    className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2 font-mono"
                  />
                </div>
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">Nome da Loja no App</label>
                  <input
                    required
                    value={extStoreName}
                    onChange={(e) => setExtStoreName(e.target.value)}
                    placeholder="Ex: Minha Loja (99Food)"
                    className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2"
                  />
                </div>
                <div className="flex items-end justify-between gap-2">
                  <label className="flex cursor-pointer items-center gap-1.5 font-semibold text-slate-700">
                    <input
                      type="checkbox"
                      checked={autoAcceptOrders}
                      onChange={(e) => setAutoAcceptOrders(e.target.checked)}
                      className="h-4 w-4 rounded accent-slate-900"
                    />
                    Aceite Automático
                  </label>
                  <button
                    type="submit"
                    className="rounded-lg bg-slate-900 px-3.5 py-2 font-bold text-white hover:bg-slate-800"
                  >
                    + Vincular Loja
                  </button>
                </div>
              </form>

              <div className="mt-4 flex flex-wrap items-center justify-between gap-2 text-xs">
                <div className="flex flex-wrap items-center gap-2">
                  <span className="font-bold text-slate-800">
                    Vínculos Ativos ({overview?.bindings.length ?? 0})
                  </span>
                  {(overview?.bindings ?? []).length > 0 && (
                    <div className="flex items-center gap-1.5">
                      <button
                        type="button"
                        onClick={() => void handleBulkToggleStores(true)}
                        className="rounded-lg border border-amber-300 bg-amber-50 px-2.5 py-1 text-[11px] font-bold text-amber-900 hover:bg-amber-100"
                      >
                        Pausar Todas
                      </button>
                      <button
                        type="button"
                        onClick={() => void handleBulkToggleStores(false)}
                        className="rounded-lg border border-emerald-300 bg-emerald-50 px-2.5 py-1 text-[11px] font-bold text-emerald-800 hover:bg-emerald-100"
                      >
                        Reabrir Todas
                      </button>
                    </div>
                  )}
                </div>
                <input
                  value={simCustomer}
                  onChange={(e) => setSimCustomer(e.target.value)}
                  placeholder="Nome cliente p/ testar pedido"
                  className="w-52 rounded-lg border border-slate-300 px-2.5 py-1 text-xs"
                />
              </div>

              <div className="mt-2.5 space-y-2.5">
                {loading ? (
                  <p className="text-xs text-slate-400">Carregando...</p>
                ) : (overview?.bindings ?? []).length === 0 ? (
                  <p className="rounded-xl border border-dashed border-slate-200 p-5 text-center text-xs text-slate-500">
                    Nenhuma loja de marketplace vinculada ainda para este estabelecimento.
                  </p>
                ) : (
                  (overview?.bindings ?? []).map((b) => (
                    <div key={b.id} className="rounded-xl border border-slate-200 p-3.5 text-xs">
                      <div className="flex flex-wrap items-center justify-between gap-2">
                        <div>
                          <span className="rounded bg-slate-900 px-2 py-0.5 text-[10px] font-bold text-white">
                            {b.providerName}
                          </span>{" "}
                          <strong className="text-sm text-slate-900">{b.externalStoreName}</strong>
                          <div className="mt-0.5 font-mono text-[11px] text-slate-500">
                            Merchant: {b.externalMerchantId} · Status: {b.status} ·{" "}
                            {b.autoAcceptOrders ? "Aceite Automático ON" : "Aceite Manual"}
                          </div>
                        </div>
                        <div className="flex flex-wrap items-center gap-1.5">
                          <button
                            onClick={() => void handleSimulateOrder(b)}
                            className="rounded-lg bg-emerald-600 px-3 py-1.5 text-[11px] font-bold text-white hover:bg-emerald-700"
                          >
                            Testar Pedido ({b.providerName} → /pedidos)
                          </button>
                          <button
                            onClick={() => void handleToggleRemoteStore(b, b.status !== "Paused")}
                            className="rounded-lg border border-slate-300 px-2.5 py-1.5 text-[11px] font-semibold text-slate-700 hover:bg-slate-50"
                          >
                            {b.status === "Paused" ? "Reabrir Loja" : "Pausar Loja"}
                          </button>
                          <button
                            type="button"
                            onClick={() => void handleToggleBindingAutoAccept(b)}
                            className={`rounded-lg border px-2.5 py-1.5 text-[11px] font-bold ${
                              b.autoAcceptOrders
                                ? "border-emerald-300 bg-emerald-50 text-emerald-800 hover:bg-emerald-100"
                                : "border-slate-300 bg-slate-50 text-slate-700 hover:bg-slate-100"
                            }`}
                            title="Alternar aceite automático para esta loja vinculada"
                          >
                            Aceite Auto: {b.autoAcceptOrders ? "ON" : "OFF"}
                          </button>
                          <button
                            type="button"
                            onClick={() => void handleUnbindStore(b)}
                            className="inline-flex items-center gap-1 rounded-lg border border-rose-200 bg-rose-50 px-2.5 py-1.5 text-[11px] font-bold text-rose-700 hover:bg-rose-100"
                            title="Remover vínculo desta loja"
                          >
                            <Trash2 className="h-3.5 w-3.5" /> Remover
                          </button>
                        </div>
                      </div>
                      {b.lastError && (
                        <p className="mt-2 rounded bg-amber-50 px-2 py-1 text-[11px] text-amber-900">
                          Último retorno gateway: {b.lastError}
                        </p>
                      )}
                    </div>
                  ))
                )}
              </div>
            </section>
          </div>

          {/* Step 3 & 4: SKU Mapping + Inbound Events Log */}
          <div className="mt-6 grid gap-6 lg:grid-cols-2">
            <section className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
              <h2 className="mb-3 text-base font-extrabold text-slate-900">3. De-Para de Produtos (Cardápio ↔ SKU App)</h2>
              <form onSubmit={handleMapCatalog} className="grid gap-2 text-xs sm:grid-cols-3">
                <select
                  required
                  value={mapBindingId}
                  onChange={(e) => setMapBindingId(e.target.value)}
                  className="rounded-lg border border-slate-300 px-2.5 py-2"
                >
                  {(overview?.bindings ?? []).map((b) => (
                    <option key={b.id} value={b.id}>
                      {b.providerName} · {b.externalStoreName}
                    </option>
                  ))}
                </select>
                <select
                  required
                  value={mapProductId}
                  onChange={(e) => setMapProductId(e.target.value)}
                  className="rounded-lg border border-slate-300 px-2.5 py-2"
                >
                  {catalogProducts.map((p) => (
                    <option key={p.id} value={p.id}>
                      {p.name} ({brl(p.basePrice)})
                    </option>
                  ))}
                </select>
                <div className="flex gap-1.5">
                  <input
                    required
                    value={mapExternalSku}
                    onChange={(e) => setMapExternalSku(e.target.value)}
                    placeholder="SKU Externo"
                    className="min-w-0 flex-1 rounded-lg border border-slate-300 px-2.5 py-2 font-mono"
                  />
                  <button
                    type="submit"
                    className="rounded-lg bg-slate-900 px-3 py-2 font-bold text-white"
                  >
                    Mapear
                  </button>
                </div>
              </form>

              <div className="mt-3 max-h-48 space-y-1.5 overflow-y-auto text-xs">
                {(overview?.mappings ?? []).map((m) => (
                  <div key={m.id} className="flex items-center justify-between rounded-lg bg-slate-50 px-3 py-2">
                    <span className="font-semibold text-slate-900">{m.internalItemTitle}</span>
                    <span className="font-mono text-slate-600">SKU: {m.externalSkuCode}</span>
                    <span className="font-mono font-bold text-emerald-700">{brl(m.lastSyncedPrice)}</span>
                  </div>
                ))}
              </div>
            </section>

            <section className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
              <h2 className="mb-3 text-base font-extrabold text-slate-900">
                4. Eventos Recebidos | Webhooks ({overview?.inboundEvents.length ?? 0})
              </h2>
              {(overview?.inboundEvents ?? []).length === 0 ? (
                <p className="text-xs text-slate-500">
                  Clique em &quot;Testar Pedido&quot; ou envie um webhook assinado com HMAC-SHA256 para visualizar os pedidos normalizados aqui e no Kanban.
                </p>
              ) : (
                <div className="max-h-56 space-y-2 overflow-y-auto text-xs">
                  {(overview?.inboundEvents ?? []).map((ev) => (
                    <div key={ev.id} className="rounded-xl border border-slate-200 p-2.5">
                      <div className="flex items-center justify-between">
                        <span className="font-bold text-slate-900">
                          {ev.provider} · {ev.externalOrderId}
                        </span>
                        <span className="rounded-full bg-emerald-100 px-2 py-0.5 text-[10px] font-bold text-emerald-800">
                          {ev.signatureVerified ? "HMAC OK" : "Sem HMAC"} · {ev.syncStatus}
                        </span>
                      </div>
                      <div className="mt-1 flex justify-between text-[11px] text-slate-600">
                        <span>{ev.normalizedCustomerName || "Cliente"}</span>
                        <span className="font-mono font-bold">{brl(ev.normalizedTotal)}</span>
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </section>
          </div>
        </>
      )}
    </StoreBrandShell>
  );
}
