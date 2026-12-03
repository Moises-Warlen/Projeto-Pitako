import type { Metadata, Viewport } from "next";
import { PwaServiceWorkerRegister } from "@/components/PwaInstallSupport";
import "./globals.css";

export const viewport: Viewport = {
  themeColor: "#dc2626",
  width: "device-width",
  initialScale: 1,
  maximumScale: 5
};

export const metadata: Metadata = {
  title: "PITAKO SaaS · Plataforma Multi-Tenant",
  description: "Gestão SaaS para food service, PDV, cardápio whitelabel, açaíteria, balança, marketplaces, salão e financeiro.",
  manifest: "/manifest.webmanifest",
  appleWebApp: {
    capable: true,
    statusBarStyle: "black-translucent",
    title: "Pitako Entregador"
  },
  other: {
    "mobile-web-app-capable": "yes"
  },
  icons: {
    icon: [
      { url: "/icons/icon-192.png", sizes: "192x192", type: "image/png" },
      { url: "/icons/icon-512.png", sizes: "512x512", type: "image/png" }
    ],
    apple: [{ url: "/icons/apple-touch-icon.png", sizes: "180x180", type: "image/png" }]
  }
};

export default function RootLayout({
  children
}: Readonly<{
  children: React.ReactNode;
}>) {
  return (
    <html lang="pt-BR">
      <body className="antialiased">
        <PwaServiceWorkerRegister />
        {children}
      </body>
    </html>
  );
}
