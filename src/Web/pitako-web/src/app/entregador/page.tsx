"use client";

import {
  AlertTriangle,
  Camera,
  CheckCircle2,
  History,
  MapPin,
  MessageSquare,
  Navigation,
  Phone,
  Play,
  Power,
  Radio,
  RefreshCw,
  Send,
  Truck,
  WifiOff
} from "lucide-react";
import { useCallback, useEffect, useRef, useState } from "react";
import { StoreBrandShell } from "@/components/StoreBrandShell";
import { apiFetch, clearSession, compressImageFileToDataUrl, loadSession } from "@/lib/api";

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

interface CourierDashboardDto {
  storeName: string;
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
  recentRuns: Array<{
    id: string;
    runCode: string;
    status: string;
    deliveredStops: number;
    commission: number;
    totalEstimatedDistanceKm: number;
    assignedAtUtc: string;
    completedAtUtc?: string | null;
  }>;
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

const GPS_QUEUE_KEY = "pitako_courier_gps_queue";

export default function EntregadorDashboardPage() {
  const [token, setToken] = useState("");
  const [data, setData] = useState<CourierDashboardDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [feedback, setFeedback] = useState<string | null>(null);

  // GPS tracking state
  const [gpsEnabled, setGpsEnabled] = useState(false);
  const [gpsPermission, setGpsPermission] = useState<"unknown" | "granted" | "denied">("unknown");
  const [lastCoords, setLastCoords] = useState<{ lat: number; lng: number; at: string } | null>(null);
  const [offlineQueueCount, setOfflineQueueCount] = useState(0);
  const watchIdRef = useRef<number | null>(null);
  const autoOnlineDoneRef = useRef(false);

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
  const [activeTab, setActiveTab] = useState<"route" | "chat" | "history">("route");

  const readQueue = (): QueuedGpsPing[] => {
    if (typeof window === "undefined") return [];
    try {
      const raw = window.localStorage.getItem(GPS_QUEUE_KEY);
      return raw ? (JSON.parse(raw) as QueuedGpsPing[]) : [];
    } catch {
      return [];
    }
  };

  const writeQueue = (items: QueuedGpsPing[]) => {
    if (typeof window === "undefined") return;
    window.localStorage.setItem(GPS_QUEUE_KEY, JSON.stringify(items.slice(-50)));
    setOfflineQueueCount(items.length);
  };

  const loadDashboard = useCallback(async () => {
    const session = loadSession();
    if (!session || session.scope !== "Establishment") {
      setLoading(false);
      setErrorMsg("Faça login com sua conta de motoboy em /login ou no portal da loja.");
      return;
    }
    setToken(session.accessToken);
    const res = await apiFetch<CourierDashboardDto>("/api/v1/courier/me/dashboard", {}, session.accessToken);
    if (res.ok && res.data) {
      setData(res.data);
      setErrorMsg(null);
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
          setFeedback("Você entrou como DISPONÍVEL! Toque em 'Ativar GPS Real' abaixo para transmitir sua posição.");
        }
      }
      if (res.data.courier.lastKnownLatitude != null && res.data.courier.lastKnownLongitude != null) {
        setLastCoords({
          lat: res.data.courier.lastKnownLatitude,
          lng: res.data.courier.lastKnownLongitude,
          at: res.data.courier.lastLocationAtUtc || new Date().toISOString()
        });
      }
    } else {
      setErrorMsg(res.errorMessage || "Não foi possível carregar o painel do entregador.");
    }
    setLoading(false);
  }, []);

  useEffect(() => {
    setOfflineQueueCount(readQueue().length);
    void loadDashboard();
    const id = setInterval(() => void loadDashboard(), 12000);
    return () => clearInterval(id);
  }, [loadDashboard]);

  const flushOfflineQueue = useCallback(async (authToken: string) => {
    const queued = readQueue();
    if (queued.length === 0) return;
    const res = await apiFetch<{ synced: number }>(
      "/api/v1/courier/me/gps-pings/sync",
      { method: "POST", body: JSON.stringify({ pings: queued }) },
      authToken
    );
    if (res.ok) {
      writeQueue([]);
      setFeedback(`Sincronizado(s) ${res.data?.synced ?? queued.length} ponto(s) GPS que estavam em fila offline.`);
    }
  }, []);

  const sendOrQueueGpsPing = useCallback(
    async (lat: number, lng: number, speedMps: number | null) => {
      if (!token) return;
      const nowIso = new Date().toISOString();
      const runId = data?.activeRun?.id ?? null;
      const speedKmh = speedMps != null && speedMps >= 0 ? Number((speedMps * 3.6).toFixed(1)) : null;

      setLastCoords({ lat, lng, at: nowIso });

      if (typeof navigator !== "undefined" && !navigator.onLine) {
        const next = [...readQueue(), { latitude: lat, longitude: lng, activeDispatchRunId: runId, speedKmh, recordedAtUtc: nowIso }];
        writeQueue(next);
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

      if (!res.ok) {
        const next = [...readQueue(), { latitude: lat, longitude: lng, activeDispatchRunId: runId, speedKmh, recordedAtUtc: nowIso }];
        writeQueue(next);
      } else {
        await flushOfflineQueue(token);
      }
    },
    [token, data?.activeRun?.id, flushOfflineQueue]
  );

  useEffect(() => {
    if (!token) return;
    const onOnline = () => {
      void flushOfflineQueue(token);
    };
    window.addEventListener("online", onOnline);
    return () => window.removeEventListener("online", onOnline);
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
      void sendOrQueueGpsPing(pos.coords.latitude, pos.coords.longitude, pos.coords.speed);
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
      setFeedback(nextStatus === "Available" ? "Você está DISPONÍVEL para novas rotas!" : "Você ficou OFFLINE.");
      if (nextStatus === "Offline") setGpsEnabled(false);
      await loadDashboard();
    } else {
      setFeedback(res.errorMessage || "Não foi possível alterar sua disponibilidade.");
    }
  }

  async function handleStartRun() {
    const res = await apiFetch("/api/v1/courier/me/start-run", { method: "POST" }, token);
    if (res.ok) {
      setGpsEnabled(true);
      setFeedback("Saída iniciada! GPS ativo e cliente notificado.");
      await loadDashboard();
    } else {
      setFeedback(res.errorMessage || "Erro ao iniciar rota.");
    }
  }

  async function handleConfirmStop(stop: CourierStopDto) {
    setBusyStopId(stop.id);
    const res = await apiFetch(
      `/api/v1/courier/me/stops/${stop.id}/confirm`,
      {
        method: "POST",
        body: JSON.stringify({
          pinCode: (pins[stop.id] || "").trim() || null,
          photoUrl: photos[stop.id] || null,
          latitude: lastCoords?.lat ?? null,
          longitude: lastCoords?.lng ?? null,
          notes: (confirmNotes[stop.id] || "").trim() || "Entrega confirmada pelo motoboy"
        })
      },
      token
    );
    setBusyStopId(null);
    if (res.ok) {
      setFeedback(`Entrega ${stop.orderNumber} confirmada com sucesso!`);
      await loadDashboard();
    } else {
      setFeedback(res.errorMessage || "PIN incorreto ou dados obrigatórios ausentes.");
    }
  }

  async function handleReportOccurrence(stop: CourierStopDto) {
    setBusyStopId(stop.id);
    const res = await apiFetch(
      `/api/v1/courier/me/stops/${stop.id}/occurrence`,
      {
        method: "POST",
        body: JSON.stringify({
          reasonCode: Number(occReason),
          details: occDetails.trim() || null,
          latitude: lastCoords?.lat ?? null,
          longitude: lastCoords?.lng ?? null
        })
      },
      token
    );
    setBusyStopId(null);
    if (res.ok) {
      setOccStopId(null);
      setOccDetails("");
      setFeedback(`Ocorrência registrada para ${stop.orderNumber}. A loja foi avisada!`);
      await loadDashboard();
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

  const activeRun = data?.activeRun ?? null;
  const fullMapsUrl =
    activeRun && data
      ? `https://www.google.com/maps/dir/${data.originLatitude},${data.originLongitude}/${activeRun.stops
          .filter((s) => s.status === "Pending")
          .map((s) => encodeURIComponent(s.destinationAddress))
          .join("/")}`
      : "#";

  return (
    <StoreBrandShell activeSection="/entregador">
      <div className="mx-auto max-w-2xl space-y-4 pb-12">
        {loading && (
          <div className="rounded-2xl border border-slate-200 bg-white p-6 text-center text-sm font-semibold text-slate-500">
            Carregando painel do entregador...
          </div>
        )}

        {errorMsg && (
          <div className="space-y-3 rounded-2xl border border-rose-200 bg-rose-50 p-5 text-sm font-bold text-rose-900">
            <p>{errorMsg}</p>
            <div className="flex flex-wrap gap-2 pt-1 text-xs">
              <button
                type="button"
                onClick={() => {
                  const s = loadSession();
                  const targetSlug = s?.storeSlug?.trim();
                  clearSession();
                  window.location.href = targetSlug ? `/portal/${encodeURIComponent(targetSlug)}?online=1` : "/login";
                }}
                className="rounded-xl bg-slate-900 px-3.5 py-2 font-extrabold text-white hover:bg-slate-800"
              >
                Trocar de Conta (Entrar como Motoboy)
              </button>
              <a
                href="/pedidos"
                className="rounded-xl border border-slate-300 bg-white px-3.5 py-2 font-bold text-slate-700 hover:bg-slate-100"
              >
                Voltar para Pedidos
              </a>
            </div>
          </div>
        )}

        {feedback && (
          <div className="flex items-center justify-between rounded-2xl border border-emerald-200 bg-emerald-50 px-4 py-3 text-xs font-bold text-emerald-900">
            <span>{feedback}</span>
            <button type="button" onClick={() => setFeedback(null)} className="underline">Ok</button>
          </div>
        )}

        {data && (
          <>
            {/* Card Status Motoboy & GPS Real */}
            <div className="rounded-2xl border border-slate-200 bg-white p-4 shadow-sm space-y-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div>
                  <p className="text-xs font-bold uppercase text-slate-400">Frota Própria · {data.storeName}</p>
                  <h1 className="text-lg font-extrabold text-slate-900">{data.courier.fullName}</h1>
                  <p className="text-xs text-slate-500">
                    {data.courier.vehicleType} {data.courier.licensePlate ? `· ${data.courier.licensePlate}` : ""} · Status:{" "}
                    <strong className="text-slate-900">{data.courier.status}</strong>
                  </p>
                </div>

                <div className="flex flex-wrap items-center gap-2">
                  {(data.courier.status === "Offline" || !gpsEnabled) && (
                    <button
                      type="button"
                      onClick={async () => {
                        if (data.courier.status === "Offline") {
                          await toggleAvailability("Available");
                        }
                        setGpsEnabled(true);
                      }}
                      className="inline-flex items-center gap-1 rounded-xl bg-emerald-600 px-3 py-2 text-xs font-extrabold text-white shadow hover:bg-emerald-700"
                    >
                      <Power className="h-3.5 w-3.5" /> Ficar Online + GPS
                    </button>
                  )}
                  {data.courier.status !== "Offline" && data.courier.status !== "OnRoute" && (
                    <button type="button" onClick={() => void toggleAvailability("Offline")} className="inline-flex items-center gap-1 rounded-xl border border-slate-300 bg-white px-3 py-2 text-xs font-bold text-slate-700 hover:bg-slate-50">
                      <Power className="h-3.5 w-3.5" /> Ficar Offline
                    </button>
                  )}
                  <button type="button" onClick={() => void loadDashboard()} aria-label="Atualizar painel" className="rounded-xl border border-slate-200 p-2 text-slate-600 hover:bg-slate-100">
                    <RefreshCw className="h-4 w-4" />
                  </button>
                </div>
              </div>

              <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-slate-100 bg-slate-50 px-3 py-2.5 text-xs">
                <div className="flex items-center gap-2">
                  <Radio className={`h-4 w-4 ${gpsEnabled ? "animate-pulse text-emerald-600" : "text-slate-400"}`} />
                  <div>
                    <p className="font-bold text-slate-800">
                      {gpsEnabled ? "GPS Ao Vivo Ativo (envio automático)" : "Compartilhamento GPS Pausado"}
                    </p>
                    <p className="text-[11px] text-slate-500">
                      {lastCoords
                        ? `Última posição: ${lastCoords.lat.toFixed(5)}, ${lastCoords.lng.toFixed(5)}`
                        : gpsPermission === "denied"
                          ? "Permissão GPS bloqueada no aparelho"
                          : "Ative ao iniciar o expediente ou sair para entrega"}
                    </p>
                  </div>
                </div>
                <div className="flex items-center gap-2">
                  {offlineQueueCount > 0 && (
                    <span className="inline-flex items-center gap-1 rounded-full bg-amber-100 px-2 py-0.5 text-[10px] font-extrabold text-amber-900">
                      <WifiOff className="h-3 w-3" /> {offlineQueueCount} em fila offline
                    </span>
                  )}
                  <button
                    type="button"
                    onClick={() => setGpsEnabled((g) => !g)}
                    className={`rounded-xl px-3 py-1.5 font-extrabold ${
                      gpsEnabled ? "bg-rose-100 text-rose-800 hover:bg-rose-200" : "bg-sky-600 text-white hover:bg-sky-700"
                    }`}
                  >
                    {gpsEnabled ? "Pausar GPS" : "Ativar GPS Real"}
                  </button>
                </div>
              </div>
            </div>

            {/* Navegação mobile entre Entregas / Chat / Histórico */}
            <div className="grid grid-cols-3 gap-2 rounded-2xl border border-slate-200 bg-white p-1.5 text-xs shadow-sm">
              <button type="button" onClick={() => setActiveTab("route")} className={`flex items-center justify-center gap-1 rounded-xl py-2 font-extrabold ${activeTab === "route" ? "bg-slate-900 text-white" : "text-slate-600"}`}>
                <Truck className="h-3.5 w-3.5" /> Rota Atual
              </button>
              <button type="button" onClick={() => setActiveTab("chat")} className={`flex items-center justify-center gap-1 rounded-xl py-2 font-extrabold ${activeTab === "chat" ? "bg-slate-900 text-white" : "text-slate-600"}`}>
                <MessageSquare className="h-3.5 w-3.5" /> Chat Loja ({data.chatMessages.length})
              </button>
              <button type="button" onClick={() => setActiveTab("history")} className={`flex items-center justify-center gap-1 rounded-xl py-2 font-extrabold ${activeTab === "history" ? "bg-slate-900 text-white" : "text-slate-600"}`}>
                <History className="h-3.5 w-3.5" /> Histórico ({data.recentRuns.length})
              </button>
            </div>

            {/* ABA ROTA ATUAL */}
            {activeTab === "route" && (
              activeRun ? (
                <div className="space-y-3">
                  <div className="rounded-2xl border border-violet-200 bg-violet-950 p-4 text-white shadow">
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

                  {activeRun.stops.map((stop) => {
                    const isPending = stop.status === "Pending";
                    const stopMapsUrl = `https://www.google.com/maps/dir/?api=1&destination=${encodeURIComponent(stop.destinationAddress)}`;
                    return (
                      <div key={stop.id} className={`rounded-2xl border bg-white p-4 shadow-sm space-y-3 ${isPending ? "border-slate-200" : "border-emerald-200 opacity-85"}`}>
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
                            <p className="text-xs text-slate-600 flex items-start gap-1">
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
                          <a href={stopMapsUrl} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1 rounded-xl bg-sky-600 px-3 py-1.5 font-extrabold text-white hover:bg-sky-700">
                            <Navigation className="h-3.5 w-3.5" /> Abrir GPS Maps
                          </a>
                          {stop.customerPhone && (
                            <a href={`tel:${stop.customerPhone.replace(/\D/g, "")}`} className="inline-flex items-center gap-1 rounded-xl border border-slate-300 bg-white px-3 py-1.5 font-bold text-slate-700 hover:bg-slate-50">
                              <Phone className="h-3.5 w-3.5" /> Ligar Cliente
                            </a>
                          )}
                        </div>

                        {isPending && (
                          <div className="border-t border-slate-100 pt-3 space-y-2.5 text-xs">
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
                              <label className="flex items-center gap-2 rounded-xl border border-dashed border-slate-300 bg-slate-50 px-3 py-2 font-bold text-slate-700 cursor-pointer">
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
                              <div className="rounded-xl border border-rose-200 bg-rose-50/70 p-3 space-y-2">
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
                <div className="rounded-2xl border border-dashed border-slate-300 bg-white p-8 text-center text-sm text-slate-500">
                  Nenhuma rota atribuída a você no momento. Mantenha seu status como <strong>Disponível</strong> para receber a próxima saída!
                </div>
              )
            )}

            {/* ABA CHAT COM A LOJA */}
            {activeTab === "chat" && (
              <div className="rounded-2xl border border-slate-200 bg-white p-4 shadow-sm space-y-3 text-xs">
                <h2 className="text-sm font-extrabold text-slate-900">Comunicação Direta com a Central / Despacho</h2>
                <div className="max-h-72 space-y-2 overflow-y-auto rounded-xl bg-slate-50 p-3">
                  {data.chatMessages.length === 0 ? (
                    <p className="text-center text-slate-400">Sem mensagens ainda.</p>
                  ) : (
                    data.chatMessages.map((m) => (
                      <div key={m.id} className={`rounded-xl p-2.5 ${m.senderRole === "Motoboy" ? "ml-6 bg-emerald-600 text-white" : "mr-6 border border-slate-200 bg-white text-slate-900"}`}>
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
                  <button type="submit" disabled={sendingChat} className="inline-flex items-center gap-1 rounded-xl bg-slate-900 px-4 py-2 font-extrabold text-white">
                    <Send className="h-3.5 w-3.5" /> Enviar
                  </button>
                </form>
              </div>
            )}

            {/* ABA HISTÓRICO PRÓPRIO */}
            {activeTab === "history" && (
              <div className="rounded-2xl border border-slate-200 bg-white p-4 shadow-sm space-y-3 text-xs">
                <h2 className="text-sm font-extrabold text-slate-900">Minhas Corridas & Ganhos (Últimos 30 dias)</h2>
                {data.recentRuns.length === 0 ? (
                  <p className="text-slate-500">Nenhuma corrida anterior registrada nos últimos 30 dias.</p>
                ) : (
                  <div className="space-y-2">
                    {data.recentRuns.map((r) => (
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
          </>
        )}
      </div>
    </StoreBrandShell>
  );
}
