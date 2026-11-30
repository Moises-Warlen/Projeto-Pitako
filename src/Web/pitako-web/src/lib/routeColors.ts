export interface OrderStatusVisual {
  code: number;
  label: string;
  fillHex: string;
  textHex: string;
  badgeBgClass: string;
  badgeTextClass: string;
}

/**
 * Reserved order-status marker colors:
 * - Received / Accepted (1, 2): Orange (#f97316)
 * - InPreparation (3): Purple (#9333ea)
 * - Ready (4): Green (#16a34a)
 * Route colors MUST never collide with orange, purple, or green hues.
 */
export const ORDER_STATUS_VISUALS: Record<number, OrderStatusVisual> = {
  1: {
    code: 1,
    label: "Novo pedido",
    fillHex: "#f97316",
    textHex: "#ffffff",
    badgeBgClass: "bg-orange-100",
    badgeTextClass: "text-orange-800",
  },
  2: {
    code: 2,
    label: "Recebido / Aceito",
    fillHex: "#f97316",
    textHex: "#ffffff",
    badgeBgClass: "bg-orange-100",
    badgeTextClass: "text-orange-800",
  },
  3: {
    code: 3,
    label: "Em preparo",
    fillHex: "#9333ea",
    textHex: "#ffffff",
    badgeBgClass: "bg-purple-100",
    badgeTextClass: "text-purple-800",
  },
  4: {
    code: 4,
    label: "Pronto",
    fillHex: "#16a34a",
    textHex: "#ffffff",
    badgeBgClass: "bg-emerald-100",
    badgeTextClass: "text-emerald-800",
  },
  5: {
    code: 5,
    label: "Em entrega",
    fillHex: "#0ea5e9",
    textHex: "#ffffff",
    badgeBgClass: "bg-sky-100",
    badgeTextClass: "text-sky-800",
  },
  6: {
    code: 6,
    label: "Concluído",
    fillHex: "#475569",
    textHex: "#ffffff",
    badgeBgClass: "bg-slate-100",
    badgeTextClass: "text-slate-700",
  },
  7: {
    code: 7,
    label: "Cancelado",
    fillHex: "#dc2626",
    textHex: "#ffffff",
    badgeBgClass: "bg-rose-100",
    badgeTextClass: "text-rose-700",
  },
};

/**
 * High-contrast palette strictly avoiding Orange (hues ~15-55),
 * Green (hues ~75-170), and Purple (hues ~245-325).
 */
export const EXCLUSIVE_ROUTE_PALETTE: readonly string[] = [
  "#0284c7", // Sky Blue
  "#e11d48", // Crimson Rose
  "#1d4ed8", // Cobalt Blue
  "#facc15", // Canary Yellow (~54 deg, clearly distinct from Orange)
  "#0891b2", // Deep Cyan
  "#b91c1c", // Brick Red
  "#db2777", // Hot Pink
  "#2563eb", // Royal Blue
  "#0e7490", // Dark Cyan
  "#0369a1", // Ocean Blue
  "#be123c", // Ruby Red
  "#f43f5e", // Coral Rose
];

function hexToRgb(hex: string): { r: number; g: number; b: number } | null {
  const clean = hex.trim().replace(/^#/, "");
  if (!/^[0-9a-fA-F]{6}$/.test(clean)) return null;
  return {
    r: parseInt(clean.slice(0, 2), 16),
    g: parseInt(clean.slice(2, 4), 16),
    b: parseInt(clean.slice(4, 6), 16),
  };
}

function rgbToHue(r: number, g: number, b: number): { h: number; s: number; l: number } {
  const rn = r / 255;
  const gn = g / 255;
  const bn = b / 255;
  const max = Math.max(rn, gn, bn);
  const min = Math.min(rn, gn, bn);
  const l = (max + min) / 2;
  const d = max - min;
  if (d === 0) return { h: 0, s: 0, l };
  const s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
  let h = 0;
  switch (max) {
    case rn:
      h = (gn - bn) / d + (gn < bn ? 6 : 0);
      break;
    case gn:
      h = (bn - rn) / d + 2;
      break;
    case bn:
      h = (rn - gn) / d + 4;
      break;
  }
  return { h: h * 60, s, l };
}

function hslToHex(h: number, sPct: number, lPct: number): string {
  const s = sPct / 100;
  const l = lPct / 100;
  const k = (n: number) => (n + h / 30) % 12;
  const a = s * Math.min(l, 1 - l);
  const f = (n: number) => l - a * Math.max(-1, Math.min(k(n) - 3, Math.min(9 - k(n), 1)));
  const toHex = (x: number) =>
    Math.round(255 * x)
      .toString(16)
      .padStart(2, "0");
  return `#${toHex(f(0))}${toHex(f(8))}${toHex(f(4))}`;
}

/**
 * Returns true if a color falls inside forbidden Orange, Green, or Purple hue bands.
 */
export function isForbiddenStatusHue(hex: string): boolean {
  const rgb = hexToRgb(hex);
  if (!rgb) return true;
  const { h, s } = rgbToHue(rgb.r, rgb.g, rgb.b);
  if (s < 0.15) return false;
  // Orange (~12..46 deg), Green (~72..172 deg), Purple (~250..325 deg)
  if (h >= 12 && h <= 46) return true;
  if (h >= 72 && h <= 172) return true;
  if (h >= 250 && h <= 325) return true;
  return false;
}

// Allowed safe hue intervals outside orange (12-46), green (72-172), and purple (250-325):
const SAFE_HUE_INTERVALS: ReadonlyArray<readonly [number, number]> = [
  [335, 358], // Ruby / Rose-Red
  [185, 240], // Cyan / Cobalt Blue
  [50, 66],   // Pure Gold / Warm Yellow
  [0, 10],    // Crimson
];

function generateOverflowRouteColor(usedHexes: Set<string>, saltIndex: number): string {
  let attempt = saltIndex;
  while (attempt < saltIndex + 720) {
    const interval = SAFE_HUE_INTERVALS[attempt % SAFE_HUE_INTERVALS.length];
    const span = interval[1] - interval[0];
    const step = Math.floor(attempt / SAFE_HUE_INTERVALS.length);
    const hue = interval[0] + ((step * 11) % Math.max(1, span));
    const sat = 78 + ((step * 7) % 18); // 78%..95%
    const light = 36 + ((step * 13) % 24); // 36%..59%
    const candidate = hslToHex(hue, sat, light).toLowerCase();
    if (!isForbiddenStatusHue(candidate) && !usedHexes.has(candidate)) {
      return candidate;
    }
    attempt += 1;
  }
  return "#0284c7";
}

export interface ActiveRouteColorSubject {
  id: string;
  courierId?: string;
  assignedAtUtc?: string;
}

/**
 * Distributes exclusive colors across all currently active routes.
 * - Preserves existing color for a route that remains active.
 * - Never assigns the same color to two simultaneous active routes.
 * - Releases colors once a route ends (is omitted from activeRuns).
 * - Never assigns Orange, Purple, or Green.
 */
export function assignExclusiveRouteColors(
  activeRuns: readonly ActiveRouteColorSubject[],
  previousMap: Readonly<Record<string, string>> = {}
): Record<string, string> {
  const next: Record<string, string> = {};
  const used = new Set<string>();

  // First pass: preserve valid, non-colliding, non-forbidden colors from still-active runs.
  for (const run of activeRuns) {
    const prev = previousMap[run.id]?.toLowerCase();
    if (prev && !used.has(prev) && !isForbiddenStatusHue(prev)) {
      next[run.id] = prev;
      used.add(prev);
    }
  }

  // Second pass: assign fresh exclusive colors to remaining active runs.
  let overflowSeed = 0;
  for (const run of activeRuns) {
    if (next[run.id]) continue;
    const freePaletteHex = EXCLUSIVE_ROUTE_PALETTE.find(
      (hex) => !used.has(hex.toLowerCase()) && !isForbiddenStatusHue(hex)
    );
    const chosen = (
      freePaletteHex ?? generateOverflowRouteColor(used, overflowSeed++)
    ).toLowerCase();
    next[run.id] = chosen;
    used.add(chosen);
  }

  return next;
}

export interface RouteAssignmentInfo {
  runId: string;
  runCode: string;
  courierId: string;
  courierName: string | null;
  routeColor: string;
  stopSequence: number;
  runStatus: string;
}

export interface OrderMarkerAppearance {
  fillHex: string;
  ringHex: string | null;
  textHex: string;
  statusLabel: string;
  routeColor: string | null;
  courierName: string | null;
  runCode: string | null;
}

export function getOrderMarkerAppearance(
  statusCode: number,
  assignment?: RouteAssignmentInfo | null
): OrderMarkerAppearance {
  const base = ORDER_STATUS_VISUALS[statusCode] ?? {
    code: statusCode,
    label: `Status ${statusCode}`,
    fillHex: "#f97316",
    textHex: "#ffffff",
    badgeBgClass: "bg-slate-100",
    badgeTextClass: "text-slate-700",
  };

  // Dispatched orders (5) adopt their active route's exclusive color if assigned,
  // whereas Received/Accepted (1,2), InPreparation (3), and Ready (4) strictly use
  // their reserved status color as fillHex with an exclusive route ring when assigned.
  const routeColor = assignment?.routeColor ?? null;
  const fillHex = statusCode === 5 && routeColor ? routeColor : base.fillHex;

  return {
    fillHex,
    ringHex: routeColor,
    textHex: base.textHex,
    statusLabel: base.label,
    routeColor,
    courierName: assignment?.courierName ?? null,
    runCode: assignment?.runCode ?? null,
  };
}
