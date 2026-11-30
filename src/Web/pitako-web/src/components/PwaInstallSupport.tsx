"use client";

import { useCallback, useEffect, useState } from "react";

interface BeforeInstallPromptEvent extends Event {
  prompt: () => Promise<void>;
  userChoice: Promise<{ outcome: "accepted" | "dismissed"; platform: string }>;
}

declare global {
  interface Window {
    __pitakoDeferredInstallPrompt?: BeforeInstallPromptEvent | null;
  }
}

/**
 * Registra o Service Worker (/sw.js) globalmente e captura `beforeinstallprompt`
 * para permitir instalação como App (PWA) no celular e desktop.
 */
export function PwaServiceWorkerRegister() {
  useEffect(() => {
    if (typeof window === "undefined") return;

    const handleBeforeInstallPrompt = (e: Event) => {
      e.preventDefault();
      window.__pitakoDeferredInstallPrompt = e as BeforeInstallPromptEvent;
      window.dispatchEvent(new CustomEvent("pitako:pwa-install-available"));
    };

    const handleAppInstalled = () => {
      window.__pitakoDeferredInstallPrompt = null;
      window.dispatchEvent(new CustomEvent("pitako:pwa-installed"));
    };

    window.addEventListener("beforeinstallprompt", handleBeforeInstallPrompt);
    window.addEventListener("appinstalled", handleAppInstalled);

    if ("serviceWorker" in navigator) {
      navigator.serviceWorker.register("/sw.js", { scope: "/" }).catch(() => {
        // Em HTTP puro sem HTTPS em IP externo, alguns browsers restringem Service Worker.
      });
    }

    return () => {
      window.removeEventListener("beforeinstallprompt", handleBeforeInstallPrompt);
      window.removeEventListener("appinstalled", handleAppInstalled);
    };
  }, []);

  return null;
}

export function usePwaInstall() {
  const [canPromptInstall, setCanPromptInstall] = useState(false);
  const [isInstalledStandalone, setIsInstalledStandalone] = useState(false);

  useEffect(() => {
    if (typeof window === "undefined") return;
    const standalone =
      window.matchMedia?.("(display-mode: standalone)")?.matches === true ||
      Boolean((window.navigator as unknown as { standalone?: boolean }).standalone);
    setIsInstalledStandalone(standalone);
    if (window.__pitakoDeferredInstallPrompt) setCanPromptInstall(true);

    const onAvail = () => setCanPromptInstall(true);
    const onDone = () => {
      setCanPromptInstall(false);
      setIsInstalledStandalone(true);
    };

    window.addEventListener("pitako:pwa-install-available", onAvail);
    window.addEventListener("pitako:pwa-installed", onDone);
    return () => {
      window.removeEventListener("pitako:pwa-install-available", onAvail);
      window.removeEventListener("pitako:pwa-installed", onDone);
    };
  }, []);

  const triggerInstall = useCallback(async (): Promise<{
    outcome: "accepted" | "dismissed" | "manual";
    hint: string;
  }> => {
    if (typeof window === "undefined") {
      return { outcome: "manual", hint: "Disponível apenas no navegador do dispositivo." };
    }

    const deferred = window.__pitakoDeferredInstallPrompt;
    if (deferred) {
      try {
        await deferred.prompt();
        const choice = await deferred.userChoice;
        window.__pitakoDeferredInstallPrompt = null;
        setCanPromptInstall(false);
        return {
          outcome: choice.outcome,
          hint:
            choice.outcome === "accepted"
              ? "App instalado com sucesso na tela inicial!"
              : "Instalação cancelada. Você pode instalar novamente a qualquer momento."
        };
      } catch {
        // Fallback manual hint
      }
    }

    const isSecure = window.isSecureContext;
    const ua = window.navigator.userAgent || "";
    const isIos = /iPhone|iPad|iPod/i.test(ua);

    if (!isSecure) {
      return {
        outcome: "manual",
        hint: "Para instalar como App completo no celular (em vez de atalho comum), acesse o sistema via HTTPS (domínio seguro com cadeado)."
      };
    }
    if (isIos) {
      return {
        outcome: "manual",
        hint: "No iPhone/iPad (Safari): toque no botão Compartilhar (quadrado com seta) e escolha 'Adicionar à Tela de Início'."
      };
    }
    return {
      outcome: "manual",
      hint: "No menu ⋮ do navegador (Chrome/Edge Android), toque em 'Instalar aplicativo' ou 'Adicionar à tela inicial'."
    };
  }, []);

  return { canPromptInstall, isInstalledStandalone, triggerInstall };
}
