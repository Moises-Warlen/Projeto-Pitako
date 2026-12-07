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
  Zap
} from "lucide-react";
import { apiFetch, saveSession } from "@/lib/api";

interface LoginApiResponse {
  accessToken: string;
  refreshToken?: string;
  scope: number;
  tenantId?: string | null;
}

export default function MasterLoginPage() {
  const router = useRouter();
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
    if (!statusMsg) return;
    const t = setTimeout(() => setStatusMsg(null), 4000);
    return () => clearTimeout(t);
  }, [statusMsg]);

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setLoading(true);
    setStatusMsg(null);

    try {
      const res = await apiFetch<LoginApiResponse>("/api/v1/auth/login-saas", {
        method: "POST",
        body: JSON.stringify({
          email: email.trim(),
          password
        })
      });

      if (!res.ok || !res.data) {
        setStatusMsg(res.errorMessage || "E-mail ou senha inválidos.");
        return;
      }

      saveSession({
        accessToken: res.data.accessToken,
        refreshToken: res.data.refreshToken,
        scope: "Saas",
        tenantId: res.data.tenantId ?? undefined,
        email: email.trim()
      });

      router.push("/master");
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
          storeSlug: null,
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

  return (
    <div className="relative flex min-h-screen w-full items-center justify-center overflow-hidden bg-[#050507] text-white selection:bg-red-600 selection:text-white">
      {/* Fundo fotorrealista widescreen com curvas vermelhas, cozinha desfocada e terminal PDV à direita */}
      <div
        aria-hidden="true"
        className="pointer-events-none absolute inset-0 bg-[#050507] bg-cover bg-center bg-no-repeat"
        style={{ backgroundImage: "url('/pitako-login-backdrop.jpg')" }}
      />
      {/* Gradiente sutil para legibilidade em celular/tablet sobre fundo */}
      <div
        aria-hidden="true"
        className="pointer-events-none absolute inset-0 bg-gradient-to-r from-[#050507]/85 via-[#050507]/45 to-transparent lg:from-[#050507]/35 lg:via-transparent lg:to-transparent"
      />

      {/* Grade responsiva de 3 áreas idêntica à imagem de referência */}
      <main className="relative z-10 mx-auto grid w-full max-w-[1440px] grid-cols-1 items-center gap-8 px-6 py-10 sm:px-10 lg:grid-cols-12 lg:gap-6 lg:px-14">
        {/* ESQUERDA — Logotipo PITAKO, chamada e 3 benefícios */}
        <section className="flex flex-col items-center text-center lg:col-span-4 lg:items-start lg:pl-6 lg:text-left">
          <div className="mb-4 select-none">
            <div className="inline-flex flex-col items-start">
              <span className="text-5xl font-black italic tracking-tight text-white drop-shadow sm:text-6xl">
                Pitako
              </span>
              <svg viewBox="0 0 220 34" className="-mt-1 h-7 w-44 sm:w-52" fill="none">
                <path
                  d="M18 8 C72 28, 148 28, 198 10"
                  stroke="#ef1422"
                  strokeWidth="7"
                  strokeLinecap="round"
                />
                <path
                  d="M184 5 L204 9 L194 26"
                  stroke="#ef1422"
                  strokeWidth="7"
                  strokeLinecap="round"
                  strokeLinejoin="round"
                />
              </svg>
            </div>
          </div>

          <h1 className="text-2xl font-extrabold leading-tight tracking-tight text-white sm:text-3xl lg:text-[32px]">
            Gestão inteligente
            <br />
            para <span className="text-[#ff1a24]">food service</span>
          </h1>

          <p className="mt-3 max-w-xs text-xs leading-relaxed text-zinc-300 sm:text-sm">
            Controle seu negócio, aumente suas vendas e ofereça a melhor experiência aos seus clientes.
          </p>

          <div className="mt-6 grid w-full max-w-[300px] grid-cols-3 divide-x divide-zinc-700/80 pt-2">
            <div className="flex flex-col items-center gap-1.5 px-2 text-center">
              <ShieldCheck className="h-5 w-5 text-white" />
              <span className="text-[11px] font-semibold text-zinc-200">Seguro</span>
            </div>
            <div className="flex flex-col items-center gap-1.5 px-2 text-center">
              <Zap className="h-5 w-5 text-white" />
              <span className="text-[11px] font-semibold text-zinc-200">Rápido</span>
            </div>
            <div className="flex flex-col items-center gap-1.5 px-2 text-center">
              <BarChart3 className="h-5 w-5 text-white" />
              <span className="text-[11px] font-semibold text-zinc-200">Completo</span>
            </div>
          </div>
        </section>

        {/* CENTRO — Card escuro único com Logo, E-mail, Senha, Entrar e Esqueci minha senha */}
        <section className="mx-auto w-full max-w-[400px] lg:col-span-4">
          <div className="rounded-2xl border border-white/15 bg-[#0b0b0e]/92 p-6 shadow-[0_28px_80px_rgba(0,0,0,0.9)] backdrop-blur-xl sm:p-8">
            {/* Logo PITAKO centralizado no topo do card */}
            <div className="mb-7 flex justify-center">
              <img
                src="/pitako-logo.jpg"
                alt="Pitako"
                className="h-16 w-auto rounded-xl object-contain shadow-lg"
              />
            </div>

            <form onSubmit={handleSubmit} className="space-y-4">
              <div>
                <label
                  htmlFor="login-email"
                  className="mb-1.5 flex items-center gap-2 text-xs font-bold text-white"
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
                  className="w-full rounded-lg border border-zinc-700/80 bg-[#17171c] px-3.5 py-2.5 text-sm text-white placeholder:text-zinc-500 focus:border-red-500 focus:outline-none"
                />
              </div>

              <div>
                <label
                  htmlFor="login-password"
                  className="mb-1.5 flex items-center gap-2 text-xs font-bold text-white"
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
                    className="w-full rounded-lg border border-zinc-700/80 bg-[#17171c] py-2.5 pl-3.5 pr-10 text-sm text-white placeholder:text-zinc-500 focus:border-red-500 focus:outline-none"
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
                className="inline-flex w-full items-center justify-center gap-2 rounded-lg bg-[#e50914] py-3 text-sm font-bold text-white shadow-lg shadow-red-600/25 transition hover:bg-[#c80710] disabled:opacity-50"
              >
                <LogIn className="h-4 w-4" />
                {loading ? "Validando sessão..." : "Entrar"}
              </button>

              <div className="relative flex items-center justify-center py-1">
                <span className="h-px w-full bg-zinc-800" />
                <span className="mx-3 shrink-0 rounded border border-zinc-800 bg-[#0b0b0e] px-2 py-0.5 text-[11px] font-medium text-zinc-400">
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
                    {forgotResult.link && (() => {
                      const pathOnly = forgotResult.link.replace(/^https?:\/\/[^/]+/, "");
                      const safeHref = pathOnly.startsWith("/reset-password") ? pathOnly : "/login";
                      return (
                        <Link href={safeHref} className="mt-1.5 inline-block font-bold text-amber-300 underline">
                          Abrir tela de nova senha
                        </Link>
                      );
                    })()}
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

        {/* DIREITA — Espaço livre preservando o terminal PDV PITAKO do plano de fundo em telas grandes */}
        <section aria-hidden="true" className="hidden lg:col-span-4 lg:block lg:min-h-[340px]" />
      </main>
    </div>
  );
}
