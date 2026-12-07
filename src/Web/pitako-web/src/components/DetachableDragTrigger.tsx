"use client";

import { ExternalLink, Move, X } from "lucide-react";
import { useEffect, useRef, useState } from "react";

interface DetachableDragTriggerProps {
  detachHref: string;
  detachTitle: string;
  windowKey: string;
  className?: string;
  children: React.ReactNode;
}

const DRAG_THRESHOLD_PX = 12;

export function DetachableDragTrigger({
  detachHref,
  detachTitle,
  windowKey,
  className = "",
  children
}: DetachableDragTriggerProps) {
  const containerRef = useRef<HTMLSpanElement | null>(null);
  const dragStateRef = useRef<{
    active: boolean;
    pointerId: number;
    startX: number;
    startY: number;
    lastScreenX: number;
    lastScreenY: number;
    detachedMode: boolean;
  }>({
    active: false,
    pointerId: -1,
    startX: 0,
    startY: 0,
    lastScreenX: 0,
    lastScreenY: 0,
    detachedMode: false
  });
  const suppressClickRef = useRef(false);
  const cleanupWinListenersRef = useRef<(() => void) | null>(null);

  const [dragPos, setDragPos] = useState<{ x: number; y: number } | null>(null);
  const [blockedFallbackUrl, setBlockedFallbackUrl] = useState<string | null>(null);

  useEffect(() => {
    return () => {
      cleanupWinListenersRef.current?.();
      if (typeof document !== "undefined") {
        document.body.style.cursor = "";
        document.body.style.userSelect = "";
      }
    };
  }, []);

  function openDetachedPopup(screenX: number, screenY: number) {
    if (typeof window === "undefined") return;
    const availW = window.screen?.availWidth || 1280;
    const availH = window.screen?.availHeight || 800;
    const winW = Math.min(1320, Math.max(900, Math.round(availW * 0.86)));
    const winH = Math.min(880, Math.max(660, Math.round(availH * 0.86)));
    const left = Math.round(screenX - winW / 2);
    const top = Math.max(0, Math.round(screenY - 56));
    const safeName = `pitako_${windowKey.replace(/[^a-zA-Z0-9_]/g, "_")}_${Date.now()}`;
    const targetUrl = new URL(detachHref, window.location.origin).toString();
    const features = `popup=yes,width=${winW},height=${winH},left=${left},top=${top},resizable=yes,scrollbars=yes`;

    let opened = window.open(targetUrl, safeName, features);
    if (!opened) {
      opened = window.open(targetUrl, "_blank", "noopener,noreferrer");
    }

    if (opened) {
      setBlockedFallbackUrl(null);
      try {
        opened.focus();
      } catch {
        // Ignore cross-window focus failure
      }
    } else {
      setBlockedFallbackUrl(targetUrl);
    }
  }

  function finishDrag(wasDetached: boolean, pointerId: number, screenX: number, screenY: number) {
    cleanupWinListenersRef.current?.();
    cleanupWinListenersRef.current = null;

    dragStateRef.current.active = false;
    dragStateRef.current.detachedMode = false;
    setDragPos(null);

    if (typeof document !== "undefined") {
      document.body.style.cursor = "";
      document.body.style.userSelect = "";
    }

    const el = containerRef.current;
    if (el && el.hasPointerCapture?.(pointerId)) {
      try {
        el.releasePointerCapture(pointerId);
      } catch {
        // Ignore release errors
      }
    }

    if (wasDetached) {
      suppressClickRef.current = true;
      openDetachedPopup(screenX, screenY);
      window.setTimeout(() => {
        suppressClickRef.current = false;
      }, 250);
    }
  }

  function handlePointerDownCapture(e: React.PointerEvent<HTMLSpanElement>) {
    if (e.button !== 0 && e.pointerType === "mouse") return;
    cleanupWinListenersRef.current?.();

    const startScreenX = e.screenX || window.screenX + e.clientX;
    const startScreenY = e.screenY || window.screenY + e.clientY;
    dragStateRef.current = {
      active: true,
      pointerId: e.pointerId,
      startX: e.clientX,
      startY: e.clientY,
      lastScreenX: startScreenX,
      lastScreenY: startScreenY,
      detachedMode: false
    };

    const onWinMove = (ev: PointerEvent) => {
      const st = dragStateRef.current;
      if (!st.active || ev.pointerId !== st.pointerId) return;
      st.lastScreenX = ev.screenX || window.screenX + ev.clientX;
      st.lastScreenY = ev.screenY || window.screenY + ev.clientY;

      const dist = Math.hypot(ev.clientX - st.startX, ev.clientY - st.startY);
      if (!st.detachedMode && dist >= DRAG_THRESHOLD_PX) {
        st.detachedMode = true;
        try {
          containerRef.current?.setPointerCapture(ev.pointerId);
        } catch {
          // Capture may fail on synthetic events; window listeners still track
        }
        if (typeof document !== "undefined") {
          document.body.style.cursor = "grabbing";
          document.body.style.userSelect = "none";
          window.getSelection()?.removeAllRanges();
        }
      }

      if (st.detachedMode) {
        const clampedX = Math.max(12, Math.min(window.innerWidth - 260, ev.clientX));
        const clampedY = Math.max(12, Math.min(window.innerHeight - 52, ev.clientY));
        setDragPos({ x: clampedX, y: clampedY });
      }
    };

    const onWinUp = (ev: PointerEvent) => {
      const st = dragStateRef.current;
      if (!st.active || ev.pointerId !== st.pointerId) return;
      const wasDetached = st.detachedMode;
      const sx = ev.screenX || st.lastScreenX || window.screenX + ev.clientX;
      const sy = ev.screenY || st.lastScreenY || window.screenY + ev.clientY;
      if (wasDetached) {
        ev.preventDefault();
        ev.stopPropagation();
      }
      finishDrag(wasDetached, ev.pointerId, sx, sy);
    };

    const onWinCancel = (ev: PointerEvent) => {
      const st = dragStateRef.current;
      if (!st.active || ev.pointerId !== st.pointerId) return;
      finishDrag(false, ev.pointerId, st.lastScreenX, st.lastScreenY);
    };

    window.addEventListener("pointermove", onWinMove, true);
    window.addEventListener("pointerup", onWinUp, true);
    window.addEventListener("pointercancel", onWinCancel, true);
    cleanupWinListenersRef.current = () => {
      window.removeEventListener("pointermove", onWinMove, true);
      window.removeEventListener("pointerup", onWinUp, true);
      window.removeEventListener("pointercancel", onWinCancel, true);
    };
  }

  function handleClickCapture(e: React.MouseEvent<HTMLSpanElement>) {
    if (suppressClickRef.current) {
      e.preventDefault();
      e.stopPropagation();
      suppressClickRef.current = false;
    }
  }

  return (
    <span
      ref={containerRef}
      style={{ WebkitUserDrag: "none", touchAction: "none" } as React.CSSProperties}
      className={`inline-flex select-none items-center ${className}`}
      draggable={false}
      onDragStart={(e) => e.preventDefault()}
      onPointerDownCapture={handlePointerDownCapture}
      onClickCapture={handleClickCapture}
      title={`${detachTitle} — clique para abrir aqui, ou segure e arraste para outra tela`}
    >
      {children}
      {dragPos && (
        <span
          data-testid="detach-drag-ghost"
          style={{ left: dragPos.x + 14, top: dragPos.y + 14 }}
          className="pointer-events-none fixed z-[9999] inline-flex items-center gap-2 rounded-2xl border border-indigo-400/60 bg-slate-950/95 px-3.5 py-2 text-xs font-extrabold text-white shadow-2xl"
        >
          <Move className="h-3.5 w-3.5 text-indigo-300" />
          <span>Solte na tela desejada: {detachTitle}</span>
          <ExternalLink className="h-3.5 w-3.5 text-emerald-300" />
        </span>
      )}
      {blockedFallbackUrl && (
        <div
          data-testid="detach-popup-fallback"
          className="fixed left-1/2 top-4 z-[9999] flex -translate-x-1/2 items-center gap-2.5 rounded-2xl border border-amber-300 bg-slate-950 px-4 py-2.5 text-xs font-bold text-white shadow-2xl"
        >
          <span>Pop-up bloqueado pelo navegador:</span>
          <a
            href={blockedFallbackUrl}
            target="_blank"
            rel="noopener noreferrer"
            onClick={() => setBlockedFallbackUrl(null)}
            className="inline-flex items-center gap-1 rounded-xl bg-emerald-500 px-3 py-1 text-slate-950 hover:bg-emerald-400"
          >
            <ExternalLink className="h-3.5 w-3.5" /> Abrir {detachTitle}
          </a>
          <button
            type="button"
            onClick={() => setBlockedFallbackUrl(null)}
            aria-label="Fechar aviso"
            className="rounded-lg p-1 text-slate-400 hover:text-white"
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      )}
    </span>
  );
}
