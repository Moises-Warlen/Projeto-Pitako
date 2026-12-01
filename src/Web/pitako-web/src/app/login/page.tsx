"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  BarChart3,
  Eye,
  EyeOff,
  Lock,
  LogIn,
  Mail,
  ShieldCheck,
  Store,
  Zap
} from "lucide-react";
import { apiFetch, saveSession } from "@/lib/api";

interface LoginApiResponse {
  accessToken: string;
  scope: number;
  tenantId?: string | null;
}

export default function LoginPage() {
  const router = useRouter();
  const [storeSlug, setStoreSlug] = useState("");
  const [slugPromptOpen, setSlugPromptOpen] = useState(false);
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
    if (typeof window === "undefined") return;
    const params = new URLSearchParams(window.location.search);
    const loja = params.get("loja");
    if (loja && loja.trim()) {
      setStoreSlug(loja.trim().toLowerCase());
      setSlugPromptOpen(false);
    }
  }, []);

  useEffect(() => {
    if (!statusMsg) return;
    const t = setTimeout(() => setStatusMsg(null), 4000);
    return () => clearTimeout(t);
  }, [statusMsg]);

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
          storeSlug: storeSlug.trim() || null,
          webBaseUrl: typeof window !== "undefined" ? window.location.origin : "http://localhost:3000"
        })
      }
    );
    setForgotLoading(false);
    if (res.ok && res.data) {
      setForgotResult({ text: res.data.message, link: res.data.resetLinkOutbox });
    } else {
      setForgotResult({ text: res.errorMessage || "Não foi possível enviar a recuperação de senha." });
    }
  }

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    const resolvedSlug = storeSlug.trim().toLowerCase();
    if (!resolvedSlug) {
      setSlugPromptOpen(true);
      setStatusMsg("Informe o identificador (slug) do seu estabelecimento ou acesse pelo link exclusivo da loja.");
      return;
    }

    setLoading(true);
    setStatusMsg(null);

    try {
      const res = await apiFetch<LoginApiResponse>("/api/v1/auth/login-store", {
        method: "POST",
        body: JSON.stringify({
          storeSlug: resolvedSlug,
          email: email.trim(),
          password
        })
      });

      if (!res.ok || !res.data) {
        if (res.status === 404) {
          setSlugPromptOpen(true);
        }
        setStatusMsg(res.errorMessage || "Credenciais inválidas para este estabelecimento.");
        return;
      }

      saveSession({
        accessToken: res.data.accessToken,
        scope: "Establishment",
        tenantId: res.data.tenantId ?? undefined,
        storeSlug: resolvedSlug,
        email: email.trim()
      });

      const meRes = await apiFetch<{ establishmentRole?: number | string; storeSlug?: string }>(
        "/api/v1/auth/me",
        {},
        res.data.accessToken
      );
      if (meRes.data?.storeSlug && meRes.data.storeSlug !== resolvedSlug) {
        saveSession({
          accessToken: res.data.accessToken,
          scope: "Establishment",
          tenantId: res.data.tenantId ?? undefined,
          storeSlug: meRes.data.storeSlug,
          email: email.trim()
        });
      }
      const roleVal = meRes.data?.establishmentRole;
      const isCourier = roleVal === 7 || String(roleVal ?? "").toLowerCase() === "courier";
      const wantsAutoOnline =
        typeof window !== "undefined" && new URLSearchParams(window.location.search).get("online") === "1";
      router.push(isCourier ? (wantsAutoOnline ? "/entregador?online=1" : "/entregador") : "/admin");
    } finally {
      setLoading(false);
    }
  }

  return (
    <div className="relative flex min-h-screen w-full items-center justify-center overflow-hidden bg-[#060608] text-white selection:bg-red-600 selection:text-white">
      {/* Elementos decorativos de fundo fielmente inspirados na identidade visual PITAKO */}
      <div aria-hidden="true" className="pointer-events-none absolute inset-0 overflow-hidden">
        {/* Curvas geométricas vermelhas esquerda superior & inferior */}
        <svg
          viewBox="0 0 600 900"
          preserveAspectRatio="none"
          className="absolute -left-24 top-0 h-full w-[38vw] min-w-[260px] max-w-[520px] opacity-90"
        >
          <path d="M0,0 L240,0 C110,160 65,300 40,460 L0,460 Z" fill="#b90814" opacity="0.85" />
          <path d="M0,0 L165,0 C85,120 40,220 0,340 Z" fill="#ef1422" />
          <path d="M0,690 C90,740 165,810 290,900 L0,900 Z" fill="#d90b19" />
          <path d="M0,770 C75,805 135,850 190,900 L0,900 Z" fill="#ff1e2d" />
        </svg>

        {/* Brilho ambiente vermelho atrás do terminal PDV */}
        <div className="absolute -bottom-24 right-10 h-80 w-[480px] rounded-full bg-red-600/20 blur-[110px]" />
        <div className="absolute right-0 bottom-0 h-16 w-[38vw] bg-gradient-to-tl from-[#e50914] via-[#b80711]/70 to-transparent opacity-80" />

        {/* Silhueta discreta de chapéu de chef ao fundo à direita */}
        <svg
          viewBox="0 0 180 180"
          className="absolute right-[10%] top-[8%] hidden h-44 w-44 text-white/[0.06] lg:block"
          fill="none"
          stroke="currentColor"
          strokeWidth="4.5"
        >
          <path d="M46 92c-16-4-24-22-14-38 9-14 27-16 38-8 7-14 28-18 42-6 14 11 12 33-2 43 4 10 0 21-10 25l-4 28H50l-4-44Z" />
          <path d="M52 128h60" />
        </svg>
      </div>

      {/* Grade responsiva de 3 colunas: Marca (Esq.) | Card Login (Centro) | Terminal PDV (Dir.) */}
      <main className="relative z-10 mx-auto grid w-full max-w-[1440px] grid-cols-1 items-center gap-10 px-6 py-10 sm:px-10 lg:grid-cols-12 lg:gap-8 lg:px-12">
        {/* COLUNA ESQUERDA — Marca, Proposta e Benefícios */}
        <section className="flex flex-col items-center text-center lg:col-span-4 lg:items-start lg:text-left">
          <div className="mb-5 select-none">
            <div className="inline-flex flex-col items-start">
              <span className="text-5xl font-black italic tracking-tight text-white sm:text-6xl">
                Pitako
              </span>
              <svg viewBox="0 0 220 34" className="-mt-1 h-7 w-44 sm:w-52" fill="none">
                <path
                  d="M18 8 C72 28, 148 28, 198 10"
                  stroke="#ef1422"
                  strokeWidth="6.5"
                  strokeLinecap="round"
                />
                <path
                  d="M184 5 L204 9 L194 26"
                  stroke="#ef1422"
                  strokeWidth="6.5"
                  strokeLinecap="round"
                  strokeLinejoin="round"
                />
              </svg>
            </div>
          </div>

          <h1 className="text-2xl font-extrabold leading-tight tracking-tight text-white sm:text-3xl lg:text-[32px]">
            Gestão inteligente
            <br />
            para <span className="text-[#ef1422]">food service</span>
          </h1>

          <p className="mt-3 max-w-sm text-sm leading-relaxed text-zinc-300">
            Controle seu negócio, aumente suas vendas e ofereça a melhor experiência aos seus clientes.
          </p>

          <div className="mt-7 grid w-full max-w-sm grid-cols-3 divide-x divide-zinc-800 border-t border-zinc-800/80 pt-5">
            <div className="flex flex-col items-center gap-1.5 px-2 text-center">
              <ShieldCheck className="h-5 w-5 text-white" />
              <span className="text-xs font-semibold text-zinc-200">Seguro</span>
            </div>
            <div className="flex flex-col items-center gap-1.5 px-2 text-center">
              <Zap className="h-5 w-5 text-white" />
              <span className="text-xs font-semibold text-zinc-200">Rápido</span>
            </div>
            <div className="flex flex-col items-center gap-1.5 px-2 text-center">
              <BarChart3 className="h-5 w-5 text-white" />
              <span className="text-xs font-semibold text-zinc-200">Completo</span>
            </div>
          </div>
        </section>

        {/* COLUNA CENTRAL — Card Único de Autenticação do Estabelecimento */}
        <section className="mx-auto w-full max-w-[410px] lg:col-span-4">
          <div className="rounded-2xl border border-zinc-800/90 bg-[#0e0e12]/95 p-6 shadow-[0_28px_80px_rgba(0,0,0,0.85)] backdrop-blur-md sm:p-8">
            {/* Logo PITAKO no topo do card */}
            <div className="mb-7 flex justify-center">
              <img
                src="/pitako-logo.jpg"
                alt="Pitako"
                className="h-16 w-auto rounded-xl object-contain shadow-lg"
              />
            </div>

            <form onSubmit={handleSubmit} className="space-y-4">
              {slugPromptOpen && (
                <div>
                  <label
                    htmlFor="login-store-slug"
                    className="mb-1.5 flex items-center gap-2 text-xs font-bold text-zinc-200"
                  >
                    <Store className="h-3.5 w-3.5 text-zinc-300" />
                    Identificador da Loja (Slug)
                  </label>
                  <input
                    id="login-store-slug"
                    value={storeSlug}
                    onChange={(e) => setStoreSlug(e.target.value)}
                    placeholder="ex: sua-loja"
                    className="w-full rounded-lg border border-zinc-700/80 bg-[#17171d] px-3.5 py-2.5 text-sm text-white placeholder:text-zinc-500 focus:border-red-500 focus:outline-none"
                  />
                </div>
              )}

              <div>
                <label
                  htmlFor="login-email"
                  className="mb-1.5 flex items-center gap-2 text-xs font-bold text-zinc-200"
                >
                  <Mail className="h-3.5 w-3.5 text-white" />
                  E-mail
                </label>
                <input
                  id="login-email"
                  type="email"
                  autoComplete="email"
                  value={email}
                  onChange={(e) => setEmail(e.target.value)}
                  placeholder="Digite seu e-mail..."
                  required
                  className="w-full rounded-lg border border-zinc-700/80 bg-[#17171d] px-3.5 py-2.5 text-sm text-white placeholder:text-zinc-500 focus:border-red-500 focus:outline-none"
                />
              </div>

              <div>
                <label
                  htmlFor="login-password"
                  className="mb-1.5 flex items-center gap-2 text-xs font-bold text-zinc-200"
                >
                  <Lock className="h-3.5 w-3.5 text-white" />
                  Senha
                </label>
                <div className="relative">
                  <input
                    id="login-password"
                    type={showPassword ? "text" : "password"}
                    autoComplete="current-password"
                    value={password}
                    onChange={(e) => setPassword(e.target.value)}
                    placeholder="Digite sua senha..."
                    required
                    className="w-full rounded-lg border border-zinc-700/80 bg-[#17171d] py-2.5 pl-3.5 pr-10 text-sm text-white placeholder:text-zinc-500 focus:border-red-500 focus:outline-none"
                  />
                  <button
                    type="button"
                    onClick={() => setShowPassword((prev) => !prev)}
                    aria-label={showPassword ? "Ocultar senha" : "Visualizar senha"}
                    className="absolute right-2.5 top-1/2 -translate-y-1/2 rounded p-1 text-zinc-400 transition hover:text-white"
                  >
                    {showPassword ? <EyeOff className="h-4 w-4" /> : <Eye className="h-4 w-4" />}
                  </button>
                </div>
              </div>

              {statusMsg && (
                <div
                  role="alert"
                  className="rounded-lg border border-red-500/40 bg-red-950/60 p-3 text-xs font-medium text-red-200"
                >
                  {statusMsg}
                </div>
              )}

              <button
                type="submit"
                disabled={loading}
                className="inline-flex w-full items-center justify-center gap-2 rounded-lg bg-[#e50914] py-3 text-sm font-bold text-white shadow-lg shadow-red-600/20 transition hover:bg-[#c80710] disabled:opacity-50"
              >
                <LogIn className="h-4 w-4" />
                {loading ? "Validando sessão..." : "Entrar"}
              </button>

              <div className="relative flex items-center justify-center py-1">
                <span className="h-px w-full bg-zinc-800" />
                <span className="mx-3 shrink-0 rounded border border-zinc-800 bg-[#0e0e12] px-2 py-0.5 text-[11px] font-medium text-zinc-400">
                  ou
                </span>
                <span className="h-px w-full bg-zinc-800" />
              </div>

              <button
                type="button"
                onClick={() => {
                  setForgotOpen((prev) => !prev);
                  setForgotEmail(email);
                  setForgotResult(null);
                }}
                className="inline-flex w-full items-center justify-center gap-2 rounded-lg border border-red-900/70 bg-transparent py-2.5 text-sm font-semibold text-white transition hover:border-red-600/70 hover:bg-red-950/30"
              >
                <Lock className="h-3.5 w-3.5 text-zinc-300" />
                Esqueci minha senha
              </button>
            </form>

            {forgotOpen && (
              <form
                onSubmit={handleForgotSubmit}
                className="mt-5 space-y-3 rounded-xl border border-zinc-800 bg-[#141419] p-4"
              >
                <p className="text-xs font-bold text-white">Recuperar senha por e-mail cadastrado</p>
                <p className="text-[11px] text-zinc-400">
                  Informe seu e-mail cadastrado para receber o link de redefinição de senha.
                </p>
                <input
                  type="email"
                  autoComplete="email"
                  required
                  value={forgotEmail}
                  onChange={(e) => setForgotEmail(e.target.value)}
                  placeholder="seu@email.com.br"
                  className="w-full rounded-lg border border-zinc-700 bg-zinc-900 px-3 py-2 text-xs text-white placeholder:text-zinc-500 focus:border-red-500 focus:outline-none"
                />
                {forgotResult && (
                  <div className="rounded-lg border border-emerald-500/40 bg-emerald-950/50 p-2.5 text-[11px] text-emerald-200">
                    <p>{forgotResult.text}</p>
                    {forgotResult.link && (
                      <Link
                        href={forgotResult.link.replace(/^https?:\/\/[^/]+/, "")}
                        className="mt-1.5 inline-block font-bold text-amber-300 underline"
                      >
                        Abrir tela de nova senha
                      </Link>
                    )}
                  </div>
                )}
                <button
                  type="submit"
                  disabled={forgotLoading}
                  className="w-full rounded-lg bg-zinc-800 py-2 text-xs font-semibold text-white hover:bg-zinc-700 disabled:opacity-50"
                >
                  {forgotLoading ? "Enviando e-mail..." : "Enviar recuperação para meu e-mail"}
                </button>
              </form>
            )}
          </div>
        </section>

        {/* COLUNA DIREITA — Ilustração Terminal PDV com Identidade PITAKO */}
        <section
          aria-hidden="true"
          className="hidden items-center justify-center lg:col-span-4 lg:flex"
        >
          <div className="relative w-full max-w-[360px] select-none">
            <svg viewBox="0 0 380 340" className="w-full drop-shadow-[0_26px_45px_rgba(0,0,0,0.9)]">
              <defs>
                <linearGradient id="posScreenGrad" x1="0" y1="0" x2="1" y2="1">
                  <stop offset="0%" stopColor="#ff2432" />
                  <stop offset="55%" stopColor="#dc0816" />
                  <stop offset="100%" stopColor="#94040d" />
                </linearGradient>
                <linearGradient id="posBodyGrad" x1="0" y1="0" x2="0" y2="1">
                  <stop offset="0%" stopColor="#27272e" />
                  <stop offset="100%" stopColor="#0f0f14" />
                </linearGradient>
                <radialGradient id="posFloorGlow" cx="50%" cy="50%" r="50%">
                  <stop offset="0%" stopColor="#ef1422" stopOpacity="0.45" />
                  <stop offset="100%" stopColor="#ef1422" stopOpacity="0" />
                </radialGradient>
              </defs>

              {/* Brilho vermelho na bancada abaixo do terminal */}
              <ellipse cx="195" cy="296" rx="145" ry="28" fill="url(#posFloorGlow)" />

              {/* Base / Suporte traseiro do Terminal PDV */}
              <path d="M135 288 L265 288 L250 268 L152 268 Z" fill="#18181f" stroke="#2d2d36" strokeWidth="1.5" />
              <path d="M210 218 L242 278 L216 280 L185 224 Z" fill="#121218" />

              {/* Moldura da tela inclinada do terminal PDV */}
              <g transform="rotate(-4 190 155)">
                <rect
                  x="42"
                  y="44"
                  width="292"
                  height="198"
                  rx="16"
                  fill="url(#posBodyGrad)"
                  stroke="#3b3b47"
                  strokeWidth="2.5"
                />
                {/* Leitor lateral de cartão */}
                <rect x="326" y="72" width="12" height="122" rx="5" fill="#18181e" stroke="#32323d" strokeWidth="1.5" />
                {/* Tela interna vermelha PITAKO */}
                <rect x="58" y="60" width="256" height="162" rx="8" fill="url(#posScreenGrad)" />
                {/* Reflexo diagonal sutil na tela */}
                <polygon points="58,60 198,60 120,222 58,222" fill="#ffffff" opacity="0.08" />

                {/* Marca PITAKO dentro da tela do PDV */}
                <text
                  x="186"
                  y="148"
                  textAnchor="middle"
                  fill="#ffffff"
                  fontSize="50"
                  fontWeight="900"
                  fontStyle="italic"
                  fontFamily="system-ui, -apple-system, sans-serif"
                  letterSpacing="-1.5"
                >
                  Pitako
                </text>
                <path
                  d="M126 164 C162 182, 212 182, 246 166"
                  fill="none"
                  stroke="#ffffff"
                  strokeWidth="5.5"
                  strokeLinecap="round"
                />
                <path
                  d="M235 162 L250 165 L242 178"
                  fill="none"
                  stroke="#ffffff"
                  strokeWidth="5"
                  strokeLinecap="round"
                  strokeLinejoin="round"
                />
              </g>
            </svg>
          </div>
        </section>
      </main>
    </div>
  );
}
