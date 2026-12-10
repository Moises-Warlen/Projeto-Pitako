import { API_BASE_URL, loadSession } from "./api";

export interface LocalAgentHealth {
  online: boolean;
  machineName?: string;
  storeTradeName?: string | null;
  cloudConnected?: boolean;
  lastCloudSyncUtc?: string | null;
  lastCloudError?: string | null;
  installedPrinters: string[];
  serialPorts: string[];
  jobsPrintedTotal?: number;
  jobsFailedTotal?: number;
}

export interface LocalScaleReading {
  connected: boolean;
  weightGrams?: number | null;
  isStable: boolean;
  connectionType: string;
  endpointOrPort: string;
  message: string;
}

export const DEFAULT_LOCAL_AGENT_PORT = 18450;
let cachedBridgeSecret: string | null = null;
let inflightSecretFetch: Promise<string | null> | null = null;

export function setLocalAgentBridgeSecret(secret?: string | null): void {
  cachedBridgeSecret = secret?.trim() || null;
}

export function clearLocalAgentBridgeSecret(): void {
  cachedBridgeSecret = null;
  inflightSecretFetch = null;
}

async function resolveLocalBridgeSecret(): Promise<string | null> {
  if (cachedBridgeSecret) return cachedBridgeSecret;
  if (typeof window === "undefined") return null;
  const session = loadSession();
  if (!session?.accessToken) return null;
  if (inflightSecretFetch) return inflightSecretFetch;

  inflightSecretFetch = (async () => {
    try {
      const res = await fetch(`${API_BASE_URL}/api/v1/printing/agent/status`, {
        method: "GET",
        credentials: "include",
        cache: "no-store",
        headers: { Authorization: `Bearer ${session.accessToken}` },
      });
      if (!res.ok) return null;
      const data = (await res.json()) as { localBridgeSecret?: string | null };
      if (data?.localBridgeSecret) {
        cachedBridgeSecret = data.localBridgeSecret.trim();
        return cachedBridgeSecret;
      }
      return null;
    } catch {
      return null;
    } finally {
      inflightSecretFetch = null;
    }
  })();

  return inflightSecretFetch;
}

export async function probeLocalAgent(port = DEFAULT_LOCAL_AGENT_PORT): Promise<LocalAgentHealth | null> {
  if (typeof window === "undefined") return null;
  const secret = await resolveLocalBridgeSecret();
  if (!secret) return null;

  const ctrl = new AbortController();
  const timer = window.setTimeout(() => ctrl.abort(), 900);
  try {
    const res = await fetch(`http://127.0.0.1:${port}/health`, {
      method: "GET",
      headers: { "X-Pitako-Local-Secret": secret },
      signal: ctrl.signal,
      cache: "no-store",
    });
    if (!res.ok) return null;
    return (await res.json()) as LocalAgentHealth;
  } catch {
    return null;
  } finally {
    window.clearTimeout(timer);
  }
}

export async function printViaLocalAgent(
  params: {
    connectionKind?: string | null;
    endpointOrPort?: string | null;
    escPosBase64?: string | null;
    plainText?: string | null;
    copies?: number;
    openDrawer?: boolean;
  },
  port = DEFAULT_LOCAL_AGENT_PORT
): Promise<{ printed: boolean; message: string }> {
  const secret = await resolveLocalBridgeSecret();
  if (!secret) {
    return { printed: false, message: "Agente Local não pareado (gere ou carregue o token em /admin)." };
  }

  const ctrl = new AbortController();
  const timer = window.setTimeout(() => ctrl.abort(), 3500);
  try {
    const res = await fetch(`http://127.0.0.1:${port}/print`, {
      method: "POST",
      headers: {
        "Content-Type": "application/json",
        "X-Pitako-Local-Secret": secret,
      },
      body: JSON.stringify(params),
      signal: ctrl.signal,
    });
    const data = (await res.json().catch(() => ({}))) as { printed?: boolean; message?: string };
    return {
      printed: Boolean(res.ok && data.printed),
      message: data.message || (res.ok ? "Impresso via Agente Local." : `Falha HTTP ${res.status}`),
    };
  } catch (err) {
    return {
      printed: false,
      message: err instanceof Error ? err.message : "Agente Local indisponível nesta máquina.",
    };
  } finally {
    window.clearTimeout(timer);
  }
}

export async function openCashDrawerViaLocalAgent(
  params?: {
    connectionKind?: string | null;
    endpointOrPort?: string | null;
  },
  port = DEFAULT_LOCAL_AGENT_PORT
): Promise<{ opened: boolean; message: string }> {
  if (typeof window === "undefined") {
    return { opened: false, message: "Indisponível fora do navegador." };
  }
  const secret = await resolveLocalBridgeSecret();
  if (!secret) {
    return { opened: false, message: "Agente Local não pareado (gere ou carregue o token em /admin)." };
  }

  const ctrl = new AbortController();
  const timer = window.setTimeout(() => ctrl.abort(), 3000);
  try {
    const res = await fetch(`http://127.0.0.1:${port}/drawer/open`, {
      method: "POST",
      headers: {
        "Content-Type": "application/json",
        "X-Pitako-Local-Secret": secret,
      },
      body: JSON.stringify(params ?? {}),
      signal: ctrl.signal,
    });
    const data = (await res.json().catch(() => ({}))) as { opened?: boolean; message?: string };
    return {
      opened: Boolean(res.ok && data.opened),
      message: data.message || (res.ok ? "Gaveta acionada via Agente Local." : `Falha HTTP ${res.status}`),
    };
  } catch (err) {
    return {
      opened: false,
      message: err instanceof Error ? err.message : "Agente Local indisponível nesta máquina.",
    };
  } finally {
    window.clearTimeout(timer);
  }
}

export async function readScaleViaLocalAgent(
  params?: {
    connectionType?: string | null;
    endpointOrPort?: string | null;
    baudRate?: number;
  },
  port = DEFAULT_LOCAL_AGENT_PORT
): Promise<LocalScaleReading | null> {
  if (typeof window === "undefined") return null;
  const secret = await resolveLocalBridgeSecret();
  if (!secret) return null;

  const ctrl = new AbortController();
  const timer = window.setTimeout(() => ctrl.abort(), 2500);
  try {
    const qs = new URLSearchParams();
    if (params?.connectionType) qs.set("connectionType", params.connectionType);
    if (params?.endpointOrPort) qs.set("endpointOrPort", params.endpointOrPort);
    if (params?.baudRate) qs.set("baudRate", String(params.baudRate));
    const q = qs.toString();
    const res = await fetch(`http://127.0.0.1:${port}/scale/weight${q ? `?${q}` : ""}`, {
      method: "GET",
      headers: { "X-Pitako-Local-Secret": secret },
      signal: ctrl.signal,
      cache: "no-store",
    });
    if (!res.ok) return null;
    return (await res.json()) as LocalScaleReading;
  } catch {
    return null;
  } finally {
    window.clearTimeout(timer);
  }
}

export function downloadTextFile(filename: string, content: string, mime = "text/plain;charset=utf-8"): void {
  if (typeof window === "undefined") return;
  const blob = new Blob([content], { type: mime });
  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  a.href = url;
  a.download = filename;
  a.click();
  URL.revokeObjectURL(url);
}
