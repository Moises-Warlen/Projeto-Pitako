"use client";

import { useEffect } from "react";
import { useRouter } from "next/navigation";
import { apiFetch, clearSession, loadSession } from "@/lib/api";

export default function HomePage() {
  const router = useRouter();

  useEffect(() => {
    let active = true;

    async function resolveLanding() {
      const session = loadSession();
      if (!session?.accessToken) {
        router.replace("/login");
        return;
      }

      const meRes = await apiFetch<{
        scope?: number | string;
        establishmentRole?: number | string;
        effectiveModules?: string[];
      }>("/api/v1/auth/me", {}, session.accessToken);

      if (!active) return;

      if (!meRes.ok || !meRes.data) {
        clearSession();
        router.replace("/login");
        return;
      }

      const currentSession = loadSession();
      const scopeRaw = String(meRes.data.scope ?? currentSession?.scope ?? "").toLowerCase();
      if (scopeRaw === "saas" || scopeRaw === "1" || currentSession?.scope === "Saas") {
        router.replace("/master");
        return;
      }

      const roleVal = meRes.data.establishmentRole;
      const isCourier = roleVal === 7 || String(roleVal ?? "").toLowerCase() === "courier";
      if (isCourier) {
        router.replace("/entregador");
        return;
      }

      const eff = meRes.data.effectiveModules ?? [];
      const adminModules = ["catalog", "inventory", "whatsapp", "reports", "coupons", "printing", "tenants", "data_lifecycle", "security", "acai"];
      const hasAdminArea = eff.length === 0 || adminModules.some((m) => eff.includes(m));
      const landingRoute = !hasAdminArea && eff.includes("pdv")
        ? "/pdv"
        : !hasAdminArea && eff.includes("orders")
          ? "/pedidos"
          : !hasAdminArea && eff.includes("dining_hall")
            ? "/salao"
            : !hasAdminArea && eff.includes("finance")
              ? "/financeiro"
              : "/admin";

      router.replace(landingRoute);
    }

    void resolveLanding();
    return () => {
      active = false;
    };
  }, [router]);

  return (
    <div className="flex min-h-screen w-full items-center justify-center bg-[#050507] text-zinc-400">
      <div className="flex flex-col items-center gap-3 text-xs font-semibold">
        <img src="/pitako-logo.jpg" alt="Pitako" className="h-12 w-auto rounded-xl object-contain opacity-90" />
        <span>Redirecionando...</span>
      </div>
    </div>
  );
}
