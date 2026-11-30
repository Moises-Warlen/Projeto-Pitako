export interface CourierHistoryPdfRunItem {
  runCode: string;
  status: string;
  deliveredStops: number;
  totalEstimatedDistanceKm: number;
  commission: number;
  assignedAtUtc: string;
  completedAtUtc?: string | null;
}

export interface CourierHistoryPdfOptions {
  storeName: string;
  storeCnpj?: string | null;
  courierName: string;
  fromDate: string;
  toDate: string;
  runs: CourierHistoryPdfRunItem[];
  generatedAtIso?: string;
}

function toAsciiSafe(input: string): string {
  return input
    .normalize("NFD")
    .replace(/[\u0300-\u036f]/g, "")
    .replace(/[^\x20-\x7E]/g, " ")
    .replace(/\\/g, "\\\\")
    .replace(/\(/g, "\\(")
    .replace(/\)/g, "\\)");
}

function padRight(text: string, width: number): string {
  const clean = text.slice(0, width);
  return clean + " ".repeat(Math.max(0, width - clean.length));
}

function formatBrDate(isoOrYmd: string, withTime = false): string {
  if (!isoOrYmd) return "-";
  if (/^\d{4}-\d{2}-\d{2}$/.test(isoOrYmd)) {
    const [y, m, d] = isoOrYmd.split("-");
    return `${d}/${m}/${y}`;
  }
  const dt = new Date(isoOrYmd);
  if (Number.isNaN(dt.getTime())) return isoOrYmd;
  return withTime
    ? dt.toLocaleString("pt-BR", { day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit" })
    : dt.toLocaleDateString("pt-BR");
}

function translateStatus(status: string): string {
  switch (status) {
    case "Completed":
      return "Concluida";
    case "Cancelled":
      return "Cancelada";
    case "InTransit":
      return "Em Rota";
    case "Assigned":
      return "Atribuida";
    default:
      return status || "-";
  }
}

/**
 * Gera bytes de um PDF 1.4 válido com o relatório do histórico de corridas do entregador.
 */
export function buildCourierHistoryPdfBytes(opts: CourierHistoryPdfOptions): Uint8Array {
  const totalRuns = opts.runs.length;
  const totalDelivered = opts.runs.reduce((s, r) => s + r.deliveredStops, 0);
  const totalKm = opts.runs.reduce((s, r) => s + r.totalEstimatedDistanceKm, 0);
  const totalCommission = opts.runs.reduce((s, r) => s + r.commission, 0);

  const periodText =
    opts.fromDate || opts.toDate
      ? `${opts.fromDate ? formatBrDate(opts.fromDate) : "Inicio"} ate ${opts.toDate ? formatBrDate(opts.toDate) : "Hoje"}`
      : "Ultimos 30 dias";

  const generatedLabel = formatBrDate(opts.generatedAtIso || new Date().toISOString(), true);

  const lines: Array<{ text: string; bold?: boolean; size?: number }> = [
    { text: `HISTORICO DE ENTREGAS - ${opts.storeName.toUpperCase()}`, bold: true, size: 13 },
    {
      text: `${opts.storeCnpj ? `CNPJ: ${opts.storeCnpj}   ` : ""}Entregador: ${opts.courierName}`,
      size: 10
    },
    { text: `Periodo filtrado: ${periodText}   |   Emitido em: ${generatedLabel}`, size: 9 },
    { text: "------------------------------------------------------------------------------------", size: 9 },
    {
      text: `${padRight("ROMANEIO", 14)} ${padRight("DATA/HORA", 18)} ${padRight("STATUS", 11)} ${padRight("ENTR.", 6)} ${padRight("KM", 7)} ${padRight("GANHO", 12)}`,
      bold: true,
      size: 9
    },
    { text: "------------------------------------------------------------------------------------", size: 9 }
  ];

  if (opts.runs.length === 0) {
    lines.push({ text: "Nenhuma corrida encontrada no periodo selecionado.", size: 10 });
  } else {
    for (const r of opts.runs) {
      const code = padRight(r.runCode || "-", 14);
      const dateStr = padRight(formatBrDate(r.assignedAtUtc, true), 18);
      const st = padRight(translateStatus(r.status), 11);
      const stops = padRight(String(r.deliveredStops), 6);
      const km = padRight(r.totalEstimatedDistanceKm.toFixed(1), 7);
      const comm = padRight(`R$ ${r.commission.toFixed(2)}`, 12);
      lines.push({ text: `${code} ${dateStr} ${st} ${stops} ${km} ${comm}`, size: 9 });
    }
  }

  lines.push({ text: "------------------------------------------------------------------------------------", size: 9 });
  lines.push({
    text: `TOTAIS: ${totalRuns} corrida(s) | ${totalDelivered} entrega(s) | ${totalKm.toFixed(1)} km | R$ ${totalCommission.toFixed(2)}`,
    bold: true,
    size: 10
  });

  // Paginar em chunks de até 46 linhas por página A4 (595 x 842 pts)
  const linesPerPage = 46;
  const pages: Array<typeof lines> = [];
  for (let i = 0; i < lines.length; i += linesPerPage) {
    pages.push(lines.slice(i, i + linesPerPage));
  }

  const objects: string[] = [];
  const addObj = (body: string): number => {
    objects.push(body);
    return objects.length;
  };

  const fontRegularId = addObj("<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>");
  const fontBoldId = addObj("<< /Type /Font /Subtype /Type1 /BaseFont /Courier-Bold >>");

  const pagesPlaceholderIdx = objects.length;
  objects.push(""); // placeholder para /Pages

  const pageIds: number[] = [];
  for (const pageLines of pages) {
    const streamParts: string[] = ["BT"];
    let y = 800;
    for (const ln of pageLines) {
      const fontName = ln.bold ? "/F2" : "/F1";
      const fontSize = ln.size ?? 9;
      streamParts.push(`${fontName} ${fontSize} Tf`);
      streamParts.push(`1 0 0 1 36 ${y} Tm`);
      streamParts.push(`(${toAsciiSafe(ln.text)}) Tj`);
      y -= fontSize + 5;
    }
    streamParts.push("ET");
    const streamBody = streamParts.join("\n");
    const contentId = addObj(`<< /Length ${streamBody.length} >>\nstream\n${streamBody}\nendstream`);
    const pageId = addObj(
      `<< /Type /Page /Parent ${pagesPlaceholderIdx + 1} 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 ${fontRegularId} 0 R /F2 ${fontBoldId} 0 R >> >> /Contents ${contentId} 0 R >>`
    );
    pageIds.push(pageId);
  }

  objects[pagesPlaceholderIdx] = `<< /Type /Pages /Kids [${pageIds.map((id) => `${id} 0 R`).join(" ")}] /Count ${pageIds.length} >>`;
  const catalogId = addObj(`<< /Type /Catalog /Pages ${pagesPlaceholderIdx + 1} 0 R >>`);

  let pdf = "%PDF-1.4\n";
  const offsets: number[] = [0];
  for (let i = 0; i < objects.length; i++) {
    offsets.push(pdf.length);
    pdf += `${i + 1} 0 obj\n${objects[i]}\nendobj\n`;
  }
  const xrefOffset = pdf.length;
  pdf += `xref\n0 ${objects.length + 1}\n0000000000 65535 f \n`;
  for (let i = 1; i <= objects.length; i++) {
    pdf += `${String(offsets[i]).padStart(10, "0")} 00000 n \n`;
  }
  pdf += `trailer\n<< /Size ${objects.length + 1} /Root ${catalogId} 0 R >>\nstartxref\n${xrefOffset}\n%%EOF`;

  const bytes = new Uint8Array(pdf.length);
  for (let i = 0; i < pdf.length; i++) {
    bytes[i] = pdf.charCodeAt(i) & 0xff;
  }
  return bytes;
}

export function downloadCourierHistoryPdf(opts: CourierHistoryPdfOptions): void {
  const bytes = buildCourierHistoryPdfBytes(opts);
  const blob = new Blob([bytes.buffer as ArrayBuffer], { type: "application/pdf" });
  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  const safeDate = (opts.toDate || new Date().toISOString().slice(0, 10)).replace(/[^0-9-]/g, "");
  a.href = url;
  a.download = `historico-entregas-${safeDate}.pdf`;
  document.body.appendChild(a);
  a.click();
  document.body.removeChild(a);
  setTimeout(() => URL.revokeObjectURL(url), 1500);
}
