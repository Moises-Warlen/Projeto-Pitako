"use client";

import {
  Archive,
  Bot,
  Brain,
  Check,
  ChevronLeft,
  ChevronRight,
  Clock3,
  Copy,
  Filter,
  Megaphone,
  MessageCircle,
  MoreVertical,
  Plus,
  Power,
  QrCode,
  RefreshCw,
  RotateCcw,
  Search,
  Send,
  Sparkles,
  Trash2,
  X
} from "lucide-react";
import QRCode from "qrcode";
import { useCallback, useEffect, useRef, useState } from "react";
import { QrCodeMatrix } from "@/components/QrCodeMatrix";
import { apiFetch, resolveMediaUrl } from "@/lib/api";
import { usePitakoRealtime } from "@/lib/usePitakoRealtime";

export interface ConversationMessageItemDto {
  id: string;
  direction: string;
  contentText: string;
  deliveryStatus: string;
  deliveryError?: string | null;
  groundedByFacts: boolean;
  sentAtUtc: string;
}

export interface ChatConversationDto {
  id: string;
  customerName: string;
  customerPhone: string;
  status: string;
  humanHandoffReason?: string | null;
  lastMessagePreview: string;
  unreadCount: number;
  startedAtUtc: string;
  lastInteractionAtUtc: string;
  resolvedAtUtc?: string | null;
  resolvedByUserId?: string | null;
  resolvedByUserName?: string | null;
  isArchived?: boolean;
  archivedAtUtc?: string | null;
  reopenedAtUtc?: string | null;
  assignedAgentUserId?: string | null;
  assignedAgentName?: string | null;
  subjectKey?: string | null;
  legalRetentionHold?: boolean;
  messages: ConversationMessageItemDto[];
}

export interface ChatPaginationMeta {
  totalCount: number;
  page: number;
  pageSize: number;
  totalPages: number;
}

export interface ChatTabCounts {
  allOpen: number;
  waiting: number;
  inService: number;
  archived: number;
}

export interface ChatAgentOption {
  id: string;
  fullName: string;
  email: string;
}

export interface ConversationsPageResponseDto {
  items: ChatConversationDto[];
  totalCount: number;
  page: number;
  pageSize: number;
  totalPages: number;
  tabCounts: ChatTabCounts;
  canDeleteConversations: boolean;
  agents: ChatAgentOption[];
}

export interface WhatsAppDashboardDto {
  channel: {
    id: string;
    storeTradeName: string;
    displayPhoneNumber: string;
    phoneNumberId: string;
    autoReplyMode: string;
    menuUrl?: string | null;
    isActive: boolean;
    lastWebhookUtc?: string | null;
  } | null;
  chatAgentName: string;
  storeSlug?: string | null;
  segmentCode?: string | null;
  publicMenuUrl?: string | null;
  aiEnabled: boolean;
  hasGeminiApiKey: boolean;
  hasGlobalAiKey?: boolean;
  geminiApiKeyMasked?: string | null;
  canDeleteConversations?: boolean;
  agents?: ChatAgentOption[];
  pagination?: ChatPaginationMeta;
  tabCounts?: ChatTabCounts;
  metrics: {
    messagesReceived: number;
    aiReplies: number;
    messagesSent: number;
    humanHandoffs: number;
    profanityBlocked: number;
    menuReturns: number;
    customersInBase: number;
    optOuts: number;
  };
  conversations: ChatConversationDto[];
  campaigns: Array<{
    id: string;
    title: string;
    messageText: string;
    audienceCount: number;
    createdAtUtc: string;
    status: string;
  }>;
  weeklySchedule?: {
    enabled: boolean;
    dayOfWeek: string;
    time: string;
  };
  feedbacks?: Array<{
    id: string;
    customerPhone: string;
    customerName?: string;
    messageText: string;
    createdAtUtc: string;
    status?: string;
    updatedAtUtc?: string | null;
  }>;
  qrSession?: {
    sessionId: string;
    qrPayload: string;
    pairingCode: string;
    status: string;
    provider?: string;
    bridgeConfigured?: boolean;
    pairedPhone?: string | null;
    createdAtUtc?: string | null;
    expiresAtUtc?: string | null;
  } | null;
  bridgeConfig?: {
    isConfigured: boolean;
    bridgeUrl: string;
    instanceName: string;
    maskedApiKey: string;
    fromGlobalEnv?: boolean;
    webhookUrl?: string | null;
  } | null;
  training?: {
    assistantPersona: string;
    attendantName?: string;
    employeeRoleTitle?: string;
    employeeDirectives?: string;
    welcomeGreeting: string;
    storeKnowledgeNotes: string;
    faqs: Array<{ id: string; questionTitle: string; keywordsCsv: string; answerText: string; isActive: boolean }>;
  } | null;
  catalogSync?: {
    categoriesCount: number;
    productsCount: number;
    modifierGroupsCount: number;
    categoryNames: string[];
    lastSyncedAtUtc?: string | null;
  } | null;
}

const SEGMENT_LABELS: Record<string, string> = {
  acaiteria: "Açaiteria",
  adega: "Adega & Bebidas",
  pizzaria: "Pizzaria",
  hamburgueria: "Hamburgueria",
  lanchonete: "Lanchonete",
  restaurante: "Restaurante",
  marmitex: "Marmitex",
  padaria: "Padaria",
  sorveteria: "Sorveteria",
  pastelaria: "Pastelaria",
  doceria: "Doceria",
  rotisseria: "Rotisseria"
};

const CHAT_SHORTCUTS = [
  { label: "🔥 Em Preparo", text: "Seu pedido já entrou em preparo na nossa cozinha! Logo sairá quentinho." },
  { label: "🛵 Saiu p/ Entrega", text: "Oba! Nosso entregador já saiu com o seu pedido. Fique atento ao portão/campainha!" },
  { label: "📍 Ponto de Ref.", text: "Poderia confirmar um ponto de referência próximo ao seu endereço para facilitar para o motoboy?" },
  { label: "✅ Pagamento Aprovado", text: "Pagamento confirmado com sucesso! Muito obrigado pela preferência." },
  { label: "🛍️ Pronto no Balcão", text: "Seu pedido está prontinho esperando por você aqui no nosso balcão de retirada!" },
  { label: "⭐ Agradecimento", text: "Agradecemos pelo seu pedido! Esperamos que goste muito. Qualquer dúvida, estamos por aqui." }
];

type ChatTabKey = "all_open" | "waiting" | "in_service" | "archived";

const CHAT_PAGE_SIZE = 5;

function statusMeta(status: string, isArchived?: boolean): { label: string; cls: string; darkCls: string } {
  if (isArchived && status !== "Resolved") {
    return { label: "Arquivada", cls: "bg-slate-200 text-slate-700", darkCls: "bg-white/20 text-white" };
  }
  switch (status) {
    case "WaitingHuman":
      return { label: "Aguardando", cls: "bg-amber-100 text-amber-800", darkCls: "bg-amber-400/25 text-amber-200" };
    case "AssignedHuman":
      return { label: "Em atendimento", cls: "bg-emerald-100 text-emerald-800", darkCls: "bg-emerald-400/25 text-emerald-200" };
    case "Resolved":
      return { label: "Resolvido", cls: "bg-slate-200 text-slate-700", darkCls: "bg-white/20 text-slate-200" };
    default:
      return { label: "Bot / Automático", cls: "bg-sky-100 text-sky-800", darkCls: "bg-sky-400/25 text-sky-200" };
  }
}

export function AdminCustomerChatPanel({
  token,
  storeTradeName,
  prefillMessage,
  initialConversationId,
  onNotify
}: {
  token: string;
  storeTradeName: string;
  prefillMessage?: string | null;
  initialConversationId?: string | null;
  onNotify: (msg: string) => void;
}) {
  const [metaData, setMetaData] = useState<WhatsAppDashboardDto | null>(null);
  const [pageData, setPageData] = useState<ConversationsPageResponseDto | null>(null);
  const [activeConvDetail, setActiveConvDetail] = useState<ChatConversationDto | null>(null);
  const [selectedId, setSelectedId] = useState<string>(initialConversationId || "");
  const selectedIdRef = useRef<string>(initialConversationId || "");
  selectedIdRef.current = selectedId;

  function clearSelectedConversation() {
    selectedIdRef.current = "";
    setSelectedId("");
    setActiveConvDetail(null);
  }

  const [tab, setTab] = useState<ChatTabKey>("all_open");
  const [page, setPage] = useState<number>(1);
  const [searchTerm, setSearchTerm] = useState<string>("");
  const [agentFilterId, setAgentFilterId] = useState<string>("");
  const [dateFrom, setDateFrom] = useState<string>("");
  const [dateTo, setDateTo] = useState<string>("");
  const [showFilters, setShowFilters] = useState<boolean>(false);

  const [agentName, setAgentName] = useState(storeTradeName);
  const [replyText, setReplyText] = useState(prefillMessage || "");
  const [sending, setSending] = useState(false);
  const [busyActionId, setBusyActionId] = useState<string | null>(null);
  const [openMenuId, setOpenMenuId] = useState<string | null>(null);
  const [loadErr, setLoadErr] = useState<string | null>(null);

  // Modais de gerenciamento (Excluir individual & Limpar conversas)
  const [deleteTarget, setDeleteTarget] = useState<ChatConversationDto | null>(null);
  const [deleteReason, setDeleteReason] = useState<string>("");
  const [deleting, setDeleting] = useState<boolean>(false);

  const [cleanupOpen, setCleanupOpen] = useState<boolean>(false);
  const [cleanupEligible, setCleanupEligible] = useState<ChatConversationDto[]>([]);
  const [cleanupSelectedIds, setCleanupSelectedIds] = useState<string[]>([]);
  const [cleanupReason, setCleanupReason] = useState<string>("");
  const [cleanupLoading, setCleanupLoading] = useState<boolean>(false);
  const [cleanupBusy, setCleanupBusy] = useState<boolean>(false);

  useEffect(() => {
    if (prefillMessage) setReplyText(prefillMessage);
  }, [prefillMessage]);

  useEffect(() => {
    if (initialConversationId) setSelectedId(initialConversationId);
  }, [initialConversationId]);

  useEffect(() => {
    if (!openMenuId) return;
    const close = () => setOpenMenuId(null);
    document.addEventListener("click", close);
    return () => document.removeEventListener("click", close);
  }, [openMenuId]);

  const buildQueryString = useCallback(
    (targetPage: number, targetTab: ChatTabKey, targetPageSize = CHAT_PAGE_SIZE) => {
      const qs = new URLSearchParams();
      qs.set("tab", targetTab);
      qs.set("page", String(targetPage));
      qs.set("pageSize", String(targetPageSize));
      if (searchTerm.trim()) qs.set("search", searchTerm.trim());
      if (agentFilterId) qs.set("agentId", agentFilterId);
      if (dateFrom) qs.set("fromUtc", new Date(`${dateFrom}T00:00:00`).toISOString());
      if (dateTo) qs.set("toUtc", new Date(`${dateTo}T23:59:59`).toISOString());
      return qs.toString();
    },
    [searchTerm, agentFilterId, dateFrom, dateTo]
  );

  const loadData = useCallback(
    async (explicitPage?: number, explicitTab?: ChatTabKey) => {
      if (!token) return;
      const targetTab = explicitTab ?? tab;
      const targetPage = explicitPage ?? page;
      const qs = buildQueryString(targetPage, targetTab, CHAT_PAGE_SIZE);

      const [convRes, dashRes] = await Promise.all([
        apiFetch<ConversationsPageResponseDto>(`/api/v1/whatsapp/conversations?${qs}`, {}, token),
        !metaData
          ? apiFetch<WhatsAppDashboardDto>(`/api/v1/whatsapp/dashboard?${qs}`, {}, token)
          : Promise.resolve({ ok: true, status: 200, data: undefined as WhatsAppDashboardDto | undefined })
      ]);

      if (dashRes.ok && dashRes.data) {
        setMetaData(dashRes.data);
        if (dashRes.data.chatAgentName) setAgentName(dashRes.data.chatAgentName);
      }

      if (convRes.ok && convRes.data) {
        setLoadErr(null);
        setPageData(convRes.data);
        if (convRes.data.page !== page) setPage(convRes.data.page);

        const items = convRes.data.items;
        const currentSelectedId = selectedIdRef.current;
        if (currentSelectedId) {
          const foundInPage = items.find((c) => c.id === currentSelectedId);
          if (foundInPage) {
            setActiveConvDetail(foundInPage);
          } else {
            const singleRes = await apiFetch<ChatConversationDto>(`/api/v1/whatsapp/conversations/${currentSelectedId}`, {}, token);
            if (singleRes.ok && singleRes.data) {
              setActiveConvDetail(singleRes.data);
            } else {
              const nextId = items[0]?.id || "";
              selectedIdRef.current = nextId;
              setSelectedId(nextId);
              setActiveConvDetail(items[0] || null);
            }
          }
        } else if (items.length > 0) {
          selectedIdRef.current = items[0].id;
          setSelectedId(items[0].id);
          setActiveConvDetail(items[0]);
        } else {
          setActiveConvDetail(null);
        }
      } else if (!convRes.ok) {
        setLoadErr(convRes.errorMessage || "Erro ao carregar conversas.");
      }
    },
    [token, tab, page, buildQueryString, metaData]
  );

  useEffect(() => {
    void loadData();
    const timer = setInterval(() => {
      void loadData();
    }, 5000);
    return () => clearInterval(timer);
  }, [loadData]);

  usePitakoRealtime(token, {
    onWhatsappInboxUpdated: () => {
      void loadData();
    }
  });

  const conversationsList = pageData?.items ?? [];
  const tabCounts: ChatTabCounts = pageData?.tabCounts ??
    metaData?.tabCounts ?? { allOpen: 0, waiting: 0, inService: 0, archived: 0 };
  const pagination: ChatPaginationMeta = pageData
    ? {
        totalCount: pageData.totalCount,
        page: pageData.page,
        pageSize: pageData.pageSize,
        totalPages: pageData.totalPages
      }
    : metaData?.pagination ?? { totalCount: 0, page: 1, pageSize: CHAT_PAGE_SIZE, totalPages: 1 };
  const agents = pageData?.agents ?? metaData?.agents ?? [];
  const canDelete = Boolean(pageData?.canDeleteConversations ?? metaData?.canDeleteConversations);

  const activeConv =
    conversationsList.find((c) => c.id === selectedId) ||
    (activeConvDetail && activeConvDetail.id === selectedId ? activeConvDetail : null) ||
    conversationsList[0] ||
    null;

  async function selectConversation(conv: ChatConversationDto) {
    setSelectedId(conv.id);
    setActiveConvDetail(conv);
    setOpenMenuId(null);
    const res = await apiFetch<ChatConversationDto>(`/api/v1/whatsapp/conversations/${conv.id}`, {}, token);
    if (res.ok && res.data) setActiveConvDetail(res.data);
  }

  async function saveAgentName() {
    const res = await apiFetch(
      "/api/v1/whatsapp/channel",
      {
        method: "PUT",
        body: JSON.stringify({
          displayPhoneNumber: metaData?.channel?.displayPhoneNumber,
          isActive: metaData?.channel?.isActive ?? true,
          aiEnabled: metaData?.aiEnabled ?? true,
          chatAgentName: agentName
        })
      },
      token
    );
    if (res.ok) {
      onNotify("Nome do atendente salvo!");
      await loadData();
    }
  }

  async function sendReply(e: React.FormEvent) {
    e.preventDefault();
    if (!activeConv || !replyText.trim()) return;
    setSending(true);
    const res = await apiFetch(
      `/api/v1/whatsapp/conversations/${activeConv.id}/reply`,
      { method: "POST", body: JSON.stringify({ messageText: replyText.trim() }) },
      token
    );
    setSending(false);
    if (res.ok) {
      setReplyText("");
      onNotify("Mensagem enviada ao cliente!");
      await loadData();
    } else onNotify(res.errorMessage || "Erro ao enviar resposta.");
  }

  async function resolveConv(id: string) {
    setBusyActionId(id);
    setOpenMenuId(null);
    const res = await apiFetch(`/api/v1/whatsapp/conversations/${id}/resolve`, { method: "POST" }, token);
    setBusyActionId(null);
    if (res.ok) {
      onNotify("Conversa resolvida e arquivada automaticamente.");
      if (selectedIdRef.current === id && tab !== "archived") {
        clearSelectedConversation();
      }
      await loadData();
    } else {
      onNotify(res.errorMessage || "Não foi possível resolver a conversa.");
    }
  }

  async function archiveConv(id: string) {
    setBusyActionId(id);
    setOpenMenuId(null);
    const res = await apiFetch(`/api/v1/whatsapp/conversations/${id}/archive`, { method: "POST" }, token);
    setBusyActionId(null);
    if (res.ok) {
      onNotify("Conversa arquivada com sucesso.");
      if (selectedIdRef.current === id && tab !== "archived") {
        clearSelectedConversation();
      }
      await loadData();
    } else {
      onNotify(res.errorMessage || "Erro ao arquivar conversa.");
    }
  }

  async function reopenConv(id: string) {
    setBusyActionId(id);
    setOpenMenuId(null);
    const res = await apiFetch(
      `/api/v1/whatsapp/conversations/${id}/reopen`,
      { method: "POST", body: JSON.stringify({ reason: "Reaberta manualmente no painel" }) },
      token
    );
    setBusyActionId(null);
    if (res.ok) {
      onNotify("Conversa reaberta para Aguardando Atendimento!");
      if (tab === "archived" && selectedIdRef.current === id) {
        clearSelectedConversation();
      }
      await loadData();
    } else {
      onNotify(res.errorMessage || "Erro ao reabrir conversa.");
    }
  }

  async function confirmDeleteIndividual() {
    if (!deleteTarget) return;
    setDeleting(true);
    const qs = deleteReason.trim() ? `?reason=${encodeURIComponent(deleteReason.trim())}` : "";
    const res = await apiFetch(`/api/v1/whatsapp/conversations/${deleteTarget.id}${qs}`, { method: "DELETE" }, token);
    setDeleting(false);
    if (res.ok) {
      onNotify(`Conversa de ${deleteTarget.customerName} excluída com segurança.`);
      if (selectedIdRef.current === deleteTarget.id) {
        clearSelectedConversation();
      }
      setDeleteTarget(null);
      setDeleteReason("");
      await loadData();
    } else {
      onNotify(res.errorMessage || "Sem permissão ou conversa protegida contra exclusão.");
    }
  }

  async function openCleanupModal() {
    setCleanupOpen(true);
    setCleanupLoading(true);
    setCleanupSelectedIds([]);
    setCleanupReason("");
    const res = await apiFetch<ConversationsPageResponseDto>(
      "/api/v1/whatsapp/conversations?tab=archived&page=1&pageSize=50",
      {},
      token
    );
    setCleanupLoading(false);
    if (res.ok && res.data) {
      const eligible = res.data.items.filter((c) => (c.isArchived || c.status === "Resolved") && !c.legalRetentionHold);
      setCleanupEligible(eligible);
    } else {
      setCleanupEligible([]);
    }
  }

  async function executeCleanup() {
    if (cleanupSelectedIds.length === 0) return;
    setCleanupBusy(true);
    const res = await apiFetch<{ deletedCount: number; skippedOpenCount: number; skippedRetentionCount: number }>(
      "/api/v1/whatsapp/conversations/cleanup",
      {
        method: "POST",
        body: JSON.stringify({
          conversationIds: cleanupSelectedIds,
          reason: cleanupReason.trim() || "Limpeza de conversas arquivadas/resolvidas"
        })
      },
      token
    );
    setCleanupBusy(false);
    if (res.ok && res.data) {
      onNotify(`${res.data.deletedCount} conversa(s) arquivada(s)/resolvida(s) removida(s) na limpeza.`);
      setCleanupOpen(false);
      if (cleanupSelectedIds.includes(selectedIdRef.current)) {
        clearSelectedConversation();
      }
      await loadData();
    } else {
      onNotify(res.errorMessage || "Não foi possível executar a limpeza.");
    }
  }

  const pageNumbers = Array.from({ length: Math.max(1, pagination.totalPages) }, (_, idx) => idx + 1);

  return (
    <div className="space-y-4">
      {/* Barra superior de Abas, Pesquisa, Filtros e Limpeza */}
      <div className="rounded-2xl border border-slate-200 bg-white p-3.5 shadow-sm space-y-3">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div className="flex flex-wrap items-center gap-1.5">
            {[
              { key: "all_open" as const, label: "Todas/Abertas", count: tabCounts.allOpen },
              { key: "waiting" as const, label: "Aguardando", count: tabCounts.waiting },
              { key: "in_service" as const, label: "Em atendimento", count: tabCounts.inService },
              { key: "archived" as const, label: "Arquivadas", count: tabCounts.archived }
            ].map((t) => (
              <button
                key={t.key}
                type="button"
                onClick={() => {
                  setTab(t.key);
                  setPage(1);
                  setSelectedId("");
                }}
                className={`inline-flex items-center gap-1.5 rounded-xl px-3 py-1.5 text-xs font-extrabold transition ${
                  tab === t.key ? "bg-slate-900 text-white shadow-sm" : "bg-slate-100 text-slate-700 hover:bg-slate-200"
                }`}
              >
                <span>{t.label}</span>
                <span
                  className={`rounded-full px-1.5 py-0.5 text-[10px] font-bold ${
                    tab === t.key ? "bg-white/20 text-white" : "bg-white text-slate-700"
                  }`}
                >
                  {t.count}
                </span>
              </button>
            ))}
          </div>

          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              onClick={() => setShowFilters((s) => !s)}
              className={`inline-flex items-center gap-1 rounded-xl border px-3 py-1.5 text-xs font-bold transition ${
                showFilters || agentFilterId || dateFrom || dateTo
                  ? "border-indigo-300 bg-indigo-50 text-indigo-800"
                  : "border-slate-200 text-slate-700 hover:bg-slate-50"
              }`}
            >
              <Filter className="h-3.5 w-3.5" /> Filtros
            </button>
            <button
              type="button"
              onClick={() => void loadData()}
              className="inline-flex items-center gap-1 rounded-xl border border-slate-200 px-3 py-1.5 text-xs font-bold text-slate-700 hover:bg-slate-50"
            >
              <RefreshCw className="h-3.5 w-3.5" /> Atualizar
            </button>
            {canDelete && (
              <button
                type="button"
                onClick={() => void openCleanupModal()}
                className="inline-flex items-center gap-1 rounded-xl border border-rose-200 bg-rose-50 px-3 py-1.5 text-xs font-extrabold text-rose-700 hover:bg-rose-100"
              >
                <Trash2 className="h-3.5 w-3.5" /> Limpar Conversas
              </button>
            )}
          </div>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          <div className="relative min-w-[220px] flex-1">
            <Search className="pointer-events-none absolute left-3 top-2.5 h-3.5 w-3.5 text-slate-400" />
            <input
              value={searchTerm}
              onChange={(e) => {
                setSearchTerm(e.target.value);
                setPage(1);
              }}
              placeholder="Pesquisar por nome, telefone ou mensagem..."
              className="w-full rounded-xl border border-slate-200 py-2 pl-8 pr-3 text-xs outline-none focus:border-slate-400"
            />
          </div>
          <span className="text-[11px] font-bold text-slate-500">
            Total exibido: {pagination.totalCount} conversa(s)
          </span>
        </div>

        {showFilters && (
          <div className="grid gap-2 border-t border-slate-100 pt-2.5 sm:grid-cols-4">
            <select
              value={agentFilterId}
              onChange={(e) => {
                setAgentFilterId(e.target.value);
                setPage(1);
              }}
              className="rounded-xl border border-slate-200 bg-white px-2.5 py-1.5 text-xs font-semibold text-slate-700"
            >
              <option value="">Todos os atendentes</option>
              {agents.map((ag) => (
                <option key={ag.id} value={ag.id}>
                  {ag.fullName}
                </option>
              ))}
            </select>
            <input
              type="date"
              value={dateFrom}
              onChange={(e) => {
                setDateFrom(e.target.value);
                setPage(1);
              }}
              title="Data inicial"
              className="rounded-xl border border-slate-200 px-2.5 py-1.5 text-xs text-slate-700"
            />
            <input
              type="date"
              value={dateTo}
              onChange={(e) => {
                setDateTo(e.target.value);
                setPage(1);
              }}
              title="Data final"
              className="rounded-xl border border-slate-200 px-2.5 py-1.5 text-xs text-slate-700"
            />
            <button
              type="button"
              onClick={() => {
                setSearchTerm("");
                setAgentFilterId("");
                setDateFrom("");
                setDateTo("");
                setPage(1);
              }}
              className="rounded-xl border border-slate-200 px-3 py-1.5 text-xs font-bold text-slate-600 hover:bg-slate-50"
            >
              Limpar Filtros
            </button>
          </div>
        )}
      </div>

      {/* Área principal: Lista Paginada (máx 5 por página) + Thread */}
      <div className="grid gap-4 lg:grid-cols-3">
        <div className="flex flex-col justify-between rounded-2xl border border-slate-200 bg-white p-4 shadow-sm">
          <div>
            <div className="mb-3 flex items-center justify-between">
              <h3 className="text-sm font-extrabold text-slate-900">
                {tab === "archived" ? "Conversas Arquivadas" : "Conversas com Clientes"}
              </h3>
              <span className="text-[11px] font-bold text-slate-500">
                Pág. {pagination.page}/{pagination.totalPages}
              </span>
            </div>

            {loadErr && (
              <div className="mb-2 rounded-xl border border-rose-200 bg-rose-50 px-3 py-2 text-[11px] font-bold text-rose-800">
                {loadErr}
              </div>
            )}

            {conversationsList.length === 0 ? (
              <div className="rounded-xl border border-dashed border-slate-200 p-6 text-center text-xs text-slate-500">
                {tab === "archived"
                  ? "Nenhuma conversa arquivada encontrada para os filtros atuais."
                  : "Nenhuma conversa nesta fila. Novas mensagens aparecem aqui automaticamente."}
              </div>
            ) : (
              <div className="space-y-2">
                {conversationsList.map((c) => {
                  const selected = activeConv?.id === c.id;
                  const meta = statusMeta(c.status, c.isArchived);
                  return (
                    <div
                      key={c.id}
                      className={`relative rounded-xl border p-3 transition ${
                        selected ? "border-slate-900 bg-slate-900 text-white" : "border-slate-200 bg-slate-50 hover:bg-slate-100"
                      }`}
                    >
                      <div className="flex items-start justify-between gap-2">
                        <button
                          type="button"
                          onClick={() => void selectConversation(c)}
                          className="min-w-0 flex-1 text-left"
                        >
                          <div className="flex flex-wrap items-center gap-1.5">
                            <span className="truncate text-xs font-extrabold">{c.customerName}</span>
                            {c.unreadCount > 0 && !c.isArchived && (
                              <span className="rounded-full bg-rose-500 px-1.5 py-0.5 text-[10px] font-black text-white">
                                {c.unreadCount}
                              </span>
                            )}
                            <span className={`rounded-full px-2 py-0.5 text-[10px] font-bold ${selected ? meta.darkCls : meta.cls}`}>
                              {meta.label}
                            </span>
                          </div>
                          <p className={`mt-1 text-[11px] ${selected ? "text-slate-300" : "text-slate-500"}`}>{c.customerPhone}</p>
                          <p className={`mt-1 line-clamp-1 text-xs ${selected ? "text-slate-200" : "text-slate-700"}`}>
                            {c.lastMessagePreview}
                          </p>
                          {c.isArchived && c.resolvedAtUtc && (
                            <p className={`mt-1 text-[10px] ${selected ? "text-slate-300" : "text-slate-500"}`}>
                              Resolvida em {new Date(c.resolvedAtUtc).toLocaleString("pt-BR")}
                              {c.resolvedByUserName ? ` · por ${c.resolvedByUserName}` : ""}
                            </p>
                          )}
                        </button>

                        {/* Menu de três pontos */}
                        <div className="relative" onClick={(e) => e.stopPropagation()}>
                          <button
                            type="button"
                            aria-label={`Gerenciar conversa de ${c.customerName}`}
                            disabled={busyActionId === c.id}
                            onClick={() => setOpenMenuId((cur) => (cur === c.id ? null : c.id))}
                            className={`rounded-lg p-1 transition ${
                              selected ? "text-slate-300 hover:bg-white/15 hover:text-white" : "text-slate-500 hover:bg-slate-200 hover:text-slate-900"
                            }`}
                          >
                            <MoreVertical className="h-4 w-4" />
                          </button>

                          {openMenuId === c.id && (
                            <div className="absolute right-0 top-7 z-30 w-44 overflow-hidden rounded-xl border border-slate-200 bg-white py-1 text-xs text-slate-800 shadow-xl">
                              <button
                                type="button"
                                onClick={() => void selectConversation(c)}
                                className="flex w-full items-center gap-2 px-3 py-2 text-left font-semibold hover:bg-slate-100"
                              >
                                <MessageCircle className="h-3.5 w-3.5 text-slate-500" /> Abrir conversa
                              </button>
                              {c.status !== "Resolved" && (
                                <button
                                  type="button"
                                  onClick={() => void resolveConv(c.id)}
                                  className="flex w-full items-center gap-2 px-3 py-2 text-left font-semibold text-emerald-700 hover:bg-emerald-50"
                                >
                                  <Check className="h-3.5 w-3.5" /> Resolver
                                </button>
                              )}
                              {!c.isArchived && (
                                <button
                                  type="button"
                                  onClick={() => void archiveConv(c.id)}
                                  className="flex w-full items-center gap-2 px-3 py-2 text-left font-semibold text-slate-700 hover:bg-slate-100"
                                >
                                  <Archive className="h-3.5 w-3.5" /> Arquivar
                                </button>
                              )}
                              {(c.isArchived || c.status === "Resolved") && (
                                <button
                                  type="button"
                                  onClick={() => void reopenConv(c.id)}
                                  className="flex w-full items-center gap-2 px-3 py-2 text-left font-semibold text-indigo-700 hover:bg-indigo-50"
                                >
                                  <RotateCcw className="h-3.5 w-3.5" /> Reabrir
                                </button>
                              )}
                              {canDelete && (
                                <button
                                  type="button"
                                  onClick={() => {
                                    setOpenMenuId(null);
                                    setDeleteTarget(c);
                                    setDeleteReason("");
                                  }}
                                  className="flex w-full items-center gap-2 border-t border-slate-100 px-3 py-2 text-left font-bold text-rose-700 hover:bg-rose-50"
                                >
                                  <Trash2 className="h-3.5 w-3.5" /> Excluir conversa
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
            )}
          </div>

          {/* Controles de Paginação */}
          <div className="mt-4 flex flex-wrap items-center justify-between gap-2 border-t border-slate-100 pt-3 text-xs">
            <button
              type="button"
              disabled={pagination.page <= 1}
              onClick={() => setPage((p) => Math.max(1, p - 1))}
              className="inline-flex items-center gap-1 rounded-lg border border-slate-200 px-2.5 py-1 font-bold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
            >
              <ChevronLeft className="h-3.5 w-3.5" /> Anterior
            </button>
            <div className="flex flex-wrap items-center gap-1">
              {pageNumbers.map((num) => (
                <button
                  key={num}
                  type="button"
                  onClick={() => setPage(num)}
                  className={`h-7 min-w-[28px] rounded-lg px-2 text-[11px] font-extrabold ${
                    pagination.page === num ? "bg-slate-900 text-white" : "border border-slate-200 text-slate-700 hover:bg-slate-100"
                  }`}
                >
                  {num}
                </button>
              ))}
            </div>
            <button
              type="button"
              disabled={pagination.page >= pagination.totalPages}
              onClick={() => setPage((p) => Math.min(pagination.totalPages, p + 1))}
              className="inline-flex items-center gap-1 rounded-lg border border-slate-200 px-2.5 py-1 font-bold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
            >
              Próxima <ChevronRight className="h-3.5 w-3.5" />
            </button>
          </div>
        </div>

        {/* Painel direito: Histórico e resposta */}
        <div className="flex flex-col rounded-2xl border border-slate-200 bg-white shadow-sm lg:col-span-2">
          <div className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-200 px-4 py-3">
            <div>
              <p className="text-sm font-extrabold text-slate-900">
                {activeConv ? `${activeConv.customerName} (${activeConv.customerPhone})` : "Selecione uma conversa"}
              </p>
              {activeConv?.humanHandoffReason && (
                <p className="text-[11px] font-semibold text-amber-700">Motivo transbordo: {activeConv.humanHandoffReason}</p>
              )}
              {activeConv?.isArchived && activeConv.resolvedAtUtc && (
                <p className="text-[11px] font-semibold text-slate-500">
                  Arquivada/Resolvida em {new Date(activeConv.resolvedAtUtc).toLocaleString("pt-BR")}
                  {activeConv.resolvedByUserName ? ` · Responsável: ${activeConv.resolvedByUserName}` : ""}
                </p>
              )}
            </div>

            <div className="flex flex-wrap items-center gap-2">
              <span className="text-[11px] font-semibold text-slate-500">Atendente:</span>
              <input
                value={agentName}
                onChange={(e) => setAgentName(e.target.value)}
                className="w-28 rounded-lg border border-slate-200 px-2.5 py-1 text-xs sm:w-32"
              />
              <button
                type="button"
                onClick={() => void saveAgentName()}
                className="rounded-lg bg-emerald-600 px-2.5 py-1 text-xs font-bold text-white hover:bg-emerald-700"
              >
                Salvar
              </button>
              {activeConv && !activeConv.isArchived && activeConv.status !== "Resolved" && (
                <button
                  type="button"
                  disabled={busyActionId === activeConv.id}
                  onClick={() => void resolveConv(activeConv.id)}
                  className="inline-flex items-center gap-1 rounded-lg bg-slate-900 px-3 py-1 text-xs font-extrabold text-white hover:bg-slate-800 disabled:opacity-50"
                >
                  <Check className="h-3.5 w-3.5" /> Resolvido
                </button>
              )}
              {activeConv && (activeConv.isArchived || activeConv.status === "Resolved") && (
                <button
                  type="button"
                  disabled={busyActionId === activeConv.id}
                  onClick={() => void reopenConv(activeConv.id)}
                  className="inline-flex items-center gap-1 rounded-lg border border-indigo-200 bg-indigo-50 px-2.5 py-1 text-xs font-bold text-indigo-700 hover:bg-indigo-100 disabled:opacity-50"
                >
                  <RotateCcw className="h-3.5 w-3.5" /> Reabrir
                </button>
              )}
              {activeConv && canDelete && (
                <button
                  type="button"
                  onClick={() => {
                    setDeleteTarget(activeConv);
                    setDeleteReason("");
                  }}
                  className="inline-flex items-center gap-1 rounded-lg border border-rose-200 px-2.5 py-1 text-xs font-bold text-rose-700 hover:bg-rose-50"
                >
                  <Trash2 className="h-3.5 w-3.5" /> Excluir
                </button>
              )}
            </div>
          </div>

          <div className="min-h-[290px] max-h-[520px] flex-1 space-y-2.5 overflow-y-auto bg-slate-50 p-4 text-xs">
            {!activeConv ? (
              <div className="flex h-56 items-center justify-center text-slate-400">
                Selecione uma conversa ao lado para visualizar o histórico e responder.
              </div>
            ) : (
              activeConv.messages.map((m) => {
                const isCustomer = m.direction === "Inbound";
                return (
                  <div key={m.id} className={`flex ${isCustomer ? "justify-start" : "justify-end"}`}>
                    <div
                      className={`max-w-[82%] rounded-2xl px-3.5 py-2.5 shadow-sm ${
                        isCustomer ? "border border-slate-200 bg-white text-slate-900" : "bg-slate-900 text-white"
                      }`}
                    >
                      <p className="text-[10px] font-bold opacity-75">
                        {isCustomer ? activeConv.customerName : m.direction === "OutboundAiGrounded" ? storeTradeName : agentName}
                      </p>
                      <p className="mt-0.5 whitespace-pre-wrap leading-relaxed">{m.contentText}</p>
                      <p className="mt-1 text-[10px] opacity-70">
                        {new Date(m.sentAtUtc).toLocaleTimeString("pt-BR", { hour: "2-digit", minute: "2-digit" })}
                      </p>
                    </div>
                  </div>
                );
              })
            )}
          </div>

          <div className="border-t border-slate-200 bg-white p-3">
            <div className="mb-2 flex flex-wrap items-center gap-1.5">
              <span className="text-[11px] font-bold text-slate-500">⚡ Atalhos:</span>
              <button
                type="button"
                onClick={() => {
                  const url = metaData?.publicMenuUrl || (metaData?.storeSlug ? `${window.location.origin}/loja/${metaData.storeSlug}` : "");
                  setReplyText(
                    url
                      ? `Aqui está o link oficial do nosso cardápio digital para montar e finalizar seu pedido: ${url}?origem=whatsapp`
                      : "Você pode fazer seu pedido direto pelo nosso cardápio digital ou enviar os itens, endereço e forma de pagamento por aqui!"
                  );
                }}
                className="rounded-lg border border-indigo-200 bg-indigo-50 px-2.5 py-1 text-[11px] font-bold text-indigo-800 hover:bg-indigo-100"
              >
                📲 Link Cardápio
              </button>
              <button
                type="button"
                onClick={() =>
                  setReplyText(
                    "Para fechar seu pedido aqui mesmo pelo WhatsApp, me envie: 1) Itens e tamanhos; 2) Endereço completo (ou Retirada); 3) Forma de pagamento (PIX, Cartão ou Dinheiro com troco)."
                  )
                }
                className="rounded-lg border border-emerald-200 bg-emerald-50 px-2.5 py-1 text-[11px] font-bold text-emerald-800 hover:bg-emerald-100"
              >
                🧾 Fechar no Zap
              </button>
              {CHAT_SHORTCUTS.map((sc) => (
                <button
                  key={sc.label}
                  type="button"
                  onClick={() => setReplyText(sc.text)}
                  className="rounded-lg border border-slate-200 bg-slate-50 px-2.5 py-1 text-[11px] font-bold text-slate-700 hover:bg-slate-100"
                >
                  {sc.label}
                </button>
              ))}
            </div>

            <form onSubmit={sendReply} className="flex items-center gap-2">
              <input
                value={replyText}
                onChange={(e) => setReplyText(e.target.value)}
                placeholder="Digite sua resposta ou use um atalho rápido..."
                className="flex-1 rounded-xl border border-slate-200 px-3 py-2 text-xs outline-none focus:border-slate-400"
              />
              <button
                type="submit"
                disabled={sending || !activeConv}
                className="inline-flex items-center gap-1.5 rounded-xl bg-emerald-600 px-4 py-2 text-xs font-bold text-white hover:bg-emerald-700 disabled:opacity-50"
              >
                <Send className="h-3.5 w-3.5" /> Enviar
              </button>
            </form>
          </div>
        </div>
      </div>

      {/* Modal: Confirmação Exclusão Individual */}
      {deleteTarget && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4 backdrop-blur-sm">
          <div className="w-full max-w-md rounded-2xl border border-slate-200 bg-white p-5 shadow-2xl space-y-3">
            <div className="flex items-center justify-between">
              <h4 className="text-sm font-extrabold text-rose-700">Confirmar Exclusão de Conversa</h4>
              <button type="button" onClick={() => setDeleteTarget(null)} className="text-slate-400 hover:text-slate-700">
                <X className="h-4 w-4" />
              </button>
            </div>
            <p className="text-xs text-slate-700">
              Você está prestes a excluir somente a conversa abaixo, sem afetar outros atendimentos deste cliente:
            </p>
            <div className="rounded-xl border border-slate-200 bg-slate-50 p-3 text-xs space-y-1">
              <p className="font-extrabold text-slate-900">{deleteTarget.customerName}</p>
              <p className="text-slate-600">Telefone: {deleteTarget.customerPhone}</p>
              <p className="font-mono text-[10px] text-slate-500">ID: {deleteTarget.id}</p>
            </div>
            <input
              value={deleteReason}
              onChange={(e) => setDeleteReason(e.target.value)}
              placeholder="Motivo da exclusão (opcional, registrado na auditoria)"
              className="w-full rounded-xl border border-slate-200 px-3 py-2 text-xs"
            />
            <div className="flex justify-end gap-2 pt-2">
              <button
                type="button"
                onClick={() => setDeleteTarget(null)}
                className="rounded-xl border border-slate-200 px-3 py-1.5 text-xs font-bold text-slate-700 hover:bg-slate-50"
              >
                Cancelar
              </button>
              <button
                type="button"
                disabled={deleting}
                onClick={() => void confirmDeleteIndividual()}
                className="rounded-xl bg-rose-600 px-4 py-1.5 text-xs font-extrabold text-white hover:bg-rose-700 disabled:opacity-50"
              >
                {deleting ? "Excluindo..." : "Confirmar Exclusão"}
              </button>
            </div>
          </div>
        </div>
      )}

      {/* Modal: Limpar Conversas (somente resolvidas/arquivadas) */}
      {cleanupOpen && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4 backdrop-blur-sm">
          <div className="flex max-h-[85vh] w-full max-w-lg flex-col rounded-2xl border border-slate-200 bg-white p-5 shadow-2xl space-y-3">
            <div className="flex items-center justify-between">
              <h4 className="text-sm font-extrabold text-slate-900">Limpar Conversas Resolvidas ou Arquivadas</h4>
              <button type="button" onClick={() => setCleanupOpen(false)} className="text-slate-400 hover:text-slate-700">
                <X className="h-4 w-4" />
              </button>
            </div>
            <p className="rounded-xl border border-amber-200 bg-amber-50 px-3 py-2 text-[11px] font-semibold text-amber-900">
              Somente conversas resolvidas ou arquivadas podem ser selecionadas. Conversas abertas nunca são removidas automaticamente.
            </p>

            {cleanupLoading ? (
              <div className="py-8 text-center text-xs text-slate-500">Carregando conversas elegíveis...</div>
            ) : cleanupEligible.length === 0 ? (
              <div className="rounded-xl border border-dashed border-slate-200 py-8 text-center text-xs text-slate-500">
                Nenhuma conversa arquivada ou resolvida disponível para limpeza.
              </div>
            ) : (
              <>
                <div className="flex items-center justify-between text-xs">
                  <button
                    type="button"
                    onClick={() =>
                      setCleanupSelectedIds((cur) =>
                        cur.length === cleanupEligible.length ? [] : cleanupEligible.map((e) => e.id)
                      )
                    }
                    className="font-bold text-indigo-700 hover:underline"
                  >
                    {cleanupSelectedIds.length === cleanupEligible.length ? "Desmarcar todas" : "Selecionar todas elegíveis"}
                  </button>
                  <span className="font-bold text-slate-600">{cleanupSelectedIds.length} conversa(s) será(ão) afetada(s)</span>
                </div>
                <div className="max-h-60 space-y-1.5 overflow-y-auto pr-1">
                  {cleanupEligible.map((item) => {
                    const checked = cleanupSelectedIds.includes(item.id);
                    return (
                      <label
                        key={item.id}
                        className={`flex cursor-pointer items-center justify-between gap-2 rounded-xl border p-2.5 text-xs ${
                          checked ? "border-rose-300 bg-rose-50" : "border-slate-200 bg-slate-50"
                        }`}
                      >
                        <div className="flex items-center gap-2 min-w-0">
                          <input
                            type="checkbox"
                            checked={checked}
                            onChange={() =>
                              setCleanupSelectedIds((prev) =>
                                prev.includes(item.id) ? prev.filter((id) => id !== item.id) : [...prev, item.id]
                              )
                            }
                          />
                          <div className="min-w-0">
                            <p className="truncate font-extrabold text-slate-900">{item.customerName} ({item.customerPhone})</p>
                            <p className="truncate text-[11px] text-slate-500">{item.lastMessagePreview}</p>
                          </div>
                        </div>
                        <span className="shrink-0 rounded-full bg-white px-2 py-0.5 text-[10px] font-bold text-slate-700">
                          {item.resolvedAtUtc ? new Date(item.resolvedAtUtc).toLocaleDateString("pt-BR") : "Arquivada"}
                        </span>
                      </label>
                    );
                  })}
                </div>
              </>
            )}

            <input
              value={cleanupReason}
              onChange={(e) => setCleanupReason(e.target.value)}
              placeholder="Motivo da limpeza (registrado na auditoria)"
              className="w-full rounded-xl border border-slate-200 px-3 py-2 text-xs"
            />

            <div className="flex justify-end gap-2 pt-1">
              <button
                type="button"
                onClick={() => setCleanupOpen(false)}
                className="rounded-xl border border-slate-200 px-3 py-1.5 text-xs font-bold text-slate-700 hover:bg-slate-50"
              >
                Cancelar
              </button>
              <button
                type="button"
                disabled={cleanupBusy || cleanupSelectedIds.length === 0}
                onClick={() => void executeCleanup()}
                className="rounded-xl bg-rose-600 px-4 py-1.5 text-xs font-extrabold text-white hover:bg-rose-700 disabled:opacity-40"
              >
                {cleanupBusy ? "Limpando..." : `Confirmar Limpeza (${cleanupSelectedIds.length})`}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

export function AdminWhatsAppBotPanel({
  token,
  storeTradeName,
  onNotify
}: {
  token: string;
  storeTradeName: string;
  onNotify: (msg: string) => void;
}) {
  const [data, setData] = useState<WhatsAppDashboardDto | null>(null);
  const [phoneInput, setPhoneInput] = useState("");
  const [aiEnabled, setAiEnabled] = useState(true);
  const [geminiKey, setGeminiKey] = useState("");
  const [testPhone, setTestPhone] = useState("16991098863");
  const [testMsg, setTestMsg] = useState(`Olá! Esta é uma mensagem de teste da ${storeTradeName}.`);
  const [testFeedback, setTestFeedback] = useState<string | null>(null);
  const [campTitle, setCampTitle] = useState("Oferta do Fim de Semana");
  const [campText, setCampText] = useState(`Aproveite hoje na ${storeTradeName}! Peça no cardápio digital com desconto especial.`);
  const [schedEnabled, setSchedEnabled] = useState(false);
  const [schedDay, setSchedDay] = useState("Sexta-feira");
  const [schedHour, setSchedHour] = useState("17:00");

  // Conexão por QR Code
  const [qrModeOpen, setQrModeOpen] = useState(false);
  const [qrDataUrl, setQrDataUrl] = useState<string>("");
  const [qrPayloadText, setQrPayloadText] = useState<string>("");
  const [qrError, setQrError] = useState<string | null>(null);
  const [qrBusy, setQrBusy] = useState(false);

  // Treinamento do Bot & IA
  const trainingSectionRef = useRef<HTMLDivElement | null>(null);
  const [botAttendantName, setBotAttendantName] = useState("Gustavo");
  const [botPersona, setBotPersona] = useState("Amigável e Acolhedor");
  const [botRoleTitle, setBotRoleTitle] = useState("Atendente Virtual");
  const [botDirectives, setBotDirectives] = useState("");
  const [botGreeting, setBotGreeting] = useState("");
  const [botNotes, setBotNotes] = useState("");
  const [presetSegment, setPresetSegment] = useState("acaiteria");
  const [applyingPreset, setApplyingPreset] = useState(false);
  const [syncingCatalog, setSyncingCatalog] = useState(false);
  const [botFaqs, setBotFaqs] = useState<Array<{ id: string; questionTitle: string; keywordsCsv: string; answerText: string; isActive: boolean }>>([]);
  const [newFaqTitle, setNewFaqTitle] = useState("");
  const [newFaqKeywords, setNewFaqKeywords] = useState("");
  const [newFaqAnswer, setNewFaqAnswer] = useState("");
  const [savingTraining, setSavingTraining] = useState(false);
  const [simQuestion, setSimQuestion] = useState("Oi");
  const [simSessionId, setSimSessionId] = useState(() => `999${String(Date.now()).slice(-8)}`);
  const [simHistory, setSimHistory] = useState<Array<{
    role: "cliente" | "bot";
    text: string;
    engine?: string;
    imageUrls?: string[];
  }>>([]);
  const [simResult, setSimResult] = useState<{
    replyText: string;
    matchedFaqTitle?: string | null;
    usedTraining: boolean;
    usedExternalLlm?: boolean;
    aiEngineLabel?: string;
    imageUrls?: string[];
  } | null>(null);
  const [fbSearch, setFbSearch] = useState("");
  const [fbStatusFilter, setFbStatusFilter] = useState<"all" | "unresolved" | "Analyzing" | "Resolved">("all");
  const [fbPage, setFbPage] = useState(1);
  const [simulatingBot, setSimulatingBot] = useState(false);

  const [bridgeOpen, setBridgeOpen] = useState(false);
  const [bridgeUrl, setBridgeUrl] = useState("");
  const [bridgeInstance, setBridgeInstance] = useState("");
  const [bridgeApiKey, setBridgeApiKey] = useState("");
  const [savingBridge, setSavingBridge] = useState(false);
  const [qrLiveBase64, setQrLiveBase64] = useState<string>("");

  const renderQrImage = useCallback(async (payload?: string | null) => {
    if (!payload) {
      setQrDataUrl("");
      setQrPayloadText("");
      return;
    }
    setQrPayloadText(payload);
    try {
      const url = await QRCode.toDataURL(payload, { width: 220, margin: 1 });
      setQrDataUrl(url);
    } catch {
      setQrDataUrl("");
    }
  }, []);

  const load = useCallback(async () => {
    if (!token) return;
    const res = await apiFetch<WhatsAppDashboardDto>("/api/v1/whatsapp/dashboard", {}, token);
    if (res.ok && res.data) {
      setData(res.data);
      setPhoneInput(res.data.channel?.displayPhoneNumber || "");
      setAiEnabled(res.data.aiEnabled);
      if (res.data.weeklySchedule) {
        setSchedEnabled(res.data.weeklySchedule.enabled);
        setSchedDay(res.data.weeklySchedule.dayOfWeek || "Sexta-feira");
        setSchedHour(res.data.weeklySchedule.time || "17:00");
      }
      if (res.data.qrSession?.qrPayload) {
        void renderQrImage(res.data.qrSession.qrPayload);
        if (res.data.qrSession.status === "WaitingScan") setQrModeOpen(true);
      }
      if (res.data.bridgeConfig) {
        setBridgeUrl(res.data.bridgeConfig.bridgeUrl || "");
        setBridgeInstance(res.data.bridgeConfig.instanceName || "");
      }
      if (res.data.segmentCode) {
        setPresetSegment(res.data.segmentCode);
      }
      if (res.data.training) {
        setBotAttendantName(res.data.training.attendantName || res.data.chatAgentName || "Gustavo");
        setBotPersona(res.data.training.assistantPersona || "Amigável e Acolhedor");
        setBotRoleTitle(res.data.training.employeeRoleTitle || "Atendente Virtual");
        setBotDirectives(res.data.training.employeeDirectives || "");
        setBotGreeting(res.data.training.welcomeGreeting || "");
        setBotNotes(res.data.training.storeKnowledgeNotes || "");
        setBotFaqs(res.data.training.faqs || []);
      }
    }
  }, [renderQrImage, token]);

  async function handleGenerateQrCode() {
    setQrBusy(true);
    setQrError(null);
    setQrLiveBase64("");
    setQrDataUrl("");
    setQrPayloadText("");
    setQrModeOpen(true);
    try {
      const res = await apiFetch<{
        sessionId: string;
        qrPayload: string;
        qrBase64?: string | null;
        pairingCode: string;
        status: string;
        bridgeConfigured?: boolean;
      }>(
        "/api/v1/whatsapp/qr-session",
        { method: "POST" },
        token
      );
      if (res.ok && res.data) {
        if (res.data.qrBase64) {
          setQrLiveBase64(res.data.qrBase64);
        } else if (res.data.qrPayload) {
          await renderQrImage(res.data.qrPayload);
        }
        onNotify(
          res.data.bridgeConfigured
            ? `QR Code oficial gerado pela Bridge (código ${res.data.pairingCode})! Aponte a câmera no WhatsApp.`
            : `Modo Link Direto / Sandbox (${res.data.pairingCode}). Configure uma Bridge Evolution/WPPConnect abaixo para parear celular real.`
        );
        await load();
      } else {
        const err = res.errorMessage || "Não foi possível gerar o QR Code no momento.";
        setQrError(err);
        onNotify(err);
      }
    } catch {
      const err = "Falha de comunicação ao gerar o QR Code. Tente novamente.";
      setQrError(err);
      onNotify(err);
    } finally {
      setQrBusy(false);
    }
  }

  async function handleSaveBridgeConfig(e: React.FormEvent) {
    e.preventDefault();
    setSavingBridge(true);
    try {
      const res = await apiFetch(
        "/api/v1/whatsapp/bridge-settings",
        {
          method: "PUT",
          body: JSON.stringify({
            bridgeUrl: bridgeUrl.trim(),
            instanceName: bridgeInstance.trim(),
            apiKey: bridgeApiKey.trim()
          })
        },
        token
      );
      if (res.ok) {
        setBridgeApiKey("");
        setBridgeOpen(false);
        onNotify(
          bridgeUrl.trim()
            ? "Bridge WhatsApp Web salva! Agora clique em 'Conectar via QR Code' para gerar o QR real de Dispositivos Conectados."
            : "Bridge WhatsApp removida (modo sandbox/webchat)."
        );
        await load();
      } else {
        onNotify(res.errorMessage || "Erro ao salvar configuração da Bridge WhatsApp.");
      }
    } finally {
      setSavingBridge(false);
    }
  }

  async function handleConfirmQrPairing() {
    setQrBusy(true);
    setQrError(null);
    try {
      const res = await apiFetch<{ connected: boolean; displayPhoneNumber: string }>(
        "/api/v1/whatsapp/qr-session/confirm",
        { method: "POST", body: JSON.stringify({}) },
        token
      );
      if (res.ok && res.data) {
        setQrModeOpen(false);
        onNotify(`WhatsApp conectado via QR Code!`);
        await load();
      } else {
        const err = res.errorMessage || "Erro ao confirmar pareamento QR.";
        setQrError(err);
        onNotify(err);
      }
    } catch {
      const err = "Falha ao confirmar conexão via QR Code. Tente novamente.";
      setQrError(err);
      onNotify(err);
    } finally {
      setQrBusy(false);
    }
  }

  async function handleApplyCategoryPreset() {
    setApplyingPreset(true);
    try {
      const targetSeg = data?.segmentCode || presetSegment;
      const res = await apiFetch<{
        segmentCode?: string;
        publicMenuUrl?: string;
        training?: {
          assistantPersona: string;
          attendantName?: string;
          employeeRoleTitle?: string;
          employeeDirectives?: string;
          welcomeGreeting: string;
          storeKnowledgeNotes: string;
          faqs: Array<{ id: string; questionTitle: string; keywordsCsv: string; answerText: string; isActive: boolean }>;
        };
      }>(`/api/v1/whatsapp/training/preset?segmentCode=${encodeURIComponent(targetSeg)}`, {}, token);

      if (!res.ok || !res.data?.training) {
        onNotify(res.errorMessage || "Não foi possível carregar o treinamento desta categoria.");
        return;
      }

      const preset = res.data.training;
      setBotPersona(preset.assistantPersona || "Amigável e Acolhedor");
      setBotRoleTitle(preset.employeeRoleTitle || "Atendente Virtual");
      setBotDirectives(preset.employeeDirectives || "");
      setBotGreeting(preset.welcomeGreeting || "");
      setBotNotes(preset.storeKnowledgeNotes || "");
      setBotFaqs(preset.faqs || []);

      const saveRes = await apiFetch<{ saved: boolean }>(
        "/api/v1/whatsapp/training",
        {
          method: "PUT",
          body: JSON.stringify({
            assistantPersona: preset.assistantPersona || "Amigável e Acolhedor",
            attendantName: botAttendantName || preset.attendantName || "Gustavo",
            employeeRoleTitle: preset.employeeRoleTitle || "Atendente Virtual",
            employeeDirectives: preset.employeeDirectives || "",
            welcomeGreeting: preset.welcomeGreeting || "",
            storeKnowledgeNotes: preset.storeKnowledgeNotes || "",
            faqs: preset.faqs || []
          })
        },
        token
      );
      if (saveRes.ok) {
        onNotify("Treinamento base da categoria aplicado e salvo com saudação, links e regras de venda!");
        await load();
      } else {
        onNotify("Treinamento preenchido! Clique em 'Salvar Treinamento do Bot' para confirmar.");
      }
    } finally {
      setApplyingPreset(false);
    }
  }

  async function handleSyncCatalogToBot() {
    setSyncingCatalog(true);
    try {
      const res = await apiFetch<{
        synced: boolean;
        catalogSync?: WhatsAppDashboardDto["catalogSync"];
        training?: WhatsAppDashboardDto["training"];
      }>("/api/v1/whatsapp/training/sync-catalog", { method: "POST" }, token);

      if (res.ok && res.data) {
        if (res.data.training?.faqs) setBotFaqs(res.data.training.faqs);
        const cs = res.data.catalogSync;
        onNotify(
          cs
            ? `Cardápio sincronizado! O Bot agora reconhece ${cs.categoriesCount} categorias e ${cs.productsCount} produtos ativos.`
            : "Cardápio atualizado e sincronizado no Bot!"
        );
        await load();
      } else {
        onNotify(res.errorMessage || "Erro ao atualizar cardápio na IA.");
      }
    } finally {
      setSyncingCatalog(false);
    }
  }

  async function handleSaveBotTraining(nextFaqs = botFaqs) {
    setSavingTraining(true);
    try {
      const res = await apiFetch<{ saved: boolean }>(
        "/api/v1/whatsapp/training",
        {
          method: "PUT",
          body: JSON.stringify({
            assistantPersona: botPersona,
            attendantName: botAttendantName.trim() || "Gustavo",
            employeeRoleTitle: botRoleTitle,
            employeeDirectives: botDirectives,
            welcomeGreeting: botGreeting,
            storeKnowledgeNotes: botNotes,
            faqs: nextFaqs
          })
        },
        token
      );
      if (res.ok) {
        onNotify("Treinamento do Bot salvo e aplicado ao atendimento!");
        await load();
      } else {
        onNotify(res.errorMessage || "Erro ao salvar treinamento.");
      }
    } finally {
      setSavingTraining(false);
    }
  }

  async function handleSimulateBotTraining(e: React.FormEvent) {
    e.preventDefault();
    const q = simQuestion.trim();
    if (!q) return;
    setSimulatingBot(true);
    try {
      const historyLines = simHistory
        .slice(-16)
        .map((m) => `${m.role === "cliente" ? "Cliente" : "Atendente"}: ${m.text}`);
      const res = await apiFetch<{
        replyText: string;
        matchedFaqTitle?: string | null;
        usedTraining: boolean;
        usedExternalLlm?: boolean;
        aiEngineLabel?: string;
        imageUrls?: string[];
      }>(
        "/api/v1/whatsapp/training/test",
        {
          method: "POST",
          body: JSON.stringify({
            question: q,
            historyLines,
            simulationSessionId: simSessionId
          })
        },
        token
      );
      if (res.ok && res.data) {
        const reply = res.data;
        setSimResult(reply);
        setSimHistory((prev) => [
          ...prev,
          { role: "cliente", text: q },
          {
            role: "bot",
            text: reply.replyText,
            engine: reply.aiEngineLabel,
            imageUrls: reply.imageUrls
          }
        ]);
        setSimQuestion("");
      } else {
        onNotify(res.errorMessage || "Erro ao testar bot treinado.");
      }
    } finally {
      setSimulatingBot(false);
    }
  }

  function handleResetBotSimulation() {
    setSimHistory([]);
    setSimResult(null);
    setSimSessionId(`999${String(Date.now()).slice(-8)}`);
    setSimQuestion("Oi");
  }

  useEffect(() => {
    void load();
  }, [load]);

  async function updateChannel(isActive: boolean, nextAi = aiEnabled, clearStoreKey = false) {
    const res = await apiFetch(
      "/api/v1/whatsapp/channel",
      {
        method: "PUT",
        body: JSON.stringify({
          displayPhoneNumber: phoneInput,
          isActive,
          aiEnabled: nextAi,
          geminiApiKey: clearStoreKey ? null : geminiKey || null,
          clearGeminiApiKey: clearStoreKey
        })
      },
      token
    );
    if (res.ok) {
      setGeminiKey("");
      onNotify(
        clearStoreKey
          ? "Chave própria removida! A loja agora usa a IA Global do Pitako."
          : isActive
            ? "Configuração WhatsApp & IA atualizada!"
            : "Bot WhatsApp desconectado."
      );
      await load();
    } else onNotify(res.errorMessage || "Erro ao atualizar canal WhatsApp.");
  }

  async function sendTest(e: React.FormEvent) {
    e.preventDefault();
    const res = await apiFetch<{ deliveredToExternalMeta: boolean; note: string }>(
      "/api/v1/whatsapp/test-message",
      { method: "POST", body: JSON.stringify({ targetPhone: testPhone, messageText: testMsg }) },
      token
    );
    if (res.ok && res.data) {
      setTestFeedback(
        res.data.deliveredToExternalMeta
          ? "Enviado via Meta Cloud API com sucesso."
          : `Mensagem registrada no inbox da loja (${res.data.note})`
      );
      await load();
    } else onNotify(res.errorMessage || "Erro no teste WhatsApp.");
  }

  async function createCampaign(e: React.FormEvent) {
    e.preventDefault();
    const res = await apiFetch(
      "/api/v1/whatsapp/campaigns",
      { method: "POST", body: JSON.stringify({ title: campTitle, messageText: campText }) },
      token
    );
    if (res.ok) {
      onNotify("Campanha LGPD salva na fila!");
      await load();
    }
  }

  const m = data?.metrics;

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-3 rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
        <div>
          <h2 className="flex items-center gap-2 text-base font-extrabold text-slate-900">
            <Bot className="h-5 w-5 text-emerald-600" /> Bot WhatsApp & Atendente Virtual com IA
          </h2>
          <p className="text-xs text-slate-500">
            Atendimento 24h, consulta dinâmica ao cardápio, rastreamento de pedidos e notificações automáticas de status.
          </p>
        </div>
        <span
          className={`inline-flex items-center gap-1.5 rounded-full px-3.5 py-1.5 text-xs font-extrabold ${
            data?.channel?.isActive ? "bg-emerald-100 text-emerald-800" : "bg-slate-200 text-slate-700"
          }`}
        >
          <span className={`h-2 w-2 rounded-full ${data?.channel?.isActive ? "bg-emerald-500" : "bg-slate-500"}`} />
          {data?.channel?.isActive ? "Conectado via QR Code" : "Desconectado"}
        </span>
      </div>

      <div className="grid gap-6 lg:grid-cols-2">
        <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div>
              <h3 className="flex items-center gap-2 text-sm font-extrabold text-slate-900">
                <QrCode className="h-4 w-4 text-slate-600" /> Conexão com o WhatsApp
              </h3>
              <p className="mt-1 text-xs text-slate-500">Conecte exclusivamente escaneando o QR Code no WhatsApp da loja.</p>
            </div>
            <button
              type="button"
              disabled={qrBusy}
              onClick={() => void handleGenerateQrCode()}
              className="inline-flex items-center gap-1.5 rounded-xl bg-slate-900 px-3 py-1.5 text-xs font-extrabold text-white hover:bg-slate-800 disabled:opacity-50"
            >
              <QrCode className="h-3.5 w-3.5" /> {qrBusy ? "Gerando QR..." : "Conectar via QR Code"}
            </button>
          </div>

          <div className="mt-4 rounded-2xl border border-slate-200 bg-slate-50 p-5 text-center">
            {qrError && (
              <div className="mb-3 rounded-xl border border-rose-200 bg-rose-50 px-3 py-2 text-xs font-bold text-rose-700">
                {qrError}
              </div>
            )}

            {qrBusy && !qrLiveBase64 && !qrPayloadText && (
              <div className="py-6 text-xs font-semibold text-slate-600">
                Conectando na Evolution API e gerando QR Code oficial... na primeira conexão pode levar até 30 segundos.
              </div>
            )}

            {!data?.bridgeConfig?.isConfigured && (
              <div className="mb-3 rounded-xl border border-amber-300 bg-amber-50 p-3 text-left text-[11px] text-amber-950">
                <p className="font-extrabold">⚠️ Sem Bridge WhatsApp Web configurada (Modo Teste / Chat Vitrine):</p>
                <p className="mt-1">
                  O celular só conecta em <em>WhatsApp → Dispositivos Conectados</em> quando existe uma{" "}
                  <strong>Bridge Evolution API / WPPConnect</strong> ativa (sem ela, o QR Code é apenas um link direto{" "}
                  <code>wa.me</code> e a câmera de Dispositivos Conectados não pareia).{" "}
                  <button
                    type="button"
                    onClick={() => setBridgeOpen((v) => !v)}
                    className="font-extrabold text-amber-900 underline"
                  >
                    {bridgeOpen ? "Fechar configuração Bridge" : "Configurar Bridge Evolution / WPPConnect"}
                  </button>
                </p>
              </div>
            )}

            {data?.bridgeConfig?.isConfigured && (
              <div className="mb-3 flex flex-wrap items-center justify-between gap-2 rounded-xl border border-emerald-200 bg-emerald-50 px-3 py-2 text-left text-[11px] text-emerald-900">
                <span>
                  <strong>Bridge Real Conectável:</strong> <code>{data.bridgeConfig.instanceName}</code> (
                  {data.bridgeConfig.bridgeUrl})
                </span>
                <button
                  type="button"
                  onClick={() => setBridgeOpen((v) => !v)}
                  className="font-bold underline"
                >
                  {bridgeOpen ? "Ocultar" : "Alterar Bridge"}
                </button>
              </div>
            )}

            {bridgeOpen && (
              <form onSubmit={handleSaveBridgeConfig} className="mb-4 space-y-2 rounded-xl border border-slate-200 bg-white p-3.5 text-left text-xs shadow-sm">
                <p className="font-extrabold text-slate-900">Conectar Ponte WhatsApp Web Real (Evolution API v1/v2 / WPPConnect)</p>
                <input
                  value={bridgeUrl}
                  onChange={(e) => setBridgeUrl(e.target.value)}
                  placeholder="URL da Bridge (ex: https://sua-evolution.onrender.com)"
                  className="w-full rounded-lg border border-slate-300 px-3 py-1.5 text-xs"
                />
                <div className="grid gap-2 sm:grid-cols-2">
                  <input
                    value={bridgeInstance}
                    onChange={(e) => setBridgeInstance(e.target.value)}
                    placeholder="Nome da instância (ex: acai-demo)"
                    className="w-full rounded-lg border border-slate-300 px-3 py-1.5 text-xs"
                  />
                  <input
                    type="password"
                    autoComplete="off"
                    value={bridgeApiKey}
                    onChange={(e) => setBridgeApiKey(e.target.value)}
                    placeholder={
                      data?.bridgeConfig?.maskedApiKey
                        ? `API Key (${data.bridgeConfig.maskedApiKey} · vazio mantém)`
                        : "API Key / Token da Bridge"
                    }
                    className="w-full rounded-lg border border-slate-300 px-3 py-1.5 text-xs"
                  />
                </div>
                {data?.bridgeConfig?.webhookUrl && (
                  <p className="text-[10px] text-slate-500">
                    Webhook automático para mensagens recebidas: <code className="select-all">{data.bridgeConfig.webhookUrl}</code>
                  </p>
                )}
                <div className="flex flex-wrap gap-2">
                  <button
                    type="submit"
                    disabled={savingBridge}
                    className="rounded-lg bg-slate-900 px-3 py-1.5 text-xs font-bold text-white hover:bg-slate-800 disabled:opacity-50"
                  >
                    {savingBridge ? "Salvando..." : "Salvar Bridge Real"}
                  </button>
                  <button
                    type="button"
                    onClick={() => setBridgeOpen(false)}
                    className="rounded-lg border border-slate-300 px-3 py-1.5 text-xs font-semibold text-slate-600"
                  >
                    Cancelar
                  </button>
                </div>
              </form>
            )}

            {qrModeOpen && (qrLiveBase64 || qrDataUrl || qrPayloadText) ? (
              <div className="space-y-3">
                <p className="text-xs font-extrabold text-slate-900">
                  {data?.bridgeConfig?.isConfigured || qrLiveBase64
                    ? "Escaneie este QR Code oficial no seu WhatsApp (Dispositivos Conectados)"
                    : "QR Code de Link Direto (Modo Teste / Abrir conversa no WhatsApp)"}
                </p>
                {qrLiveBase64 || qrDataUrl ? (
                  <img
                    src={
                      qrLiveBase64
                        ? (qrLiveBase64.startsWith("data:") ? qrLiveBase64 : `data:image/png;base64,${qrLiveBase64}`)
                        : qrDataUrl
                    }
                    alt="QR Code conexão WhatsApp"
                    className="mx-auto h-44 w-44 rounded-xl border-4 border-white bg-white shadow-md"
                  />
                ) : (
                  <div className="mx-auto flex justify-center">
                    <QrCodeMatrix value={qrPayloadText} size={176} alt="QR Code conexão WhatsApp" />
                  </div>
                )}
                {data?.qrSession?.pairingCode && (
                  <p className="font-mono text-xs font-extrabold text-indigo-700">
                    Código de Pareamento: {data.qrSession.pairingCode}
                  </p>
                )}
                <p className="mx-auto max-w-xs text-[11px] text-slate-600">
                  {data?.bridgeConfig?.isConfigured || qrLiveBase64 ? (
                    <>
                      No celular: <strong>WhatsApp → Dispositivos Conectados → Conectar Dispositivo</strong> e aponte a câmera. Depois confirme abaixo:
                    </>
                  ) : (
                    <>
                      Este QR abre o link direto do WhatsApp para testes. Para parear em <strong>Dispositivos Conectados</strong>, configure uma Bridge acima e gere o QR novamente.
                    </>
                  )}
                </p>
                <div className="flex flex-wrap justify-center gap-2">
                  <button
                    type="button"
                    disabled={qrBusy}
                    onClick={() => void handleConfirmQrPairing()}
                    className="inline-flex items-center gap-1 rounded-xl bg-emerald-600 px-3.5 py-2 text-xs font-extrabold text-white hover:bg-emerald-700 disabled:opacity-50"
                  >
                    <Check className="h-3.5 w-3.5" /> Confirmar Conexão QR
                  </button>
                  <button
                    type="button"
                    disabled={qrBusy}
                    onClick={() => void handleGenerateQrCode()}
                    className="inline-flex items-center gap-1 rounded-xl border border-slate-300 bg-white px-3 py-2 text-xs font-bold text-slate-700 hover:bg-slate-100"
                  >
                    <RefreshCw className="h-3.5 w-3.5" /> Novo QR Code
                  </button>
                  <button
                    type="button"
                    onClick={() => setQrModeOpen(false)}
                    className="rounded-xl border border-slate-200 px-3 py-2 text-xs font-semibold text-slate-500 hover:bg-white"
                  >
                    Fechar
                  </button>
                </div>
              </div>
            ) : data?.channel?.isActive ? (
              <div className="space-y-3">
                <MessageCircle className="mx-auto h-10 w-10 text-emerald-600" />
                <p className="text-sm font-extrabold text-emerald-700">WhatsApp Conectado via QR Code!</p>
                {data.qrSession?.pairingCode && (
                  <p className="font-mono text-[11px] text-slate-500">Pareamento ativo: {data.qrSession.pairingCode}</p>
                )}
                <div className="flex flex-wrap justify-center gap-2 pt-1">
                  <button
                    type="button"
                    disabled={qrBusy}
                    onClick={() => void handleGenerateQrCode()}
                    className="inline-flex items-center gap-1 rounded-xl border border-slate-300 bg-white px-3 py-2 text-xs font-bold text-slate-700 hover:bg-slate-100"
                  >
                    <RefreshCw className="h-3.5 w-3.5" /> Gerar Novo QR Code
                  </button>
                  <button
                    type="button"
                    onClick={() => void updateChannel(false)}
                    className="inline-flex items-center gap-1 rounded-xl bg-rose-600 px-3.5 py-2 text-xs font-bold text-white hover:bg-rose-700"
                  >
                    <Power className="h-3.5 w-3.5" /> Desconectar
                  </button>
                </div>
              </div>
            ) : (
              <div className="space-y-2">
                <QrCode className="mx-auto h-12 w-12 text-slate-400" />
                <p className="text-xs font-semibold text-slate-600">
                  Canal desconectado. Clique em <strong>Conectar via QR Code</strong> acima para parear o aparelho.
                </p>
              </div>
            )}
          </div>
        </div>

        <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h3 className="flex items-center gap-2 text-sm font-extrabold text-slate-900">
              <Sparkles className="h-4 w-4 text-violet-600" /> Cérebro com Inteligência Artificial
            </h3>
            <div className="flex flex-wrap items-center gap-2">
              <button
                type="button"
                disabled={syncingCatalog}
                onClick={() => void handleSyncCatalogToBot()}
                className="inline-flex items-center gap-1 rounded-lg border border-sky-200 bg-sky-50 px-2.5 py-1 text-[11px] font-extrabold text-sky-800 hover:bg-sky-100 disabled:opacity-50"
              >
                <RefreshCw className={`h-3.5 w-3.5 ${syncingCatalog ? "animate-spin" : ""}`} />
                {syncingCatalog ? "Atualizando..." : "Atualizar Cardápio"}
              </button>
              <button
                type="button"
                onClick={() => trainingSectionRef.current?.scrollIntoView({ behavior: "smooth", block: "start" })}
                className="inline-flex items-center gap-1 rounded-lg bg-violet-100 px-2.5 py-1 text-[11px] font-extrabold text-violet-800 hover:bg-violet-200"
              >
                <Brain className="h-3.5 w-3.5" /> Treinar Meu Bot ↓
              </button>
              <label className="flex items-center gap-2 text-xs font-extrabold text-slate-700">
                <input
                  type="checkbox"
                  checked={aiEnabled}
                  onChange={(e) => {
                    setAiEnabled(e.target.checked);
                    void updateChannel(data?.channel?.isActive ?? true, e.target.checked);
                  }}
                />
                IA Ativa
              </label>
            </div>
          </div>

          <ul className="mt-3 space-y-1.5 rounded-xl bg-slate-50 p-3.5 text-xs text-slate-700">
            <li>• <strong>Catálogo em Tempo Real:</strong> lê categorias, produtos, variações e adicionais ao vivo.</li>
            <li>• <strong>Ortografia Inteligente:</strong> entende erros de digitação, abreviações e falta de acento naturalmente.</li>
            <li>• <strong>Moderação Neutra (Zero Debate):</strong> responde com educação e firmeza a palavrões, política, racismo ou homofobia sem discutir.</li>
            <li>• <strong>Rastreio &amp; Vendas:</strong> acompanha pedidos pelo telefone, envia link clicável e auxilia pedidos pelo Zap.</li>
          </ul>

          <div className="mt-3">
            <label className="text-[11px] font-bold text-slate-600">
              Chave API IA (Google Gemini <code>AIza...</code> / <code>AQ....</code> ou ChatGPT OpenAI <code>sk-...</code>)
              {data?.geminiApiKeyMasked
                ? ` • Chave Loja: ${data.geminiApiKeyMasked}`
                : data?.hasGlobalAiKey
                  ? " • Chave Global da Plataforma Ativa"
                  : " • Opcional (Motor Local Cardápio Completo ativo)"}
            </label>
            <div className="mt-1 flex gap-2">
              <input
                type="password"
                autoComplete="off"
                value={geminiKey}
                onChange={(e) => setGeminiKey(e.target.value)}
                placeholder="Cole AIza... / AQ.... (Gemini) ou sk-... (OpenAI)"
                className="flex-1 rounded-xl border border-slate-200 px-3 py-2 text-xs"
              />
              <button
                type="button"
                onClick={() => void updateChannel(data?.channel?.isActive ?? true)}
                className="rounded-xl bg-emerald-600 px-3.5 py-2 text-xs font-bold text-white hover:bg-emerald-700"
              >
                Salvar Chave
              </button>
              {data?.geminiApiKeyMasked && (
                <button
                  type="button"
                  onClick={() => void updateChannel(data?.channel?.isActive ?? true, aiEnabled, true)}
                  className="rounded-xl border border-rose-200 bg-rose-50 px-3 py-2 text-xs font-bold text-rose-700 hover:bg-rose-100"
                >
                  Usar Global
                </button>
              )}
            </div>
          </div>

          <form onSubmit={sendTest} className="mt-4 border-t border-slate-100 pt-3">
            <p className="mb-1.5 text-[11px] font-extrabold text-slate-700">⚡ Enviar Mensagem de Teste</p>
            <div className="flex flex-wrap gap-2">
              <input
                value={testPhone}
                onChange={(e) => setTestPhone(e.target.value)}
                placeholder="DDD + Telefone"
                className="w-36 rounded-xl border border-slate-200 px-2.5 py-1.5 text-xs font-mono"
              />
              <input
                value={testMsg}
                onChange={(e) => setTestMsg(e.target.value)}
                className="flex-1 rounded-xl border border-slate-200 px-2.5 py-1.5 text-xs"
              />
              <button
                type="submit"
                className="rounded-xl border border-slate-300 bg-slate-900 px-3 py-1.5 text-xs font-bold text-white"
              >
                Enviar
              </button>
            </div>
            {testFeedback && <p className="mt-1.5 text-[11px] font-semibold text-emerald-700">{testFeedback}</p>}
          </form>
        </div>
      </div>

      {/* Treinar Meu Bot & Base de Conhecimento */}
      <div ref={trainingSectionRef} className="rounded-2xl border-2 border-violet-200 bg-white p-5 shadow-sm space-y-5">
        <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-100 pb-3">
          <div>
            <h3 className="flex items-center gap-2 text-sm font-extrabold text-violet-950">
              <Brain className="h-5 w-5 text-violet-600" /> Treinar Meu Bot &amp; Base de Conhecimento ({botFaqs.length} regras)
            </h3>
            <p className="text-xs text-slate-500">
              Ensine o tom de atendimento, regras da loja (frete, PIX, alergênicos) e respostas automáticas por palavra-chave usadas no Chat e WhatsApp.
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              disabled={syncingCatalog}
              onClick={() => void handleSyncCatalogToBot()}
              className="inline-flex items-center gap-1 rounded-xl border border-sky-300 bg-sky-50 px-3 py-1.5 text-xs font-extrabold text-sky-900 hover:bg-sky-100 disabled:opacity-50"
            >
              <RefreshCw className={`h-3.5 w-3.5 ${syncingCatalog ? "animate-spin" : ""}`} />
              {syncingCatalog ? "Atualizando..." : "Atualizar Cardápio na IA"}
            </button>
            <span className="rounded-xl border border-violet-200 bg-violet-50/70 px-3 py-1.5 text-xs font-extrabold text-violet-900">
              Segmento: {SEGMENT_LABELS[(data?.segmentCode || presetSegment || "").toLowerCase()] || "Personalizado"}
            </span>
            <button
              type="button"
              disabled={applyingPreset}
              onClick={() => void handleApplyCategoryPreset()}
              className="rounded-xl border border-violet-300 bg-violet-50 px-3 py-1.5 text-xs font-bold text-violet-800 hover:bg-violet-100 disabled:opacity-50"
            >
              {applyingPreset
                ? "Aplicando..."
                : `Aplicar Treinamento Base (${SEGMENT_LABELS[(data?.segmentCode || presetSegment || "").toLowerCase()] || "da Loja"})`}
            </button>
            <button
              type="button"
              disabled={savingTraining}
              onClick={() => void handleSaveBotTraining()}
              className="rounded-xl bg-violet-700 px-4 py-1.5 text-xs font-extrabold text-white shadow-sm hover:bg-violet-800 disabled:opacity-50"
            >
              {savingTraining ? "Salvando..." : "Salvar Treinamento do Bot"}
            </button>
          </div>
        </div>

        {(data?.publicMenuUrl || data?.storeSlug) && (
          <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-emerald-200 bg-emerald-50/70 px-3.5 py-2.5 text-xs">
            <div className="min-w-0 flex-1">
              <p className="font-extrabold text-emerald-900">🔗 Link Oficial do Cardápio Digital (usado automaticamente pelo Bot nas respostas):</p>
              <p className="truncate font-mono text-[11px] font-bold text-emerald-800">
                {data?.publicMenuUrl || `${typeof window !== "undefined" ? window.location.origin : ""}/loja/${data?.storeSlug}`}
              </p>
            </div>
            <button
              type="button"
              onClick={() => {
                const link = data?.publicMenuUrl || `${window.location.origin}/loja/${data?.storeSlug}`;
                void navigator.clipboard?.writeText(link);
                onNotify("Link do cardápio digital copiado!");
              }}
              className="inline-flex items-center gap-1 rounded-lg border border-emerald-300 bg-white px-2.5 py-1 text-[11px] font-bold text-emerald-800 hover:bg-emerald-100"
            >
              <Copy className="h-3.5 w-3.5" /> Copiar Link
            </button>
          </div>
        )}

        {data?.catalogSync && (
          <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-sky-200 bg-sky-50/70 px-3.5 py-2 text-xs text-sky-950">
            <div>
              <strong>📦 Cardápio ativo lido pelo Bot:</strong>{" "}
              {data.catalogSync.categoriesCount} categoria(s) • {data.catalogSync.productsCount} produto(s) • {data.catalogSync.modifierGroupsCount} grupo(s) de adicionais
              {data.catalogSync.categoryNames?.length > 0 && (
                <span className="ml-1 text-[11px] text-sky-800">
                  ({data.catalogSync.categoryNames.slice(0, 6).join(", ")}
                  {data.catalogSync.categoryNames.length > 6 ? "..." : ""})
                </span>
              )}
            </div>
            {data.catalogSync.lastSyncedAtUtc && (
              <span className="font-mono text-[10px] font-bold text-sky-700">
                Sincronizado em {new Date(data.catalogSync.lastSyncedAtUtc).toLocaleString("pt-BR")}
              </span>
            )}
          </div>
        )}

        <div className="grid gap-5 lg:grid-cols-2">
          <div className="space-y-3 text-xs">
            <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
              <label className="block font-bold text-slate-700">
                Nome do Atendente (Padrão: Gustavo)
                <input
                  value={botAttendantName}
                  onChange={(e) => setBotAttendantName(e.target.value)}
                  placeholder="Ex: Gustavo"
                  data-testid="bot-attendant-name-input"
                  className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2"
                />
              </label>
              <label className="block font-bold text-slate-700">
                Cargo / Atuação como Funcionário
                <select
                  value={botRoleTitle}
                  onChange={(e) => setBotRoleTitle(e.target.value)}
                  className="mt-1 w-full rounded-xl border border-slate-200 bg-white px-3 py-2"
                >
                  <option value="Atendente Virtual">Atendente Virtual</option>
                  <option value="Vendedor / Consultor de Cardápio">Vendedor / Consultor</option>
                  <option value="Garçom Digital">Garçom Digital</option>
                  <option value="Atendente Balcão & Delivery">Balcão & Delivery</option>
                </select>
              </label>
              <label className="block font-bold text-slate-700">
                Tom / Personalidade do Bot
                <select
                  value={botPersona}
                  onChange={(e) => setBotPersona(e.target.value)}
                  className="mt-1 w-full rounded-xl border border-slate-200 bg-white px-3 py-2"
                >
                  <option value="Amigável e Acolhedor">Amigável e Acolhedor</option>
                  <option value="Rápido e Direto">Rápido e Direto</option>
                  <option value="Vendedor / Sugestivo">Vendedor / Sugestivo</option>
                  <option value="Formal">Formal</option>
                </select>
              </label>
              <label className="block font-bold text-slate-700">
                Saudação / Abertura do Bot
                <input
                  value={botGreeting}
                  onChange={(e) => setBotGreeting(e.target.value)}
                  placeholder={`Ex: Seja bem-vindo(a) à ${storeTradeName}!`}
                  className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2"
                />
              </label>
            </div>

            <label className="block font-bold text-slate-700">
              Instruções de Atuação como Funcionário (O que perguntar, sugerir e como conduzir vendas)
              <input
                value={botDirectives}
                onChange={(e) => setBotDirectives(e.target.value)}
                placeholder="Ex: Pergunte sempre o tamanho, ofereça Nutella ou Morango extra e confirme pagamento PIX ou Cartão."
                className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2"
              />
            </label>

            <label className="block font-bold text-slate-700">
              Conhecimento Geral da Loja (Regras, Taxas, Bairros, Diferenciais)
              <textarea
                rows={3}
                value={botNotes}
                onChange={(e) => setBotNotes(e.target.value)}
                placeholder="Ex: Nosso açaí é 100% artesanal sem xarope de guaraná. Entregas de seg a dom das 11h às 23h. Pedidos acima de R$ 60 têm entrega grátis!"
                className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2"
              />
            </label>

            {/* Simulador ao Vivo */}
            <form onSubmit={handleSimulateBotTraining} className="rounded-xl border border-slate-200 bg-slate-50 p-3.5 space-y-2.5">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <p className="text-[11px] font-extrabold uppercase tracking-wide text-slate-700">
                  🧪 Simulador: Teste como o Bot Responde Agora
                </p>
                {simHistory.length > 0 && (
                  <button
                    type="button"
                    onClick={handleResetBotSimulation}
                    className="rounded-lg border border-slate-300 bg-white px-2.5 py-1 text-[11px] font-bold text-slate-700 hover:bg-slate-100"
                  >
                    Nova conversa
                  </button>
                )}
              </div>
              {simHistory.length > 0 && (
                <div className="max-h-72 space-y-2 overflow-y-auto rounded-xl border border-slate-200 bg-white p-2.5">
                  {simHistory.map((item, idx) => (
                    <div
                      key={`${item.role}-${idx}`}
                      className={`rounded-xl px-3 py-2 text-xs ${
                        item.role === "cliente"
                          ? "ml-8 bg-slate-100 text-slate-800"
                          : "mr-4 border border-emerald-200 bg-emerald-50/70 text-slate-900"
                      }`}
                    >
                      <div className="mb-1 flex flex-wrap items-center gap-1.5">
                        <span className="text-[10px] font-extrabold uppercase text-slate-600">
                          {item.role === "cliente" ? "Cliente" : "Bot"}
                        </span>
                        {item.engine && (
                          <span className="rounded-full bg-sky-100 px-2 py-0.5 text-[10px] font-bold text-sky-800">
                            {item.engine}
                          </span>
                        )}
                      </div>
                      <p className="whitespace-pre-line">{item.text}</p>
                      {item.imageUrls && item.imageUrls.length > 0 && (
                        <div className="mt-2 flex flex-wrap gap-2">
                          {item.imageUrls.map((imgUrl, imgIdx) => {
                            const src = resolveMediaUrl(imgUrl);
                            if (!src) return null;
                            return (
                              <img
                                key={`${src}-${imgIdx}`}
                                src={src}
                                alt="Cartão visual do menu WhatsApp"
                                className="max-h-56 rounded-xl border border-slate-200 object-contain shadow-sm"
                              />
                            );
                          })}
                        </div>
                      )}
                    </div>
                  ))}
                </div>
              )}
              <div className="flex gap-2">
                <input
                  value={simQuestion}
                  onChange={(e) => setSimQuestion(e.target.value)}
                  placeholder="Digite uma mensagem como cliente..."
                  className="flex-1 rounded-xl border border-slate-300 bg-white px-3 py-1.5 text-xs"
                />
                <button
                  type="submit"
                  disabled={simulatingBot}
                  className="rounded-xl bg-slate-900 px-3.5 py-1.5 text-xs font-bold text-white hover:bg-slate-800 disabled:opacity-50"
                >
                  {simulatingBot ? "Testando..." : "Enviar"}
                </button>
              </div>
              {simResult && simHistory.length === 0 && (
                <div className="rounded-xl border border-emerald-200 bg-white p-3 text-xs text-slate-800">
                  <div className="mb-1 flex flex-wrap items-center gap-1.5">
                    <span className="rounded-full bg-emerald-100 px-2 py-0.5 text-[10px] font-extrabold text-emerald-800">
                      Resposta do Bot
                    </span>
                    {simResult.aiEngineLabel && (
                      <span className="rounded-full bg-sky-100 px-2 py-0.5 text-[10px] font-bold text-sky-800">
                        {simResult.aiEngineLabel}
                      </span>
                    )}
                    {simResult.matchedFaqTitle && (
                      <span className="rounded-full bg-violet-100 px-2 py-0.5 text-[10px] font-bold text-violet-800">
                        FAQ ativada: {simResult.matchedFaqTitle}
                      </span>
                    )}
                  </div>
                  <p className="whitespace-pre-line">{simResult.replyText}</p>
                  {simResult.imageUrls && simResult.imageUrls.length > 0 && (
                    <div className="mt-2.5 flex flex-wrap gap-2">
                      {simResult.imageUrls.map((imgUrl, idx) => {
                        const src = resolveMediaUrl(imgUrl);
                        if (!src) return null;
                        return (
                          <img
                            key={`${src}-${idx}`}
                            src={src}
                            alt="Cartão visual do menu WhatsApp"
                            className="max-h-80 rounded-xl border border-slate-200 object-contain shadow-sm"
                          />
                        );
                      })}
                    </div>
                  )}
                </div>
              )}
            </form>
          </div>

          <div className="space-y-3 text-xs">
            <div className="rounded-xl border border-slate-200 bg-slate-50 p-3.5 space-y-2">
              <p className="font-extrabold text-slate-900">Adicionar Nova Resposta Treinada (FAQ)</p>
              <div className="grid gap-2 sm:grid-cols-2">
                <input
                  value={newFaqTitle}
                  onChange={(e) => setNewFaqTitle(e.target.value)}
                  placeholder="Assunto (ex: Açaí Zero Açúcar)"
                  className="rounded-xl border border-slate-300 bg-white px-3 py-1.5"
                />
                <input
                  value={newFaqKeywords}
                  onChange={(e) => setNewFaqKeywords(e.target.value)}
                  placeholder="Palavras-chave (ex: zero, diet, acucar)"
                  className="rounded-xl border border-slate-300 bg-white px-3 py-1.5"
                />
              </div>
              <textarea
                rows={2}
                value={newFaqAnswer}
                onChange={(e) => setNewFaqAnswer(e.target.value)}
                placeholder="Resposta que o bot deve dar quando o cliente perguntar sobre isso..."
                className="w-full rounded-xl border border-slate-300 bg-white px-3 py-1.5"
              />
              <button
                type="button"
                onClick={() => {
                  if (!newFaqTitle.trim() || !newFaqAnswer.trim()) {
                    onNotify("Preencha o assunto e a resposta para treinar a regra.");
                    return;
                  }
                  const updated = [
                    ...botFaqs,
                    {
                      id: crypto.randomUUID(),
                      questionTitle: newFaqTitle.trim(),
                      keywordsCsv: newFaqKeywords.trim() || newFaqTitle.trim(),
                      answerText: newFaqAnswer.trim(),
                      isActive: true
                    }
                  ];
                  setBotFaqs(updated);
                  setNewFaqTitle("");
                  setNewFaqKeywords("");
                  setNewFaqAnswer("");
                  void handleSaveBotTraining(updated);
                }}
                className="inline-flex items-center gap-1 rounded-xl bg-emerald-600 px-3.5 py-2 text-xs font-extrabold text-white hover:bg-emerald-700"
              >
                <Plus className="h-3.5 w-3.5" /> Adicionar e Salvar Regra
              </button>
            </div>

            <div className="max-h-56 space-y-2 overflow-y-auto">
              {botFaqs.length === 0 ? (
                <p className="rounded-xl border border-dashed border-slate-200 p-4 text-center text-slate-400">
                  Nenhuma FAQ treinada ainda. Adicione regras acima ou clique em &quot;Aplicar Treinamento Base da Categoria&quot;.
                </p>
              ) : (
                botFaqs.map((f) => (
                  <div key={f.id} className="rounded-xl border border-slate-200 bg-white p-3">
                    <div className="flex items-start justify-between gap-2">
                      <div>
                        <p className="font-extrabold text-slate-900">{f.questionTitle}</p>
                        <p className="text-[10px] font-semibold text-violet-700">Gatilhos: {f.keywordsCsv}</p>
                        <p className="mt-1 text-slate-700">{f.answerText}</p>
                      </div>
                      <button
                        type="button"
                        onClick={() => {
                          const updated = botFaqs.filter((x) => x.id !== f.id);
                          setBotFaqs(updated);
                          void handleSaveBotTraining(updated);
                        }}
                        aria-label={`Remover regra ${f.questionTitle}`}
                        className="rounded-lg p-1 text-rose-600 hover:bg-rose-50"
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </button>
                    </div>
                  </div>
                ))
              )}
            </div>
          </div>
        </div>
      </div>

      <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
        <p className="mb-3 text-xs font-extrabold uppercase tracking-wide text-slate-500">Desempenho do Atendimento Automático</p>
        <div className="grid grid-cols-2 gap-3 sm:grid-cols-4 lg:grid-cols-8">
          {[
            { label: "Msg. Recebidas", value: m?.messagesReceived ?? 0 },
            { label: "Respostas IA", value: m?.aiReplies ?? 0 },
            { label: "Msg. Enviadas", value: m?.messagesSent ?? 0 },
            { label: "Transbordos", value: m?.humanHandoffs ?? 0 },
            { label: "Filtro Ofensas", value: m?.profanityBlocked ?? 0 },
            { label: "Retornos Menu", value: m?.menuReturns ?? 0 },
            { label: "Clientes Base", value: m?.customersInBase ?? 0 },
            { label: "Descadastros", value: m?.optOuts ?? 0 }
          ].map((k) => (
            <div key={k.label} className="rounded-xl border border-slate-200 bg-slate-50 p-3 text-center">
              <p className="text-[11px] font-semibold text-slate-500">{k.label}</p>
              <p className="mt-1 font-mono text-xl font-extrabold text-slate-900">{k.value}</p>
            </div>
          ))}
        </div>
      </div>

      <div className="grid gap-6 lg:grid-cols-2">
        <div className="rounded-2xl border border-amber-200 bg-white p-5 shadow-sm space-y-3">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h3 className="text-sm font-extrabold text-amber-800">⏰ Programação Automática Semanal</h3>
            <label className="flex items-center gap-2 text-xs font-bold text-slate-700">
              <input type="checkbox" checked={schedEnabled} onChange={(e) => setSchedEnabled(e.target.checked)} />
              Ativar Disparo Automático Semanal
            </label>
          </div>
          <div className="grid grid-cols-2 gap-2 text-xs">
            <label className="font-bold text-slate-700">
              Dia da Semana
              <select value={schedDay} onChange={(e) => setSchedDay(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2">
                {["Domingo", "Segunda-feira", "Terça-feira", "Quarta-feira", "Quinta-feira", "Sexta-feira", "Sábado"].map((d) => (
                  <option key={d} value={d}>{d}</option>
                ))}
              </select>
            </label>
            <label className="font-bold text-slate-700">
              Horário
              <input type="time" value={schedHour} onChange={(e) => setSchedHour(e.target.value)} className="mt-1 w-full rounded-xl border border-slate-200 px-3 py-2 font-mono" />
            </label>
          </div>
          <button
            type="button"
            onClick={async () => {
              const r = await apiFetch("/api/v1/whatsapp/weekly-schedule", { method: "PUT", body: JSON.stringify({ enabled: schedEnabled, dayOfWeek: schedDay, time: schedHour }) }, token);
              if (r.ok) {
                onNotify("Programação semanal salva com sucesso!");
                await load();
              }
            }}
            className="w-full rounded-xl bg-emerald-600 py-2 text-xs font-extrabold text-white hover:bg-emerald-700"
          >
            Salvar Programação
          </button>
        </div>

        <form onSubmit={createCampaign} className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
          <h3 className="flex items-center gap-2 text-sm font-extrabold text-slate-900">
            <Megaphone className="h-4 w-4 text-rose-600" /> Criador de Ofertas & Reengajamento LGPD
          </h3>
          <p className="mt-1 text-xs text-slate-500">
            Dispara somente para clientes que já interagiram com a loja, com opção de descadastro automático (&quot;sair&quot;).
          </p>
          <div className="mt-3 space-y-2">
            <input
              value={campTitle}
              onChange={(e) => setCampTitle(e.target.value)}
              placeholder="Produto / Título da oferta"
              className="w-full rounded-xl border border-slate-200 px-3 py-2 text-xs font-bold"
            />
            <textarea
              value={campText}
              onChange={(e) => setCampText(e.target.value)}
              rows={2}
              className="w-full rounded-xl border border-slate-200 px-3 py-2 text-xs"
            />
            <button
              type="submit"
              style={{ backgroundColor: "var(--store-primary)" }}
              className="w-full rounded-xl px-4 py-2 text-xs font-bold text-white hover:opacity-90"
            >
              Disparar / Registrar Campanha ({m?.customersInBase ?? 0})
            </button>
          </div>
        </form>
      </div>

      {/* Ouvidoria WhatsApp */}
      {(() => {
        const allFbs = data?.feedbacks || [];
        const qFb = fbSearch.trim().toLowerCase();
        const filteredFbs = allFbs.filter((fb) => {
          const status = fb.status || "Pending";
          if (fbStatusFilter === "unresolved" && status === "Resolved") return false;
          if (fbStatusFilter === "Analyzing" && status !== "Analyzing") return false;
          if (fbStatusFilter === "Resolved" && status !== "Resolved") return false;
          if (!qFb) return true;
          return (
            fb.customerPhone.toLowerCase().includes(qFb) ||
            (fb.customerName || "").toLowerCase().includes(qFb) ||
            fb.messageText.toLowerCase().includes(qFb)
          );
        });
        const PAGE_SIZE = 5;
        const totalPages = Math.max(1, Math.ceil(filteredFbs.length / PAGE_SIZE));
        const currentPage = Math.min(fbPage, totalPages);
        const pageItems = filteredFbs.slice((currentPage - 1) * PAGE_SIZE, currentPage * PAGE_SIZE);
        const unresolvedCount = allFbs.filter((f) => (f.status || "Pending") !== "Resolved").length;

        return (
          <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm space-y-4">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div>
                <h3 className="text-sm font-extrabold text-slate-900">
                  📋 Ouvidoria WhatsApp & Chat: Sugestões & Reclamações ({filteredFbs.length} exibidas • {unresolvedCount} não resolvidas)
                </h3>
                <p className="text-[11px] text-slate-500">
                  Avise o cliente que está em análise (envia mensagem no chat), marque como resolvida ou exclua o registro.
                </p>
              </div>
              <div className="flex flex-wrap items-center gap-2">
                <div className="relative">
                  <Search className="pointer-events-none absolute left-2.5 top-2 h-3.5 w-3.5 text-slate-400" />
                  <input
                    value={fbSearch}
                    onChange={(e) => {
                      setFbSearch(e.target.value);
                      setFbPage(1);
                    }}
                    placeholder="Buscar telefone ou texto..."
                    className="rounded-xl border border-slate-200 bg-slate-50 pl-8 pr-3 py-1.5 text-xs outline-none focus:border-slate-400 focus:bg-white"
                  />
                </div>
                <select
                  value={fbStatusFilter}
                  onChange={(e) => {
                    setFbStatusFilter(e.target.value as "all" | "unresolved" | "Analyzing" | "Resolved");
                    setFbPage(1);
                  }}
                  aria-label="Filtrar ocorrências por status"
                  className="rounded-xl border border-slate-200 bg-white px-3 py-1.5 text-xs font-bold text-slate-700"
                >
                  <option value="all">Todos os Status ({allFbs.length})</option>
                  <option value="unresolved">Não Resolvidos ({unresolvedCount})</option>
                  <option value="Analyzing">Em Análise ({allFbs.filter((f) => f.status === "Analyzing").length})</option>
                  <option value="Resolved">Resolvidos ({allFbs.filter((f) => f.status === "Resolved").length})</option>
                </select>
              </div>
            </div>

            {pageItems.length === 0 ? (
              <p className="rounded-xl border border-dashed border-slate-200 p-4 text-center text-xs text-slate-400">
                Nenhuma sugestão ou reclamação encontrada com este filtro.
              </p>
            ) : (
              <div className="space-y-2.5">
                {pageItems.map((fb) => {
                  const st = fb.status || "Pending";
                  const isResolved = st === "Resolved";
                  const isAnalyzing = st === "Analyzing";
                  return (
                    <div
                      key={fb.id}
                      className={`flex flex-wrap items-center justify-between gap-3 rounded-xl border px-3.5 py-2.5 text-xs ${
                        isResolved
                          ? "border-emerald-200 bg-emerald-50/50"
                          : isAnalyzing
                            ? "border-amber-200 bg-amber-50/70"
                            : "border-rose-200 bg-rose-50/70"
                      }`}
                    >
                      <div className="min-w-0 flex-1">
                        <div className="flex flex-wrap items-center gap-1.5">
                          <span
                            className={`rounded px-2 py-0.5 text-[10px] font-bold text-white ${
                              isResolved ? "bg-emerald-600" : isAnalyzing ? "bg-amber-600" : "bg-rose-600"
                            }`}
                          >
                            {isResolved ? "Resolvido" : isAnalyzing ? "Em Análise" : "Não Resolvido"}
                          </span>
                          <strong className="font-mono text-slate-900">{fb.customerPhone}</strong>
                          {fb.customerName && <span className="text-slate-600">• {fb.customerName}</span>}
                          <span className="text-[10px] text-slate-400">
                            {new Date(fb.createdAtUtc).toLocaleString("pt-BR")}
                          </span>
                        </div>
                        <p className="mt-1 text-slate-800">&quot;{fb.messageText}&quot;</p>
                      </div>

                      <div className="flex flex-wrap items-center gap-1.5">
                        {!isResolved && (
                          <button
                            type="button"
                            onClick={async () => {
                              const r = await apiFetch(`/api/v1/whatsapp/feedbacks/${fb.id}/analyze`, { method: "POST" }, token);
                              if (r.ok) {
                                onNotify("Cliente avisado no chat que a ocorrência está em análise!");
                                await load();
                              } else onNotify(r.errorMessage || "Erro ao avisar cliente.");
                            }}
                            className="inline-flex items-center gap-1 rounded-lg border border-amber-300 bg-amber-100 px-2.5 py-1.5 font-bold text-amber-900 hover:bg-amber-200"
                          >
                            <Clock3 className="h-3.5 w-3.5" /> Avisar: Em Análise
                          </button>
                        )}
                        {!isResolved && (
                          <button
                            type="button"
                            onClick={async () => {
                              const r = await apiFetch(`/api/v1/whatsapp/feedbacks/${fb.id}/resolve`, { method: "POST" }, token);
                              if (r.ok) {
                                onNotify("Ocorrência marcada como resolvida.");
                                await load();
                              } else onNotify(r.errorMessage || "Erro ao resolver ocorrência.");
                            }}
                            className="inline-flex items-center gap-1 rounded-lg bg-emerald-600 px-2.5 py-1.5 font-bold text-white hover:bg-emerald-700"
                          >
                            <Check className="h-3.5 w-3.5" /> Resolver
                          </button>
                        )}
                        <button
                          type="button"
                          onClick={async () => {
                            const r = await apiFetch(`/api/v1/whatsapp/feedbacks/${fb.id}`, { method: "DELETE" }, token);
                            if (r.ok) {
                              onNotify("Registro da Ouvidoria excluído.");
                              await load();
                            } else onNotify(r.errorMessage || "Erro ao excluir ocorrência.");
                          }}
                          className="inline-flex items-center gap-1 rounded-lg border border-rose-300 bg-white px-2.5 py-1.5 font-bold text-rose-700 hover:bg-rose-100"
                        >
                          <Trash2 className="h-3.5 w-3.5" /> Excluir
                        </button>
                      </div>
                    </div>
                  );
                })}
              </div>
            )}

            {filteredFbs.length > PAGE_SIZE && (
              <div className="flex items-center justify-between border-t border-slate-100 pt-3 text-xs">
                <span className="text-slate-500">
                  Mostrando {(currentPage - 1) * PAGE_SIZE + 1}–{Math.min(currentPage * PAGE_SIZE, filteredFbs.length)} de {filteredFbs.length} ocorrências
                </span>
                <div className="flex items-center gap-2">
                  <button
                    type="button"
                    disabled={currentPage <= 1}
                    onClick={() => setFbPage((p) => Math.max(1, p - 1))}
                    className="rounded-lg border border-slate-200 px-3 py-1 font-bold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
                  >
                    Anterior
                  </button>
                  <span className="font-bold text-slate-700">
                    Página {currentPage} de {totalPages}
                  </span>
                  <button
                    type="button"
                    disabled={currentPage >= totalPages}
                    onClick={() => setFbPage((p) => Math.min(totalPages, p + 1))}
                    className="rounded-lg border border-slate-200 px-3 py-1 font-bold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
                  >
                    Próxima
                  </button>
                </div>
              </div>
            )}
          </div>
        );
      })()}

      {(data?.campaigns || []).length > 0 && (
        <div className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm">
          <h3 className="text-sm font-extrabold text-slate-900">Campanhas Registradas ({data?.campaigns.length ?? 0})</h3>
          <div className="mt-3 grid gap-2 sm:grid-cols-2">
            {data!.campaigns.map((c) => (
              <div key={c.id} className="rounded-xl border border-slate-100 bg-slate-50 p-3 text-xs">
                <div className="flex items-center justify-between font-bold text-slate-900">
                  <span>{c.title}</span>
                  <span className="rounded-full bg-emerald-100 px-2 py-0.5 text-[10px] text-emerald-800">{c.status}</span>
                </div>
                <p className="mt-1 text-slate-600">{c.messageText}</p>
                <p className="mt-1 text-[11px] text-slate-400">Alcance estimado: {c.audienceCount} clientes</p>
              </div>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}
