export interface OfflinePdvReceiptLine {
  id: string;
  productId?: string;
  variationId?: string;
  imgSrc?: string | null;
  title: string;
  detail: string;
  note?: string;
  quantity: number;
  unitPrice: number;
  total: number;
}

export interface OfflinePdvSaleRecord {
  idempotencyKey: string;
  tenantKey: string;
  localReceiptNumber: string;
  createdAtUtc: string;
  payload: Record<string, unknown>;
  receiptPreview: {
    grossAmount: number;
    discountAmount: number;
    netTotalAmount: number;
    fulfillmentMode: 1 | 2 | 3;
    totalChangeGiven: number;
    customerName?: string | null;
    customerCpf?: string | null;
    operatorName?: string | null;
    lines: OfflinePdvReceiptLine[];
    payments: { methodLabel: string; allocated: number; tendered: number; change: number }[];
  };
  attempts: number;
  lastError?: string | null;
}

export interface OfflineCourierActionRecord {
  id: string;
  userKey: string;
  kind: "start_run" | "confirm_stop" | "occurrence";
  path: string;
  label: string;
  payload?: Record<string, unknown>;
  createdAtUtc: string;
  attempts: number;
  lastError?: string | null;
}

export interface OfflineGpsPingRecord {
  id: string;
  userKey: string;
  latitude: number;
  longitude: number;
  activeDispatchRunId?: string | null;
  speedKmh?: number | null;
  recordedAtUtc: string;
}

const DB_NAME = "pitako-offline-v1";
const DB_VERSION = 1;
const STORE_SNAPSHOTS = "snapshots";
const STORE_PDV_SALES = "pdv_sales_queue";
const STORE_COURIER_ACTIONS = "courier_actions_queue";
const STORE_COURIER_GPS = "courier_gps_queue";

const FALLBACK_PREFIX = "pitako_offline_fb_";

export function createOfflineId(prefix = "off"): string {
  if (typeof crypto !== "undefined" && typeof crypto.randomUUID === "function") {
    return `${prefix}-${crypto.randomUUID()}`;
  }
  return `${prefix}-${Date.now()}-${Math.random().toString(36).slice(2, 10)}`;
}

export function isOfflineOrNetworkFailure(status: number): boolean {
  if (status === 0) return true;
  if (typeof navigator !== "undefined" && !navigator.onLine && status >= 500) return true;
  return false;
}

function openOfflineDb(): Promise<IDBDatabase | null> {
  if (typeof window === "undefined" || typeof indexedDB === "undefined") {
    return Promise.resolve(null);
  }

  return new Promise((resolve) => {
    try {
      const req = indexedDB.open(DB_NAME, DB_VERSION);
      req.onupgradeneeded = () => {
        const db = req.result;
        if (!db.objectStoreNames.contains(STORE_SNAPSHOTS)) {
          db.createObjectStore(STORE_SNAPSHOTS, { keyPath: "key" });
        }
        if (!db.objectStoreNames.contains(STORE_PDV_SALES)) {
          db.createObjectStore(STORE_PDV_SALES, { keyPath: "idempotencyKey" });
        }
        if (!db.objectStoreNames.contains(STORE_COURIER_ACTIONS)) {
          db.createObjectStore(STORE_COURIER_ACTIONS, { keyPath: "id" });
        }
        if (!db.objectStoreNames.contains(STORE_COURIER_GPS)) {
          db.createObjectStore(STORE_COURIER_GPS, { keyPath: "id" });
        }
      };
      req.onsuccess = () => resolve(req.result);
      req.onerror = () => resolve(null);
      req.onblocked = () => resolve(null);
    } catch {
      resolve(null);
    }
  });
}

function readFallback<T>(key: string, emptyValue: T): T {
  if (typeof window === "undefined") return emptyValue;
  try {
    const raw = window.localStorage.getItem(`${FALLBACK_PREFIX}${key}`);
    return raw ? (JSON.parse(raw) as T) : emptyValue;
  } catch {
    return emptyValue;
  }
}

function writeFallback<T>(key: string, value: T): void {
  if (typeof window === "undefined") return;
  try {
    window.localStorage.setItem(`${FALLBACK_PREFIX}${key}`, JSON.stringify(value));
  } catch {
    // quota excedida
  }
}

async function idbGetAll<T>(storeName: string, fallbackKey: string): Promise<T[]> {
  const db = await openOfflineDb();
  if (!db) return readFallback<T[]>(fallbackKey, []);

  return new Promise((resolve) => {
    try {
      const tx = db.transaction(storeName, "readonly");
      const req = tx.objectStore(storeName).getAll();
      req.onsuccess = () => resolve((req.result as T[]) || []);
      req.onerror = () => resolve(readFallback<T[]>(fallbackKey, []));
    } catch {
      resolve(readFallback<T[]>(fallbackKey, []));
    }
  });
}

async function idbPut<T extends object>(storeName: string, record: T, fallbackKey?: string): Promise<void> {
  const db = await openOfflineDb();
  if (!db) {
    if (fallbackKey) {
      const existing = readFallback<T[]>(fallbackKey, []);
      writeFallback(fallbackKey, [...existing, record]);
    }
    return;
  }

  await new Promise<void>((resolve) => {
    try {
      const tx = db.transaction(storeName, "readwrite");
      tx.objectStore(storeName).put(record);
      tx.oncomplete = () => resolve();
      tx.onerror = () => resolve();
    } catch {
      resolve();
    }
  });
}

async function idbDelete(storeName: string, keyValue: string): Promise<void> {
  const db = await openOfflineDb();
  if (!db) return;

  await new Promise<void>((resolve) => {
    try {
      const tx = db.transaction(storeName, "readwrite");
      tx.objectStore(storeName).delete(keyValue);
      tx.oncomplete = () => resolve();
      tx.onerror = () => resolve();
    } catch {
      resolve();
    }
  });
}

export async function saveOfflineSnapshot<T>(key: string, value: T): Promise<void> {
  const record = { key, value, updatedAtUtc: new Date().toISOString() };
  const db = await openOfflineDb();
  if (!db) {
    writeFallback(`snap_${key}`, record);
    return;
  }
  await idbPut(STORE_SNAPSHOTS, record);
}

export async function loadOfflineSnapshot<T>(key: string): Promise<{ value: T; updatedAtUtc: string } | null> {
  const db = await openOfflineDb();
  if (!db) {
    return readFallback<{ value: T; updatedAtUtc: string } | null>(`snap_${key}`, null);
  }

  return new Promise((resolve) => {
    try {
      const tx = db.transaction(STORE_SNAPSHOTS, "readonly");
      const req = tx.objectStore(STORE_SNAPSHOTS).get(key);
      req.onsuccess = () => {
        const res = req.result as { key: string; value: T; updatedAtUtc: string } | undefined;
        resolve(res ? { value: res.value, updatedAtUtc: res.updatedAtUtc } : null);
      };
      req.onerror = () => resolve(readFallback<{ value: T; updatedAtUtc: string } | null>(`snap_${key}`, null));
    } catch {
      resolve(readFallback<{ value: T; updatedAtUtc: string } | null>(`snap_${key}`, null));
    }
  });
}

export async function listQueuedPdvSales(tenantKey?: string): Promise<OfflinePdvSaleRecord[]> {
  const all = await idbGetAll<OfflinePdvSaleRecord>(STORE_PDV_SALES, "pdv_sales");
  const filtered = tenantKey ? all.filter((x) => x.tenantKey === tenantKey) : all;
  return filtered.sort((a, b) => a.createdAtUtc.localeCompare(b.createdAtUtc));
}

export async function enqueueOfflinePdvSale(record: OfflinePdvSaleRecord): Promise<void> {
  const db = await openOfflineDb();
  if (!db) {
    const prev = readFallback<OfflinePdvSaleRecord[]>("pdv_sales", []).filter(
      (x) => x.idempotencyKey !== record.idempotencyKey
    );
    writeFallback("pdv_sales", [...prev, record]);
    return;
  }
  await idbPut(STORE_PDV_SALES, record);
}

export async function removeQueuedPdvSale(idempotencyKey: string): Promise<void> {
  const db = await openOfflineDb();
  if (!db) {
    const prev = readFallback<OfflinePdvSaleRecord[]>("pdv_sales", []).filter(
      (x) => x.idempotencyKey !== idempotencyKey
    );
    writeFallback("pdv_sales", prev);
    return;
  }
  await idbDelete(STORE_PDV_SALES, idempotencyKey);
}

export async function listQueuedCourierActions(userKey?: string): Promise<OfflineCourierActionRecord[]> {
  const all = await idbGetAll<OfflineCourierActionRecord>(STORE_COURIER_ACTIONS, "courier_actions");
  const filtered = userKey ? all.filter((x) => x.userKey === userKey) : all;
  return filtered.sort((a, b) => a.createdAtUtc.localeCompare(b.createdAtUtc));
}

export async function enqueueOfflineCourierAction(record: OfflineCourierActionRecord): Promise<void> {
  const db = await openOfflineDb();
  if (!db) {
    const prev = readFallback<OfflineCourierActionRecord[]>("courier_actions", []).filter((x) => x.id !== record.id);
    writeFallback("courier_actions", [...prev, record]);
    return;
  }
  await idbPut(STORE_COURIER_ACTIONS, record);
}

export async function removeQueuedCourierAction(id: string): Promise<void> {
  const db = await openOfflineDb();
  if (!db) {
    const prev = readFallback<OfflineCourierActionRecord[]>("courier_actions", []).filter((x) => x.id !== id);
    writeFallback("courier_actions", prev);
    return;
  }
  await idbDelete(STORE_COURIER_ACTIONS, id);
}

export async function listQueuedGpsPings(userKey?: string): Promise<OfflineGpsPingRecord[]> {
  const all = await idbGetAll<OfflineGpsPingRecord>(STORE_COURIER_GPS, "courier_gps");
  const filtered = userKey ? all.filter((x) => x.userKey === userKey) : all;
  return filtered.sort((a, b) => a.recordedAtUtc.localeCompare(b.recordedAtUtc));
}

export async function enqueueOfflineGpsPing(record: OfflineGpsPingRecord): Promise<void> {
  const db = await openOfflineDb();
  if (!db) {
    const prev = readFallback<OfflineGpsPingRecord[]>("courier_gps", []).filter((x) => x.id !== record.id);
    writeFallback("courier_gps", [...prev, record].slice(-500));
    return;
  }
  await idbPut(STORE_COURIER_GPS, record);
  // Mantém no máximo os 500 pontos mais recentes para preservar cota de armazenamento do celular.
  const all = await listQueuedGpsPings(record.userKey);
  if (all.length > 500) {
    const excess = all.slice(0, all.length - 500);
    await Promise.all(excess.map((item) => idbDelete(STORE_COURIER_GPS, item.id)));
  }
}

export async function removeQueuedGpsPings(ids: string[]): Promise<void> {
  if (ids.length === 0) return;
  const db = await openOfflineDb();
  if (!db) {
    const set = new Set(ids);
    const prev = readFallback<OfflineGpsPingRecord[]>("courier_gps", []).filter((x) => !set.has(x.id));
    writeFallback("courier_gps", prev);
    return;
  }
  await Promise.all(ids.map((id) => idbDelete(STORE_COURIER_GPS, id)));
}
