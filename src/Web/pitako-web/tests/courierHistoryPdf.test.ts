import test from "node:test";
import assert from "node:assert/strict";
import { buildCourierHistoryPdfBytes } from "../src/lib/courierHistoryPdf";

test("buildCourierHistoryPdfBytes produces a valid PDF 1.4 document with filtered runs and totals", () => {
  const bytes = buildCourierHistoryPdfBytes({
    storeName: "Adega Zero Grau",
    storeCnpj: "46.403.560/0001-98",
    courierName: "Felipe",
    fromDate: "2026-11-01",
    toDate: "2026-11-30",
    runs: [
      {
        runCode: "ROT-0001",
        status: "Completed",
        deliveredStops: 3,
        totalEstimatedDistanceKm: 8.4,
        commission: 21.5,
        assignedAtUtc: "2026-11-29T18:30:00Z"
      }
    ]
  });

  const text = Buffer.from(bytes).toString("latin1");
  assert.ok(text.startsWith("%PDF-1.4\n"), "Must start with %PDF-1.4 header");
  assert.ok(text.trimEnd().endsWith("%%EOF"), "Must end with %%EOF trailer");
  assert.ok(text.includes("ROT-0001"), "Must contain run code");
  assert.ok(text.includes("Adega Zero Grau".toUpperCase()), "Must contain store name");
  assert.ok(text.includes("R$ 21.50"), "Must contain commission total");
});
