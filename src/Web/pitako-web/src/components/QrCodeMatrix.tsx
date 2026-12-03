"use client";

import QRCode from "qrcode";
import { useEffect, useState } from "react";
import { resolveMediaUrl } from "@/lib/api";

export function QrCodeMatrix({
  value,
  size = 180,
  alt = "QR Code",
  logoUrl,
  logoAlt
}: {
  value: string;
  size?: number;
  alt?: string;
  logoUrl?: string | null;
  logoAlt?: string;
}) {
  const [src, setSrc] = useState<string>("");
  const resolvedLogo = resolveMediaUrl(logoUrl);

  useEffect(() => {
    let active = true;
    if (!value) return;
    QRCode.toDataURL(value, {
      width: size,
      margin: 1,
      errorCorrectionLevel: resolvedLogo ? "H" : "M",
      color: { dark: "#0f172a", light: "#ffffff" }
    })
      .then((url) => {
        if (active) setSrc(url);
      })
      .catch(() => {});
    return () => {
      active = false;
    };
  }, [value, size, resolvedLogo]);

  if (!src) {
    return <div style={{ width: size, height: size }} className="animate-pulse rounded-xl bg-slate-200" />;
  }

  return (
    <div className="relative inline-flex items-center justify-center">
      <img src={src} width={size} height={size} alt={alt} className="rounded-xl border border-slate-200 bg-white p-1" />
      {resolvedLogo && (
        <img
          src={resolvedLogo}
          alt={logoAlt || "Logo da Loja"}
          className="pointer-events-none absolute h-10 w-10 rounded-xl border border-slate-200 bg-white object-contain p-1 shadow-md"
        />
      )}
    </div>
  );
}
