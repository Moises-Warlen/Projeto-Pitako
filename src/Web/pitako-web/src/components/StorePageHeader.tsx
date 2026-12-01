"use client";

import { ChevronRight, MessageCircle } from "lucide-react";
import { useEffect, useState } from "react";

export function StorePageHeader({
  icon,
  title,
  subtitle,
  badge,
  rightSlot,
  showMessagesShortcut = false,
}: {
  icon: React.ReactNode;
  title: string;
  subtitle?: string;
  badge?: React.ReactNode;
  rightSlot?: React.ReactNode;
  showMessagesShortcut?: boolean;
}) {
  const [unreadCount, setUnreadCount] = useState(0);

  useEffect(() => {
    if (!showMessagesShortcut || typeof window === "undefined") return;
    const handler = (ev: Event) => {
      const detail = (ev as CustomEvent<{ unreadCount?: number }>).detail;
      if (typeof detail?.unreadCount === "number") {
        setUnreadCount(detail.unreadCount);
      }
    };
    window.addEventListener("pitako:chat-unread-sync", handler);
    return () => window.removeEventListener("pitako:chat-unread-sync", handler);
  }, [showMessagesShortcut]);

  return (
    <div className="mb-5 flex flex-wrap items-center justify-between gap-4 rounded-3xl border border-slate-200/80 bg-white px-5 py-4 shadow-sm print:hidden">
      <div className="flex min-w-0 items-center gap-3.5">
        <div
          style={{
            background:
              "linear-gradient(135deg, var(--store-primary) 0%, color-mix(in srgb, var(--store-primary) 72%, #4f46e5) 100%)",
          }}
          className="flex h-12 w-12 shrink-0 items-center justify-center rounded-2xl text-white shadow-md"
        >
          {icon}
        </div>
        <div className="min-w-0">
          <div className="flex flex-wrap items-center gap-2">
            <h1 className="truncate text-xl font-extrabold tracking-tight text-slate-900 sm:text-2xl">{title}</h1>
            {badge}
          </div>
          {subtitle && <p className="mt-0.5 text-xs text-slate-500 sm:text-[13px]">{subtitle}</p>}
        </div>
      </div>

      {(rightSlot || showMessagesShortcut) && (
        <div className="flex flex-wrap items-center gap-2.5">
          {rightSlot}
          {showMessagesShortcut && (
            <button
              type="button"
              onClick={() => window.dispatchEvent(new CustomEvent("pitako:open-chat-inbox"))}
              className="relative inline-flex items-center gap-2.5 rounded-full border border-slate-200/90 bg-slate-50/90 px-4 py-2 text-xs font-bold text-slate-800 shadow-sm transition hover:border-violet-300 hover:bg-violet-50/70"
            >
              <span className="relative flex h-7 w-7 items-center justify-center rounded-full bg-violet-600 text-white">
                <MessageCircle className="h-3.5 w-3.5" />
                {unreadCount > 0 && (
                  <span className="absolute -right-1 -top-1 flex h-4 min-w-[16px] items-center justify-center rounded-full bg-rose-500 px-1 text-[9px] font-black text-white">
                    {unreadCount}
                  </span>
                )}
              </span>
              <span>Novas mensagens</span>
              <ChevronRight className="h-3.5 w-3.5 text-slate-400" />
            </button>
          )}
        </div>
      )}
    </div>
  );
}
