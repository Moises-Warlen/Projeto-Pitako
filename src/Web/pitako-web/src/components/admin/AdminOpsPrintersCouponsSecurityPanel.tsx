"use client";

import { CheckCircle2, Copy, CreditCard, Download, KeyRound, MapPin, MessageCircle, Pause, Play, Plus, Printer, RefreshCw, Save, ShieldAlert, Tag, Ticket, Trash2, Truck, Usb } from "lucide-react";
import { useCallback, useEffect, useState } from "react";
import { apiFetch } from "@/lib/api";
import { LocalAgentHealth, downloadTextFile, probeLocalAgent, setLocalAgentBridgeSecret } from "@/lib/localAgentBridge";
import { StoreOperatingHoursEntry } from "@/types/menu";
import { AdminCouponDto } from "./AdminCommercialAndStoreTab";
import { SecurityAlertRulesCard } from "@/components/SecurityAlertRulesCard";

const DAY_NAMES = ["Domingo", "Segunda-feira", "Terça-feira", "Quarta-feira", "Quinta-feira", "Sexta-feira", "Sábado"];

export function AdminPrintersPanel({
  token,
  onNotify
}: {
  token: string;
  onNotify: (msg: string) => void;
}) {
  const [printers, setPrinters] = useState<
    Array<{
      id: string;
      printerCode: string;
      displayName: string;
      sector: string;
      isPrimaryForSector?: boolean;
      connectionKind: string;
      endpointOrPort: string;
      paperWidthMm: number;
      status: string;
      isAutoPrintEnabled: boolean;
    }>
  >([]);
  const [selectedPrinterId, setSelectedPrinterId] = useState("");
  const [addFormOpen, setAddFormOpen] = useState(false);
  const [newName, setNewName] = useState("");
  const [newSector, setNewSector] = useState("Kitchen");
  const [newConnKind, setNewConnKind] = useState("UsbSpooler");
  const [newEndpoint, setNewEndpoint] = useState("USB002");
  const [newPaperMm, setNewPaperMm] = useState<58 | 80>(80);
  const [newSetPrimary, setNewSetPrimary] = useState(true);
  const [savingNew, setSavingNew] = useState(false);
  const [testPreview, setTestPreview] = useState<{
    printerCode: string;
    storeLogoUrl?: string | null;
    storeTradeName: string;
    statusMessage: string;
    previewTicketText: string;
  } | null>(null);
  const [agentStatus, setAgentStatus] = useState<{
    hasToken: boolean;
    tokenMasked?: string | null;
    isOnline: boolean;
    lastSeenUtc?: string | null;
    machineName?: string | null;
    installedPrinters: string[];
    serialPorts: string[];
    pendingJobsCount: number;
    printedRecentCount: number;
    suggestedApiUrl: string;
    storeSlug: string;
  } | null>(null);
  const [localBridgeHealth, setLocalBridgeHealth] = useState<LocalAgentHealth | null>(null);
  const [agentBusy, setAgentBusy] = useState(false);
  const [freshAgentConfig, setFreshAgentConfig] = useState<{ token: string; configJson: string } | null>(null);

  const loadPrinters = useCallback(async () => {
    if (!token) return;
    const [res, agRes, localProbe] = await Promise.all([
      apiFetch<{ printers: typeof printers }>("/api/v1/printing/printers", {}, token),
      apiFetch<typeof agentStatus>("/api/v1/printing/agent/status", {}, token),
      probeLocalAgent()
    ]);
    if (res.ok && res.data) {
      const list = res.data.printers || [];
      setPrinters(list);
      if (list.length > 0) {
        setSelectedPrinterId((prev) => (prev && list.some((p) => p.id === prev) ? prev : list[0].id));
      }
    }
    if (agRes.ok && agRes.data) {
      setAgentStatus(agRes.data);
    }
    setLocalBridgeHealth(localProbe);
  }, [token]);

  async function handleGenerateAgentConfig() {
    setAgentBusy(true);
    const res = await apiFetch<{ agentToken: string; tokenMasked: string; localBridgeSecret?: string; configJson: string }>(
      "/api/v1/printing/agent/token",
      { method: "POST" },
      token
    );
    setAgentBusy(false);
    if (res.ok && res.data) {
      if (res.data.localBridgeSecret) {
        setLocalAgentBridgeSecret(res.data.localBridgeSecret);
      }
      setFreshAgentConfig({ token: res.data.agentToken, configJson: res.data.configJson });
      downloadTextFile("pitako-agent.json", res.data.configJson, "application/json;charset=utf-8");
      onNotify("Token do Agente Local gerado e pitako-agent.json baixado! Coloque junto ao Pitako.LocalAgent.exe.");
      await loadPrinters();
    } else {
      onNotify(res.errorMessage || "Erro ao gerar token do Agente Local.");
    }
  }

  async function handleRevokeAgentToken() {
    setAgentBusy(true);
    const res = await apiFetch("/api/v1/printing/agent/token", { method: "DELETE" }, token);
    setAgentBusy(false);
    if (res.ok) {
      setFreshAgentConfig(null);
      onNotify("Token do Agente Local revogado.");
      await loadPrinters();
    } else {
      onNotify(res.errorMessage || "Erro ao revogar token.");
    }
  }

  function handleDownloadStarterBat() {
    const bat = [
      "@echo off",
      "title PITAKO Local Agent (Impressora e Balanca)",
      "cd /d \"%~dp0\"",
      "if not exist \"Pitako.LocalAgent.exe\" (",
      "  echo Coloque Pitako.LocalAgent.exe e pitako-agent.json nesta pasta antes de executar.",
      "  pause",
      "  exit /b 1",
      ")",
      "echo Iniciando PITAKO Local Agent...",
      "\"%~dp0Pitako.LocalAgent.exe\"",
      ""
    ].join("\r\n");
    downloadTextFile("Iniciar-Pitako-Agente.bat", bat);
    onNotify("Atalho Iniciar-Pitako-Agente.bat baixado!");
  }

  useEffect(() => {
    void loadPrinters();
  }, [loadPrinters]);

  async function toggleAuto(id: string) {
    const res = await apiFetch(`/api/v1/printing/printers/${id}/toggle-auto`, { method: "POST" }, token);
    if (res.ok) {
      onNotify("Status automático da impressora atualizado.");
      await loadPrinters();
    }
  }

  async function selectPrinter(id: string, sector?: string) {
    setSelectedPrinterId(id);
    const qs = sector ? `?sector=${encodeURIComponent(sector)}` : "";
    const res = await apiFetch(`/api/v1/printing/printers/${id}/select${qs}`, { method: "POST" }, token);
    if (res.ok) {
      onNotify("Impressora selecionada como ativa para o setor!");
      await loadPrinters();
    } else onNotify(res.errorMessage || "Erro ao selecionar impressora.");
  }

  async function addPrinter(e: React.FormEvent) {
    e.preventDefault();
    if (!newName.trim() || !newEndpoint.trim()) {
      onNotify("Preencha o nome e a porta/IP da nova impressora.");
      return;
    }
    setSavingNew(true);
    const res = await apiFetch(
      "/api/v1/printing/printers/register",
      {
        method: "POST",
        body: JSON.stringify({
          displayName: newName.trim(),
          sector: newSector,
          connectionKind: newConnKind,
          endpointOrPort: newEndpoint.trim(),
          paperWidthMm: newPaperMm,
          setAsPrimary: newSetPrimary
        })
      },
      token
    );
    setSavingNew(false);
    if (res.ok) {
      setNewName("");
      setAddFormOpen(false);
      onNotify("Nova impressora adicionada e pronta para uso!");
      await loadPrinters();
    } else onNotify(res.errorMessage || "Erro ao adicionar impressora.");
  }

  async function removePrinter(id: string, name: string) {
    const res = await apiFetch(`/api/v1/printing/printers/${id}`, { method: "DELETE" }, token);
    if (res.ok) {
      onNotify(`Impressora "${name}" removida.`);
      await loadPrinters();
    } else onNotify(res.errorMessage || "Erro ao remover impressora.");
  }

  async function runTest(id: string) {
    const res = await apiFetch<typeof testPreview>(`/api/v1/printing/printers/${id}/test`, { method: "POST" }, token);
    if (res.ok && res.data) {
      setTestPreview(res.data);
      onNotify(res.data.statusMessage);
    } else onNotify(res.errorMessage || "Erro ao testar impressora.");
  }

  return (
    <div className="space-y-5">
      {/* Agente Local Windows (Impressão Direta ESC/POS & Balança) */}
      <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <div className="flex flex-wrap items-center gap-2">
              <h2 className="flex items-center gap-2 text-base font-extrabold text-slate-900">
                <Usb className="h-5 w-5 text-indigo-700" /> Agente Local Windows (Impressão Direta | Balança)
              </h2>
              <span
                className={`rounded-full px-2.5 py-0.5 text-[11px] font-extrabold ${
                  agentStatus?.isOnline || localBridgeHealth?.online
                    ? "bg-emerald-100 text-emerald-800"
                    : agentStatus?.hasToken
                      ? "bg-amber-100 text-amber-900"
                      : "bg-slate-100 text-slate-600"
                }`}
              >
                {localBridgeHealth?.online
                  ? `Bridge Local Ativa (${localBridgeHealth.machineName || "Este PC"})`
                  : agentStatus?.isOnline
                    ? `Online na Loja (${agentStatus.machineName || "PC Caixa"})`
                    : agentStatus?.hasToken
                      ? "Aguardando Agente conectar"
                      : "Opcional (Não pareado)"}
              </span>
            </div>
            <p className="mt-1 text-xs text-slate-500">
              Imprime direto na térmica USB do Windows ou TCP/IP (:9100) sem abrir diálogo do navegador e lê balanças COM/TCP no PDV.
              {agentStatus?.tokenMasked && (
                <span className="ml-1 font-mono font-bold text-slate-700">Token: {agentStatus.tokenMasked}</span>
              )}
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              onClick={() => void loadPrinters()}
              className="inline-flex items-center gap-1 rounded-xl border border-slate-300 bg-white px-3 py-2 text-xs font-bold text-slate-700 hover:bg-slate-50"
            >
              <RefreshCw className="h-3.5 w-3.5" /> Atualizar
            </button>
            <button
              type="button"
              disabled={agentBusy}
              onClick={() => void handleGenerateAgentConfig()}
              className="inline-flex items-center gap-1.5 rounded-xl bg-indigo-600 px-3.5 py-2 text-xs font-extrabold text-white hover:bg-indigo-700 disabled:opacity-50"
            >
              <KeyRound className="h-3.5 w-3.5" />
              {agentStatus?.hasToken ? "Gerar Novo Token + pitako-agent.json" : "Parear e Baixar pitako-agent.json"}
            </button>
            <button
              type="button"
              onClick={handleDownloadStarterBat}
              className="inline-flex items-center gap-1 rounded-xl border border-slate-300 bg-white px-3 py-2 text-xs font-bold text-slate-800 hover:bg-slate-50"
            >
              <Download className="h-3.5 w-3.5" /> Baixar .bat
            </button>
            {agentStatus?.hasToken && (
              <button
                type="button"
                disabled={agentBusy}
                onClick={() => void handleRevokeAgentToken()}
                className="inline-flex items-center gap-1 rounded-xl border border-rose-200 bg-rose-50 px-3 py-2 text-xs font-bold text-rose-700 hover:bg-rose-100"
              >
                Revogar
              </button>
            )}
          </div>
        </div>

        {freshAgentConfig && (
          <div className="mt-3 rounded-xl border border-emerald-200 bg-emerald-50 p-3 text-xs text-emerald-950">
            <p className="font-extrabold">Arquivo <code>pitako-agent.json</code> gerado com sucesso!</p>
            <p className="mt-1">
              Coloque o arquivo baixado <strong>na mesma pasta de <code>Pitako.LocalAgent.exe</code></strong> e dê dois cliques para iniciar.
            </p>
          </div>
        )}

        {((localBridgeHealth?.installedPrinters?.length ?? 0) > 0 || (agentStatus?.installedPrinters?.length ?? 0) > 0) && (
          <div className="mt-3 rounded-xl border border-slate-200 bg-slate-50 p-3 text-xs">
            <p className="font-bold text-slate-700">
              Impressoras Windows detectadas (clique para preencher no cadastro abaixo):
            </p>
            <div className="mt-2 flex flex-wrap gap-1.5">
              {(localBridgeHealth?.installedPrinters?.length
                ? localBridgeHealth.installedPrinters
                : agentStatus?.installedPrinters || []
              ).map((name) => (
                <button
                  key={name}
                  type="button"
                  onClick={() => {
                    setNewName(name);
                    setNewConnKind("UsbSpooler");
                    setNewEndpoint(name);
                    setAddFormOpen(true);
                  }}
                  className="rounded-lg border border-indigo-200 bg-white px-2.5 py-1 text-[11px] font-bold text-indigo-800 hover:bg-indigo-50"
                >
                  + {name}
                </button>
              ))}
            </div>
          </div>
        )}
      </div>

      <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h2 className="flex items-center gap-2 text-base font-extrabold text-slate-900">
              <Printer className="h-5 w-5 text-slate-700" /> Gerenciamento de Impressoras Térmicas
            </h2>
            <p className="mt-1 text-xs text-slate-500">
              Selecione sua impressora padrão, adicione novas impressoras (Cozinha, Caixa, Bar, Balcão) ou remova dispositivos inutilizados.
            </p>
          </div>
          <button
            type="button"
            onClick={() => setAddFormOpen((v) => !v)}
            className="inline-flex items-center gap-1.5 rounded-xl bg-slate-900 px-3.5 py-2 text-xs font-extrabold text-white hover:bg-slate-800"
          >
            <Plus className="h-3.5 w-3.5" /> {addFormOpen ? "Cancelar" : "Adicionar Impressora"}
          </button>
        </div>

        {/* Seletor Rápido da Impressora Ativa */}
        {printers.length > 0 && (
          <div className="mt-4 flex flex-wrap items-center gap-2 rounded-xl border border-slate-200 bg-slate-50 px-4 py-3 text-xs">
            <span className="font-extrabold text-slate-700">Impressora Selecionada Agora:</span>
            <select
              value={selectedPrinterId}
              onChange={(e) => {
                const chosen = printers.find((x) => x.id === e.target.value);
                void selectPrinter(e.target.value, chosen?.sector);
              }}
              aria-label="Selecionar impressora principal"
              className="flex-1 min-w-[220px] rounded-lg border border-slate-300 bg-white px-3 py-1.5 font-bold text-slate-900"
            >
              {printers.map((p) => (
                <option key={p.id} value={p.id}>
                  {p.displayName} ({p.sector.toUpperCase()} · {p.paperWidthMm}mm · {p.endpointOrPort})
                </option>
              ))}
            </select>
            {selectedPrinterId && (
              <button
                type="button"
                onClick={() => void runTest(selectedPrinterId)}
                className="rounded-lg border border-slate-300 bg-white px-3 py-1.5 font-bold text-slate-800 hover:bg-slate-100"
              >
                Testar Selecionada
              </button>
            )}
          </div>
        )}

        {/* Formulário de Nova Impressora */}
        {addFormOpen && (
          <form onSubmit={addPrinter} className="mt-4 rounded-2xl border border-indigo-200 bg-indigo-50/40 p-4 text-xs space-y-3">
            <p className="font-extrabold text-indigo-950">➕ Cadastrar Nova Impressora Térmica</p>
            <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
              <label className="font-bold text-slate-700">
                Nome da Impressora
                <input
                  required
                  value={newName}
                  onChange={(e) => setNewName(e.target.value)}
                  placeholder="Ex: Impressora Caixa 02 (Epson TM-T20)"
                  className="mt-1 w-full rounded-xl border border-slate-300 bg-white px-3 py-2"
                />
              </label>
              <label className="font-bold text-slate-700">
                Setor
                <select value={newSector} onChange={(e) => setNewSector(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-300 bg-white px-3 py-2">
                  <option value="Kitchen">Cozinha / Produção (Kitchen)</option>
                  <option value="Counter">Balcão | Entrega (Counter)</option>
                  <option value="Cashier">Caixa (Cashier)</option>
                  <option value="Production">Montagem (Production)</option>
                  <option value="Bar">Bar / Bebidas (Bar)</option>
                </select>
              </label>
              <label className="font-bold text-slate-700">
                Conexão
                <select value={newConnKind} onChange={(e) => setNewConnKind(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-300 bg-white px-3 py-2">
                  <option value="UsbSpooler">USB / Spooler Windows</option>
                  <option value="NetworkTcpEscPos">Rede TCP/IP (Wi-Fi/Cabo)</option>
                  <option value="SerialEscPos">Serial (COM)</option>
                </select>
              </label>
              <label className="font-bold text-slate-700">
                Porta / IP e Bobina
                <div className="mt-1 flex gap-1.5">
                  <input
                    required
                    value={newEndpoint}
                    onChange={(e) => setNewEndpoint(e.target.value)}
                    placeholder="USB002 ou 192.168.0.105:9100"
                    className="min-w-0 flex-1 rounded-xl border border-slate-300 bg-white px-2.5 py-2 font-mono"
                  />
                  <select
                    value={newPaperMm}
                    onChange={(e) => setNewPaperMm(Number(e.target.value) === 58 ? 58 : 80)}
                    className="rounded-xl border border-slate-300 bg-white px-2 py-2 font-bold"
                  >
                    <option value={80}>80mm</option>
                    <option value={58}>58mm</option>
                  </select>
                </div>
              </label>
            </div>
            <div className="flex flex-wrap items-center justify-between gap-2">
              <label className="inline-flex items-center gap-2 font-bold text-slate-700">
                <input type="checkbox" checked={newSetPrimary} onChange={(e) => setNewSetPrimary(e.target.checked)} />
                Definir como impressora principal deste setor
              </label>
              <button
                type="submit"
                disabled={savingNew}
                className="rounded-xl bg-emerald-600 px-4 py-2 font-extrabold text-white hover:bg-emerald-700 disabled:opacity-50"
              >
                {savingNew ? "Salvando..." : "Salvar Nova Impressora"}
              </button>
            </div>
          </form>
        )}

        <div className="mt-4 space-y-3">
          {printers.map((p) => {
            const isSelected = p.id === selectedPrinterId;
            return (
              <div
                key={p.id}
                className={`flex flex-wrap items-center justify-between gap-3 rounded-2xl border p-4 transition ${
                  isSelected ? "border-emerald-400 bg-emerald-50/40" : "border-slate-200 bg-slate-50"
                }`}
              >
                <div>
                  <div className="flex flex-wrap items-center gap-2">
                    <p className="text-sm font-extrabold text-slate-900">{p.displayName}</p>
                    {p.isPrimaryForSector && (
                      <span className="inline-flex items-center gap-1 rounded-full bg-indigo-100 px-2 py-0.5 text-[10px] font-extrabold text-indigo-800">
                        <CheckCircle2 className="h-3 w-3" /> Principal ({p.sector})
                      </span>
                    )}
                    {isSelected && (
                      <span className="rounded-full bg-emerald-600 px-2 py-0.5 text-[10px] font-extrabold text-white">
                        Selecionada
                      </span>
                    )}
                  </div>
                  <p className="text-xs text-slate-500">
                    Setor: <strong>{p.sector.toUpperCase()}</strong> • Bobina: {p.paperWidthMm}mm • {p.endpointOrPort}
                  </p>
                  <p className={`mt-1 text-xs font-extrabold ${p.isAutoPrintEnabled ? "text-emerald-700" : "text-amber-700"}`}>
                    {p.isAutoPrintEnabled
                      ? "⚡ Auto-Impressão ATIVA (sai automático)"
                      : "⏸️ Auto-Impressão DESLIGADA (impressão somente manual)"}
                  </p>
                </div>
                <div className="flex flex-wrap items-center gap-2">
                  <button
                    type="button"
                    onClick={() => void selectPrinter(p.id, p.sector)}
                    className={`rounded-xl px-3 py-2 text-xs font-bold ${
                      isSelected
                        ? "bg-emerald-700 text-white"
                        : "border border-emerald-300 bg-emerald-50 text-emerald-800 hover:bg-emerald-100"
                    }`}
                  >
                    {isSelected ? "Selecionada" : "Selecionar"}
                  </button>
                  <button
                    type="button"
                    onClick={() => void toggleAuto(p.id)}
                    className={`rounded-xl px-3 py-2 text-xs font-bold text-white ${
                      p.isAutoPrintEnabled ? "bg-rose-600 hover:bg-rose-700" : "bg-emerald-600 hover:bg-emerald-700"
                    }`}
                  >
                    {p.isAutoPrintEnabled ? "Desativar Auto" : "Ativar Auto"}
                  </button>
                  <button
                    type="button"
                    onClick={() => void runTest(p.id)}
                    className="rounded-xl border border-slate-300 bg-white px-3 py-2 text-xs font-bold text-slate-800 hover:bg-slate-100"
                  >
                    Imprimir Teste
                  </button>
                  <button
                    type="button"
                    onClick={() => void removePrinter(p.id, p.displayName)}
                    title={`Remover ${p.displayName}`}
                    className="inline-flex items-center gap-1 rounded-xl border border-rose-300 bg-white px-3 py-2 text-xs font-bold text-rose-700 hover:bg-rose-50"
                  >
                    <Trash2 className="h-3.5 w-3.5" /> Remover
                  </button>
                </div>
              </div>
            );
          })}
        </div>
      </div>

      {testPreview && (
        <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
          <p className="text-xs font-extrabold text-emerald-700">{testPreview.statusMessage}</p>
          <div className="mt-3 max-w-sm rounded-xl border border-amber-300 bg-amber-50 p-4 font-mono text-[11px] text-slate-900">
            {testPreview.storeLogoUrl && (
              <img
                src={testPreview.storeLogoUrl}
                alt={testPreview.storeTradeName}
                className="mx-auto mb-2 h-12 w-12 object-contain"
              />
            )}
            <pre className="whitespace-pre-wrap">{testPreview.previewTicketText}</pre>
          </div>
        </div>
      )}
    </div>
  );
}

export function AdminCouponsPanel({
  token,
  coupons,
  onSendInChat,
  onNotify,
  onReload
}: {
  token: string;
  coupons: AdminCouponDto[];
  onSendInChat: (couponText: string) => void;
  onNotify: (msg: string) => void;
  onReload: () => Promise<void>;
}) {
  const [code, setCode] = useState("");
  const [discountType, setDiscountType] = useState("2");
  const [discountValue, setDiscountValue] = useState("10");
  const [minOrder, setMinOrder] = useState("30");
  const [durationPreset, setDurationPreset] = useState("7d");
  const [customUntil, setCustomUntil] = useState(() => new Date(Date.now() + 7 * 86400_000).toISOString().slice(0, 16));
  const [maxTotalUses, setMaxTotalUses] = useState("100");
  const [maxPerCustomer, setMaxPerCustomer] = useState("1");
  const [firstOrderOnly, setFirstOrderOnly] = useState(false);

  async function handleCreate(e: React.FormEvent) {
    e.preventDefault();
    const now = new Date();
    let untilMs = now.getTime() + 7 * 86400_000;
    if (durationPreset === "24h") untilMs = now.getTime() + 86400_000;
    else if (durationPreset === "3d") untilMs = now.getTime() + 3 * 86400_000;
    else if (durationPreset === "15d") untilMs = now.getTime() + 15 * 86400_000;
    else if (durationPreset === "30d") untilMs = now.getTime() + 30 * 86400_000;
    else if (durationPreset === "365d") untilMs = now.getTime() + 365 * 86400_000;
    else if (durationPreset === "custom" && customUntil) {
      const parsed = new Date(customUntil).getTime();
      if (!Number.isNaN(parsed) && parsed > now.getTime()) untilMs = parsed;
    }

    const totalLimit = maxTotalUses.trim() && Number(maxTotalUses) > 0 ? Number(maxTotalUses) : null;
    const perCustLimit = firstOrderOnly
      ? 1
      : maxPerCustomer.trim() && Number(maxPerCustomer) > 0
        ? Number(maxPerCustomer)
        : null;

    const res = await apiFetch(
      "/api/v1/coupons",
      {
        method: "POST",
        body: JSON.stringify({
          code: code.trim().toUpperCase(),
          discountType: Number(discountType),
          discountValue: Number(discountValue),
          validFromUtc: now.toISOString(),
          validUntilUtc: new Date(untilMs).toISOString(),
          minimumOrderAmount: Number(minOrder),
          maxTotalUses: totalLimit,
          maxUsesPerCustomer: perCustLimit,
          firstOrderOnly,
          canCombineWithPromotions: false
        })
      },
      token
    );
    if (res.ok) {
      setCode("");
      setFirstOrderOnly(false);
      onNotify("Cupom criado com regras de duração e limite de uso!");
      await onReload();
    } else onNotify(res.errorMessage || "Erro ao criar cupom.");
  }

  async function handleDelete(id: string) {
    const res = await apiFetch(`/api/v1/coupons/${id}`, { method: "DELETE" }, token);
    if (res.ok) {
      onNotify("Cupom removido.");
      await onReload();
    }
  }

  return (
    <div className="grid gap-6 lg:grid-cols-3">
      <form onSubmit={handleCreate} className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
        <h3 className="flex items-center gap-2 text-sm font-extrabold text-slate-900">
          <Ticket className="h-4 w-4 text-emerald-600" /> Criar Novo Cupom
        </h3>
        <div className="mt-4 space-y-3 text-xs">
          <div>
            <label className="font-bold text-slate-700">Código do Cupom</label>
            <input
              value={code}
              onChange={(e) => setCode(e.target.value.toUpperCase())}
              required
              placeholder="EX: BEMVINDO10"
              className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono font-bold uppercase"
            />
          </div>
          <div>
            <label className="font-bold text-slate-700">Tipo de Desconto</label>
            <select
              value={discountType}
              onChange={(e) => setDiscountType(e.target.value)}
              className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-bold"
            >
              <option value="2">Valor Fixo (R$)</option>
              <option value="1">Percentual (%)</option>
              <option value="3">Frete Grátis</option>
            </select>
          </div>
          <div className="grid grid-cols-2 gap-2">
            <div>
              <label className="font-bold text-slate-700">Desconto</label>
              <input
                type="number"
                step="0.5"
                value={discountValue}
                onChange={(e) => setDiscountValue(e.target.value)}
                className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono"
              />
            </div>
            <div>
              <label className="font-bold text-slate-700">Pedido Mínimo</label>
              <input
                type="number"
                step="1"
                value={minOrder}
                onChange={(e) => setMinOrder(e.target.value)}
                className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono"
              />
            </div>
          </div>
          <div>
            <label className="font-bold text-slate-700">Tempo de Duração</label>
            <select
              value={durationPreset}
              onChange={(e) => setDurationPreset(e.target.value)}
              className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-bold"
            >
              <option value="24h">24 horas</option>
              <option value="3d">3 dias</option>
              <option value="7d">7 dias</option>
              <option value="15d">15 dias</option>
              <option value="30d">30 dias</option>
              <option value="365d">1 ano</option>
              <option value="custom">Data/Hora personalizada</option>
            </select>
            {durationPreset === "custom" && (
              <input
                type="datetime-local"
                value={customUntil}
                onChange={(e) => setCustomUntil(e.target.value)}
                className="mt-2 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono text-xs"
              />
            )}
          </div>
          <div className="grid grid-cols-2 gap-2">
            <div>
              <label className="font-bold text-slate-700">Limite Total de Usos</label>
              <input
                type="number"
                min={0}
                value={maxTotalUses}
                onChange={(e) => setMaxTotalUses(e.target.value)}
                placeholder="0 = Ilimitado"
                className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono"
              />
            </div>
            <div>
              <label className="font-bold text-slate-700">Usos por Cliente</label>
              <input
                type="number"
                min={0}
                value={firstOrderOnly ? "1" : maxPerCustomer}
                disabled={firstOrderOnly}
                onChange={(e) => setMaxPerCustomer(e.target.value)}
                placeholder="Ex: 1"
                className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono disabled:opacity-60"
              />
            </div>
          </div>
          <label className="flex cursor-pointer items-center gap-2 rounded-xl border border-indigo-200 bg-indigo-50/70 px-3 py-2 font-bold text-indigo-900">
            <input
              type="checkbox"
              checked={firstOrderOnly}
              onChange={(e) => setFirstOrderOnly(e.target.checked)}
            />
            Cupom exclusivo para o 1º Pedido do cliente
          </label>
          <button
            type="submit"
            style={{ backgroundColor: "var(--store-primary)" }}
            className="w-full rounded-xl px-4 py-2.5 text-xs font-extrabold text-white hover:opacity-90"
          >
            Salvar Cupom
          </button>
        </div>
      </form>

      <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm lg:col-span-2">
        <h3 className="flex items-center gap-2 text-sm font-extrabold text-slate-900">
          <Tag className="h-4 w-4 text-slate-700" /> Cupons Cadastrados ({coupons.length})
        </h3>
        <div className="mt-4 space-y-2.5">
          {coupons.map((c) => {
            const shareMsg = `Use o cupom ${c.code} e ganhe ${
              c.discountType === 1 ? `${c.discountValue}% de desconto` : c.discountType === 3 ? "Frete Grátis" : `R$ ${c.discountValue.toFixed(2)} OFF`
            } em pedidos acima de R$ ${c.minimumOrderAmount.toFixed(2)}!`;
            return (
              <div
                key={c.id}
                className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-slate-200 bg-slate-50 p-3.5 text-xs"
              >
                <div>
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="font-mono text-sm font-extrabold text-slate-900">{c.code}</span>
                    <span className={`rounded-full px-2 py-0.5 text-[10px] font-bold ${c.isActive ? "bg-emerald-100 text-emerald-800" : "bg-slate-200 text-slate-600"}`}>
                      {c.isActive ? "ATIVO" : "INATIVO"}
                    </span>
                    {c.firstOrderOnly && (
                      <span className="rounded-full bg-indigo-100 px-2 py-0.5 text-[10px] font-bold text-indigo-800">
                        1º PEDIDO
                      </span>
                    )}
                  </div>
                  <p className="mt-1 text-slate-600">
                    {c.discountType === 1 ? `${c.discountValue}%` : c.discountType === 3 ? "Frete Grátis" : `R$ ${c.discountValue.toFixed(2)}`} • Mín. R$ {c.minimumOrderAmount.toFixed(2)} • Usos: {c.currentUses}{c.maxTotalUses ? `/${c.maxTotalUses}` : ""}
                    {c.maxUsesPerCustomer ? ` · Máx ${c.maxUsesPerCustomer}x/cliente` : ""}
                    {c.validUntilUtc ? ` · Até ${new Date(c.validUntilUtc).toLocaleDateString("pt-BR")}` : ""}
                  </p>
                </div>
                <div className="flex flex-wrap items-center gap-1.5">
                  <button
                    type="button"
                    onClick={() => {
                      if (typeof navigator !== "undefined" && navigator.clipboard) {
                        void navigator.clipboard.writeText(c.code);
                        onNotify(`Cupom ${c.code} copiado!`);
                      }
                    }}
                    className="inline-flex items-center gap-1 rounded-lg border border-slate-200 bg-white px-2.5 py-1.5 font-bold text-slate-700 hover:bg-slate-100"
                  >
                    <Copy className="h-3 w-3" /> Copiar
                  </button>
                  <button
                    type="button"
                    onClick={() => onSendInChat(shareMsg)}
                    className="inline-flex items-center gap-1 rounded-lg bg-emerald-600 px-2.5 py-1.5 font-bold text-white hover:bg-emerald-700"
                  >
                    <MessageCircle className="h-3 w-3" /> Enviar Chat
                  </button>
                  <button
                    type="button"
                    onClick={() => void handleDelete(c.id)}
                    className="rounded-lg border border-rose-200 bg-rose-50 p-1.5 text-rose-700 hover:bg-rose-100"
                    title="Excluir cupom"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
              </div>
            );
          })}
        </div>
      </div>
    </div>
  );
}

export function AdminSecurityFirewallPanel({ token }: { token: string }) {
  const [severity, setSeverity] = useState("Todos");
  const [data, setData] = useState<{
    kpis: { criticalBlocks: number; failedLogins: number; unauthorizedOrProfanity: number; totalEvents24h: number };
    events: Array<{ id: string; occurredAtUtc: string; severity: string; eventType: string; ipAddress: string; routeMethod: string; details: string }>;
  } | null>(null);

  const load = useCallback(async () => {
    if (!token) return;
    const res = await apiFetch<typeof data>(`/api/v1/security/audit-logs?severity=${encodeURIComponent(severity)}`, {}, token);
    if (res.ok && res.data) setData(res.data);
  }, [severity, token]);

  useEffect(() => {
    void load();
  }, [load]);

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-3 rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
        <div>
          <h2 className="flex items-center gap-2 text-base font-extrabold text-slate-900">
            <ShieldAlert className="h-5 w-5 text-rose-600" /> Firewall, Auditoria | Logs de Segurança
          </h2>
          <p className="text-xs text-slate-500">
            Monitoramento ativo de força bruta (429), acessos 401/403 não autorizados e bloqueios de linguagem imprópria da loja.
          </p>
        </div>
        <div className="flex items-center gap-2">
          <button
            type="button"
            onClick={() => void load()}
            className="rounded-xl border border-slate-200 px-3.5 py-2 text-xs font-bold text-slate-700 hover:bg-slate-50"
          >
            Atualizar Logs
          </button>
          <button
            type="button"
            onClick={async () => {
              await apiFetch("/api/v1/security/audit-logs/clear", { method: "POST" }, token);
              await load();
            }}
            className="rounded-xl border border-rose-200 bg-rose-50 px-3.5 py-2 text-xs font-bold text-rose-700 hover:bg-rose-100"
          >
            Limpar Histórico
          </button>
        </div>
      </div>

      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <div className="rounded-2xl border border-slate-200 bg-white p-4 shadow-sm">
          <p className="text-[11px] font-bold uppercase text-slate-500">Bloqueios Críticos (429)</p>
          <p className="mt-1 font-mono text-2xl font-extrabold text-rose-700">{data?.kpis.criticalBlocks ?? 0}</p>
        </div>
        <div className="rounded-2xl border border-slate-200 bg-white p-4 shadow-sm">
          <p className="text-[11px] font-bold uppercase text-slate-500">Tentativas de Senha Falha</p>
          <p className="mt-1 font-mono text-2xl font-extrabold text-amber-600">{data?.kpis.failedLogins ?? 0}</p>
        </div>
        <div className="rounded-2xl border border-slate-200 bg-white p-4 shadow-sm">
          <p className="text-[11px] font-bold uppercase text-slate-500">Acessos 401 / Palavrões</p>
          <p className="mt-1 font-mono text-2xl font-extrabold text-sky-700">{data?.kpis.unauthorizedOrProfanity ?? 0}</p>
        </div>
        <div className="rounded-2xl border border-slate-200 bg-white p-4 shadow-sm">
          <p className="text-[11px] font-bold uppercase text-slate-500">Total de Eventos (24h)</p>
          <p className="mt-1 font-mono text-2xl font-extrabold text-slate-900">{data?.kpis.totalEvents24h ?? 0}</p>
        </div>
      </div>

      <SecurityAlertRulesCard
        token={token}
        endpointPrefix="/api/v1/security/alert-rules"
        theme="light"
      />

      <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
        <div className="mb-3 flex flex-wrap gap-2">
          {["Todos", "Critico", "Alto", "Medio", "Info"].map((sev) => (
            <button
              key={sev}
              type="button"
              onClick={() => setSeverity(sev)}
              style={severity === sev ? { backgroundColor: "var(--store-primary)", color: "#fff" } : undefined}
              className={`rounded-lg px-3 py-1 text-xs font-bold ${severity === sev ? "" : "border border-slate-200 text-slate-700"}`}
            >
              {sev}
            </button>
          ))}
        </div>

        <div className="overflow-x-auto">
          <table className="w-full text-left text-xs">
            <thead className="border-b border-slate-200 bg-slate-50 text-slate-600">
              <tr>
                <th className="px-3 py-2 font-bold">Data / Hora</th>
                <th className="px-3 py-2 font-bold">Severidade</th>
                <th className="px-3 py-2 font-bold">Tipo de Evento</th>
                <th className="px-3 py-2 font-bold">IP Origem</th>
                <th className="px-3 py-2 font-bold">Rota / Método</th>
                <th className="px-3 py-2 font-bold">Detalhes</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {(data?.events || []).map((e) => (
                <tr key={e.id}>
                  <td className="whitespace-nowrap px-3 py-2 font-mono text-slate-600">
                    {new Date(e.occurredAtUtc).toLocaleString("pt-BR")}
                  </td>
                  <td className="px-3 py-2">
                    <span
                      className={`rounded-full px-2 py-0.5 text-[10px] font-extrabold ${
                        e.severity === "Critico"
                          ? "bg-rose-100 text-rose-800"
                          : e.severity === "Alto"
                            ? "bg-amber-100 text-amber-800"
                            : "bg-sky-100 text-sky-800"
                      }`}
                    >
                      {e.severity}
                    </span>
                  </td>
                  <td className="px-3 py-2 font-bold text-slate-900">{e.eventType}</td>
                  <td className="px-3 py-2 font-mono text-slate-600">{e.ipAddress}</td>
                  <td className="px-3 py-2 font-mono text-slate-600">{e.routeMethod}</td>
                  <td className="px-3 py-2 text-slate-700">{e.details}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>
    </div>
  );
}

export function AdminOperationalSettingsPanel({
  token,
  onNotify,
  onReload
}: {
  token: string;
  onNotify: (msg: string) => void;
  onReload: () => Promise<void>;
}) {
  const [feePerKm, setFeePerKm] = useState("1.50");
  const [minFreightFee, setMinFreightFee] = useState("5.00");
  const [freeKm, setFreeKm] = useState("2");
  const [storeWhatsApp, setStoreWhatsApp] = useState("");
  const [chatAgentName, setChatAgentName] = useState("");
  const [storeAddress, setStoreAddress] = useState("");
  const [topBannerText, setTopBannerText] = useState("");
  const [autoOpenClose, setAutoOpenClose] = useState(true);
  const [autoAcceptKanbanOrders, setAutoAcceptKanbanOrders] = useState(false);
  const [autoAcceptIncludeMarketplaces, setAutoAcceptIncludeMarketplaces] = useState(true);
  const [autoAcceptTargetStatus, setAutoAcceptTargetStatus] = useState<"Accepted" | "InPreparation">("Accepted");
  const [enableBarcodeScanner, setEnableBarcodeScanner] = useState(false);
  const [schedule, setSchedule] = useState<StoreOperatingHoursEntry[]>([]);
  const [autoReplyClosed, setAutoReplyClosed] = useState(true);
  const [closedMsg, setClosedMsg] = useState("");
  const [pixKey, setPixKey] = useState("");
  const [mpToken, setMpToken] = useState("");
  const [mpMasked, setMpMasked] = useState<string | null>(null);
  const [mpPublicKey, setMpPublicKey] = useState("");
  const [mpWebhookSecret, setMpWebhookSecret] = useState("");
  const [mpWebhookMasked, setMpWebhookMasked] = useState<string | null>(null);
  const [mpPointDeviceId, setMpPointDeviceId] = useState("");
  const [pointDevices, setPointDevices] = useState<Array<{ id: string; posId?: string | null; storeId?: string | null; operatingMode?: string | null }>>([]);
  const [loadingPointDevices, setLoadingPointDevices] = useState(false);
  const [requirePaymentBeforeKitchen, setRequirePaymentBeforeKitchen] = useState(true);
  const [autoOpenCashDrawerOnCash, setAutoOpenCashDrawerOnCash] = useState(true);
  const [waGatewayUrl, setWaGatewayUrl] = useState("");
  const [waGatewayToken, setWaGatewayToken] = useState("");
  const [waGatewayTokenMasked, setWaGatewayTokenMasked] = useState<string | null>(null);

  // Política oficial de Delivery & Frete (/api/v1/delivery/policy)
  const [policyId, setPolicyId] = useState<string | null>(null);
  const [originLat, setOriginLat] = useState("-20.5386");
  const [originLng, setOriginLng] = useState("-47.4008");
  const [maxRadiusKm, setMaxRadiusKm] = useState("15");
  const [calcMode, setCalcMode] = useState("3");
  const [baseFeeAmt, setBaseFeeAmt] = useState("5.00");
  const [includedKmVal, setIncludedKmVal] = useState("2");
  const [policyFeePerKm, setPolicyFeePerKm] = useState("1.50");
  const [estMinutes, setEstMinutes] = useState("35");
  const [minOrderAmt, setMinOrderAmt] = useState("0");
  const [freeThresholdAmt, setFreeThresholdAmt] = useState("");
  const [isDeliveryEnabled, setIsDeliveryEnabled] = useState(true);
  const [allowPickup, setAllowPickup] = useState(true);
  const [policyPaused, setPolicyPaused] = useState(false);
  const [policyPauseReason, setPolicyPauseReason] = useState<string | null>(null);
  const [distanceTiers, setDistanceTiers] = useState<Array<{ id: string; minKm: number; maxKm: number; fee: number; estimatedMinutes: number }>>([]);
  const [zoneRules, setZoneRules] = useState<Array<{ id: string; zoneName: string; zipCodePrefix?: string | null; fee: number; estimatedMinutes: number; isBlocked: boolean }>>([]);
  const [newTierMin, setNewTierMin] = useState("0");
  const [newTierMax, setNewTierMax] = useState("3");
  const [newTierFee, setNewTierFee] = useState("6.00");
  const [newTierMinTime, setNewTierMinTime] = useState("30");
  const [newZoneName, setNewZoneName] = useState("");
  const [newZoneCep, setNewZoneCep] = useState("");
  const [newZoneFee, setNewZoneFee] = useState("7.00");
  const [newZoneMins, setNewZoneMins] = useState("35");
  const [newZoneBlocked, setNewZoneBlocked] = useState(false);
  const [geocodingOrigin, setGeocodingOrigin] = useState(false);

  const loadDeliveryPolicy = useCallback(async () => {
    if (!token) return;
    const res = await apiFetch<{
      id: string;
      originLatitude: number;
      originLongitude: number;
      maxRadiusKm: number;
      calculationMode: number;
      baseFee: number;
      includedKm: number;
      feePerKm: number;
      baseEstimatedMinutes: number;
      minimumOrderAmount: number;
      freeShippingThreshold?: number | null;
      isDeliveryEnabled: boolean;
      allowPickup: boolean;
      isTemporarilyPaused: boolean;
      pauseReason?: string | null;
      distanceTiers: Array<{ id: string; minKm: number; maxKm: number; fee: number; estimatedMinutes: number }>;
      zoneRules: Array<{ id: string; zoneName: string; zipCodePrefix?: string | null; fee: number; estimatedMinutes: number; isBlocked: boolean }>;
    } | null>("/api/v1/delivery/policy", {}, token);
    if (!res.ok || !res.data) return;
    const p = res.data;
    setPolicyId(p.id);
    setOriginLat(String(p.originLatitude));
    setOriginLng(String(p.originLongitude));
    setMaxRadiusKm(String(p.maxRadiusKm));
    setCalcMode(String(p.calculationMode));
    setBaseFeeAmt(String(p.baseFee));
    setIncludedKmVal(String(p.includedKm));
    setPolicyFeePerKm(String(p.feePerKm));
    setEstMinutes(String(p.baseEstimatedMinutes));
    setMinOrderAmt(String(p.minimumOrderAmount));
    setFreeThresholdAmt(p.freeShippingThreshold != null ? String(p.freeShippingThreshold) : "");
    setIsDeliveryEnabled(Boolean(p.isDeliveryEnabled));
    setAllowPickup(Boolean(p.allowPickup));
    setPolicyPaused(Boolean(p.isTemporarilyPaused));
    setPolicyPauseReason(p.pauseReason || null);
    setDistanceTiers(p.distanceTiers || []);
    setZoneRules(p.zoneRules || []);
  }, [token]);

  useEffect(() => {
    void loadDeliveryPolicy();
  }, [loadDeliveryPolicy]);

  useEffect(() => {
    if (!token) return;
    apiFetch<{
      feePerKm: number;
      minFreightFee: number;
      freeFreightUpToKm: number;
      storeWhatsAppPhone: string;
      chatAgentName: string;
      storeAddress: string;
      topBannerText: string;
      autoOpenCloseBySchedule: boolean;
      schedule: StoreOperatingHoursEntry[];
      autoReplyWhenClosedEnabled: boolean;
      autoReplyWhenClosedMessage: string;
      pixKey: string;
      mercadoPagoAccessTokenMasked?: string | null;
      mercadoPagoPublicKey?: string | null;
      mercadoPagoWebhookSecretMasked?: string | null;
      mercadoPagoPointDeviceId?: string | null;
      requirePaymentBeforeKitchenForOnlineOrders?: boolean;
      autoOpenCashDrawerOnCashPayment?: boolean;
      whatsappGatewayUrl?: string | null;
      whatsappGatewayTokenMasked?: string | null;
      autoAcceptKanbanOrders?: boolean;
      autoAcceptIncludeMarketplaces?: boolean;
      autoAcceptTargetStatus?: string;
      enableBarcodeScanner?: boolean;
    }>("/api/v1/store/operational-settings", {}, token).then((res) => {
      if (!res.ok || !res.data) return;
      const d = res.data;
      setFeePerKm(String(d.feePerKm));
      setMinFreightFee(String(d.minFreightFee));
      setFreeKm(String(d.freeFreightUpToKm));
      setStoreWhatsApp(d.storeWhatsAppPhone || "");
      setChatAgentName(d.chatAgentName || "");
      setStoreAddress(d.storeAddress || "");
      setTopBannerText(d.topBannerText || "");
      setAutoOpenClose(Boolean(d.autoOpenCloseBySchedule));
      setAutoAcceptKanbanOrders(Boolean(d.autoAcceptKanbanOrders));
      setAutoAcceptIncludeMarketplaces(d.autoAcceptIncludeMarketplaces !== false);
      setAutoAcceptTargetStatus(d.autoAcceptTargetStatus === "InPreparation" ? "InPreparation" : "Accepted");
      setEnableBarcodeScanner(Boolean(d.enableBarcodeScanner));
      setSchedule(d.schedule || []);
      setAutoReplyClosed(Boolean(d.autoReplyWhenClosedEnabled));
      setClosedMsg(d.autoReplyWhenClosedMessage || "");
      setPixKey(d.pixKey || "");
      setMpMasked(d.mercadoPagoAccessTokenMasked || null);
      setMpPublicKey(d.mercadoPagoPublicKey || "");
      setMpWebhookMasked(d.mercadoPagoWebhookSecretMasked || null);
      setMpPointDeviceId(d.mercadoPagoPointDeviceId || "");
      setRequirePaymentBeforeKitchen(d.requirePaymentBeforeKitchenForOnlineOrders !== false);
      setAutoOpenCashDrawerOnCash(d.autoOpenCashDrawerOnCashPayment !== false);
      setWaGatewayUrl(d.whatsappGatewayUrl || "");
      setWaGatewayTokenMasked(d.whatsappGatewayTokenMasked || null);
      setWaGatewayToken("");
    });
  }, [token]);

  async function saveAll(e: React.FormEvent) {
    e.preventDefault();
    const res = await apiFetch(
      "/api/v1/store/operational-settings",
      {
        method: "PUT",
        body: JSON.stringify({
          feePerKm: Number(feePerKm),
          minFreightFee: Number(minFreightFee),
          freeFreightUpToKm: Number(freeKm),
          storeWhatsAppPhone: storeWhatsApp,
          chatAgentName,
          storeAddress,
          topBannerText,
          autoOpenCloseBySchedule: autoOpenClose,
          schedule,
          autoReplyWhenClosedEnabled: autoReplyClosed,
          autoReplyWhenClosedMessage: closedMsg,
          pixKey,
          mercadoPagoAccessToken: mpToken || null,
          mercadoPagoPublicKey: mpPublicKey.trim(),
          mercadoPagoWebhookSecret: mpWebhookSecret || null,
          mercadoPagoPointDeviceId: mpPointDeviceId.trim(),
          requirePaymentBeforeKitchenForOnlineOrders: requirePaymentBeforeKitchen,
          autoOpenCashDrawerOnCashPayment: autoOpenCashDrawerOnCash,
          whatsappGatewayUrl: waGatewayUrl || null,
          whatsappGatewayToken: waGatewayToken.trim() && !waGatewayToken.includes("*") ? waGatewayToken.trim() : null,
          autoAcceptKanbanOrders,
          autoAcceptIncludeMarketplaces,
          autoAcceptTargetStatus,
          enableBarcodeScanner
        })
      },
      token
    );
    if (res.ok) {
      setMpToken("");
      setMpWebhookSecret("");
      setWaGatewayToken("");
      onNotify("Configurações da loja, pagamentos, Point, gaveta e gateways salvas com sucesso!");
      await onReload();
    } else onNotify(res.errorMessage || "Erro ao salvar configurações.");
  }

  async function fetchPointDevices() {
    setLoadingPointDevices(true);
    try {
      const res = await apiFetch<{ devices: Array<{ id: string; posId?: string | null; storeId?: string | null; operatingMode?: string | null }> }>(
        "/api/v1/payments/point/devices",
        {},
        token
      );
      if (res.ok && res.data?.devices) {
        setPointDevices(res.data.devices);
        if (res.data.devices.length === 0) {
          onNotify("Nenhuma maquininha Point pareada encontrada nesta conta Mercado Pago.");
        } else {
          if (!mpPointDeviceId) setMpPointDeviceId(res.data.devices[0].id);
          onNotify(`${res.data.devices.length} maquininha(s) Mercado Pago Point encontrada(s).`);
        }
      } else {
        onNotify(res.errorMessage || "Salve primeiro um Access Token válido do Mercado Pago para buscar suas maquininhas Point.");
      }
    } finally {
      setLoadingPointDevices(false);
    }
  }

  async function geocodeStoreOrigin() {
    if (!storeAddress.trim()) {
      onNotify("Preencha o Endereço (Ponto de Partida) acima antes de geocodificar.");
      return;
    }
    setGeocodingOrigin(true);
    const res = await apiFetch<{ latitude: number; longitude: number; provider: string }>(
      "/api/v1/delivery/geocode",
      { method: "POST", body: JSON.stringify({ address: storeAddress.trim() }) },
      token
    );
    setGeocodingOrigin(false);
    if (res.ok && res.data) {
      setOriginLat(String(res.data.latitude));
      setOriginLng(String(res.data.longitude));
      onNotify(`Coordenadas localizadas via ${res.data.provider}: ${res.data.latitude}, ${res.data.longitude}`);
    } else {
      onNotify(res.errorMessage || "Não foi possível geocodificar o endereço automaticamente.");
    }
  }

  async function saveOfficialPolicy() {
    const payload = {
      originLatitude: Number(originLat),
      originLongitude: Number(originLng),
      maxRadiusKm: Number(maxRadiusKm),
      calculationMode: Number(calcMode),
      baseFeeAmount: Number(baseFeeAmt),
      includedKm: Number(includedKmVal),
      feePerKmAmount: Number(policyFeePerKm),
      baseEstimatedMinutes: Number(estMinutes),
      minimumOrderAmount: Number(minOrderAmt),
      freeShippingThresholdAmount: freeThresholdAmt.trim() ? Number(freeThresholdAmt) : null,
      isDeliveryEnabled,
      allowPickup
    };
    const res = policyId
      ? await apiFetch(`/api/v1/delivery/policy/${policyId}`, { method: "PUT", body: JSON.stringify(payload) }, token)
      : await apiFetch("/api/v1/delivery/policy", { method: "POST", body: JSON.stringify(payload) }, token);

    if (res.ok) {
      onNotify("Política oficial de delivery e cálculo de frete salva!");
      await loadDeliveryPolicy();
      await onReload();
    } else {
      onNotify(res.errorMessage || "Erro ao salvar política de delivery.");
    }
  }

  async function togglePolicyPause() {
    if (!policyId) return;
    const endpoint = policyPaused ? `/api/v1/delivery/policy/${policyId}/resume` : `/api/v1/delivery/policy/${policyId}/pause`;
    const body = policyPaused ? undefined : JSON.stringify({ reason: "Pausa operacional nas entregas" });
    const res = await apiFetch(endpoint, { method: "POST", body }, token);
    if (res.ok) {
      onNotify(policyPaused ? "Entregas reativadas no cardápio!" : "Entregas pausadas temporariamente.");
      await loadDeliveryPolicy();
    } else {
      onNotify(res.errorMessage || "Erro ao alterar pausa de entregas.");
    }
  }

  async function handleAddTier() {
    if (!policyId) return onNotify("Salve a política principal primeiro.");
    const res = await apiFetch(
      `/api/v1/delivery/policy/${policyId}/tiers`,
      {
        method: "POST",
        body: JSON.stringify({
          minKm: Number(newTierMin),
          maxKm: Number(newTierMax),
          feeAmount: Number(newTierFee),
          estimatedMinutes: Number(newTierMinTime)
        })
      },
      token
    );
    if (res.ok) {
      onNotify("Faixa de distância adicionada!");
      await loadDeliveryPolicy();
    } else {
      onNotify(res.errorMessage || "Erro ao adicionar faixa de KM.");
    }
  }

  async function handleRemoveTier(tierId: string) {
    if (!policyId) return;
    const res = await apiFetch(`/api/v1/delivery/policy/${policyId}/tiers/${tierId}`, { method: "DELETE" }, token);
    if (res.ok) {
      onNotify("Faixa removida.");
      await loadDeliveryPolicy();
    }
  }

  async function handleAddZone() {
    if (!policyId) return onNotify("Salve a política principal primeiro.");
    if (!newZoneName.trim()) return;
    const res = await apiFetch(
      `/api/v1/delivery/policy/${policyId}/zones`,
      {
        method: "POST",
        body: JSON.stringify({
          zoneName: newZoneName.trim(),
          zipCodePrefix: newZoneCep.trim() || null,
          feeAmount: Number(newZoneFee),
          estimatedMinutes: Number(newZoneMins),
          isBlocked: newZoneBlocked
        })
      },
      token
    );
    if (res.ok) {
      setNewZoneName("");
      setNewZoneCep("");
      onNotify("Bairro / Zona adicionado à política!");
      await loadDeliveryPolicy();
    } else {
      onNotify(res.errorMessage || "Erro ao adicionar zona/bairro.");
    }
  }

  async function handleRemoveZone(zoneId: string) {
    if (!policyId) return;
    const res = await apiFetch(`/api/v1/delivery/policy/${policyId}/zones/${zoneId}`, { method: "DELETE" }, token);
    if (res.ok) {
      onNotify("Zona removida.");
      await loadDeliveryPolicy();
    }
  }

  return (
    <div className="space-y-6">
    <form onSubmit={saveAll} className="space-y-6">
      <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
        <h3 className="text-sm font-extrabold text-slate-900">Configurações da Loja | Frete</h3>
        <div className="mt-4 grid gap-3 text-xs sm:grid-cols-3">
          <div>
            <label className="font-bold text-slate-700">Taxa de Entrega por KM (R$)</label>
            <input type="number" step="0.1" value={feePerKm} onChange={(e) => setFeePerKm(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
          </div>
          <div>
            <label className="font-bold text-slate-700">Frete Mínimo (R$)</label>
            <input type="number" step="0.5" value={minFreightFee} onChange={(e) => setMinFreightFee(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
          </div>
          <div>
            <label className="font-bold text-slate-700">Distância p/ Frete Grátis (Km)</label>
            <input type="number" step="0.5" value={freeKm} onChange={(e) => setFreeKm(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
          </div>
          <div>
            <label className="font-bold text-slate-700">WhatsApp da Loja (com DDD)</label>
            <input value={storeWhatsApp} onChange={(e) => setStoreWhatsApp(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
          </div>
          <div>
            <label className="font-bold text-slate-700">Nome do Atendente no Chat</label>
            <input value={chatAgentName} onChange={(e) => setChatAgentName(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2" />
          </div>
          <div>
            <label className="font-bold text-slate-700">Endereço (Ponto de Partida)</label>
            <input value={storeAddress} onChange={(e) => setStoreAddress(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2" />
          </div>
          <div className="sm:col-span-3">
            <label className="font-bold text-slate-700">Texto do Banner Promocional do Topo</label>
            <input value={topBannerText} onChange={(e) => setTopBannerText(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2" />
          </div>
        </div>
      </div>

      <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h3 className="text-sm font-extrabold text-slate-900">Aceite Automático de Pedidos no Kanban (/pedidos)</h3>
            <p className="text-[11px] text-slate-500">
              Escolha se novos pedidos (Cardápio Digital, WhatsApp, Totem e Marketplaces) entram em &quot;Novos Pedidos&quot; ou são aceitos automaticamente. Você também pode alternar direto no topo de /pedidos.
            </p>
          </div>
          <label className="flex cursor-pointer items-center gap-2 rounded-xl border border-slate-200 bg-slate-50 px-3 py-2 text-xs font-extrabold text-slate-800">
            <input
              type="checkbox"
              checked={autoAcceptKanbanOrders}
              onChange={(e) => setAutoAcceptKanbanOrders(e.target.checked)}
            />
            {autoAcceptKanbanOrders ? "Aceite Automático ATIVADO" : "Aceite Manual (Novos Pedidos)"}
          </label>
        </div>
        {autoAcceptKanbanOrders && (
          <div className="mt-3 grid gap-3 rounded-xl border border-emerald-200 bg-emerald-50/70 p-3 text-xs sm:grid-cols-2">
            <div>
              <label className="mb-1 block font-bold text-slate-700">Mover novos pedidos automaticamente para:</label>
              <select
                value={autoAcceptTargetStatus}
                onChange={(e) => setAutoAcceptTargetStatus(e.target.value === "InPreparation" ? "InPreparation" : "Accepted")}
                className="w-full rounded-lg border border-slate-200 bg-white px-2.5 py-2 font-semibold text-slate-800"
              >
                <option value="Accepted">Coluna Aceitos</option>
                <option value="InPreparation">Direto para Em Preparo (Cozinha)</option>
              </select>
            </div>
            <label className="flex cursor-pointer items-center gap-2 self-end rounded-lg border border-emerald-200 bg-white px-3 py-2 font-bold text-slate-800">
              <input
                type="checkbox"
                checked={autoAcceptIncludeMarketplaces}
                onChange={(e) => setAutoAcceptIncludeMarketplaces(e.target.checked)}
              />
              Aplicar também para iFood / Marketplaces
            </label>
          </div>
        )}
      </div>

      <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm space-y-3">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h3 className="text-sm font-extrabold text-slate-900">Leitor de Código de Barras e Gaveta de Dinheiro (PDV /pdv)</h3>
            <p className="text-[11px] text-slate-500">
              Configure o leitor USB/Bluetooth e o pulso ESC/POS automático para abrir a gaveta conectada na impressora térmica.
            </p>
          </div>
          <label className="flex cursor-pointer items-center gap-2 rounded-xl border border-slate-200 bg-slate-50 px-3 py-2 text-xs font-extrabold text-slate-800">
            <input
              type="checkbox"
              checked={enableBarcodeScanner}
              onChange={(e) => setEnableBarcodeScanner(e.target.checked)}
            />
            {enableBarcodeScanner ? "Modo Leitor ATIVADO" : "Modo Leitor Opcional (Desativado)"}
          </label>
        </div>
        <label className="flex cursor-pointer items-center gap-2 rounded-xl border border-emerald-200 bg-emerald-50/70 px-3 py-2 text-xs font-bold text-emerald-950">
          <input
            type="checkbox"
            checked={autoOpenCashDrawerOnCash}
            onChange={(e) => setAutoOpenCashDrawerOnCash(e.target.checked)}
          />
          Abrir gaveta de dinheiro automaticamente (ESC/POS via Agente Local) ao finalizar venda em Dinheiro no PDV
        </label>
      </div>

      <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h3 className="text-sm font-extrabold text-slate-900">Horários de Funcionamento</h3>
          <label className="flex items-center gap-2 text-xs font-bold text-slate-700">
            <input type="checkbox" checked={autoOpenClose} onChange={(e) => setAutoOpenClose(e.target.checked)} />
            Ativar abrir e fechar automaticamente pelo horário
          </label>
        </div>
        <div className="mt-3 space-y-2 text-xs">
          {schedule.map((entry, idx) => (
            <div key={entry.dayOfWeek} className="flex flex-wrap items-center gap-3 rounded-xl bg-slate-50 px-3 py-2">
              <label className="flex w-36 items-center gap-2 font-bold text-slate-800">
                <input
                  type="checkbox"
                  checked={entry.isOpen}
                  onChange={(e) => {
                    const next = [...schedule];
                    next[idx] = { ...entry, isOpen: e.target.checked };
                    setSchedule(next);
                  }}
                />
                {DAY_NAMES[entry.dayOfWeek] || `Dia ${entry.dayOfWeek}`}
              </label>
              <span>Abre:</span>
              <input
                type="time"
                value={entry.openTime}
                onChange={(e) => {
                  const next = [...schedule];
                  next[idx] = { ...entry, openTime: e.target.value };
                  setSchedule(next);
                }}
                className="rounded-lg border border-slate-200 bg-white px-2 py-1 font-mono"
              />
              <span>Fecha:</span>
              <input
                type="time"
                value={entry.closeTime}
                onChange={(e) => {
                  const next = [...schedule];
                  next[idx] = { ...entry, closeTime: e.target.value };
                  setSchedule(next);
                }}
                className="rounded-lg border border-slate-200 bg-white px-2 py-1 font-mono"
              />
            </div>
          ))}
        </div>
      </div>

      <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h3 className="text-sm font-extrabold text-slate-900">Resposta Automática no Chat (Quando a Loja Estiver Fechada)</h3>
          <label className="flex items-center gap-2 text-xs font-bold text-slate-700">
            <input type="checkbox" checked={autoReplyClosed} onChange={(e) => setAutoReplyClosed(e.target.checked)} />
            Ativar Resposta Automática
          </label>
        </div>
        <textarea
          value={closedMsg}
          onChange={(e) => setClosedMsg(e.target.value)}
          rows={2}
          className="mt-3 w-full rounded-xl border border-slate-200 px-3 py-2 text-xs"
        />
        <p className="mt-1 text-[11px] text-slate-400">Dica: use {"{HORARIO}"} para inserir o horário de abertura automaticamente.</p>
      </div>

      <div className="grid gap-6 md:grid-cols-2">
        <div className="rounded-2xl border border-emerald-200 bg-white p-5 shadow-sm">
          <h3 className="flex items-center gap-2 text-sm font-extrabold text-emerald-800">
            <CreditCard className="h-4 w-4" /> Pagamento Online (PIX | Cartão | Maquininha Point)
          </h3>
          <div className="mt-3 space-y-3 text-xs">
            <div>
              <label className="font-bold text-slate-700">Chave PIX da Loja (Celular / CPF / CNPJ / Aleatória)</label>
              <input value={pixKey} onChange={(e) => setPixKey(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
            </div>
            <div>
              <label className="font-bold text-slate-700">
                Mercado Pago Public Key (para Cartão Online no Cardápio/Totem)
              </label>
              <input
                value={mpPublicKey}
                onChange={(e) => setMpPublicKey(e.target.value)}
                placeholder="APP_USR-... ou TEST-..."
                className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono"
              />
            </div>
            <div>
              <label className="font-bold text-slate-700">
                Mercado Pago Access Token {mpMasked ? `(Configurado: ${mpMasked})` : "(Opcional)"}
              </label>
              <input
                type="password"
                autoComplete="off"
                value={mpToken}
                onChange={(e) => setMpToken(e.target.value)}
                placeholder="APP_USR-..."
                className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono"
              />
            </div>
            <div>
              <label className="font-bold text-slate-700">
                Mercado Pago Webhook Secret {mpWebhookMasked ? `(Configurado: ${mpWebhookMasked})` : "(Opcional)"}
              </label>
              <input
                type="password"
                autoComplete="off"
                value={mpWebhookSecret}
                onChange={(e) => setMpWebhookSecret(e.target.value)}
                placeholder="Segredo de assinatura x-signature do painel MP"
                className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono"
              />
            </div>
            <div>
              <div className="flex items-center justify-between gap-2">
                <label className="font-bold text-slate-700">ID da Maquininha Mercado Pago Point</label>
                <button
                  type="button"
                  disabled={loadingPointDevices}
                  onClick={() => void fetchPointDevices()}
                  className="rounded-lg border border-emerald-300 bg-emerald-50 px-2.5 py-1 text-[11px] font-bold text-emerald-800 hover:bg-emerald-100 disabled:opacity-50"
                >
                  {loadingPointDevices ? "Buscando..." : "Buscar Maquininhas Point"}
                </button>
              </div>
              {pointDevices.length > 0 && (
                <select
                  value={mpPointDeviceId}
                  onChange={(e) => setMpPointDeviceId(e.target.value)}
                  className="mt-1 w-full rounded-xl border border-emerald-300 bg-emerald-50/40 px-3 py-2 font-mono"
                >
                  <option value="">-- Selecione a maquininha --</option>
                  {pointDevices.map((d) => (
                    <option key={d.id} value={d.id}>
                      {d.id} ({d.operatingMode || "Point"} {d.posId ? `· PDV ${d.posId}` : ""})
                    </option>
                  ))}
                </select>
              )}
              <input
                value={mpPointDeviceId}
                onChange={(e) => setMpPointDeviceId(e.target.value)}
                placeholder="Ex: PAX_A910__SMARTPOS123456"
                className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono"
              />
            </div>
            <label className="flex cursor-pointer items-start gap-2 rounded-xl border border-amber-200 bg-amber-50/70 p-2.5 text-[11px] font-bold text-amber-950">
              <input
                type="checkbox"
                checked={requirePaymentBeforeKitchen}
                onChange={(e) => setRequirePaymentBeforeKitchen(e.target.checked)}
                className="mt-0.5"
              />
              <span>
                Só liberar pedido online (PIX / Cartão Online / Totem) para a cozinha em /pedidos depois de constar PAGO
              </span>
            </label>
          </div>
        </div>

        <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
          <h3 className="text-sm font-extrabold text-slate-900">Notificações Automáticas via Gateway de WhatsApp (Opcional)</h3>
          <div className="mt-3 space-y-3 text-xs">
            <div>
              <label className="font-bold text-slate-700">URL do Webhook / API WhatsApp</label>
              <input
                value={waGatewayUrl}
                onChange={(e) => setWaGatewayUrl(e.target.value)}
                placeholder="https://sua-api.com/message/sendText"
                className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono"
              />
            </div>
            <div>
              <label className="font-bold text-slate-700">Token / API Key</label>
              <input
                type="password"
                autoComplete="off"
                value={waGatewayToken}
                onChange={(e) => setWaGatewayToken(e.target.value)}
                placeholder={
                  waGatewayTokenMasked
                    ? `Atual: ${waGatewayTokenMasked} (deixe vazio p/ manter)`
                    : "Token ou Chave do Gateway"
                }
                className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono"
              />
            </div>
          </div>
        </div>
      </div>

      <button
        type="submit"
        className="inline-flex items-center gap-2 rounded-xl bg-emerald-600 px-5 py-3 text-xs font-extrabold text-white shadow-sm hover:bg-emerald-700"
      >
        <Save className="h-4 w-4" /> Salvar Configurações Completas
      </button>
    </form>

    {/* Política Oficial de Frete, Raio, Faixas e Bairros */}
    <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div>
          <h3 className="flex items-center gap-2 text-sm font-extrabold text-slate-900">
            <Truck className="h-4 w-4 text-sky-600" /> Regras Oficiais de Frete, Raio GPS, Faixas de KM e Bairros
          </h3>
          <p className="text-[11px] text-slate-500">
            Fonte única oficial para cotação do cardápio digital, checkout e ponto de partida das rotas.
          </p>
        </div>
        {policyId && (
          <button
            type="button"
            onClick={() => void togglePolicyPause()}
            className={`inline-flex items-center gap-1.5 rounded-xl px-3 py-1.5 text-xs font-extrabold ${
              policyPaused ? "bg-emerald-600 text-white hover:bg-emerald-700" : "bg-amber-100 text-amber-900 hover:bg-amber-200"
            }`}
          >
            {policyPaused ? <Play className="h-3.5 w-3.5" /> : <Pause className="h-3.5 w-3.5" />}
            {policyPaused ? "Retomar Entregas" : "Pausar Entregas"}
          </button>
        )}
      </div>

      {policyPaused && (
        <div className="rounded-xl border border-amber-200 bg-amber-50 px-3 py-2 text-xs font-bold text-amber-900">
          Entregas temporariamente pausadas {policyPauseReason ? `(${policyPauseReason})` : ""}.
        </div>
      )}

      <div className="grid gap-3 text-xs sm:grid-cols-4">
        <div>
          <label className="font-bold text-slate-700">Modo de Cálculo</label>
          <select value={calcMode} onChange={(e) => setCalcMode(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 bg-white px-3 py-2 font-bold">
            <option value="1">Taxa Fixa Única</option>
            <option value="2">Tabela por Faixas de KM</option>
            <option value="3">Taxa Base + Adicional por KM</option>
            <option value="4">Por Bairro / Prefixo CEP</option>
          </select>
        </div>
        <div>
          <label className="font-bold text-slate-700">Latitude da Loja</label>
          <input value={originLat} onChange={(e) => setOriginLat(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
        </div>
        <div>
          <label className="font-bold text-slate-700">Longitude da Loja</label>
          <input value={originLng} onChange={(e) => setOriginLng(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
        </div>
        <div className="flex items-end">
          <button
            type="button"
            disabled={geocodingOrigin}
            onClick={() => void geocodeStoreOrigin()}
            className="inline-flex w-full items-center justify-center gap-1.5 rounded-xl border border-sky-300 bg-sky-50 px-3 py-2 font-extrabold text-sky-900 hover:bg-sky-100 disabled:opacity-50"
          >
            <MapPin className="h-3.5 w-3.5" /> {geocodingOrigin ? "Localizando..." : "Geocodificar Endereço"}
          </button>
        </div>

        <div>
          <label className="font-bold text-slate-700">Raio Máximo (km)</label>
          <input type="number" step="0.5" value={maxRadiusKm} onChange={(e) => setMaxRadiusKm(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
        </div>
        <div>
          <label className="font-bold text-slate-700">Taxa Base (R$)</label>
          <input type="number" step="0.5" value={baseFeeAmt} onChange={(e) => setBaseFeeAmt(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
        </div>
        <div>
          <label className="font-bold text-slate-700">KM Inclusos na Base</label>
          <input type="number" step="0.5" value={includedKmVal} onChange={(e) => setIncludedKmVal(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
        </div>
        <div>
          <label className="font-bold text-slate-700">Adicional por KM (R$)</label>
          <input type="number" step="0.5" value={policyFeePerKm} onChange={(e) => setPolicyFeePerKm(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
        </div>

        <div>
          <label className="font-bold text-slate-700">Tempo Estimado Base (min)</label>
          <input type="number" value={estMinutes} onChange={(e) => setEstMinutes(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
        </div>
        <div>
          <label className="font-bold text-slate-700">Pedido Mínimo (R$)</label>
          <input type="number" step="1" value={minOrderAmt} onChange={(e) => setMinOrderAmt(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
        </div>
        <div>
          <label className="font-bold text-slate-700">Frete Grátis Acima de (R$)</label>
          <input type="number" step="1" value={freeThresholdAmt} onChange={(e) => setFreeThresholdAmt(e.target.value)} placeholder="Opcional" className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
        </div>
        <div className="flex flex-col justify-center gap-1.5">
          <label className="flex items-center gap-2 font-bold text-slate-700">
            <input type="checkbox" checked={isDeliveryEnabled} onChange={(e) => setIsDeliveryEnabled(e.target.checked)} />
            Delivery Ativo
          </label>
          <label className="flex items-center gap-2 font-bold text-slate-700">
            <input type="checkbox" checked={allowPickup} onChange={(e) => setAllowPickup(e.target.checked)} />
            Aceitar Retirada no Balcão
          </label>
        </div>
      </div>

      <button
        type="button"
        onClick={() => void saveOfficialPolicy()}
        className="inline-flex items-center gap-2 rounded-xl bg-slate-900 px-4 py-2.5 text-xs font-extrabold text-white hover:bg-slate-800"
      >
        <Save className="h-3.5 w-3.5" /> {policyId ? "Atualizar Política Oficial de Frete" : "Criar Política Oficial de Frete"}
      </button>

      {policyId && (
        <div className="grid gap-5 border-t border-slate-100 pt-4 md:grid-cols-2">
          {/* Faixas de KM */}
          <div className="space-y-2 text-xs">
            <h4 className="font-extrabold text-slate-900">Faixas de Distância (KM) ({distanceTiers.length})</h4>
            <div className="space-y-1.5">
              {distanceTiers.map((t) => (
                <div key={t.id} className="flex items-center justify-between rounded-xl bg-slate-50 px-3 py-2">
                  <span><strong>{t.minKm} a {t.maxKm} km</strong> · R$ {t.fee.toFixed(2)} · {t.estimatedMinutes} min</span>
                  <button type="button" onClick={() => void handleRemoveTier(t.id)} className="text-rose-600 hover:underline"><Trash2 className="h-3.5 w-3.5" /></button>
                </div>
              ))}
            </div>
            <div className="flex flex-wrap gap-1.5 pt-1">
              <input type="number" step="0.5" value={newTierMin} onChange={(e) => setNewTierMin(e.target.value)} placeholder="De km" className="w-16 rounded-lg border px-2 py-1 font-mono" />
              <input type="number" step="0.5" value={newTierMax} onChange={(e) => setNewTierMax(e.target.value)} placeholder="Até km" className="w-16 rounded-lg border px-2 py-1 font-mono" />
              <input type="number" step="0.5" value={newTierFee} onChange={(e) => setNewTierFee(e.target.value)} placeholder="Taxa R$" className="w-20 rounded-lg border px-2 py-1 font-mono" />
              <input type="number" value={newTierMinTime} onChange={(e) => setNewTierMinTime(e.target.value)} placeholder="Min" className="w-16 rounded-lg border px-2 py-1 font-mono" />
              <button type="button" onClick={() => void handleAddTier()} className="inline-flex items-center gap-1 rounded-lg bg-sky-600 px-3 py-1 font-bold text-white hover:bg-sky-700">
                <Plus className="h-3 w-3" /> Faixa
              </button>
            </div>
          </div>

          {/* Zonas / Bairros */}
          <div className="space-y-2 text-xs">
            <h4 className="font-extrabold text-slate-900">Bairros / Prefixos CEP ({zoneRules.length})</h4>
            <div className="space-y-1.5">
              {zoneRules.map((z) => (
                <div key={z.id} className="flex items-center justify-between rounded-xl bg-slate-50 px-3 py-2">
                  <span>
                    <strong>{z.zoneName}</strong> {z.zipCodePrefix ? `(${z.zipCodePrefix})` : ""} · {z.isBlocked ? <span className="text-rose-600 font-bold">Bloqueado</span> : `R$ ${z.fee.toFixed(2)} (${z.estimatedMinutes} min)`}
                  </span>
                  <button type="button" onClick={() => void handleRemoveZone(z.id)} className="text-rose-600 hover:underline"><Trash2 className="h-3.5 w-3.5" /></button>
                </div>
              ))}
            </div>
            <div className="flex flex-wrap items-center gap-1.5 pt-1">
              <input value={newZoneName} onChange={(e) => setNewZoneName(e.target.value)} placeholder="Bairro" className="min-w-[110px] flex-1 rounded-lg border px-2 py-1" />
              <input value={newZoneCep} onChange={(e) => setNewZoneCep(e.target.value)} placeholder="CEP prefixo" className="w-24 rounded-lg border px-2 py-1 font-mono" />
              <input type="number" step="0.5" value={newZoneFee} onChange={(e) => setNewZoneFee(e.target.value)} placeholder="Taxa" className="w-16 rounded-lg border px-2 py-1 font-mono" />
              <input type="number" value={newZoneMins} onChange={(e) => setNewZoneMins(e.target.value)} placeholder="Min" className="w-14 rounded-lg border px-2 py-1 font-mono" />
              <label className="flex items-center gap-1 font-bold"><input type="checkbox" checked={newZoneBlocked} onChange={(e) => setNewZoneBlocked(e.target.checked)} /> Bloq.</label>
              <button type="button" onClick={() => void handleAddZone()} className="inline-flex items-center gap-1 rounded-lg bg-slate-900 px-3 py-1 font-bold text-white hover:bg-slate-800">
                <Plus className="h-3 w-3" /> Zona
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
    </div>
  );
}
