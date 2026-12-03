"use client";

import { BarChart3 } from "lucide-react";
import { useMemo, useState } from "react";

export interface DailySalesPoint {
  date: string;
  label: string;
  revenue: number;
  salesCount: number;
}

interface SalesHistoryChartProps {
  points: DailySalesPoint[];
  loading?: boolean;
}

function formatBrl(val: number): string {
  return val.toLocaleString("pt-BR", { style: "currency", currency: "BRL" });
}

function computeNiceAxisMax(maxValue: number): number {
  if (maxValue <= 0) return 300;
  const roughStep = maxValue / 3;
  const magnitude = Math.pow(10, Math.floor(Math.log10(roughStep)));
  const fraction = roughStep / magnitude;
  let niceFraction = 1;
  if (fraction <= 1) niceFraction = 1;
  else if (fraction <= 2) niceFraction = 2;
  else if (fraction <= 5) niceFraction = 5;
  else niceFraction = 10;
  return niceFraction * magnitude * 3;
}

function buildSmoothSvgPath(coords: Array<{ x: number; y: number }>): string {
  if (coords.length === 0) return "";
  if (coords.length === 1) return `M ${coords[0].x} ${coords[0].y}`;
  let path = `M ${coords[0].x.toFixed(2)} ${coords[0].y.toFixed(2)}`;
  for (let i = 0; i < coords.length - 1; i++) {
    const p0 = coords[i];
    const p1 = coords[i + 1];
    const midX = (p0.x + p1.x) / 2;
    path += ` C ${midX.toFixed(2)} ${p0.y.toFixed(2)}, ${midX.toFixed(2)} ${p1.y.toFixed(2)}, ${p1.x.toFixed(2)} ${p1.y.toFixed(2)}`;
  }
  return path;
}

export function SalesHistoryChart({ points, loading }: SalesHistoryChartProps) {
  const [hoveredIdx, setHoveredIdx] = useState<number | null>(null);

  const chartModel = useMemo(() => {
    const data = points.length > 0 ? points : [];
    const maxRevRaw = data.reduce((m, p) => Math.max(m, p.revenue), 0);
    const maxRev = computeNiceAxisMax(maxRevRaw);
    const maxCount = Math.max(1, data.reduce((m, p) => Math.max(m, p.salesCount), 0));

    const ticks = [maxRev, (maxRev * 2) / 3, maxRev / 3, 0];

    // Normalized SVG coordinate space (640 x 148)
    const width = 640;
    const height = 148;
    const padTop = 16;
    const padBottom = 8;
    const usableH = height - padTop - padBottom;
    const count = Math.max(1, data.length);
    const stepX = width / count;

    const lineCoords = data.map((p, idx) => {
      const x = stepX * idx + stepX / 2;
      const ratio = p.salesCount > 0 ? Math.min(1, p.salesCount / maxCount) : 0;
      const y = padTop + usableH * (1 - ratio * 0.84);
      return { x, y };
    });

    const barRects = data.map((p, idx) => {
      const xCenter = stepX * idx + stepX / 2;
      const barW = Math.min(34, Math.max(8, stepX * 0.42));
      const ratio = maxRev > 0 ? Math.min(1, Math.max(0, p.revenue / maxRev)) : 0;
      const barH = p.revenue > 0 ? Math.max(4, usableH * ratio) : 0;
      return {
        x: xCenter - barW / 2,
        y: height - padBottom - barH,
        w: barW,
        h: barH,
      };
    });

    const labelStep = data.length > 16 ? Math.ceil(data.length / 8) : data.length > 10 ? 2 : 1;

    return {
      data,
      maxRev,
      ticks,
      width,
      height,
      padTop,
      padBottom,
      lineCoords,
      barRects,
      smoothPath: buildSmoothSvgPath(lineCoords),
      labelStep,
    };
  }, [points]);

  const activePoint = hoveredIdx !== null ? chartModel.data[hoveredIdx] ?? null : null;

  return (
    <section
      data-testid="pdv-history-daily-chart"
      className="rounded-2xl border border-slate-200/90 bg-white p-4 shadow-xs"
    >
      <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-2">
          <BarChart3 className="h-4 w-4 text-violet-700" />
          <h3 className="text-sm font-extrabold text-slate-900">Faturamento por Dia</h3>
          {loading && <span className="text-[11px] font-medium text-slate-400">Atualizando...</span>}
        </div>

        <div className="flex items-center gap-4 text-[11px] font-semibold text-slate-600">
          {activePoint && (
            <span className="rounded-full bg-violet-50 px-2.5 py-0.5 text-[11px] font-bold text-violet-900">
              {activePoint.label}: {formatBrl(activePoint.revenue)} ({activePoint.salesCount}{" "}
              {activePoint.salesCount === 1 ? "venda" : "vendas"})
            </span>
          )}
          <span className="inline-flex items-center gap-1.5">
            <span className="h-2.5 w-2.5 rounded-full bg-violet-700" />
            Faturamento
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span className="h-2.5 w-2.5 rounded-full bg-violet-300 ring-1 ring-violet-400" />
            Vendas
          </span>
        </div>
      </div>

      {chartModel.data.length === 0 ? (
        <div className="flex h-40 items-center justify-center rounded-xl border border-dashed border-slate-200 text-xs text-slate-500">
          Sem dados diários disponíveis para o período selecionado.
        </div>
      ) : (
        <div className="flex gap-2">
          {/* Y-Axis BRL Labels */}
          <div className="flex w-20 shrink-0 flex-col justify-between pb-6 pt-2 text-right font-mono text-[10px] font-semibold text-slate-500">
            {chartModel.ticks.map((tick, i) => (
              <span key={i}>{formatBrl(tick)}</span>
            ))}
          </div>

          {/* Plot Area */}
          <div className="relative min-w-0 flex-1">
            <svg
              viewBox={`0 0 ${chartModel.width} ${chartModel.height}`}
              className="h-36 w-full overflow-visible"
              preserveAspectRatio="none"
            >
              <defs>
                <linearGradient id="pitakoBarGrad" x1="0" y1="0" x2="0" y2="1">
                  <stop offset="0%" stopColor="#8b5cf6" />
                  <stop offset="100%" stopColor="#6d28d9" />
                </linearGradient>
              </defs>

              {/* Horizontal Grid Lines */}
              {[0, 1, 2, 3].map((idx) => {
                const y =
                  chartModel.padTop +
                  ((chartModel.height - chartModel.padTop - chartModel.padBottom) * idx) / 3;
                return (
                  <line
                    key={idx}
                    x1={0}
                    x2={chartModel.width}
                    y1={y}
                    y2={y}
                    stroke={idx === 3 ? "#cbd5e1" : "#f1f5f9"}
                    strokeWidth={1}
                  />
                );
              })}

              {/* Revenue Bars */}
              {chartModel.barRects.map((rect, idx) => (
                <g
                  key={chartModel.data[idx].date}
                  onMouseEnter={() => setHoveredIdx(idx)}
                  onMouseLeave={() => setHoveredIdx((prev) => (prev === idx ? null : prev))}
                  className="cursor-pointer"
                >
                  <rect
                    x={rect.x}
                    y={chartModel.padTop}
                    width={Math.max(rect.w + 8, 16)}
                    height={chartModel.height - chartModel.padTop - chartModel.padBottom}
                    fill="transparent"
                  />
                  {rect.h > 0 && (
                    <rect
                      x={rect.x}
                      y={rect.y}
                      width={rect.w}
                      height={rect.h}
                      rx={4}
                      ry={4}
                      fill="url(#pitakoBarGrad)"
                      opacity={hoveredIdx === null || hoveredIdx === idx ? 0.94 : 0.65}
                    />
                  )}
                </g>
              ))}

              {/* Sales Count Smooth Line */}
              {chartModel.lineCoords.length > 1 && (
                <path
                  d={chartModel.smoothPath}
                  fill="none"
                  stroke="#c084fc"
                  strokeWidth={2.2}
                  strokeLinecap="round"
                />
              )}

              {/* Sales Count Markers */}
              {chartModel.lineCoords.map((pt, idx) => (
                <circle
                  key={`dot-${chartModel.data[idx].date}`}
                  cx={pt.x}
                  cy={pt.y}
                  r={hoveredIdx === idx ? 4.8 : 3.5}
                  fill="#ffffff"
                  stroke={hoveredIdx === idx ? "#7c3aed" : "#a855f7"}
                  strokeWidth={2}
                  onMouseEnter={() => setHoveredIdx(idx)}
                  onMouseLeave={() => setHoveredIdx((prev) => (prev === idx ? null : prev))}
                  className="cursor-pointer"
                />
              ))}
            </svg>

            {/* X-Axis Dates */}
            <div
              className="mt-1 grid text-center text-[10px] font-semibold text-slate-500"
              style={{ gridTemplateColumns: `repeat(${chartModel.data.length}, minmax(0, 1fr))` }}
            >
              {chartModel.data.map((p, idx) => (
                <span
                  key={p.date}
                  className={`truncate ${hoveredIdx === idx ? "font-extrabold text-violet-700" : ""}`}
                >
                  {idx % chartModel.labelStep === 0 || idx === chartModel.data.length - 1 ? p.label : ""}
                </span>
              ))}
            </div>
          </div>
        </div>
      )}
    </section>
  );
}
