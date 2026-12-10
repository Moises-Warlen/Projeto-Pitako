export const API_BASE_URL =
  process.env.NEXT_PUBLIC_API_URL?.trim().replace(/[,;\s/]+$/g, "") || "http://localhost:5000";

export function toLocalDateInputValue(d: Date = new Date()): string {
  const y = d.getFullYear();
  const m = String(d.getMonth() + 1).padStart(2, "0");
  const day = String(d.getDate()).padStart(2, "0");
  return `${y}-${m}-${day}`;
}

export function resolveMediaUrl(url?: string | null): string | null {
  if (!url) return null;
  const trimmed = url.trim();
  if (!trimmed) return null;
  if (trimmed.startsWith("/api/")) return `${API_BASE_URL}${trimmed}`;
  if (trimmed.startsWith("/") && !trimmed.startsWith("//")) return trimmed;
  if (/^https?:\/\//i.test(trimmed)) return trimmed;
  if (/^data:image\/(?:png|jpeg|jpg|webp|gif|svg\+xml);base64,[a-z0-9+/=\s]+$/i.test(trimmed)) return trimmed;
  return null;
}

export async function compressImageFileToDataUrl(file: File, maxDim = 480, quality = 0.72): Promise<string> {
  const dataUrl = await new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result || ""));
    reader.onerror = () => reject(new Error("Falha ao ler arquivo selecionado."));
    reader.readAsDataURL(file);
  });

  if (file.type === "image/svg+xml" || dataUrl.length < 45_000) {
    return dataUrl;
  }

  return await new Promise<string>((resolve) => {
    const img = new window.Image();
    img.onload = () => {
      const ratio = Math.min(1, maxDim / Math.max(img.width || 1, img.height || 1));
      const w = Math.max(1, Math.round(img.width * ratio));
      const h = Math.max(1, Math.round(img.height * ratio));
      const canvas = document.createElement("canvas");
      canvas.width = w;
      canvas.height = h;
      const ctx = canvas.getContext("2d");
      if (!ctx) return resolve(dataUrl);
      ctx.drawImage(img, 0, 0, w, h);
      const webp = canvas.toDataURL("image/webp", quality);
      resolve(webp.startsWith("data:image/webp") ? webp : canvas.toDataURL("image/jpeg", quality));
    };
    img.onerror = () => resolve(dataUrl);
    img.src = dataUrl;
  });
}

export interface AuthSession {
  accessToken: string;
  refreshToken?: string;
  scope: "Saas" | "Establishment";
  tenantId?: string;
  storeSlug?: string;
  email: string;
}

const SESSION_KEY = "pitako_auth_session";
let inflightRefreshPromise: Promise<AuthSession | null> | null = null;
let inMemoryRefreshToken: string | null = null;

export function loadSession(): AuthSession | null {
  if (typeof window === "undefined") return null;
  try {
    const raw = window.localStorage.getItem(SESSION_KEY);
    return raw ? (JSON.parse(raw) as AuthSession) : null;
  } catch {
    return null;
  }
}

export function saveSession(session: AuthSession): void {
  if (typeof window === "undefined") return;
  if (session.refreshToken) {
    inMemoryRefreshToken = session.refreshToken;
  }
  const safeStored: AuthSession = {
    accessToken: session.accessToken,
    scope: session.scope,
    tenantId: session.tenantId,
    storeSlug: session.storeSlug,
    email: session.email
  };
  window.localStorage.setItem(SESSION_KEY, JSON.stringify(safeStored));
}

export function clearSession(): void {
  inMemoryRefreshToken = null;
  if (typeof window === "undefined") return;
  window.localStorage.removeItem(SESSION_KEY);
  void import("./localAgentBridge")
    .then((m) => m.clearLocalAgentBridgeSecret())
    .catch(() => {});
}

export async function refreshAuthSession(): Promise<AuthSession | null> {
  if (typeof window === "undefined") return null;
  if (inflightRefreshPromise) return inflightRefreshPromise;

  inflightRefreshPromise = (async () => {
    const current = loadSession();
    try {
      const res = await fetch(`${API_BASE_URL}/api/v1/auth/refresh`, {
        method: "POST",
        credentials: "include",
        cache: "no-store",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ refreshToken: inMemoryRefreshToken })
      });

      if (!res.ok) {
        if (res.status === 401 || res.status === 403) {
          clearSession();
        }
        return null;
      }

      const data = (await res.json()) as {
        accessToken?: string;
        refreshToken?: string;
        scope?: number | string;
        tenantId?: string | null;
      };

      if (!data?.accessToken) return null;

      if (data.refreshToken) {
        inMemoryRefreshToken = data.refreshToken;
      }

      const updated: AuthSession = {
        accessToken: data.accessToken,
        scope:
          current?.scope ||
          (data.scope === 1 || String(data.scope).toLowerCase() === "saas" ? "Saas" : "Establishment"),
        tenantId: data.tenantId ?? current?.tenantId,
        storeSlug: current?.storeSlug,
        email: current?.email || ""
      };
      saveSession(updated);
      return updated;
    } catch {
      return null;
    } finally {
      inflightRefreshPromise = null;
    }
  })();

  return inflightRefreshPromise;
}

export async function logoutSession(): Promise<void> {
  const current = loadSession();
  try {
    const headers: Record<string, string> = { "Content-Type": "application/json" };
    if (current?.accessToken) {
      headers.Authorization = `Bearer ${current.accessToken}`;
    }
    await fetch(`${API_BASE_URL}/api/v1/auth/logout`, {
      method: "POST",
      credentials: "include",
      cache: "no-store",
      headers,
      body: JSON.stringify({ refreshToken: inMemoryRefreshToken })
    });
  } catch {
    // Mesmo sem rede, limpa credenciais locais do navegador.
  } finally {
    clearSession();
  }
}

export async function apiFetch<T>(
  path: string,
  options: RequestInit = {},
  token?: string
): Promise<{ ok: boolean; status: number; data?: T; errorMessage?: string }> {
  const isLocalBackend = /^https?:\/\/(localhost|127\.0\.0\.1)(:\d+)?$/i.test(API_BASE_URL);
  const isLongBridgeCall = path.includes("/whatsapp/qr-session");
  const timeoutMs = isLongBridgeCall ? 80_000 : isLocalBackend ? 20_000 : 65_000;
  const controller = !options.signal ? new AbortController() : null;
  const timeoutId = controller ? setTimeout(() => controller.abort(), timeoutMs) : null;

  const isAuthBypassPath =
    path.startsWith("/api/v1/auth/login-") ||
    path.startsWith("/api/v1/auth/refresh") ||
    path.startsWith("/api/v1/auth/logout") ||
    path.startsWith("/api/v1/auth/password-");

  async function executeRequest(bearerToken?: string): Promise<Response> {
    const headers = new Headers(options.headers || {});
    if (!headers.has("Content-Type") && options.body && !(options.body instanceof FormData)) {
      headers.set("Content-Type", "application/json");
    }
    if (bearerToken) {
      headers.set("Authorization", `Bearer ${bearerToken}`);
    }

    return await fetch(`${API_BASE_URL}${path}`, {
      ...options,
      headers,
      credentials: "include",
      cache: "no-store",
      signal: options.signal ?? controller?.signal
    });
  }

  try {
    let res = await executeRequest(token);

    if (res.status === 401 && token && !isAuthBypassPath && !options.signal) {
      const refreshed = await refreshAuthSession();
      if (refreshed?.accessToken) {
        res = await executeRequest(refreshed.accessToken);
      }
    }

    if (!res.ok) {
      let detail = `Erro HTTP ${res.status}`;
      try {
        const problem = await res.json();
        detail = problem.detail || problem.title || detail;
      } catch {
        // Sem JSON ProblemDetails
      }
      return { ok: false, status: res.status, errorMessage: detail };
    }

    const contentType = res.headers.get("content-type") || "";
    if (contentType.includes("application/json")) {
      const data = (await res.json()) as T;
      return { ok: true, status: res.status, data };
    }
    return { ok: true, status: res.status };
  } catch (err) {
    if (err instanceof DOMException && err.name === "AbortError") {
      return {
        ok: false,
        status: 0,
        errorMessage: isLocalBackend
          ? `Tempo limite esgotado ao conectar em ${API_BASE_URL}. Verifique se Pitako.Api está em execução.`
          : `Tempo limite esgotado ao aguardar ${API_BASE_URL} (o servidor na nuvem pode estar acordando da hibernação). Aguarde alguns segundos e tente novamente.`
      };
    }
    return {
      ok: false,
      status: 0,
      errorMessage: `Backend Pitako.Api inacessível em ${API_BASE_URL}. Inicie Pitako.Api para dados ao vivo.`
    };
  } finally {
    if (timeoutId) clearTimeout(timeoutId);
  }
}
