export function detectCardBrand(cardNumber: string): string {
  const digits = cardNumber.replace(/\D/g, "");
  if (!digits) return "Cartão";
  if (/^4/.test(digits)) return "Visa";
  if (/^(5[1-5]|2[2-7])/.test(digits)) return "Mastercard";
  if (/^(34|37)/.test(digits)) return "Amex";
  if (/^(4011|4312|4389|4514|4576|5041|5066|5067|509|6277|6362|6363|650|651|655)/.test(digits)) return "Elo";
  if (/^(606282|3841)/.test(digits)) return "Hipercard";
  return "Cartão";
}

export function formatCardNumberMask(value: string): string {
  const digits = value.replace(/\D/g, "").slice(0, 16);
  return digits.replace(/(\d{4})(?=\d)/g, "$1 ");
}

export function formatCardExpiry(value: string): string {
  const digits = value.replace(/\D/g, "").slice(0, 4);
  if (digits.length <= 2) return digits;
  return `${digits.slice(0, 2)}/${digits.slice(2)}`;
}

export function validateOnlineCardFields(params: {
  holder: string;
  number: string;
  expiry: string;
  cvv: string;
}): { error?: string; last4: string; brand: string } {
  const digits = params.number.replace(/\D/g, "");
  const expiryDigits = params.expiry.replace(/\D/g, "");
  const cvvDigits = params.cvv.replace(/\D/g, "");

  if (params.holder.trim().length < 3) {
    return { error: "Informe o nome do titular como está no cartão.", last4: "", brand: "Cartão" };
  }
  if (digits.length < 13) {
    return { error: "Informe um número de cartão válido (mínimo 13 dígitos).", last4: "", brand: "Cartão" };
  }
  if (expiryDigits.length !== 4) {
    return { error: "Informe a validade do cartão no formato MM/AA.", last4: "", brand: "Cartão" };
  }
  const month = Number(expiryDigits.slice(0, 2));
  if (month < 1 || month > 12) {
    return { error: "Mês de validade do cartão inválido (01 a 12).", last4: "", brand: "Cartão" };
  }
  if (cvvDigits.length < 3 || cvvDigits.length > 4) {
    return { error: "Informe o código de segurança (CVV) com 3 ou 4 dígitos.", last4: "", brand: "Cartão" };
  }

  return {
    last4: digits.slice(-4),
    brand: detectCardBrand(digits)
  };
}

export function buildInstallmentOptions(totalAmount: number, formatBrlFn: (value: number) => string) {
  const safeTotal = Math.max(0, totalAmount);
  return Array.from({ length: 12 }, (_, idx) => {
    const count = idx + 1;
    const perInstallment = count > 0 ? safeTotal / count : safeTotal;
    return {
      count,
      label:
        count === 1
        ? `1x de ${formatBrlFn(safeTotal)} (à vista sem juros)`
        : `${count}x de ${formatBrlFn(perInstallment)} sem juros`
    };
  });
}

interface MpSdkInstance {
  createCardToken(payload: {
    cardNumber: string;
    cardholderName: string;
    cardExpirationMonth: string;
    cardExpirationYear: string;
    securityCode: string;
    identificationType?: string;
    identificationNumber?: string;
  }): Promise<{
    id?: string;
    last_four_digits?: string;
    payment_method_id?: string;
  }>;
}

declare global {
  interface Window {
    MercadoPago?: new (publicKey: string, opts?: { locale?: string }) => MpSdkInstance;
  }
}

let mpSdkPromise: Promise<void> | null = null;

export function loadMercadoPagoJsSdk(): Promise<void> {
  if (typeof window === "undefined") {
    return Promise.reject(new Error("MercadoPago.js indisponível fora do navegador."));
  }
  if (window.MercadoPago) return Promise.resolve();
  if (mpSdkPromise) return mpSdkPromise;

  mpSdkPromise = new Promise<void>((resolve, reject) => {
    const script = document.createElement("script");
    script.src = "https://sdk.mercadopago.com/js/v2";
    script.async = true;
    script.onload = () => resolve();
    script.onerror = () => {
      mpSdkPromise = null;
      reject(new Error("Não foi possível carregar o SDK oficial do Mercado Pago."));
    };
    document.head.appendChild(script);
  });

  return mpSdkPromise;
}

export async function createMercadoPagoCardToken(params: {
  publicKey: string;
  holder: string;
  number: string;
  expiry: string;
  cvv: string;
  payerDocNumber?: string;
}): Promise<{ token: string; last4: string; paymentMethodId?: string; brand: string }> {
  const digits = params.number.replace(/\D/g, "");
  const expiryDigits = params.expiry.replace(/\D/g, "");
  const cvvDigits = params.cvv.replace(/\D/g, "");
  const cleanDoc = (params.payerDocNumber ?? "").replace(/\D/g, "");

  await loadMercadoPagoJsSdk();
  if (!window.MercadoPago) {
    throw new Error("SDK Mercado Pago não inicializou no navegador.");
  }

  const mp = new window.MercadoPago(params.publicKey.trim(), { locale: "pt-BR" });
  const month = expiryDigits.slice(0, 2);
  const year = `20${expiryDigits.slice(2, 4)}`;

  const res = await mp.createCardToken({
    cardNumber: digits,
    cardholderName: params.holder.trim(),
    cardExpirationMonth: month,
    cardExpirationYear: year,
    securityCode: cvvDigits,
    ...(cleanDoc.length === 11 || cleanDoc.length === 14
      ? {
          identificationType: cleanDoc.length === 11 ? "CPF" : "CNPJ",
          identificationNumber: cleanDoc
        }
      : {})
  });

  if (!res?.id) {
    throw new Error("Não foi possível tokenizar os dados do cartão no Mercado Pago.");
  }

  return {
    token: res.id,
    last4: res.last_four_digits || digits.slice(-4),
    paymentMethodId: res.payment_method_id,
    brand: detectCardBrand(digits)
  };
}
