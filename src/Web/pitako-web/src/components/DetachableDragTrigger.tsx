"use client";

import { ExternalLink, Move } from "lucide-react";
import { useEffect, useRef, useState } from "react";

interface DetachableDragTriggerProps {
  detachHref: string;
  detachTitle: string;
  windowKey: string;
  className?: string;
  children: React.ReactNode;
}

const DRAG_THRESHOLD_PX = 24;

export function DetachableDragTrigger({
  detachHref,
  detachTitle,
  windowKey,
  className = "",
  children
}: DetachableDragTriggerProps) {
  const dragStateRef = useRef<{
    active: boolean;
    pointerId: number;
    startX: number;
    startY: number;
    detachedMode: boolean;
  }>({
    active: false,
    pointerId: -1,
    startX: 0,
    startY: 0,
    detachedMode: false
  });
  const suppressClickRef = useRef(false);
  const [dragPos, setDragPos] = useState<{ x: number; y: number } | null>(null);

  useEffect(() => {
    if (!dragPos) return;
    const clear = () => setDragPos(null);
    window.addEventListener("blur", clear);
    return () => window.removeEventListener("blur", clear);
  }, [dragPos]);

  function openDetachedPopup(screenX: number, screenY: number) {
    if (typeof window === "undefined") return;
    const availW = window.screen?.availWidth || 1280;
    const availH = window.screen?.availHeight || 800;
    const winW = Math.min(1320, Math.max(900, Math.round(availW * 0.86)));
    const winH = Math.min(880, Math.max(660, Math.round(availH * 0.86)));
    const left = Math.round(screenX - winW / 2);
    const top = Math.max(0, Math.round(screenY - 56));
    const safeName = `pitako_${windowKey.replace(/[^a-zA-Z0-9_]/g, "_")}_${Date.now()}`;
    const features = `popup=yes,width=${winW},height=${winH},left=${left},top=${top},resizable=yes,scrollbars=yes`;
    const opened = window.open(detachHref, safeName, features);
    if (opened) {
      opened.focus();
    }
  }

  function handlePointerDownCapture(e: React.PointerEvent<HTMLSpanElement>) {
    if (e.button !== 0 && e.pointerType === "mouse") return;
    dragStateRef.current = {
      active: true,
      pointerId: e.pointerId,
      startX: e.clientX,
      startY: e.clientY,
      detachedMode: false
    };
  }

  function handlePointerMoveCapture(e: React.PointerEvent<HTMLSpanElement>) {
    const st = dragStateRef.current;
    if (!st.active || st.pointerId !== e.pointerId) return;
    const dist = Math.hypot(e.clientX - st.startX, e.clientY - st.startY);
    if (!st.detachedMode && dist >= DRAG_THRESHOLD_PX) {
      st.detachedMode = true;
      try {
        e.currentTarget.setPointerCapture(e.pointerId);
      } catch {
        // Ignore capture failure on touch/synthetic events
      }
      setDragPos({ x: e.clientX, y: e.clientY });
    } else if (st.detachedMode) {
      setDragPos({ x: e.clientX, y: e.clientY });
    }
  }

  function handlePointerUpCapture(e: React.PointerEvent<HTMLSpanElement>) {
    const st = dragStateRef.current;
    if (!st.active || st.pointerId !== e.pointerId) return;
    const wasDetached = st.detachedMode;
    dragStateRef.current = {
      active: false,
      pointerId: -1,
      startX: 0,
      startY: 0,
      detachedMode: false
    };
    setDragPos(null);

    if (e.currentTarget.hasPointerCapture?.(e.pointerId)) {
      try {
        e.currentTarget.releasePointerCapture(e.pointerId);
      } catch {
        // Ignore release errors
      }
    }

    if (wasDetached) {
      suppressClickRef.current = true;
      e.preventDefault();
      e.stopPropagation();
      openDetachedPopup(e.screenX || window.screenX + e.clientX, e.screenY || window.screenY + e.clientY);
      window.setTimeout(() => {
        suppressClickRef.current = false;
      }, 150);
    }
  }

  function handlePointerCancelCapture() {
    dragStateRef.current.active = false;
    dragStateRef.current.detachedMode = false;
    setDragPos(null);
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
      className={`inline-flex select-none items-center ${className}`}
      draggable={false}
      onDragStart={(e) => e.preventDefault()}
      onPointerDownCapture={handlePointerDownCapture}
      onPointerMoveCapture={handlePointerMoveCapture}
      onPointerUpCapture={handlePointerUpCapture}
      onPointerCancelCapture={handlePointerCancelCapture}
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
    </span>
  );
}
