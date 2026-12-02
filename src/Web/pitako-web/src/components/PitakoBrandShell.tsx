"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useRef, useState } from "react";
import { AlertTriangle, Bell, CheckCheck, CreditCard, Headphones, LogIn, LogOut, Menu, X } from "lucide-react";
import { logoutSession } from "@/lib/api";

export interface MasterBellNotification {
  id: string;
  notificationRecordId?: string | null;
  category: string;
  title: string;
  detail: string;
  occurredAtUtc: string;
  isRead: boolean;
  targetTab: string;
  targetFilter?: string | null;
}

/**
 * Identidade visual exclusiva da plataforma PITAKO (vermelho, branco e preto).
 * Nunca deve ser utilizada em cardápios públicos, QR Code de mesa, Totem ou comprovantes das lojas clientes.
 */
export function PitakoBrandShell({
  title,
  subtitle,
  showMasterLogoff = false,
  masterNotifications,
  children
}: {
  title: string;
  subtitle?: string;
  showMasterLogoff?: boolean;
  masterNotifications?: {
    unreadCount: number;
    items: MasterBellNotification[];
    onSelectNotification: (item: MasterBellNotification) => void;
    onMarkAllRead?: () => void;
  };
  children: React.ReactNode;
}) {
  const router = useRouter();
  const [menuOpen, setMenuOpen] = useState(false);
  const [loggingOut, setLoggingOut] = useState(false);
  const [notifOpen, setNotifOpen] = useState(false);
  const notifContainerRef = useRef<HTMLDivElement | null>(null);

  useEffect(() => {
    if (!notifOpen) return;
    function handleOutside(ev: MouseEvent) {
      if (notifContainerRef.current && !notifContainerRef.current.contains(ev.target as Node)) {
        setNotifOpen(false);
      }
    }
    document.addEventListener("mousedown", handleOutside);
    return () => document.removeEventListener("mousedown", handleOutside);
  }, [notifOpen]);

  async function handleLogoff() {
    if (loggingOut) return;
    setLoggingOut(true);
    await logoutSession();
    router.replace("/login");
  }

  return (
    <div className="min-h-screen w-full max-w-full overflow-x-clip bg-zinc-950 text-zinc-100">
      <header className="sticky top-0 z-40 w-full border-b border-zinc-800 bg-zinc-950/95 backdrop-blur-sm">
        <div className="mx-auto flex max-w-7xl items-center justify-between gap-3 px-3 py-3 sm:px-6 sm:py-4 2xl:max-w-[1640px] min-[1920px]:max-w-[94%]">
          <div className="flex items-center gap-3">
            <Link href={showMasterLogoff ? "/master" : "/"} className="flex shrink-0 items-center">
              <img
                src="/pitako-logo.jpg"
                alt="Logo Oficial PITAKO"
                width={60}
                height={40}
                className="h-9 w-[54px] shrink-0 rounded-lg object-contain shadow-sm sm:h-10 sm:w-[60px]"
              />
            </Link>
          </div>

          {showMasterLogoff ? (
            <div className="flex items-center gap-2.5">
              {masterNotifications && (
                <div ref={notifContainerRef} className="relative">
                  <button
                    type="button"
                    aria-label="Central de Notificações Master"
                    aria-expanded={notifOpen}
                    onClick={() => setNotifOpen((prev) => !prev)}
                    className={`relative inline-flex items-center gap-1.5 rounded-lg border px-2.5 py-2 text-xs font-bold transition sm:px-3 ${
                      masterNotifications.unreadCount > 0
                        ? "border-amber-500/60 bg-amber-500/15 text-amber-300 shadow-sm hover:bg-amber-500/25"
                        : "border-zinc-700 bg-zinc-900 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-200"
                    }`}
                  >
                    <Bell className={`h-4 w-4 ${masterNotifications.unreadCount > 0 ? "text-amber-300" : ""}`} />
                    {masterNotifications.unreadCount > 0 && (
                      <span className="inline-flex min-w-[18px] items-center justify-center rounded-full bg-red-600 px-1.5 py-0.5 text-[10px] font-black leading-none text-white">
                        {masterNotifications.unreadCount > 99 ? "99+" : masterNotifications.unreadCount}
                      </span>
                    )}
                  </button>

                  {notifOpen && (
                    <div className="absolute right-0 z-50 mt-2 w-80 overflow-hidden rounded-xl border border-zinc-700 bg-zinc-900 shadow-2xl sm:w-96">
                      <div className="flex items-center justify-between border-b border-zinc-800 px-4 py-3">
                        <div>
                          <p className="text-xs font-bold text-white">Notificações | Alertas Master</p>
                          <p className="text-[11px] text-zinc-400">
                            {masterNotifications.unreadCount > 0
                              ? `${masterNotifications.unreadCount} pendência(s) — clique para abrir`
                              : "Nenhuma novidade pendente"}
                          </p>
                        </div>
                        {masterNotifications.onMarkAllRead && masterNotifications.unreadCount > 0 && (
                          <button
                            type="button"
                            onClick={() => {
                              masterNotifications.onMarkAllRead?.();
                            }}
                            className="inline-flex items-center gap-1 rounded-md border border-zinc-700 px-2 py-1 text-[10px] font-semibold text-zinc-300 hover:bg-zinc-800"
                          >
                            <CheckCheck className="h-3 w-3" />
                            <span>Marcar lidas</span>
                          </button>
                        )}
                      </div>

                      <div className="max-h-80 divide-y divide-zinc-800 overflow-y-auto">
                        {masterNotifications.items.length === 0 ? (
                          <p className="p-4 text-center text-xs text-zinc-400">Tudo em dia por aqui.</p>
                        ) : (
                          masterNotifications.items.map((item) => {
                            const IconComp =
                              item.category === "chamado"
                                ? Headphones
                                : item.category === "vencimento"
                                  ? CreditCard
                                  : item.category === "webhook"
                                    ? AlertTriangle
                                    : Bell;
                            const iconColor =
                              item.category === "chamado"
                                ? "text-sky-400 bg-sky-500/15"
                                : item.category === "vencimento"
                                  ? "text-amber-400 bg-amber-500/15"
                                  : item.category === "webhook"
                                    ? "text-rose-400 bg-rose-500/15"
                                    : "text-emerald-400 bg-emerald-500/15";
                            return (
                              <button
                                key={item.id}
                                type="button"
                                onClick={() => {
                                  setNotifOpen(false);
                                  masterNotifications.onSelectNotification(item);
                                }}
                                className={`flex w-full items-start gap-3 px-4 py-3 text-left transition hover:bg-zinc-800/80 ${
                                  item.isRead ? "opacity-65" : "bg-zinc-900"
                                }`}
                              >
                                <span className={`mt-0.5 flex h-8 w-8 shrink-0 items-center justify-center rounded-lg ${iconColor}`}>
                                  <IconComp className="h-4 w-4" />
                                </span>
                                <div className="min-w-0 flex-1">
                                  <p className="truncate text-xs font-bold text-white">{item.title}</p>
                                  <p className="mt-0.5 truncate text-[11px] text-zinc-400">{item.detail}</p>
                                  <p className="mt-0.5 text-[10px] text-zinc-500">
                                    {new Date(item.occurredAtUtc).toLocaleString("pt-BR")}
                                  </p>
                                </div>
                              </button>
                            );
                          })
                        )}
                      </div>
                    </div>
                  )}
                </div>
              )}

              <button
                type="button"
                disabled={loggingOut}
                onClick={() => void handleLogoff()}
                className="inline-flex items-center gap-1.5 rounded-lg bg-red-600 px-3.5 py-2 text-xs font-bold text-white shadow-sm transition hover:bg-red-700 disabled:opacity-60 sm:text-sm"
              >
                <LogOut className="h-4 w-4" />
                {loggingOut ? "Saindo..." : "Logoff"}
              </button>
            </div>
          ) : (
            <>
              <button
                type="button"
                onClick={() => setMenuOpen((prev) => !prev)}
                aria-label="Abrir menu PITAKO"
                className="inline-flex h-9 w-9 items-center justify-center rounded-lg border border-zinc-800 bg-zinc-900 text-zinc-200 md:hidden"
              >
                {menuOpen ? <X className="h-4 w-4" /> : <Menu className="h-4 w-4" />}
              </button>
              <nav className="hidden flex-wrap items-center gap-3 text-sm md:flex">
                <Link href="/login" className="flex items-center gap-1.5 rounded-lg bg-red-600 px-3.5 py-1.5 font-medium text-white hover:bg-red-700">
                  <LogIn className="h-4 w-4" />
                  Entrar
                </Link>
              </nav>
            </>
          )}
        </div>

        {!showMasterLogoff && menuOpen && (
          <nav className="flex flex-col gap-1.5 border-t border-zinc-800 bg-zinc-900/90 px-3 py-3 text-sm md:hidden">
            <Link href="/login" onClick={() => setMenuOpen(false)} className="flex items-center justify-center gap-2 rounded-lg bg-red-600 px-3 py-2 font-semibold text-white">
              <LogIn className="h-4 w-4" /> Entrar
            </Link>
          </nav>
        )}
      </header>
      <main className="mx-auto w-full max-w-7xl px-3 py-5 sm:px-6 sm:py-8 2xl:max-w-[1640px] min-[1920px]:max-w-[94%]">
        <div className="mb-6 border-b border-zinc-800 pb-4 sm:mb-8 sm:pb-5">
          <h1 className="text-xl font-bold text-white sm:text-2xl">{title}</h1>
          {subtitle && <p className="mt-1 text-xs text-zinc-400 sm:text-sm">{subtitle}</p>}
        </div>
        {children}
      </main>
    </div>
  );
}
