"use client";

import { getVisiblePageNumbers } from "@/lib/pagination";

interface ListPaginationBarProps {
  currentPage: number;
  totalPages: number;
  totalItems: number;
  startIndex: number;
  endIndex: number;
  onPageChange: (page: number) => void;
  tone?: "light" | "dark";
  itemLabel?: string;
  testId?: string;
}

/**
 * Reusable pagination footer for management lists (light admin tabs and dark modals).
 * Automatically hides itself when all items fit on page 1.
 */
export function ListPaginationBar({
  currentPage,
  totalPages,
  totalItems,
  startIndex,
  endIndex,
  onPageChange,
  tone = "light",
  itemLabel = "itens",
  testId
}: ListPaginationBarProps) {
  if (totalPages <= 1) return null;

  const isDark = tone === "dark";
  const visiblePages = getVisiblePageNumbers(currentPage, totalPages);

  return (
    <div
      data-testid={testId}
      className={`flex flex-wrap items-center justify-between gap-2 pt-3 ${
        isDark
          ? "border-t border-white/10 text-[11px] text-slate-300"
          : "border-t border-slate-200 text-xs text-slate-600"
      }`}
    >
      <span className="font-semibold">
        Mostrando {startIndex}–{endIndex} de {totalItems} {itemLabel} · Página {currentPage} de {totalPages}
      </span>

      <div className="flex flex-wrap items-center gap-1">
        <button
          type="button"
          disabled={currentPage <= 1}
          onClick={() => onPageChange(Math.max(1, currentPage - 1))}
          className={
            isDark
              ? "rounded-lg border border-white/15 bg-[#1b1330] px-2.5 py-1 font-bold text-slate-200 hover:bg-white/10 disabled:opacity-40"
              : "rounded-lg border border-slate-300 bg-white px-2.5 py-1 font-bold text-slate-700 hover:bg-slate-100 disabled:opacity-40"
          }
        >
          ‹ Anterior
        </button>

        {visiblePages.map((pg, idx) => {
          const prev = visiblePages[idx - 1];
          const showEllipsis = prev !== undefined && pg - prev > 1;
          return (
            <span key={pg} className="inline-flex items-center gap-1">
              {showEllipsis && <span className="px-1 opacity-60">…</span>}
              <button
                type="button"
                onClick={() => onPageChange(pg)}
                aria-current={pg === currentPage ? "page" : undefined}
                className={
                  pg === currentPage
                    ? isDark
                      ? "min-w-[26px] rounded-lg bg-emerald-600 px-2 py-1 font-extrabold text-white"
                      : "min-w-[26px] rounded-lg bg-slate-900 px-2 py-1 font-extrabold text-white"
                    : isDark
                      ? "min-w-[26px] rounded-lg border border-white/15 bg-[#1b1330] px-2 py-1 font-bold text-slate-200 hover:bg-white/10"
                      : "min-w-[26px] rounded-lg border border-slate-300 bg-white px-2 py-1 font-bold text-slate-700 hover:bg-slate-100"
                }
              >
                {pg}
              </button>
            </span>
          );
        })}

        <button
          type="button"
          disabled={currentPage >= totalPages}
          onClick={() => onPageChange(Math.min(totalPages, currentPage + 1))}
          className={
            isDark
              ? "rounded-lg border border-white/15 bg-[#1b1330] px-2.5 py-1 font-bold text-slate-200 hover:bg-white/10 disabled:opacity-40"
              : "rounded-lg border border-slate-300 bg-white px-2.5 py-1 font-bold text-slate-700 hover:bg-slate-100 disabled:opacity-40"
          }
        >
          Próxima ›
        </button>
      </div>
    </div>
  );
}
