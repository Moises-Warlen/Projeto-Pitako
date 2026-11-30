export interface ModulePermissionOption {
  code: string;
  label: string;
  description: string;
}

export const SAAS_PERMISSION_MODULES: ModulePermissionOption[] = [
  { code: "master_panel", label: "Visão Geral SaaS", description: "Indicadores executivos e gestão geral do Painel Master" },
  { code: "tenants", label: "Lojas & Modalidades", description: "Criar, editar e configurar lojas e segmentos" },
  { code: "finance", label: "Clientes, Planos & Cobrança", description: "Clientes, assinaturas, faturas, inadimplência e planos" },
  { code: "whatsapp", label: "E-mail SMTP & IA Global", description: "Caixa de saída, servidor SMTP e chave global de IA" },
  { code: "security", label: "Usuários & Permissões", description: "Gerenciar equipe SaaS e logins/permissões das lojas" },
  { code: "reports", label: "Relatórios Globais", description: "Consultas e exportações administrativas SaaS" },
  { code: "data_lifecycle", label: "Auditoria & Dados", description: "Logs de auditoria, backups e ciclo de vida" }
];

export const SAAS_ROLES: Array<{ code: number; key: string; label: string; defaultModules: string[] }> = [
  { code: 1, key: "MasterAdministrator", label: "Administrador Master (Total)", defaultModules: SAAS_PERMISSION_MODULES.map((m) => m.code) },
  { code: 2, key: "Financial", label: "Financeiro SaaS", defaultModules: ["master_panel", "finance", "reports"] },
  { code: 3, key: "Commercial", label: "Comercial / Onboarding", defaultModules: ["master_panel", "tenants", "finance"] },
  { code: 4, key: "Support", label: "Suporte / Implantação", defaultModules: ["master_panel", "tenants", "whatsapp"] },
  { code: 5, key: "Technical", label: "Técnico / Segurança", defaultModules: ["master_panel", "security", "data_lifecycle"] }
];

export const STORE_PERMISSION_MODULES: ModulePermissionOption[] = [
  { code: "orders", label: "Pedidos & Kanban", description: "Receber, preparar e concluir pedidos em tempo real" },
  { code: "catalog", label: "Cardápio & Produtos", description: "Produtos, categorias, preços e fichas técnicas" },
  { code: "acai", label: "Montadores (Açaí/Pizza/Burger)", description: "Personalização de tamanhos, itens grátis e adicionais" },
  { code: "pdv", label: "PDV & Caixa", description: "Abertura/fechamento de caixa e venda no balcão" },
  { code: "dining_hall", label: "Salão, Mesas QR & Totem", description: "Mapa de mesas, atendimento QR e autoatendimento" },
  { code: "delivery", label: "Delivery & Motoboys", description: "Frete, despacho automático e mapa de entregadores" },
  { code: "weighing", label: "Balança por Quilo", description: "Pesagem por quilo e leitura de balança" },
  { code: "inventory", label: "Estoque & Insumos", description: "Controle de insumos, perdas e fichas de custo" },
  { code: "coupons", label: "Cupons & Promoções", description: "Criação de cupons e combos promocionais" },
  { code: "whatsapp", label: "WhatsApp Bot & Chat IA", description: "Atendimento de clientes e funcionário IA" },
  { code: "marketplaces", label: "Marketplaces (iFood/MenuDino)", description: "Integrações com plataformas externas e webhook" },
  { code: "printing", label: "Impressoras Térmicas", description: "Impressão de comandas 58mm/80mm" },
  { code: "reports", label: "Relatórios (PDF/Excel/CSV)", description: "Vendas, acertos de motoboy e exportações" },
  { code: "finance", label: "Financeiro & DRE", description: "Fluxo de caixa, contas e conciliação" },
  { code: "tenants", label: "Visual, Horários & PIX", description: "Marca da loja, banners, horários e dados fiscais" },
  { code: "security", label: "Equipe, Usuários & Segurança", description: "Criar logins, editar permissões e ver firewall" },
  { code: "data_lifecycle", label: "Importação, Limpeza & LGPD", description: "Kit inicial da planilha e limpeza segura" }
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
  { code: 5, key: "Waiter", label: "Garçom (Salão & Mesas)", defaultModules: ["dining_hall", "orders", "catalog", "acai"] },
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
  createdAtUtc?: string;
}

export function getStoreRoleDefaultModules(roleCode: number): string[] {
  return STORE_ROLES.find((r) => r.code === roleCode)?.defaultModules ?? ["orders", "catalog"];
}

export function getSaasRoleDefaultModules(roleCode: number): string[] {
  return SAAS_ROLES.find((r) => r.code === roleCode)?.defaultModules ?? ["master_panel"];
}
