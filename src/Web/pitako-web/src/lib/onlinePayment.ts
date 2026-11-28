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
