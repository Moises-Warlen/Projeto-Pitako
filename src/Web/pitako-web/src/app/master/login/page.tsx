"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { Eye, EyeOff, Lock, LogIn, Mail, ShieldCheck } from "lucide-react";
import { PitakoBrandShell } from "@/components/PitakoBrandShell";
import { apiFetch, saveSession } from "@/lib/api";

interface LoginApiResponse {
  accessToken: string;
  scope: number;
  tenantId?: string | null;
}

export default function MasterSaasLoginPage() {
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
        body: JSON.stringify({ email: email.trim(), password })
      });

      if (!res.ok || !res.data) {
        setStatusMsg(res.errorMessage || "Credenciais inválidas para o Painel Master.");
        return;
      }

      saveSession({
        accessToken: res.data.accessToken,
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
    <PitakoBrandShell
      title="Acesso Administrativo Master"
      subtitle="Área exclusiva da administração SaaS PITAKO (sessão isolada dos estabelecimentos)."
    >
      <div className="mx-auto max-w-md rounded-2xl border border-zinc-800 bg-zinc-900 p-6 shadow-2xl sm:p-8">
        <div className="mb-6 flex items-center justify-center gap-2 text-xs font-bold uppercase tracking-wider text-red-400">
          <ShieldCheck className="h-4 w-4" />
          Painel Master SaaS
        </div>

        <form onSubmit={handleSubmit} className="space-y-4">
          <div>
            <label htmlFor="master-email" className="mb-1.5 flex items-center gap-2 text-xs font-semibold text-zinc-300">
              <Mail className="h-3.5 w-3.5" />
              E-mail Master
            </label>
            <input
              id="master-email"
              type="email"
              autoComplete="email"
              value={email}
              onChange={(e) => setEmail(e.target.value)}
              placeholder="Digite seu e-mail..."
              required
              className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3.5 py-2.5 text-sm text-white placeholder:text-zinc-500 focus:border-red-500 focus:outline-none"
            />
          </div>

          <div>
            <label htmlFor="master-password" className="mb-1.5 flex items-center gap-2 text-xs font-semibold text-zinc-300">
              <Lock className="h-3.5 w-3.5" />
              Senha
            </label>
            <div className="relative">
              <input
                id="master-password"
                type={showPassword ? "text" : "password"}
                autoComplete="current-password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                placeholder="Digite sua senha..."
                required
                className="w-full rounded-lg border border-zinc-700 bg-zinc-950 py-2.5 pl-3.5 pr-10 text-sm text-white placeholder:text-zinc-500 focus:border-red-500 focus:outline-none"
              />
              <button
                type="button"
                onClick={() => setShowPassword((prev) => !prev)}
                aria-label={showPassword ? "Ocultar senha" : "Visualizar senha"}
                className="absolute right-2.5 top-1/2 -translate-y-1/2 rounded p-1 text-zinc-400 hover:text-white"
              >
                {showPassword ? <EyeOff className="h-4 w-4" /> : <Eye className="h-4 w-4" />}
              </button>
            </div>
          </div>

          {statusMsg && (
            <div role="alert" className="rounded-lg border border-red-500/40 bg-red-950/60 p-3 text-xs text-red-200">
              {statusMsg}
            </div>
          )}

          <button
            type="submit"
            disabled={loading}
            className="inline-flex w-full items-center justify-center gap-2 rounded-lg bg-red-600 py-2.5 text-sm font-bold text-white hover:bg-red-700 disabled:opacity-50"
          >
            <LogIn className="h-4 w-4" />
            {loading ? "Validando sessão..." : "Entrar no Painel Master"}
          </button>

          <div className="pt-1 text-center">
            <button
              type="button"
              onClick={() => {
                setForgotOpen((prev) => !prev);
                setForgotEmail(email);
                setForgotResult(null);
              }}
              className="text-xs font-medium text-zinc-400 underline hover:text-white"
            >
              Esqueci minha senha
            </button>
          </div>
        </form>

        {forgotOpen && (
          <form onSubmit={handleForgotSubmit} className="mt-5 space-y-3 rounded-xl border border-zinc-800 bg-zinc-950 p-4">
            <p className="text-xs font-bold text-white">Recuperar acesso Master</p>
            <input
              type="email"
              autoComplete="email"
              required
              value={forgotEmail}
              onChange={(e) => setForgotEmail(e.target.value)}
              placeholder="seu@email.com.br"
              className="w-full rounded-lg border border-zinc-700 bg-zinc-900 px-3 py-2 text-xs text-white"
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
              {forgotLoading ? "Enviando e-mail..." : "Enviar recuperação"}
            </button>
          </form>
        )}
      </div>
    </PitakoBrandShell>
  );
}
