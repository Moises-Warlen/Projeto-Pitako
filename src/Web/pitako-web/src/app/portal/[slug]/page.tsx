"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { Download, ExternalLink, LockKeyhole } from "lucide-react";
import { StoreBrandShell, StoreBrandTheme } from "@/components/StoreBrandShell";
import { usePwaInstall } from "@/components/PwaInstallSupport";
import { apiFetch, saveSession } from "@/lib/api";

interface PublicStoreInfo {
  tradeName: string;
  formattedCnpj?: string;
  branding?: {
    logoUrl?: string | null;
    slogan?: string | null;
    primaryColorHex: string;
    secondaryColorHex: string;
    accentColorHex: string;
  };
}

interface LoginApiResponse {
  accessToken: string;
  refreshToken?: string;
  scope: number;
  tenantId?: string | null;
}

export default function StorePortalLoginPage({ params }: { params: { slug: string } }) {
  const router = useRouter();
  const slug = decodeURIComponent(params.slug).trim().toLowerCase();

  const [theme, setTheme] = useState<StoreBrandTheme>({
    tradeName: `Portal ${slug}`,
    primaryColorHex: "#1E293B",
    secondaryColorHex: "#F8FAFC",
    accentColorHex: "#0F766E"
  });
  const [storeNotFound, setStoreNotFound] = useState(false);
  const [slogan, setSlogan] = useState<string | null>(null);
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [statusMsg, setStatusMsg] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [forgotOpen, setForgotOpen] = useState(false);
  const [forgotEmail, setForgotEmail] = useState("");
  const [forgotLoading, setForgotLoading] = useState(false);
  const [forgotResult, setForgotResult] = useState<{ text: string; link?: string | null } | null>(null);
  const [pwaHint, setPwaHint] = useState<string | null>(null);
  const { canPromptInstall, isInstalledStandalone, triggerInstall } = usePwaInstall();

  useEffect(() => {
    if (typeof document === "undefined") return;
    const url = `/api/manifest?slug=${encodeURIComponent(slug)}&name=${encodeURIComponent(theme.tradeName)}`;
    let link = document.querySelector<HTMLLinkElement>('link[rel="manifest"]');
    if (!link) {
      link = document.createElement("link");
      link.rel = "manifest";
      document.head.appendChild(link);
    }
    link.href = url;
  }, [slug, theme.tradeName]);

  useEffect(() => {
    apiFetch<PublicStoreInfo>(`/api/v1/public/store/${encodeURIComponent(slug)}`).then((res) => {
      if (res.status === 404) {
        setStoreNotFound(true);
        setStatusMsg(`Estabelecimento "${slug}" não foi encontrado.`);
        return;
      }
      if (!res.ok) {
        setStatusMsg(res.errorMessage || "Não foi possível conectar ao servidor da loja.");
        return;
      }
      if (res.data) {
        setStoreNotFound(false);
        setSlogan(res.data.branding?.slogan ?? null);
        setTheme({
          tradeName: res.data.tradeName,
          formattedCnpj: res.data.formattedCnpj,
          logoUrl: res.data.branding?.logoUrl,
          primaryColorHex: res.data.branding?.primaryColorHex || "#1E293B",
          secondaryColorHex: res.data.branding?.secondaryColorHex || "#F8FAFC",
          accentColorHex: res.data.branding?.accentColorHex || "#0F766E"
        });
      }
    });
  }, [slug]);

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setLoading(true);
    setStatusMsg(null);

    try {
      const res = await apiFetch<LoginApiResponse>("/api/v1/auth/login-store", {
        method: "POST",
        body: JSON.stringify({
          storeSlug: slug,
          email,
          password
        })
      });

      if (!res.ok || !res.data) {
        setStatusMsg(res.errorMessage || "E-mail ou senha inválidos para esta loja.");
        return;
      }

      saveSession({
        accessToken: res.data.accessToken,
        refreshToken: res.data.refreshToken,
        scope: "Establishment",
        tenantId: res.data.tenantId ?? undefined,
        storeSlug: slug,
        email
      });

      const meRes = await apiFetch<{ establishmentRole?: number | string; storeSlug?: string }>("/api/v1/auth/me", {}, res.data.accessToken);
      if (meRes.data?.storeSlug && meRes.data.storeSlug !== slug) {
        saveSession({
          accessToken: res.data.accessToken,
          refreshToken: res.data.refreshToken,
          scope: "Establishment",
          tenantId: res.data.tenantId ?? undefined,
          storeSlug: meRes.data.storeSlug,
          email
        });
      }
      const roleVal = meRes.data?.establishmentRole;
      const isCourier = roleVal === 7 || String(roleVal ?? "").toLowerCase() === "courier";
      const wantsAutoOnline = typeof window !== "undefined" && new URLSearchParams(window.location.search).get("online") === "1";
      router.push(isCourier ? (wantsAutoOnline ? "/entregador?online=1" : "/entregador") : "/admin");
    } finally {
      setLoading(false);
    }
  }

  async function handleForgotSubmit(e: React.FormEvent) {
    e.preventDefault();
    if (!forgotEmail.trim()) return;
    setForgotLoading(true);
    setForgotResult(null);
    const res = await apiFetch<{ accepted: boolean; message: string; resetLinkOutbox?: string | null }>(
      "/api/v1/auth/password-recovery",
      {
        method: "POST",
        body: JSON.stringify({
          email: forgotEmail.trim(),
          storeSlug: slug,
          webBaseUrl: typeof window !== "undefined" ? window.location.origin : "http://localhost:3000"
        })
      }
    );
    setForgotLoading(false);
    if (res.ok && res.data) {
      setForgotResult({ text: res.data.message, link: res.data.resetLinkOutbox });
    } else {
      setForgotResult({ text: res.errorMessage || "Não foi possível enviar a recuperação de senha por e-mail." });
    }
  }

  return (
    <StoreBrandShell theme={theme} hideOpsNav={true}>
      <div className="mx-auto max-w-md rounded-2xl border border-slate-200 bg-white p-6 shadow-sm">
        <div className="mb-5 flex items-center gap-3 border-b border-slate-100 pb-4">
          <div
            style={{ backgroundColor: theme.primaryColorHex }}
            className="flex h-10 w-10 items-center justify-center rounded-xl text-white"
          >
            <LockKeyhole className="h-5 w-5" />
          </div>
          <div>
            <h1 className="text-lg font-bold text-slate-900">Portal do Estabelecimento</h1>
            <p className="text-xs text-slate-500">
              {slogan || `Acesso exclusivo da equipe · Loja ${slug}`}
            </p>
          </div>
        </div>

        {storeNotFound ? (
          <div className="space-y-4">
            <div className="rounded-lg border border-rose-200 bg-rose-50 p-3 text-sm text-rose-700">
              {statusMsg}
            </div>
            <Link
              href="/login"
              className="inline-block rounded-lg bg-slate-900 px-4 py-2 text-sm font-medium text-white hover:bg-slate-800"
            >
              Ir para Login Geral
            </Link>
          </div>
        ) : (
          <form onSubmit={handleSubmit} className="space-y-4">
            <div className="rounded-lg bg-slate-50 px-3 py-2 text-xs text-slate-600">
              Loja conectada: <strong className="text-slate-900">{theme.tradeName}</strong> (<code>{slug}</code>)
            </div>

            <div>
              <label className="mb-1 block text-xs font-medium text-slate-700">E-mail do Usuário</label>
              <input
                type="email"
                autoComplete="email"
                value={email}
                onChange={(e) => setEmail(e.target.value)}
                required
                placeholder="seu-email@sua-loja.com.br"
                className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm text-slate-900 focus:border-slate-500 focus:outline-none"
              />
            </div>

            <div>
              <label className="mb-1 block text-xs font-medium text-slate-700">Senha</label>
              <input
                type="password"
                autoComplete="current-password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                required
                placeholder="Digite sua senha"
                className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm text-slate-900 focus:border-slate-500 focus:outline-none"
              />
            </div>

            {statusMsg && (
              <div className="rounded-lg border border-rose-200 bg-rose-50 p-3 text-xs text-rose-700">
                {statusMsg}
              </div>
            )}

            <button
              type="submit"
              disabled={loading}
              style={{ backgroundColor: theme.primaryColorHex }}
              className="w-full rounded-lg py-2.5 text-sm font-semibold text-white transition hover:opacity-95 disabled:opacity-50"
            >
              {loading ? "Entrando..." : "Entrar no Painel da Loja"}
            </button>

            <div className="pt-1 text-center">
              <button
                type="button"
                onClick={() => {
                  setForgotOpen((prev) => !prev);
                  setForgotEmail(email);
                  setForgotResult(null);
                }}
                className="text-xs font-semibold text-slate-600 underline hover:text-slate-900"
              >
                Esqueci minha senha
              </button>
            </div>
          </form>
        )}

        {forgotOpen && !storeNotFound && (
          <form onSubmit={handleForgotSubmit} className="mt-4 space-y-3 rounded-xl border border-slate-200 bg-slate-50 p-4">
            <p className="text-xs font-bold text-slate-900">Recuperar senha por e-mail</p>
            <p className="text-[11px] text-slate-600">
              Informe o e-mail do seu usuário na loja <strong>{theme.tradeName}</strong> para receber o link de redefinição de senha.
            </p>
            <input
              type="email"
              autoComplete="email"
              required
              value={forgotEmail}
              onChange={(e) => setForgotEmail(e.target.value)}
              placeholder="seu-email@sua-loja.com.br"
              className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-xs text-slate-900"
            />
            {forgotResult && (
              <div className="rounded-lg border border-emerald-200 bg-emerald-50 p-2.5 text-[11px] text-emerald-900">
                <p>{forgotResult.text}</p>
                {forgotResult.link && (
                  <Link
                    href={forgotResult.link.replace(/^https?:\/\/[^/]+/, "")}
                    className="mt-1.5 inline-block font-bold text-slate-900 underline"
                  >
                    Abrir tela de redefinição de senha →
                  </Link>
                )}
              </div>
            )}
            <button
              type="submit"
              disabled={forgotLoading}
              style={{ backgroundColor: theme.primaryColorHex }}
              className="w-full rounded-lg py-2 text-xs font-semibold text-white hover:opacity-95 disabled:opacity-50"
            >
              {forgotLoading ? "Enviando..." : "Enviar link para meu e-mail"}
            </button>
          </form>
        )}

        <div className="mt-5 flex flex-wrap items-center justify-between gap-2 border-t border-slate-100 pt-4 text-xs text-slate-500">
          <Link href={`/loja/${slug}`} className="inline-flex items-center gap-1 font-medium text-slate-700 hover:underline">
            Ver Cardápio Público <ExternalLink className="h-3.5 w-3.5" />
          </Link>
          {!isInstalledStandalone && (
            <button
              type="button"
              onClick={async () => {
                const res = await triggerInstall();
                setPwaHint(res.hint);
              }}
              className="inline-flex items-center gap-1 rounded-lg border border-slate-200 bg-slate-50 px-2.5 py-1 font-bold text-slate-700 hover:bg-slate-100"
            >
              <Download className="h-3.5 w-3.5" /> {canPromptInstall ? "Instalar App" : "Adicionar à Tela Inicial"}
            </button>
          )}
          <Link href="/login" className="hover:underline">
            Entrar com outra conta
          </Link>
        </div>
        {pwaHint && (
          <div className="mt-3 rounded-lg border border-sky-200 bg-sky-50 px-3 py-2 text-[11px] font-medium text-sky-900">
            {pwaHint}
          </div>
        )}
      </div>
    </StoreBrandShell>
  );
}
