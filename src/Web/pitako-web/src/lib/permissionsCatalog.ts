export interface ModulePermissionOption {
  code: string;
  label: string;
  description: string;
}

export const SAAS_PERMISSION_MODULES: ModulePermissionOption[] = [
  { code: "master_panel", label: "Visão Geral SaaS", description: "Indicadores executivos e gestão geral do Painel Master" },
  { code: "tenants", label: "Lojas | Modalidades", description: "Criar, editar e configurar lojas e segmentos" },
  { code: "finance", label: "Clientes, Planos | Cobrança", description: "Clientes, assinaturas, faturas, inadimplência e planos" },
  { code: "whatsapp", label: "E-mail SMTP | IA Global", description: "Caixa de saída, servidor SMTP e chave global de IA" },
  { code: "security", label: "Usuários | Permissões", description: "Gerenciar equipe SaaS e logins/permissões das lojas" },
  { code: "reports", label: "Relatórios Globais", description: "Consultas e exportações administrativas SaaS" },
  { code: "data_lifecycle", label: "Auditoria | Dados", description: "Logs de auditoria, backups e ciclo de vida" }
];

export const SAAS_ROLES: Array<{ code: number; key: string; label: string; defaultModules: string[] }> = [
  { code: 1, key: "MasterAdministrator", label: "Administrador Master (Total)", defaultModules: SAAS_PERMISSION_MODULES.map((m) => m.code) },
  { code: 2, key: "Financial", label: "Financeiro SaaS", defaultModules: ["master_panel", "finance", "reports"] },
  { code: 3, key: "Commercial", label: "Comercial / Onboarding", defaultModules: ["master_panel", "tenants", "finance"] },
  { code: 4, key: "Support", label: "Suporte / Implantação", defaultModules: ["master_panel", "tenants", "whatsapp"] },
  { code: 5, key: "Technical", label: "Técnico / Segurança", defaultModules: ["master_panel", "security", "data_lifecycle"] }
];

export const STORE_PERMISSION_MODULES: ModulePermissionOption[] = [
  { code: "orders", label: "Pedidos | Kanban", description: "Receber, preparar e concluir pedidos em tempo real" },
  { code: "catalog", label: "Cardápio | Produtos", description: "Produtos, categorias, preços e fichas técnicas" },
  { code: "acai", label: "Montadores (Açaí/Pizza/Burger)", description: "Personalização de tamanhos, itens grátis e adicionais" },
  { code: "pdv", label: "PDV | Caixa", description: "Abertura/fechamento de caixa e venda no balcão" },
  { code: "dining_hall", label: "Salão, Mesas QR | Totem", description: "Mapa de mesas, atendimento QR e autoatendimento" },
  { code: "delivery", label: "Delivery | Motoboys", description: "Frete, despacho automático e mapa de entregadores" },
  { code: "weighing", label: "Balança por Quilo", description: "Pesagem por quilo e leitura de balança" },
  { code: "inventory", label: "Estoque | Insumos", description: "Controle de insumos, perdas e fichas de custo" },
  { code: "coupons", label: "Cupons | Promoções", description: "Criação de cupons e combos promocionais" },
  { code: "whatsapp", label: "WhatsApp Bot | Chat IA", description: "Atendimento de clientes e funcionário IA" },
  { code: "marketplaces", label: "Marketplaces (iFood/MenuDino)", description: "Integrações com plataformas externas e webhook" },
  { code: "printing", label: "Impressoras Térmicas", description: "Impressão de comandas 58mm/80mm" },
  { code: "reports", label: "Relatórios (PDF/Excel/CSV)", description: "Vendas, acertos de motoboy e exportações" },
  { code: "finance", label: "Financeiro | DRE", description: "Fluxo de caixa, contas e conciliação" },
  { code: "tenants", label: "Visual, Horários | PIX", description: "Marca da loja, banners, horários e dados fiscais" },
  { code: "security", label: "Equipe, Usuários | Segurança", description: "Criar logins, editar permissões e ver firewall" },
  { code: "data_lifecycle", label: "Importação, Limpeza | LGPD", description: "Kit inicial da planilha e limpeza segura" }
];

export const STORE_ROLES: Array<{ code: number; key: string; label: string; defaultModules: string[] }> = [
  { code: 1, key: "Administrator", label: "Administrador (Acesso Total)", defaultModules: STORE_PERMISSION_MODULES.map((m) => m.code) },
  {
    code: 2,
    key: "Manager",
    label: "Gerente Operacional",
    defaultModules: STORE_PERMISSION_MODULES.map((m) => m.code).filter((c) => c !== "data_lifecycle")
  },
  { code: 3, key: "Cashier", label: "Caixa (PDV)", defaultModules: ["pdv", "orders", "catalog", "acai", "coupons", "weighing", "printing"] },
  { code: 4, key: "Attendant", label: "Atendente", defaultModules: ["orders", "catalog", "acai", "coupons", "whatsapp", "printing"] },
  { code: 5, key: "Waiter", label: "Garçom (Salão | Mesas)", defaultModules: ["dining_hall", "orders", "catalog", "acai"] },
  { code: 6, key: "Kitchen", label: "Cozinha (KDS)", defaultModules: ["orders", "printing"] },
  { code: 7, key: "Courier", label: "Entregador / Motoboy", defaultModules: ["delivery", "orders"] },
  { code: 8, key: "Stockist", label: "Estoquista", defaultModules: ["inventory", "catalog", "acai"] },
  { code: 9, key: "Financial", label: "Financeiro", defaultModules: ["finance", "reports", "pdv", "orders", "coupons"] },
  { code: 10, key: "Dispatcher", label: "Despachante / Logística", defaultModules: ["delivery", "orders", "reports"] }
];

export interface ManagedUserDto {
  id: string;
  fullName: string;
  normalizedEmail: string;
  email?: string;
  scope?: string;
  role: string;
  roleCode?: number | null;
  isActive: boolean;
  hasCustomPermissions: boolean;
  allowedModules: string[];
  allowedFeatures?: string[];
  createdAtUtc?: string;
}

export interface StoreFeaturePermissionDefinition {
  code: string;
  label: string;
  description: string;
  category: "nav" | "orders";
}

export interface SpecialPermissionProfileDto {
  id: string;
  name: string;
  description?: string | null;
  allowedModules: string[];
  allowedFeatures: string[];
}

export const STORE_SPECIAL_NAV_FEATURES: StoreFeaturePermissionDefinition[] = [
  { code: "nav:admin", label: "Painel Loja", description: "Aba principal de gestão, cardápio e configurações", category: "nav" },
  { code: "nav:pdv", label: "Frente de Caixa", description: "Aba de vendas no balcão (PDV) e histórico", category: "nav" },
  { code: "nav:pedidos", label: "Pedidos", description: "Aba Gestor de Pedidos / Kanban", category: "nav" },
  { code: "nav:salao", label: "Mesas | Comandas", description: "Aba Mesas | Comandas e chamados", category: "nav" },
  { code: "nav:integracoes", label: "Integrações", description: "Aba Integrações | Marketplaces (iFood, 99Food etc.)", category: "nav" },
  { code: "nav:financeiro", label: "Financeiro", description: "Aba Financeiro, DRE e repasses", category: "nav" },
  { code: "nav:painel_senhas_tv", label: "Painel de Senhas TV", description: "Acesso ao modo TV / Painel de Senhas para chamada", category: "nav" },
  { code: "header:store_status", label: "Status da Loja", description: "Alternar Aberta, Pausada ou Fechada no topo", category: "nav" }
];

export const STORE_SPECIAL_ORDERS_FEATURES: StoreFeaturePermissionDefinition[] = [
  { code: "orders:filter_channel", label: "Canal / Unidade (Todos)", description: "Filtro de canal/unidade na tela de Pedidos", category: "orders" },
  { code: "orders:filter_status", label: "Status do pedido (Todos)", description: "Filtro de status na tela de Pedidos", category: "orders" },
  { code: "orders:filter_period", label: "Período (Geral)", description: "Filtro de período na tela de Pedidos", category: "orders" },
  { code: "orders:filter_payment", label: "Formas de pagamento", description: "Filtro de formas de pagamento em Pedidos", category: "orders" },
  { code: "orders:btn_routes", label: "Rotas e entregas", description: "Botão e painel de Rotas e Entregas", category: "orders" },
  { code: "orders:btn_tv_senhas", label: "Painel Senhas TV", description: "Botão Painel Senhas TV na barra de Pedidos", category: "orders" },
  { code: "orders:btn_refresh", label: "Atualizar dados", description: "Botão Atualizar dados na barra de Pedidos", category: "orders" },
  { code: "orders:view_live4", label: "Visão (4 Colunas)", description: "Alternar para visão Kanban 4 colunas", category: "orders" },
  { code: "orders:view_all7", label: "Fluxo Completo (7 Colunas)", description: "Alternar para visão Fluxo Completo 7 colunas", category: "orders" },
  { code: "orders:all_channels_bar", label: "Todos os Canais", description: "Barra rápida de canais (Todos os Canais) em Pedidos", category: "orders" }
];

export const ALL_STORE_SPECIAL_FEATURES: StoreFeaturePermissionDefinition[] = [
  ...STORE_SPECIAL_NAV_FEATURES,
  ...STORE_SPECIAL_ORDERS_FEATURES
];

export const ALL_STORE_SPECIAL_FEATURE_CODES: string[] = ALL_STORE_SPECIAL_FEATURES.map((f) => f.code);

export function deriveDefaultFeaturesFromModules(modules: string[], roleCodeOrName?: number | string | null): string[] {
  if (roleCodeOrName === 1 || roleCodeOrName === "Administrator") {
    return [...ALL_STORE_SPECIAL_FEATURE_CODES];
  }
  const set = new Set((modules ?? []).map((m) => m.toLowerCase()));
  const out = new Set<string>();
  if (["catalog", "inventory", "whatsapp", "reports", "coupons", "printing", "tenants", "data_lifecycle", "security", "acai"].some((m) => set.has(m))) {
    out.add("nav:admin");
  }
  if (set.has("tenants")) out.add("header:store_status");
  if (set.has("pdv")) out.add("nav:pdv");
  if (set.has("orders")) {
    out.add("nav:pedidos");
    out.add("nav:painel_senhas_tv");
    STORE_SPECIAL_ORDERS_FEATURES.forEach((f) => out.add(f.code));
  }
  if (set.has("dining_hall")) out.add("nav:salao");
  if (set.has("marketplaces") || set.has("whatsapp")) out.add("nav:integracoes");
  if (set.has("finance")) out.add("nav:financeiro");
  return Array.from(out);
}

export function getStoreRoleDefaultModules(roleCode: number): string[] {
  return STORE_ROLES.find((r) => r.code === roleCode)?.defaultModules ?? ["orders", "catalog"];
}

export function getSaasRoleDefaultModules(roleCode: number): string[] {
  return SAAS_ROLES.find((r) => r.code === roleCode)?.defaultModules ?? ["master_panel"];
}
