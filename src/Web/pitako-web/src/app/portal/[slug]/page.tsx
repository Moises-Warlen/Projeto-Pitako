"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { ArrowRight, Eye, EyeOff, Lock, Mail, Store, Users } from "lucide-react";
import { StoreBrandTheme, seedStoreShellCache } from "@/components/StoreBrandShell";
import { apiFetch, resolveMediaUrl, saveSession } from "@/lib/api";

interface PublicStoreInfo {
  tradeName: string;
  segmentCode?: string;
  formattedCnpj?: string;
  branding?: {
    logoUrl?: string | null;
    coverImageUrl?: string | null;
    slogan?: string | null;
    primaryColorHex: string;
    secondaryColorHex: string;
    accentColorHex: string;
  };
}

const SEGMENT_BACKGROUND_MAP: Record<string, string> = {
  acaiteria: "/login-backgrounds/acaiteria.jpg",
  acai: "/login-backgrounds/acaiteria.jpg",
  adega: "/login-backgrounds/adega.jpg",
  bebidas: "/login-backgrounds/adega.jpg",
  churrascaria: "/login-backgrounds/churrascaria.jpg",
  espetaria: "/login-backgrounds/churrascaria.jpg",
  doceria: "/login-backgrounds/doceria.jpg",
  confeitaria: "/login-backgrounds/doceria.jpg",
  hamburgueria: "/login-backgrounds/hamburgueria.jpg",
  burger: "/login-backgrounds/hamburgueria.jpg",
  lanchonete: "/login-backgrounds/lanchonete.jpg",
  hotdog: "/login-backgrounds/lanchonete.jpg",
  marmitex: "/login-backgrounds/marmitex.jpg",
  quentinhas: "/login-backgrounds/marmitex.jpg",
  padaria: "/login-backgrounds/padaria.jpg",
  pastelaria: "/login-backgrounds/pastelaria.jpg",
  petiscaria: "/login-backgrounds/petiscaria.jpg",
  bar: "/login-backgrounds/petiscaria.jpg",
  boteco: "/login-backgrounds/petiscaria.jpg",
  pizzaria: "/login-backgrounds/pizzaria.jpg",
  pizza: "/login-backgrounds/pizzaria.jpg",
  restaurante: "/login-backgrounds/restaurante.jpg",
  rotisseria: "/login-backgrounds/rotisseria.jpg",
  sorveteria: "/login-backgrounds/sorveteria.jpg",
  gelateria: "/login-backgrounds/sorveteria.jpg",
  sushi: "/login-backgrounds/sushi.jpg",
  japonesa: "/login-backgrounds/sushi.jpg",
  temakeria: "/login-backgrounds/sushi.jpg",
};

function resolveSegmentLoginBackground(segmentCode?: string | null): string | null {
  if (!segmentCode) return null;
  const norm = segmentCode.trim().toLowerCase();
  if (SEGMENT_BACKGROUND_MAP[norm]) return SEGMENT_BACKGROUND_MAP[norm];
  for (const [key, path] of Object.entries(SEGMENT_BACKGROUND_MAP)) {
    if (norm.includes(key)) return path;
  }
  return null;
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
    tradeName: "",
    primaryColorHex: "#090910",
    secondaryColorHex: "#F8FAFC",
    accentColorHex: "#0F766E"
  });
  const [segmentCode, setSegmentCode] = useState<string | null>(null);
  const [storeNotFound, setStoreNotFound] = useState(false);
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [showPassword, setShowPassword] = useState(false);
  const [statusMsg, setStatusMsg] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [forgotOpen, setForgotOpen] = useState(false);
  const [forgotEmail, setForgotEmail] = useState("");
  const [forgotLoading, setForgotLoading] = useState(false);
  const [forgotResult, setForgotResult] = useState<{ text: string; link?: string | null } | null>(null);

  useEffect(() => {
    if (typeof document === "undefined") return;
    if (theme.tradeName) {
      document.title = `${theme.tradeName} · Acesso`;
    }
    const url = `/api/manifest?slug=${encodeURIComponent(slug)}&name=${encodeURIComponent(theme.tradeName || slug)}`;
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
        setSegmentCode(res.data.segmentCode || null);
        setTheme({
          tradeName: res.data.tradeName,
          formattedCnpj: res.data.formattedCnpj,
          logoUrl: res.data.branding?.logoUrl,
          primaryColorHex: res.data.branding?.primaryColorHex || "#090910",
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

      const meRes = await apiFetch<{
        id?: string;
        fullName?: string;
        normalizedEmail?: string;
        avatarUrl?: string | null;
        establishmentRole?: number | string;
        storeSlug?: string;
        effectiveModules?: string[];
      }>("/api/v1/auth/me", {}, res.data.accessToken);
      const effectiveSlug = meRes.data?.storeSlug || slug;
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

      // Semeia o cache do cabeçalho antes de navegar para evitar qualquer flash padrão na entrada da loja.
      seedStoreShellCache({
        theme: theme.tradeName ? { ...theme } : { ...theme, tradeName: effectiveSlug },
        isCourierRole: isCourier,
        currentUser: meRes.data?.fullName
          ? {
              id: meRes.data.id,
              fullName: meRes.data.fullName,
              normalizedEmail: meRes.data.normalizedEmail || email,
              establishmentRole: meRes.data.establishmentRole,
              avatarUrl: meRes.data.avatarUrl ?? null,
              effectiveModules: meRes.data.effectiveModules ?? []
            }
          : null
      });
      const wantsAutoOnline = typeof window !== "undefined" && new URLSearchParams(window.location.search).get("online") === "1";
      const eff = meRes.data?.effectiveModules ?? [];
      const adminModules = ["catalog", "inventory", "whatsapp", "reports", "coupons", "printing", "tenants", "data_lifecycle", "security", "acai"];
      const hasAdminArea = eff.length === 0 || adminModules.some((m) => eff.includes(m));
      const landingRoute = isCourier
        ? wantsAutoOnline
          ? "/entregador?online=1"
          : "/entregador"
        : !hasAdminArea && eff.includes("pdv")
          ? "/pdv"
          : !hasAdminArea && eff.includes("orders")
            ? "/pedidos"
            : !hasAdminArea && eff.includes("dining_hall")
              ? "/salao"
              : !hasAdminArea && eff.includes("finance")
                ? "/financeiro"
                : "/admin";
      router.push(landingRoute);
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

  const resolvedLogoUrl = resolveMediaUrl(theme.logoUrl);
  const storeDisplayName = theme.tradeName || slug;
  const segmentBgUrl = resolveSegmentLoginBackground(segmentCode);

  return (
    <div className="relative flex min-h-screen w-full items-center justify-center overflow-hidden bg-gradient-to-br from-[#edeff6] via-[#f5f4f9] to-[#e9e8f3] p-4 sm:p-6">
      {segmentBgUrl ? (
        <>
          <div
            data-testid="portal-segment-background"
            aria-hidden="true"
            style={{ backgroundImage: `url(${segmentBgUrl})` }}
            className="pointer-events-none absolute inset-0 bg-cover bg-center bg-no-repeat"
          />
          <div className="pointer-events-none absolute inset-0 bg-slate-950/15" />
        </>
      ) : (
        <>
          {/* Brilhos ambientais sutis ao redor do card quando não há imagem de segmento */}
          <div className="pointer-events-none absolute -left-24 -top-24 h-80 w-80 rounded-full bg-violet-300/25 blur-3xl" />
          <div className="pointer-events-none absolute -bottom-24 -right-20 h-96 w-96 rounded-full bg-fuchsia-300/20 blur-3xl" />
        </>
      )}

      <div className="relative z-10 w-full max-w-[440px] overflow-hidden rounded-[24px] border border-white/90 bg-white/95 shadow-[0_25px_70px_-15px_rgba(15,23,42,0.28)] backdrop-blur-xl">
        {/* Cabeçalho interno com Logo e Nome dinâmicos da loja do link */}
        <div className="flex items-center gap-3 border-b border-slate-200/75 bg-white/95 px-6 py-4">
          {resolvedLogoUrl ? (
            <img
              src={resolvedLogoUrl}
              alt={`Logo ${storeDisplayName}`}
              width={36}
              height={36}
              className="h-9 w-9 shrink-0 rounded-xl border border-slate-200/80 bg-white object-contain p-0.5 shadow-sm"
            />
          ) : (
            <div className="flex h-9 w-9 shrink-0 items-center justify-center rounded-xl border border-slate-200/80 bg-slate-50 text-slate-800 shadow-sm">
              <Store className="h-4 w-4" />
            </div>
          )}
          <span className="truncate text-base font-bold tracking-tight text-slate-900">
            {storeDisplayName}
          </span>
        </div>

        <div className="px-7 py-8 sm:px-9 sm:py-9">
          {storeNotFound ? (
            <div className="space-y-4 text-center">
              <div className="rounded-xl border border-rose-200 bg-rose-50 p-3.5 text-sm text-rose-700">
                {statusMsg}
              </div>
              <Link
                href="/login"
                className="inline-flex items-center justify-center rounded-full bg-[#090910] px-6 py-3 text-sm font-bold text-white transition hover:bg-[#191926]"
              >
                Ir para Login Geral
              </Link>
            </div>
          ) : (
            <>
              <div className="text-center">
                <Users className="mx-auto h-11 w-11 text-[#161523]" strokeWidth={1.8} />
                <h1 className="mt-3 text-[28px] font-extrabold leading-tight tracking-tight text-[#0d0d16]">
                  Bem-vindo
                </h1>
                <p className="mt-1 text-sm text-slate-500">Acesse sua conta</p>
              </div>

              <form onSubmit={handleSubmit} className="mt-7 space-y-3.5">
                <div className="relative">
                  <Mail className="pointer-events-none absolute left-4 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-500" />
                  <input
                    type="email"
                    autoComplete="email"
                    value={email}
                    onChange={(e) => setEmail(e.target.value)}
                    required
                    aria-label="E-mail do Usuário"
                    placeholder="E-mail do Usuário"
                    className="w-full rounded-xl border border-slate-300/90 bg-white/90 py-3 pl-11 pr-4 text-sm text-slate-900 placeholder:text-slate-500 transition focus:border-slate-800 focus:bg-white focus:outline-none focus:ring-2 focus:ring-slate-900/10"
                  />
                </div>

                <div className="relative">
                  <Lock className="pointer-events-none absolute left-4 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-500" />
                  <input
                    type={showPassword ? "text" : "password"}
                    autoComplete="current-password"
                    value={password}
                    onChange={(e) => setPassword(e.target.value)}
                    required
                    aria-label="Senha"
                    placeholder="Senha"
                    className="w-full rounded-xl border border-slate-300/90 bg-white/90 py-3 pl-11 pr-11 text-sm text-slate-900 placeholder:text-slate-500 transition focus:border-slate-800 focus:bg-white focus:outline-none focus:ring-2 focus:ring-slate-900/10"
                  />
                  <button
                    type="button"
                    onClick={() => setShowPassword((prev) => !prev)}
                    aria-label={showPassword ? "Ocultar senha" : "Visualizar senha"}
                    className="absolute right-3.5 top-1/2 -translate-y-1/2 rounded-md p-1 text-slate-500 transition hover:text-slate-900"
                  >
                    {showPassword ? <EyeOff className="h-4 w-4" /> : <Eye className="h-4 w-4" />}
                  </button>
                </div>

                {statusMsg && (
                  <div className="rounded-xl border border-rose-200 bg-rose-50 px-3.5 py-2.5 text-xs font-medium text-rose-700">
                    {statusMsg}
                  </div>
                )}

                <button
                  type="submit"
                  disabled={loading}
                  className="mt-2 inline-flex w-full items-center justify-center gap-2 rounded-full bg-[#090910] px-6 py-3.5 text-sm font-bold text-white shadow-[0_10px_24px_-8px_rgba(9,9,16,0.55)] transition hover:bg-[#191926] disabled:opacity-50"
                >
                  <span>{loading ? "Entrando..." : "Entrar"}</span>
                  {!loading && <ArrowRight className="h-4 w-4" />}
                </button>
              </form>

              <div className="my-5 flex items-center gap-3">
                <div className="h-px flex-1 bg-slate-200/90" />
                <span className="text-xs font-medium text-slate-500">ou</span>
                <div className="h-px flex-1 bg-slate-200/90" />
              </div>

              <div className="text-center">
                <button
                  type="button"
                  onClick={() => {
                    setForgotOpen((prev) => !prev);
                    setForgotEmail(email);
                    setForgotResult(null);
                  }}
                  className="inline-flex items-center justify-center rounded-full border border-slate-300 bg-white/85 px-6 py-2 text-xs font-semibold text-slate-800 underline underline-offset-2 shadow-sm transition hover:border-slate-400 hover:bg-white"
                >
                  Esqueci minha senha
                </button>
              </div>

              {forgotOpen && (
                <form onSubmit={handleForgotSubmit} className="mt-5 space-y-3 rounded-2xl border border-slate-200 bg-slate-50/90 p-4">
                  <p className="text-xs font-bold text-slate-900">Recuperar senha por e-mail</p>
                  <p className="text-[11px] text-slate-600">
                    Informe o e-mail do seu usuário na loja <strong>{storeDisplayName}</strong> para receber o link de redefinição de senha.
                  </p>
                  <input
                    type="email"
                    autoComplete="email"
                    required
                    value={forgotEmail}
                    onChange={(e) => setForgotEmail(e.target.value)}
                    placeholder="seu-email@sua-loja.com.br"
                    className="w-full rounded-xl border border-slate-300 bg-white px-3 py-2 text-xs text-slate-900 focus:border-slate-800 focus:outline-none"
                  />
                  {forgotResult && (
                    <div className="rounded-xl border border-emerald-200 bg-emerald-50 p-2.5 text-[11px] text-emerald-900">
                      <p>{forgotResult.text}</p>
                      {forgotResult.link && (() => {
                        const pathOnly = forgotResult.link.replace(/^https?:\/\/[^/]+/, "");
                        const safeHref = pathOnly.startsWith("/reset-password") ? pathOnly : `/portal/${encodeURIComponent(slug)}`;
                        return (
                          <Link href={safeHref} className="mt-1.5 inline-block font-bold text-slate-900 underline">
                            Abrir tela de redefinição de senha →
                          </Link>
                        );
                      })()}
                    </div>
                  )}
                  <button
                    type="submit"
                    disabled={forgotLoading}
                    className="w-full rounded-full bg-[#090910] py-2.5 text-xs font-bold text-white transition hover:bg-[#191926] disabled:opacity-50"
                  >
                    {forgotLoading ? "Enviando..." : "Enviar link para meu e-mail"}
                  </button>
                </form>
              )}
            </>
          )}
        </div>
      </div>
    </div>
  );
}
