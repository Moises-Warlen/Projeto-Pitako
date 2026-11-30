import { NextRequest, NextResponse } from "next/server";

export async function GET(req: NextRequest) {
  const { searchParams } = req.nextUrl;
  const rawSlug = (searchParams.get("slug") || "").trim().toLowerCase();
  const rawName = (searchParams.get("name") || "").trim();

  const safeSlug = rawSlug.replace(/[^a-z0-9-]/g, "");
  const startUrl = safeSlug ? `/portal/${safeSlug}?online=1` : "/entregador";
  const appName = rawName ? `${rawName} · Entregador` : "Pitako Entregador";
  const shortName = rawName ? rawName.slice(0, 12) : "Pitako Moto";

  const payload = {
    id: startUrl,
    name: appName,
    short_name: shortName,
    description: "App do Entregador com rotas em tempo real, GPS, chat e histórico.",
    start_url: startUrl,
    scope: "/",
    display: "standalone",
    orientation: "portrait",
    background_color: "#ffffff",
    theme_color: "#dc2626",
    icons: [
      {
        src: "/icons/icon-192.png",
        sizes: "192x192",
        type: "image/png",
        purpose: "any"
      },
      {
        src: "/icons/icon-192.png",
        sizes: "192x192",
        type: "image/png",
        purpose: "maskable"
      },
      {
        src: "/icons/icon-512.png",
        sizes: "512x512",
        type: "image/png",
        purpose: "any"
      },
      {
        src: "/icons/icon-512.png",
        sizes: "512x512",
        type: "image/png",
        purpose: "maskable"
      }
    ]
  };

  return NextResponse.json(payload, {
    headers: {
      "Content-Type": "application/manifest+json; charset=utf-8",
      "Cache-Control": "no-store"
    }
  });
}
