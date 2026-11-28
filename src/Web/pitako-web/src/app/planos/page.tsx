"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import {
  Bot,
  Check,
  Copy,
  CreditCard,
  Download,
  FileSpreadsheet,
  Kanban,
  Layers,
  Monitor,
  QrCode,
  ShieldCheck,
  Smartphone,
  Tablet,
  Truck,
  Users,
  Utensils,
  Wallet
} from "lucide-react";
import { apiFetch } from "@/lib/api";

interface PublicPlanDto {
  id: string;
  code: string;
  name: string;
  price: number;
  unlimitedEstablishments: boolean;
  maxEstablishments: number | null;
  modules: string[];
}

const PITAKO_SHOWCASE_MODULES = [
  {
    icon: Smartphone,
    title: "Cardápio Digital Whitelabel",
    badge: "Conversão Direta",
    desc: "Vitrine própria com logo, cores, banners, cálculo automático de frete por bairro/km e cupons de desconto sem comissão por pedido."
  },
  {
    icon: CreditCard,
    title: "Pagamentos Online & Parcelamento 12x",
    badge: "PIX + Cartão",
    desc: "Receba via PIX QR Code instantâneo, Cartão de Crédito Online em até 12x, Cartão de Débito Online, Maquininha ou Dinheiro com troco."
  },
  {
    icon: Layers,
    title: "Montadores por Segmento + Fichas Técnicas",
    badge: "12 Segmentos",
    desc: "Montadores exclusivos para Açaíteria (regras de grátis por tamanho de copo), Pizzaria (meia-a-meia), Hamburgueria e Lanchonete com custo automático."
  },
  {
    icon: Bot,
    title: "WhatsApp Funcionário IA",
    badge: "ChatGPT / Gemini",
    desc: "Conecte via QR Code e deixe a IA ler seu cardápio e horários em tempo real para tirar dúvidas, sugerir combos e atender como um funcionário."
  },
  {
    icon: Truck,
    title: "Delivery, App Motoboy GPS & Hub Logístico",
    badge: "Logística Completa",
    desc: "Despacho inteligente para entregadores, rastreamento em tempo real no mapa, link de acompanhamento pro cliente e acerto financeiro automático."
  },
  {
    icon: Tablet,
    title: "Totem Touch & Mesas via QR Code",
    badge: "Autoatendimento",
    desc: "Totem full-screen com senha no painel e pagamento integrado, além de cardápio na mesa com QR Code e chamada de garçom ou conta."
  },
  {
    icon: Monitor,
    title: "PDV, Caixa & Balança por Quilo",
    badge: "Balcão Ágil",
    desc: "Abertura e fechamento cego de caixa, sangria/suprimento, leitura de balança Toledo com tara e impressão térmica 58mm/80mm."
  },
  {
    icon: Kanban,
    title: "Central de Pedidos & Cozinha em Tempo Real",
    badge: "SignalR Ao Vivo",
    desc: "Kanban em tempo real (Recebido → Preparo → Pronto → Em Rota → Entregue) com alertas sonoros e integração MenuDino, iFood, 99Food e Webhook próprio."
  },
  {
    icon: FileSpreadsheet,
    title: "Estoque, Perdas & Relatórios PDF/Excel",
    badge: "Custos & Margem",
    desc: "Baixa automática de insumos por ficha técnica ou tamanho, registro de perdas e relatórios executivos prontos em PDF, Excel e CSV."
  },
  {
    icon: Wallet,
    title: "Financeiro Completo & DRE Gerencial",
    badge: "Fluxo de Caixa",
    desc: "Contas a pagar e receber, conciliação de taxas e gateways, fluxo de caixa diário e DRE automática da operação."
  },
  {
    icon: Users,
    title: "Multi-Usuários & Permissões Granulares",
    badge: "SaaS + Lojas",
    desc: "Crie logins Admin ou operacionais escolhendo exatamente quais módulos cada usuário pode acessar, com recuperação de senha por e-mail."
  },
  {
    icon: ShieldCheck,
    title: "Segurança Multi-Tenant & LGPD",
    badge: "PostgreSQL RLS",
    desc: "Isolamento rigoroso por loja, proteção contra força bruta, trilha de auditoria e backup/migração sem perda de dados."
  }
];

const SHOWCASE_PLANS = [
  {
    code: "free-teste-7d",
    name: "Free Teste 7 Dias",
    subtitle: "Teste completo com tudo liberado por 7 dias",
    priceLabel: "Grátis",
    periodLabel: "7 dias",
    footnote: "Bloqueia automático ao fim dos 7 dias (renovável só pelo Admin Master)",
    headerColor: "#0f766e",
    featured: false,
    ctaLabel: "Solicitar Teste 7 Dias",
    highlights: [
      "Todos os 17 módulos do PITAKO liberados",
      "Cardápio Digital Whitelabel + Montadores",
      "Pagamentos Online (PIX, Crédito até 12x, Débito)",
      "WhatsApp Funcionário IA + Marketplaces",
      "PDV, Balança por Quilo, Salão QR e Totem",
      "Modo Pedido Teste exclusivo do Administrador"
    ]
  },
  {
    code: "profissional",
    name: "Profissional",
    subtitle: "Para operação completa com delivery e frota própria",
    priceLabel: "R$ 152,30",
    periodLabel: "/mês*",
    footnote: "*ou R$ 799,00 Semestral / R$ 1.490,00 Anual",
    headerColor: "#ed0015",
    featured: false,
    ctaLabel: "Contratar Profissional",
    highlights: [
      "Cardápio Digital Whitelabel + Domínio/Slug",
      "Pagamentos Online (PIX QR, Crédito até 12x, Débito)",
      "Montadores Açaí, Pizza meia-a-meia, Burger e Lanche",
      "Monitoramento de entregador + App Motoboy",
      "Despacho Automático + Controle de Taxas por distância",
      "PDV, Balança por Quilo, Impressão 58/80mm e DRE",
      "Relatórios & Dashboards + Escalas e Diárias",
      "Usuários ilimitados com permissões granulares"
    ]
  },
  {
    code: "central-entregas",
    name: "Central de Entregas",
    subtitle: "Para redes, multi-lojas e alta escala com IA e Totem",
    priceLabel: "R$ 319,00",
    periodLabel: "/mês",
    footnote: "Multi-estabelecimentos + Automação IA completa",
    headerColor: "#ef3d49",
    featured: true,
    ctaLabel: "Contratar Central",
    highlights: [
      "Tudo do plano Profissional liberado",
      "Multi estabelecimentos & Painel Unificado",
      "Bot WhatsApp QR Code + Funcionário IA (Cardápio)",
      "Totem Autoatendimento Touch + Mesas QR Code",
      "Integrações MenuDino, iFood, 99Food & Webhook Próprio",
      "Hub Logístico + Mapa de Calor + Roteirizador",
      "API de integração, Webhooks e Suporte Prioritário",
      "Importação completa por planilha Excel (12 segmentos)"
    ]
  },
  {
    code: "enterprise",
    name: "Enterprise / Ilimitado",
    subtitle: "Para redes, franquias e operadoras de entregas",
    priceLabel: "R$ 0,35",
    periodLabel: "/entrega*",
    footnote: "*ou Plano Ilimitado sob medida (setup R$ 2.497,00)",
    headerColor: "#11121d",
    featured: false,
    ctaLabel: "Falar com Consultor",
    highlights: [
      "Faturamento pós-pago ou Plano Ilimitado real",
      "Aplicativo personalizado com a sua marca",
      "Multi estabelecimentos e unidades sem teto artificial",
      "Contas pré-pagas e faturamento automatizado",
      "SLA dedicado + Engenharia de integrações PDV/ERP",
      "Todos os 17 módulos da plataforma PITAKO",
      "Onboarding guiado e migração assistida de cardápio",
      "Gestão multi-usuários SaaS e por loja"
    ]
  }
];

export default function PlanosShowcasePage() {
  const [livePlans, setLivePlans] = useState<PublicPlanDto[]>([]);
  const [copiedHtml, setCopiedHtml] = useState(false);

  useEffect(() => {
    apiFetch<PublicPlanDto[]>("/api/v1/auth/public/plans").then((res) => {
      if (res.ok && Array.isArray(res.data)) {
        setLivePlans(res.data);
      }
    });
  }, []);

  async function handleCopyHtmlSnippet() {
    try {
      const resp = await fetch("/pitako-showcase-planos.html");
      const text = await resp.text();
      await navigator.clipboard.writeText(text);
      setCopiedHtml(true);
      setTimeout(() => setCopiedHtml(false), 3000);
    } catch {
      // Fallback: usuário pode baixar pelo link direto
    }
  }

  return (
    <div className="min-h-screen bg-white text-[#11121d]">
      {/* Header no padrão visual exato do site PITAKO Soluções em Delivery */}
      <header className="sticky top-0 z-40 bg-gradient-to-r from-[#ef0014] to-[#df0011] text-white shadow-sm">
        <div className="mx-auto flex max-w-6xl flex-wrap items-center justify-between gap-3 px-4 py-3">
          <Link href="/" className="flex items-center gap-2.5 font-black tracking-tight text-white">
            <img src="/pitako-logo.jpg" alt="Logo PITAKO" className="h-8 w-auto rounded-md bg-white p-0.5" />
            <span className="text-lg">PITAKO</span>
          </Link>

          <nav className="flex flex-wrap items-center gap-4 text-xs font-bold sm:text-sm">
            <a href="#modulos" className="hover:underline">Funcionalidades & Módulos</a>
            <a href="#planos" className="hover:underline">Planos</a>
            <Link href="/loja/acai-demo" className="hover:underline">Ver Demonstração</Link>
            <Link href="/login" className="rounded-full bg-white px-4 py-1.5 text-xs font-extrabold text-[#ed0015] shadow-sm hover:bg-[#fff0f2]">
              Acessar Sistema →
            </Link>
          </nav>
        </div>
      </header>

      {/* Hero Showcase */}
      <section className="bg-gradient-to-b from-[#fff0f2] via-white to-white px-4 py-12 sm:py-16">
        <div className="mx-auto max-w-6xl text-center">
          <span className="inline-block rounded-full bg-[#ffe0e3] px-4 py-1 text-xs font-extrabold uppercase tracking-wider text-[#ed0015]">
            Plataforma Completa para Delivery & Food Service
          </span>
          <h1 className="mx-auto mt-4 max-w-4xl text-3xl font-black tracking-tight text-[#11121d] sm:text-5xl">
            Tudo que seu negócio precisa em uma{" "}
            <span className="text-[#ed0015]">única operação inteligente</span>
          </h1>
          <p className="mx-auto mt-4 max-w-2xl text-sm leading-relaxed text-[#555] sm:text-base">
            Cardápio próprio sem comissão, pagamento online em até 12x no crédito ou PIX, montadores por segmento, WhatsApp com Funcionário IA, Totem Touch, Mesas QR e controle completo de entregas.
          </p>

          <div className="mt-7 flex flex-wrap items-center justify-center gap-3">
            <a
              href="#planos"
              className="rounded-full bg-[#ed0015] px-7 py-3 text-sm font-extrabold text-white shadow-md transition hover:bg-[#cf0012]"
            >
              Conheça os Planos →
            </a>
            <button
              type="button"
              onClick={() => void handleCopyHtmlSnippet()}
              className="inline-flex items-center gap-2 rounded-full border border-[#ed0015]/30 bg-white px-6 py-3 text-sm font-bold text-[#ed0015] shadow-sm hover:bg-[#fff0f2]"
            >
              {copiedHtml ? <Check className="h-4 w-4" /> : <Copy className="h-4 w-4" />}
              {copiedHtml ? "HTML Copiado para Netlify!" : "Copiar HTML p/ Site Netlify"}
            </button>
            <a
              href="/pitako-showcase-planos.html"
              download="pitako-showcase-planos.html"
              className="inline-flex items-center gap-2 rounded-full border border-slate-200 bg-white px-5 py-3 text-sm font-bold text-[#11121d] hover:bg-slate-50"
            >
              <Download className="h-4 w-4 text-[#ed0015]" /> Baixar Página HTML
            </a>
          </div>
        </div>
      </section>

      {/* Grade Completa de Módulos */}
      <section id="modulos" className="bg-[#fafafa] px-4 py-14">
        <div className="mx-auto max-w-6xl">
          <div className="mb-10 text-center">
            <p className="text-xs font-extrabold uppercase tracking-widest text-[#ed0015]">Módulos da Plataforma</p>
            <h2 className="mt-2 text-2xl font-black text-[#11121d] sm:text-4xl">
              Todos os recursos do <span className="text-[#ed0015]">PITAKO</span> prontos para vender
            </h2>
            <p className="mx-auto mt-2 max-w-2xl text-sm text-[#68686f]">
              Cada módulo funciona de forma integrada e 100% whitelabel com a identidade visual da loja cliente.
            </p>
          </div>

          <div className="grid gap-5 sm:grid-cols-2 lg:grid-cols-3">
            {PITAKO_SHOWCASE_MODULES.map((mod) => {
              const Icon = mod.icon;
              return (
                <div
                  key={mod.title}
                  className="flex flex-col justify-between rounded-2xl border border-[#e8e8ed] bg-white p-5 shadow-sm transition hover:-translate-y-0.5 hover:border-[#ed0015]/40 hover:shadow-md"
                >
                  <div>
                    <div className="mb-3 flex items-center justify-between gap-2">
                      <span className="inline-flex h-10 w-10 items-center justify-center rounded-xl bg-[#fff0f2] text-[#ed0015]">
                        <Icon className="h-5 w-5" />
                      </span>
                      <span className="rounded-full bg-[#ffe0e3] px-2.5 py-0.5 text-[11px] font-extrabold text-[#ed0015]">
                        {mod.badge}
                      </span>
                    </div>
                    <h3 className="text-base font-extrabold text-[#11121d]">{mod.title}</h3>
                    <p className="mt-2 text-xs leading-relaxed text-[#555]">{mod.desc}</p>
                  </div>
                </div>
              );
            })}
          </div>
        </div>
      </section>

      {/* Planos de Assinatura */}
      <section id="planos" className="bg-white px-4 py-16">
        <div className="mx-auto max-w-6xl">
          <div className="mb-10 text-center">
            <p className="text-xs font-extrabold uppercase tracking-widest text-[#ed0015]">Planos de Assinatura</p>
            <h2 className="mt-2 text-2xl font-black text-[#11121d] sm:text-4xl">
              Escolha o plano ideal para o ritmo da sua operação
            </h2>
            <p className="mx-auto mt-2 max-w-2xl text-sm text-[#68686f]">
              Sem taxa escondida por pedido no cardápio próprio. Comece rápido com implantação assistida.
            </p>
          </div>

          <div className="grid gap-6 lg:grid-cols-3">
            {SHOWCASE_PLANS.map((plan) => (
              <div
                key={plan.code}
                className={`flex flex-col overflow-hidden rounded-3xl border bg-white shadow-lg transition hover:-translate-y-1 ${
                  plan.featured ? "border-[#ed0015] ring-2 ring-[#ed0015]/20" : "border-[#e8e8ed]"
                }`}
              >
                <div style={{ backgroundColor: plan.headerColor }} className="px-6 py-6 text-center text-white">
                  {plan.featured && (
                    <span className="mb-2 inline-block rounded-full bg-white/20 px-3 py-0.5 text-[10px] font-extrabold uppercase tracking-widest">
                      Mais Escolhido
                    </span>
                  )}
                  <h3 className="text-2xl font-black">{plan.name}</h3>
                  <p className="mt-1 text-xs text-white/90">{plan.subtitle}</p>
                </div>

                <div className="flex flex-1 flex-col justify-between p-6">
                  <div>
                    <div className="border-b border-slate-100 pb-5 text-center">
                      <span className="text-xs font-bold uppercase text-slate-500">À partir de</span>
                      <div className="mt-1 flex items-baseline justify-center gap-1">
                        <span className="text-4xl font-black text-[#ed0015]">{plan.priceLabel}</span>
                        <span className="text-sm font-bold text-[#11121d]">{plan.periodLabel}</span>
                      </div>
                      <p className="mt-1 text-[11px] font-semibold text-slate-500">{plan.footnote}</p>
                    </div>

                    <ul className="mt-5 space-y-2.5 text-xs text-[#20202a]">
                      {plan.highlights.map((item) => (
                        <li key={item} className="flex items-start gap-2">
                          <span className="mt-0.5 inline-flex h-4 w-4 shrink-0 items-center justify-center rounded-full bg-[#dff6e8] text-[#147b40]">
                            <Check className="h-3 w-3" />
                          </span>
                          <span>{item}</span>
                        </li>
                      ))}
                    </ul>
                  </div>

                  <div className="mt-7 pt-2 text-center">
                    <Link
                      href="/login"
                      className="inline-block w-full rounded-full bg-[#ef3d49] py-3 text-sm font-extrabold text-white shadow transition hover:bg-[#ed0015]"
                    >
                      {plan.ctaLabel} →
                    </Link>
                  </div>
                </div>
              </div>
            ))}
          </div>

          {livePlans.length > 0 && (
            <div className="mt-10 rounded-3xl border border-[#e8e8ed] bg-[#fafafa] p-6">
              <h3 className="text-base font-extrabold text-[#11121d]">
                Planos Cadastrados ao Vivo no Painel Master SaaS ({livePlans.length})
              </h3>
              <div className="mt-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
                {livePlans.map((lp) => (
                  <div key={lp.id} className="rounded-2xl border border-[#e8e8ed] bg-white p-4 text-xs">
                    <div className="flex items-center justify-between gap-2">
                      <strong className="text-sm text-[#11121d]">{lp.name}</strong>
                      <span className="rounded-full bg-[#ffe0e3] px-2.5 py-0.5 font-extrabold text-[#ed0015]">
                        R$ {lp.price.toFixed(2).replace(".", ",")}
                      </span>
                    </div>
                    <p className="mt-1 text-[11px] text-[#68686f]">
                      Lojas: <strong>{lp.unlimitedEstablishments ? "Ilimitadas" : lp.maxEstablishments ?? 1}</strong> · {lp.modules.length} módulos inclusos
                    </p>
                  </div>
                ))}
              </div>
            </div>
          )}
        </div>
      </section>

      {/* Faixa de Garantia no estilo exato do site Netlify */}
      <footer className="bg-gradient-to-r from-[#ef0014] to-[#df0011] px-4 py-6 text-white">
        <div className="mx-auto flex max-w-6xl flex-wrap items-center justify-between gap-4 text-xs font-bold sm:text-sm">
          <div className="flex items-center gap-3">
            <img src="/pitako-logo.jpg" alt="PITAKO" className="h-8 w-auto rounded-md bg-white p-0.5" />
            <span>Plataforma multi-tenant pronta para vender e escalar operações de delivery</span>
          </div>
          <div className="flex flex-wrap items-center gap-4 text-xs">
            <span className="border-r border-white/40 pr-4">Pagamento seguro</span>
            <span className="border-r border-white/40 pr-4">Suporte especializado</span>
            <span>Atualizações constantes</span>
            <Link
              href="/loja/acai-demo"
              className="rounded-full bg-white px-5 py-2 font-extrabold text-[#ed0015] hover:bg-[#fff0f2]"
            >
              Testar Cardápio ao Vivo →
            </Link>
          </div>
        </div>
      </footer>
    </div>
  );
}
