# AUDITORIA TÉCNICA COMPLETA DO SAAS E DO MÓDULO WHATSAPP — PROJETO PITAKO

> **Escopo desta entrega:** Documento gerado exclusivamente a partir de inspeção estática e auditoria técnica somente leitura do repositório `Projeto Pitako`. Nenhuma alteração de código, configuração, dependência ou banco de dados foi realizada. Nenhuma credencial, senha, token ou chave privada é exibida neste relatório.

---

## 1. Resumo Executivo

O **PITAKO** é um SaaS multiempresa (multi-tenant) voltado para estabelecimentos comerciais de alimentação e varejo rápido (açaíterias, adegas, pizzarias, hamburguerias, restaurantes, marmitex, padarias, etc.). O backend é um **Monólito Modular em .NET 8 / C# 12 (Minimal APIs)** estruturado em **19 módulos de domínio** (`AcaiBuilder`, `Catalog`, `Coupons`, `DataLifecycle`, `DeliveryLogistics`, `DiningHall`, `Finance`, `Inventory`, `Marketplaces`, `MasterPanel`, `OfflineSync`, `Orders`, `PdvCashier`, `Printing`, `Reports`, `Security`, `Tenants`, `Weighing`, `WhatsAppSupport`), apoiado por **3 BuildingBlocks** (`Pitako.SharedKernel`, `Pitako.MultiTenancy`, `Pitako.Persistence`), um agente auxiliar (`Pitako.HardwareAgent`) e um frontend SPA/SSR em **Next.js 14 (React 18 + TypeScript + Tailwind CSS)**.

### Diagnóstico Geral do SaaS, WhatsApp e IA
1. **Arquitetura e Multitenancy maduros na base operacional, com assimetrias pontuais:** 16 dos 19 `DbContext`s utilizam `PitakoDbContextBase` (EF Core Global Query Filters fail-closed em `ITenantScopedEntity` + validação no `SaveChanges`) combinados com **Row-Level Security (PostgreSQL RLS)** via `PostgresTenantRlsInterceptor` (`app.current_tenant_id`). Contudo, `TenantsDbContext` está registrado via `ConfigurePlainDb` em `PitakoServiceCollectionExtensions.cs` (sem interceptor de RLS em PostgreSQL apesar de suas tabelas terem `FORCE ROW LEVEL SECURITY`), e a tabela compartilhada `master.global_settings` concentra configurações globais e blobs por tenant sem RLS.
2. **Duas arquiteturas paralelas de WhatsApp (uma estrutural/stubbed e outra operacional em endpoint):**
   - A camada limpa `WhatsAppSupport` (`WhatsAppSupportService`, `AiGroundingValidator`, `IInboxRealtimeNotifier`) está plugada em stubs (`UnavailableWhatsAppCloudGateway`, `UnavailableExternalAiGateway`) que retornam falha em produção — ou seja, a integração nativa com **Meta WhatsApp Business Cloud API** não está implementada (apenas modelada e com verificador HMAC).
   - O fluxo real que roda em produção está implementado nos endpoints e helpers de `Pitako.Api` (`PitakoStoreSuiteEndpoints.cs` + `PitakoBotTrainingHelper.cs`), conectando via **Evolution API (`WHATSAPP-BAILEYS`)** por QR Code e chamando diretamente **Google Gemini** (`gemini-3-flash-preview` / `gemini-3.1-flash-lite-preview` / `gemini-2.5-flash` / `gemini-flash-latest`), **OpenAI** (`gpt-4o-mini`) ou o motor determinístico local (`GenerateSmartBotReply`).
3. **Inteligência Artificial existente, porém ainda reativa (prompt-only):** Já há histórico recente (6 mensagens), prompt enriquecido com catálogo (até 120 produtos e 30 grupos de adicionais), regras de entrega, cupons, último pedido do cliente, moderação neutra e tolerância ortográfica local. **Porém**, ainda **não há Tool Calling / Function Calling**, transcrição de áudio, envio de imagens/mídia/botões interativos no WhatsApp, criação direta de pedidos pelo chat do WhatsApp sem transbordo humano, visibilidade de `AcaiBuilder` no prompt da IA, nem controle de consumo de tokens e cotas de IA por loja.
4. **Alto potencial de reaproveitamento:** Quase toda a fundação transacional para um **Agente Autônomo Multi-Empresa** já existe pronta em serviços e APIs internas (`CatalogManagementService.QuoteProductItemAsync`, `ShoppingCartService`, `DeliveryPolicyAndFreightService.QuoteFreightAsync`, `CouponsManagementService`, `OrderManagementService.CheckoutCartAsync` e `PitakoPixPayloadGenerator`), bastando expor uma camada segura de orquestração por ferramentas (tools), corrigir lacunas críticas de segurança/idempotência de webhook e suprir pontos ausentes (cadastro de consumidores finais, consulta de CEP/geocodificação, áudio e fila assíncrona).

---

## 2. Tecnologias Utilizadas

### Backend (.NET / C#)
- **Runtime & SDK:** `.NET 8.0` (`global.json`: SDK `8.0.411`, `rollForward: latestFeature`; `Directory.Build.props`: `LangVersion=12`, `Nullable=enable`, `ImplicitUsings=enable`, `Deterministic=true`).
- **API Framework:** ASP.NET Core 8 Minimal APIs + SignalR (`Microsoft.AspNetCore.SignalR`).
- **ORM & Banco de Dados:**
  - `Microsoft.EntityFrameworkCore` `8.0.11` (`Pitako.Persistence.csproj`).
  - `Microsoft.EntityFrameworkCore.Relational` `8.0.11` (`Pitako.Persistence.csproj`).
  - `Npgsql.EntityFrameworkCore.PostgreSQL` `8.0.11` (`Pitako.Persistence.csproj`) — PostgreSQL (ex.: Neon) em produção.
  - `Microsoft.EntityFrameworkCore.Sqlite` `8.0.11` (`Pitako.Api.csproj`, projetos de teste) — SQLite (`pitako_dev.db` em dev; `:memory:` em testes).
  - `Microsoft.EntityFrameworkCore.Design` `8.0.11` (nos 19 `*.Infrastructure.csproj`).
- **Testes:** `Microsoft.NET.Test.Sdk` `17.11.1`, `xunit` `2.9.2`, `xunit.runner.visualstudio` `2.8.2`.
- **Criptografia & Auth:** Implementação nativa com `System.Security.Cryptography` (`HMACSHA256` para JWT customizado, `Rfc2898DeriveBytes.Pbkdf2` com 210.000 iterações, `AesGcm` 256 bits para segredos). Não utiliza `ASP.NET Identity`, `MediatR` nem `StackExchange.Redis`.

### Frontend (`src/Web/pitako-web/package.json`)
- **Framework:** `next` `14.2.18`, `react` `18.3.1`, `react-dom` `18.3.1`, `typescript` `^5.6.3`.
- **Estilização & Ícones:** `tailwindcss` `^3.4.15`, `postcss` `^8.4.49`, `autoprefixer` `^10.4.20`, `lucide-react` `^0.460.0`.
- **Tempo Real & QR Code:** `@microsoft/signalr` `^11.0.0`, `qrcode` `^1.5.4` (`@types/qrcode` `^1.5.6`).

### Infraestrutura, Hospedagem & Serviços Externos
- **Container & Hospedagem Backend:** Docker multi-stage (`Dockerfile` com `mcr.microsoft.com/dotnet/sdk:8.0` e `aspnet:8.0`, porta `10000`) + Render Web Service (`render.yaml`, `plan: free`, `healthCheckPath: /health`).
- **Hospedagem Frontend:** Vercel (URL configurada em CORS/keep-alive: `https://projeto-pitako.vercel.app/`).
- **WhatsApp Bridge Externa:** Evolution API v2 (`WHATSAPP-BAILEYS`), hospedada separadamente (ex.: serviço Render externo configurado via UI/variáveis).
- **Provedores de IA Externa:** Google Gemini API (`generativelanguage.googleapis.com`) e OpenAI Chat Completions API (`api.openai.com`).
- **Provedores de E-mail:** SMTP (`SmtpClient` em `PitakoEmailService.cs`) e modos HTTPS (`Webhook`/Google Apps Script, `Brevo`, `Resend`).
- **Monitoramento / Keep-Alive Externo:** Workflow GitHub Actions `.github/workflows/keep-alive.yml` (`cron: "*/5 * * * *"` + `workflow_dispatch`) + `PitakoBridgeKeepAliveService` interno (`BackgroundService`).

---

## 3. Arquitetura Atual

Análise real de como os padrões declarados em pastas estão de fato implementados no código:

| Padrão | Status Real | Evidências e Observações no Código |
| :--- | :--- | :--- |
| **Monólito Modular** | **Implementado** | 19 módulos independentes em `src/Modules/*`, cada um com 3 projetos (`.Domain`, `.Application`, `.Infrastructure`). Comunicação cross-módulo via interfaces `.Application` e adaptadores em `src/Hosts/Pitako.Api/Composition/CrossModuleCompositionAdapters.cs`. `ArchitectureTests.cs` garante ausência de referências diretas entre camadas de domínio/aplicação e EF/Npgsql. |
| **DDD (Domain-Driven Design)** | **Parcial / Pragmático** | Possui `Entity<TId>`, `AggregateRoot<TId>` (`Pitako.SharedKernel/Abstractions/Entity.cs`), Value Objects (`Money`, `Cnpj`, `QuotaLimit`), regras de domínio ricas em entidades (`Order`, `WhatsAppConversation`, `Product`, `ShoppingCart`) e `Result<T>`. **Limitações:** `DomainEvents` existe em `AggregateRoot` (`RaiseDomainEvent`/`ClearDomainEvents`), porém **não existe dispatcher de eventos de domínio**; além disso, parte da lógica operacional recente (WhatsApp Bridge, IA, Treinamento, Ouvidoria, Media, PIX de vitrine) vive diretamente em helpers estáticos do Host (`PitakoBotTrainingHelper.cs`, `PitakoStoreSuiteEndpoints.cs`). |
| **Clean Architecture** | **Parcial** | A divisão `Domain` → `Application` → `Infrastructure` → `Api Host` respeita inversão de dependência nos módulos centrais. Entretanto, várias regras novas foram implementadas direto nos endpoints da camada Host (`PitakoStoreSuiteEndpoints.cs`, `PitakoStoreSuiteMediaAndConfigEndpoints.cs`), acoplando handlers HTTP ao `IGlobalSettingRepository` do `MasterPanel`. |
| **Arquitetura em Camadas** | **Implementado** | Separação física em 4 camadas principais (`BuildingBlocks`, `Modules/*/{Domain,Application,Infrastructure}`, `Hosts/Pitako.Api`, `Web/pitako-web`). |
| **SOLID** | **Parcial** | Boa segregação de interfaces por módulo (`*Contracts.cs`) e injeção de abstrações (`IWhatsAppSecretProtector`, `IInboxRealtimeNotifier`, `IClock`). Violações de SRP/OCP observadas em arquivos extensos do host (`PitakoV1Endpoints.cs` > 3.300 linhas, `PitakoStoreSuiteEndpoints.cs` ~2.500 linhas, `PitakoBotTrainingHelper.cs` ~1.900 linhas, `master/page.tsx` > 2.200 linhas). |
| **Injeção de Dependência (DI)** | **Implementado** | Centralizada em `PitakoServiceCollectionExtensions.AddPitakoModularMonolith(...)` (`src/Hosts/Pitako.Api/Composition/PitakoServiceCollectionExtensions.cs`), registrando 19 `DbContext`s, repositórios, serviços de aplicação, guardas e adaptadores cross-módulo. |
| **Repository Pattern** | **Implementado** | Cada módulo define suas interfaces no `.Application` e implementações `Ef*Repository` no `.Infrastructure`. Não há `IRepository<T>` genérico nem `UnitOfWork` explícito; cada repositório chama `SaveChangesAsync` isoladamente (sem transações distribuídas entre `DbContext`s). |
| **CQRS** | **Não Implementado** | Não há MediatR, nem separação formal de pipelines Command/Query ou bancos/modelos de leitura separados. Leituras usam `AsNoTracking()` em alguns métodos de repositório, coexistindo com os mesmos modelos de escrita. |
| **Event-Driven Architecture** | **Não Implementado (Apenas SignalR pontual)** | `IDomainEvent` nunca é despachado; não existe broker/mensageria (RabbitMQ, Kafka, Azure Service Bus, MassTransit) nem tabela Outbox. Há apenas notificações UI em tempo real via SignalR (`PitakoRealtimeHub` + `SignalRRealtimeNotifiers`) e webhooks HTTP síncronos. |

---

## 4. Estrutura de Diretórios

```text
Projeto Pitako/
├── .github/workflows/keep-alive.yml          # Cron keep-alive na nuvem
├── Dockerfile / render.yaml                  # Empacotamento e deploy Render
├── Directory.Build.props / global.json       # Configurações globais .NET 8 / C# 12
├── Pitako.sln                                # Solution com 89 entradas de projeto
├── docs/                                     # Documentação técnica e implantação
├── src/
│   ├── BuildingBlocks/
│   │   ├── Pitako.SharedKernel/              # Entity, AggregateRoot, ValueObjects, Result, IClock
│   │   ├── Pitako.MultiTenancy/              # ITenantContext, TenantContext, TenantGuard, TenantScopedEntity
│   │   └── Pitako.Persistence/               # PitakoDbContextBase, PostgresRlsSqlGenerator, PostgresTenantRlsInterceptor
│   ├── Hosts/
│   │   ├── Pitako.Api/                       # Host HTTP Principal (Minimal APIs, SignalR, Segurança, KeepAlive, Email)
│   │   │   ├── Bootstrap/                    # PitakoDevDemoSeeder.cs (Seed Dev + Planos Prod + Master bootstrap)
│   │   │   ├── Composition/                  # PitakoServiceCollectionExtensions.cs, CrossModuleCompositionAdapters.cs
│   │   │   ├── Endpoints/                    # PitakoV1Endpoints, PitakoOperationsEndpoints, PitakoUniversalMenuEndpoints,
│   │   │   │                                 # PitakoStoreSuiteEndpoints, PitakoStoreSuiteMediaAndConfigEndpoints, PitakoBotTrainingHelper
│   │   │   ├── Realtime/                     # PitakoRealtimeHub.cs (/hubs/realtime)
│   │   │   ├── Security/                     # ApiSecurityAndTenancy.cs
│   │   │   └── Services/                     # PitakoEmailService.cs, PitakoBridgeKeepAliveService.cs
│   │   └── Pitako.HardwareAgent/             # Agente local para balanças/impressão/offline
│   ├── Modules/                              # 19 módulos (Domain, Application, Infrastructure):
│   │   ├── AcaiBuilder/
│   │   ├── Catalog/
│   │   ├── Coupons/
│   │   ├── DataLifecycle/
│   │   ├── DeliveryLogistics/
│   │   ├── DiningHall/
│   │   ├── Finance/
│   │   ├── Inventory/
│   │   ├── Marketplaces/
│   │   ├── MasterPanel/
│   │   ├── OfflineSync/
│   │   ├── Orders/
│   │   ├── PdvCashier/
│   │   ├── Printing/
│   │   ├── Reports/
│   │   ├── Security/
│   │   ├── Tenants/
│   │   ├── Weighing/
│   │   └── WhatsAppSupport/
│   └── Web/pitako-web/                       # Frontend Next.js 14 (App Router)
│       └── src/
│           ├── app/                          # Páginas: /, /login, /master, /admin, /pdv, /pedidos, /salao, /totem,
│           │                                 # /financeiro, /integracoes, /planos, /reset-password, /loja/[slug], /portal/[slug], /mesa/[slug]/[token]
│           ├── components/                   # StoreBrandShell, CustomerChatDrawer, CartAndCheckoutDrawer,
│           │                                 # admin/AdminChatAndBotPanel, admin/ConfirmActionModal, etc.
│           └── lib/                          # api.ts, usePitakoRealtime.ts, permissionsCatalog.ts, etc.
└── tests/
    ├── Pitako.UnitTests/
    ├── Pitako.IntegrationTests/
    └── Pitako.SecurityTests/
```

---

## 5. Banco de Dados e Entidades

O banco principal é **PostgreSQL** em produção (com fallback SQLite em desenvolvimento/testes), particionado logicamente em **19 schemas distintos** (1 `DbContext` por módulo). **Não existem chaves estrangeiras físicas entre schemas distintos** — todo relacionamento cross-módulo ocorre via `Guid` lógico.

| Módulo / `DbContext` | Schema | Herança & RLS | Tabelas e Principais Entidades |
| :--- | :--- | :--- | :--- |
| **TenantsDbContext** | `tenants` | `PitakoDbContextBase`, **sem** `PostgresTenantRlsInterceptor` (`ConfigurePlainDb`!) apesar de RLS nas migrations | `tenants` (`Tenant`), `store_units` (`StoreUnit`), `store_visual_identities` (`StoreVisualIdentity`), `store_banners` (`StoreBanner`) |
| **MasterPanelDbContext** | `master` | `DbContext` (sem filtro tenant e sem RLS) | `commercial_plans` (`CommercialPlan`), `plan_modules` (`PlanModuleEntitlement`), `plan_features` (`PlanFeatureHighlight`), `customer_accounts` (`MasterCustomerAccount`), `subscriptions` (`Subscription`), `subscription_invoices` (`SubscriptionInvoice`), `support_tickets` (`SupportTicket`), `global_settings` (`GlobalPlatformSetting`) |
| **SecurityDbContext** | `security` | `DbContext` (sem filtro tenant e sem RLS) | `users` (`User`), `user_module_permissions` (`UserModulePermission`), `user_sessions` (`UserSession`), `password_reset_tokens` (`PasswordResetToken`), `security_audit_logs` (`SecurityAuditLog`) |
| **WhatsAppDbContext** | `whatsapp` | `PitakoDbContextBase` + RLS | `channel_configs` (`WhatsAppChannelConfig`), `bot_rules` (`TraditionalMenuBotRule`), `conversations` (`WhatsAppConversation`), `messages` (`WhatsAppMessage`) |
| **CatalogDbContext** | `catalog` | `PitakoDbContextBase` + RLS | `categories`, `products`, `product_images`, `product_variations`, `variation_modifier_rules`, `modifier_groups`, `modifier_options`, `product_modifier_links`, `combos`, `combo_items`, `promotions`, `promotion_targets` |
| **AcaiBuilderDbContext** | `acai` | `PitakoDbContextBase` + RLS | `addon_categories`, `cup_sizes`, `base_flavors`, `free_toppings`, `paid_addons` |
| **OrdersDbContext** | `orders` | `PitakoDbContextBase` + RLS | `shopping_carts`, `shopping_cart_items`, `orders`, `order_items`, `order_status_histories` |
| **CouponsDbContext** | `coupons` | `PitakoDbContextBase` + RLS | `coupons`, `coupon_eligibility_rules`, `coupon_redemptions` |
| **DeliveryLogisticsDbContext** | `delivery` | `PitakoDbContextBase` + RLS | `delivery_policies`, `delivery_distance_tiers`, `delivery_zone_rules`, `delivery_couriers`, `delivery_dispatch_runs`, `delivery_run_stops`, `courier_gps_pings` |
| **FinanceDbContext** | `finance` | `PitakoDbContextBase` + RLS | `financial_entries`, `cash_flow_ledger`, `payment_gateway_configs`, `payment_transactions`, `reconciliation_batches`, `reconciliation_lines` |
| **PdvCashierDbContext** | `pdv` | `PitakoDbContextBase` + RLS | `cash_register_sessions`, `cash_movements`, `pdv_sales`, `pdv_sale_payments` |
| **DiningHallDbContext** | `dining` | `PitakoDbContextBase` + RLS | `dining_sectors`, `dining_tables`, `table_reservations`, `dining_tabs`, `dining_tab_items`, `dining_tab_audit_events`, `qr_table_sessions`, `waiter_calls`, `totem_terminals`, `totem_order_sessions`, `totem_order_lines` |
| **InventoryDbContext** | `inventory` | `PitakoDbContextBase` + RLS | `custom_units`, `supply_items`, `supply_price_histories`, `technical_sheets`, `technical_sheet_ingredients`, `technical_sheet_packagings`, `technical_sheet_cost_snapshots`, `stock_balances`, `stock_lots`, `stock_movements`, `purchase_receipts`, `purchase_receipt_items`, `production_orders`, `production_consumptions` |
| **MarketplacesDbContext** | `marketplaces` | `PitakoDbContextBase` + RLS | `partner_accounts`, `store_bindings`, `inbound_events`, `catalog_mappings`, `bulk_jobs`, `bulk_job_items` |
| **PrintingDbContext** | `printing` | `PitakoDbContextBase` + RLS | `printer_profiles`, `sector_routing_rules`, `print_jobs` |
| **WeighingDbContext** | `weighing` | `PitakoDbContextBase` + RLS | `scale_devices`, `tare_presets`, `weighing_records` |
| **ReportsDbContext** | `reports` | `PitakoDbContextBase` + RLS | `report_export_audit_logs` |
| **DataLifecycleDbContext** | `data_lifecycle` | `PitakoDbContextBase` + RLS | `migration_jobs`, `tenant_backup_snapshots`, `lgpd_data_requests` |
| **OfflineSyncDbContext** | `offline_sync` | `PitakoDbContextBase` + RLS | `offline_terminals`, `sync_operations` |

> **Observação importante:** **Não existe módulo nem tabela de Clientes Consumidores (`customers`).** Clientes finais da loja são gravados apenas de forma desnormalizada (`CustomerName`, `CustomerPhone`, `DeliveryAddress`) em `orders.orders`, `orders.shopping_carts` e `whatsapp.conversations`.

---

## 6. Auditoria Completa do WhatsApp (27 Itens Verificados)

O módulo possui duas frentes: a camada arquitetural (`src/Modules/WhatsAppSupport/*`, voltada à Meta Cloud API mas plugada em gateways `Unavailable*`) e o fluxo operacional ativo (`PitakoStoreSuiteEndpoints.cs` + `PitakoBotTrainingHelper.cs`, conectado via Evolution API).

| # | Item Auditado | Existe? | Onde / Arquivos / Serviços / Classes | Como Funciona e Limitações Encontradas |
| :--- | :--- | :--- | :--- | :--- |
| 1 | **Tecnologia / provedor que conecta o WhatsApp** | **Sim** | `PitakoBotTrainingHelper.cs`, `PitakoStoreSuiteEndpoints.cs`, `WhatsAppSupport` | Em runtime ativo usa **Evolution API** (modo `WHATSAPP-BAILEYS`). Sem bridge configurada, cai no modo sandbox (`wa.me` + webchat). |
| 2 | **Utiliza WhatsApp Business Cloud API?** | **Parcial (Stubbed)** | `WhatsAppChannelAndBot.cs`, `UnavailableWhatsAppAndAiGateways.cs`, `PitakoServiceCollectionExtensions.cs:375` | Entidades e interface `IWhatsAppCloudGateway` existem, com verificador HMAC (`X-Hub-Signature-256`). Porém **não existe cliente HTTP para `graph.facebook.com`** nem endpoints Meta Cloud no Host (`SendTextMessageAsync` sempre retorna `WhatsApp.CloudCredentialsNotConfigured`). |
| 3 | **Utiliza Evolution API?** | **Sim** | `PitakoBotTrainingHelper.cs` (`CallEvolutionConnectAsync`, `EnsureEvolutionWebhookAsync`, `CheckEvolutionConnectionAsync`, `SendEvolutionTextAsync`) | Integra `/instance/create`, `/instance/connect/{inst}`, `/webhook/set/{inst}`, `/instance/connectionState/{inst}` e `/message/sendText/{inst}`. |
| 4 | **Utiliza Baileys?** | **Indireto (via Evolution API)** | `PitakoBotTrainingHelper.cs` (`CallEvolutionConnectAsync`) | Ao criar instância na Evolution API envia `integration = "WHATSAPP-BAILEYS"`. Não roda Baileys embutido em Node no processo .NET. |
| 5 | **Utiliza outro provedor?** | **Não** | `AdminChatAndBotPanel.tsx`, `StoreOpsState` | WPPConnect é citado apenas em texto de UI; campos `whatsappGatewayUrl` / `whatsappGatewayTokenMasked` de `store_ops:{tenantId:N}` são salvos mas nunca disparados. |
| 6 | **Como acontece a autenticação?** | **Sim** | `PitakoBotTrainingHelper.cs` (`LoadBridgeConfigAsync`), `WhatsAppAesGcmSecretProtector.cs` | Para falar com a Evolution API envia header `apikey` descriptografada via AES-256-GCM (da loja, da Bridge Global `/master`, ou env `PITAKO_WA_BRIDGE_APIKEY`). Para API do painel exige JWT + `SystemModules.WhatsApp`. **Limitação:** webhook inbound da Evolution é público sem validação de assinatura/secret. |
| 7 | **Como os números são conectados?** | **Sim** | `PitakoStoreSuiteEndpoints.cs` (`/whatsapp/qr-session`, `/qr-session/confirm`), `AdminChatAndBotPanel.tsx` | Loja clica em "Conectar via QR Code": backend consulta/cria instância na Evolution API, obtém QR (`base64`/`code`) e `pairingCode`, lojista lê no WhatsApp (`Dispositivos Conectados`) e clica em "Confirmar Conexão QR" (valida `connectionState == open/connected` e cria/ativa `WhatsAppChannelConfig`). |
| 8 | **É possível conectar vários números?** | **Não (na prática)** | `WhatsAppDbContext.cs` (`(tenant_id, phone_number_id)`), `PitakoStoreSuiteEndpoints.cs` | O schema aceita múltiplos registros de `channel_configs`, **mas todos os endpoints ativos usam `channels.FirstOrDefault()`** e armazenam 1 chave de bridge/sessão QR (`wa_bridge:{tenantId:N}`, `wa_qr:{tenantId:N}`) por tenant. |
| 9 | **Cada empresa pode ter seu próprio WhatsApp?** | **Sim** | `PitakoBotTrainingHelper.cs` (`LoadBridgeConfigAsync`), `PitakoStoreSuiteEndpoints.cs` | Cada loja usa uma `InstanceName` isolada (por padrão o `slug` da loja) e seu próprio webhook `/evolution-webhook/{slug}`, podendo usar a Bridge Global do Master ou uma URL/API Key própria. |
| 10 | **Como as mensagens são recebidas?** | **Sim** | `PitakoStoreSuiteEndpoints.cs` (`evolution-webhook/{slug}`, `public/store/{slug}/chat`), `WhatsAppSupportService.ReceiveInboundWebhookAsync` | Evolution envia POST `MESSAGES_UPSERT` para `/api/v1/public/whatsapp/evolution-webhook/{slug}`. O endpoint extrai texto, normaliza JID (`remoteJidAlt`/`senderPn` para `@lid`), grava `WhatsAppMessage` (`Inbound`), avalia moderação/handoff/IA e salva a resposta. |
| 11 | **Como as mensagens são enviadas?** | **Sim** | `PitakoBotTrainingHelper.SendEvolutionTextAsync`, `PitakoStoreSuiteEndpoints.cs` (`/conversations/{id}/reply`, `/test-message`, `evolution-webhook`) | `POST {bridgeUrl}/message/sendText/{inst}` enviando `{ number, text }` (com prefixo `55` automático para números BR sem `@`, preservando JID `@lid` quando necessário). **Limitação:** `TryNotifyCustomerOrderUpdateAsync` (status de pedido) grava no histórico mas **não** chama `SendEvolutionTextAsync`. |
| 12 | **Existem webhooks?** | **Sim** | `PitakoStoreSuiteEndpoints.cs:945` (`POST /api/v1/public/whatsapp/evolution-webhook/{slug}`), `PitakoBotTrainingHelper.EnsureEvolutionWebhookAsync` | Registra automaticamente URL HTTPS (`BuildEvolutionWebhookUrl`) na Evolution API para eventos `MESSAGES_UPSERT` e `CONNECTION_UPDATE`. **Limitação:** não há verificação de token/header no webhook recebido e não existe endpoint para Meta Cloud API. |
| 13 | **Como são tratados os eventos?** | **Parcial** | `PitakoStoreSuiteEndpoints.cs` (`evolution-webhook/{slug}`) | Filtra `event` mantendo apenas eventos cujo nome contém `"message"`, ignora `fromMe == true`, grupos `@g.us` e `status@broadcast`. **`CONNECTION_UPDATE` é assinado na Evolution mas ignorado no webhook.** |
| 14 | **Existe histórico de mensagens?** | **Sim** | `WhatsAppMessage`, tabela `whatsapp.messages` (`WhatsAppDbContext.cs`) | Todas as mensagens inbound e outbound ficam gravadas por conversa (`content_text` até 4.000 caracteres, `direction`, `sent_at_utc`, `delivery_status`, `delivery_error`, `grounded_by_facts`). |
| 15 | **Existe histórico de conversas?** | **Sim** | `WhatsAppConversation`, tabela `whatsapp.conversations` (`WhatsAppInboxAndAiGrounding.cs`) | Armazena 1 conversa por `(tenant_id, channel_config_id, customer_phone)` com `status`, `unread_count`, `human_handoff_reason`, `assigned_agent_user_id`, timestamps e `resolved_at_utc`. |
| 16 | **Existe envio de imagens?** | **Não** | `PitakoBotTrainingHelper.SendEvolutionTextAsync` | Apenas texto puro (`sendText`). Não envia catálogo em imagens, QR Code PIX em imagem nem fotos de produtos. |
| 17 | **Existe envio de áudio?** | **Não** | `PitakoBotTrainingHelper.cs`, `WhatsAppSupport` | Nenhuma integração TTS ou `/message/sendWhatsAppAudio`. |
| 18 | **Existe recebimento de áudio?** | **Não** | `PitakoStoreSuiteEndpoints.cs` (`ExtractEvolutionMessageText`) | Mensagens `audioMessage` não têm texto nem parser de mídia e são descartadas como `{ ignored = true, reason = "no_text" }`. |
| 19 | **Existe envio de documentos?** | **Não** | `PitakoBotTrainingHelper.cs` | Não há envio de PDFs/comprovantes via Evolution API. |
| 20 | **Existe suporte a mensagens interativas?** | **Parcial (apenas leitura de clique + menu texto)** | `ExtractEvolutionMessageText`, `PitakoBotTrainingHelper.cs` | Lê respostas de botões/listas recebidas (`buttonsResponseMessage.selectedDisplayText`, `listResponseMessage.title`), porém **só envia texto puro** (ex.: menu numérico `1` a `6` em texto). Não envia botões/listas nativos do WhatsApp. |
| 21 | **Existe controle de status de entrega e leitura?** | **Parcial (Falho no webhook)** | `WhatsAppDeliveryStatus` (`Received`, `SentToCloud`, `DeliveryFailed`), `PitakoStoreSuiteEndpoints.cs` | **Não existem status `Delivered` nem `Read`** (evento `MESSAGES_UPDATE` não é tratado). No webhook Evolution e no chat web, `RecordOutbound(..., true, ...)` marca `SentToCloud` *antes* de enviar HTTP para a Evolution, não refletindo falhas reais da Bridge. |
| 22 | **Existe controle de conexão?** | **Sim (Sob demanda + Keep-alive)** | `CheckEvolutionConnectionAsync`, `PitakoBridgeKeepAliveService.cs` | `/qr-session/confirm` consulta `/instance/connectionState/{inst}`. Keep-alive pinga apenas a URL raiz global a cada 9 min. Não há monitoramento periódico do status da instância por loja nem atualização automática via `CONNECTION_UPDATE`. |
| 23 | **Existe reconexão automática?** | **Não** | `PitakoBotTrainingHelper.cs` | Depende da reconexão interna da própria instância Baileys na Evolution API; o SaaS não detecta desconexão `close`/`401` proativamente nem alerta ou reconecta. |
| 24 | **Existe tratamento de falhas?** | **Parcial** | `PitakoBotTrainingHelper.cs`, `WhatsAppSupportService.cs` | `CallEvolutionConnectAsync` trata 401/403/timeout (75s) com mensagens amigáveis; `SendEvolutionTextAsync` retorna `(false, detail)` em erro HTTP/exceção (exibido em `/test-message`), **mas no webhook `evolution-webhook` a falha de envio não atualiza `DeliveryStatus` para `DeliveryFailed`**. |
| 25 | **Existe fila de mensagens?** | **Não** | `PitakoStoreSuiteEndpoints.cs`, `PitakoBotTrainingHelper.cs` | Todo processamento inbound/IA/envio ocorre de forma síncrona dentro da requisição HTTP do webhook (`BridgeHttp` 75s / `SharedHttp` 28s). Não há fila persistente, background worker de envio nem dead-letter. |
| 26 | **Existe controle de duplicidade?** | **Parcial (Quebrado no webhook Evolution)** | `WhatsAppDbContext` (índice único `(tenant_id, external_message_id)`), `WhatsAppConversation.RecordInbound`, `PitakoStoreSuiteEndpoints.cs:1050` | `WhatsAppSupportService.ReceiveInboundWebhookAsync` checa duplicidade por `ExternalMessageId`. **Porém o webhook ativo `evolution-webhook/{slug}` ignora `data.key.id` da Evolution e gera `evo-{Guid.NewGuid()}` aleatório**, anulando a proteção contra reenvios/retries do webhook! |
| 27 | **Existe gerenciamento de sessões?** | **Parcial** | `WhatsAppQrSessionState` (`wa_qr:{tenantId:N}`), `WhatsAppConversation.Status` | Gerencia estado da sessão QR (`Disconnected`/`WaitingScan`/`Connected`, expiração 120–180s) e estado da conversa (`OpenBot`, `WaitingHuman`, `AssignedHuman`, `Resolved`), mas sem expiração automática de sessão de carrinho/conversa por inatividade. |

---

## 7. Auditoria de Inteligência Artificial

- **Existe IA real atualmente?** **Sim.** Embora `UnavailableExternalAiGateway` exista no módulo `WhatsAppSupport` (inativo), `PitakoBotTrainingHelper.TryCallExternalLlmAsync` integra diretamente via `HttpClient` (`SharedHttp`, timeout 28s) duas APIs de LLM externas, além de possuir um **Motor Local** determinístico de fallback.
- **Provedores e Modelos Configurados (`PitakoBotTrainingHelper.TryCallExternalLlmAsync`):**
  - **OpenAI:** acionada se a chave iniciar com `sk-`. Endpoint `/v1/chat/completions`, modelo fixo `gpt-4o-mini` (`temperature: 0.35`, `max_tokens: 450`).
  - **Google Gemini:** qualquer chave que não comece com `sk-` (suporta `AIza...` e novo formato `AQ....`). Endpoint `generativelanguage.googleapis.com/v1beta/models/{modelId}:generateContent` enviando `?key=` e header `x-goog-api-key`. Tenta em sequência: `gemini-3-flash-preview` → `gemini-3.1-flash-lite-preview` → `gemini-2.5-flash` → `gemini-flash-latest` (`temperature: 0.65`, `maxOutputTokens: 1024`, `thinkingConfig: { thinkingBudget: 0 }`, com retry automático sem `thinkingConfig` em HTTP 400).
- **Ordem de Resolução de Chave (`ResolveEffectiveAiKeyAsync`):**
  1. Chave criptografada da loja (`wa_ai_secret_meta:{tenantId:N}` + chunks `wa_ai_secret:{tenantId:N}:{i}` em `master.global_settings`).
  2. Chave Global da plataforma no Master (`platform.ai_api_key_protected`).
  3. Variáveis de ambiente (`PITAKO_AI_API_KEY`, `GEMINI_API_KEY`, `OPENAI_API_KEY`).
- **Prompts (`BuildFullStoreEmployeePrompt`):**
  - Monta um prompt de sistema extenso com cargo, persona, cumprimento (horário de Brasília), 10 diretrizes de conduta (tom humano, não repetir cumprimento se houver histórico, comparar mais barato/vantajoso, ensinar passo a passo com exemplo, tolerar ortografia, regra zero de debate, instruções de transbordo e comando `VOLTAR`/`SAIR`), notas da loja, status aberta/fechada, endereço, telefone, `DeliveryPolicy`, cupons, último pedido do cliente, categorias ativas, até **120 produtos** (preços, promoções, variações, nomes de personalizações), até **30 grupos de adicionais** (até 20 opções cada) e FAQs ativas.
  - **Ponto cego:** **Não inclui** os itens do módulo `AcaiBuilder` (`cup_sizes`, `base_flavors`, `free_toppings`, `paid_addons`), `combos` nem `promotions` (apenas o preço promocional direto no `Product`).
- **Histórico e Memória:**
  - Envia as últimas **6 mensagens anteriores** (`SkipLast(1).TakeLast(6)`) serializadas como texto corrido dentro de `"Histórico recente:..."` na única mensagem `user` (não usa turnos estruturados `user`/`assistant` no JSON da OpenAI/Gemini).
- **Interpretação, Moderação e Motor Local (`GenerateSmartBotReply`, `EvaluateMessageModeration`):**
  - **Moderação pré-LLM:** Detecta `HateSpeech`, `Profanity` e `Politics` via tokens exatos + frases normalizadas antes de chamar o LLM, devolvendo resposta neutra sem debate (`Guardrail Educado (Sem Discussão)`).
  - **Motor Local:** Normalização sem acentos (`NormalizeSearchText`), mapa de gírias/erros (`MapCommonBrazilianTypo`), distância de Levenshtein (`ComputeLevenshtein`), comparador de mais barato/vantajoso, menu `1`–`6`, busca de produtos/modificadores, detecção de fechamento pelo WhatsApp (`HasWhatsAppOrderClosingSignals`) e FAQs por palavra-chave.
- **Uso de Ferramentas (Tool Calling / Chamadas a APIs):** **NÃO EXISTE.** O LLM nunca recebe `tools` nem `functionDeclarations` e não consegue consultar estoque, calcular frete para endereço novo, montar carrinho, criar pedido ou gerar PIX autonomamente.
- **Validação Anti-Alucinação (`AiGroundingValidator`):** **Existe no código de domínio**, verificando preços (`R$`) e números de pedido (`#`), **porém NÃO é chamado no fluxo ativo (`PitakoBotTrainingHelper.GenerateAiEmployeeReplyAsync`)** — uma resposta com preço inventado pelo Gemini/OpenAI passa direto para o cliente!
- **Transcrição de Áudio, Tokens, Limites e Custos por Empresa:**
  - **Transcrição de áudio:** **Não existe.**
  - **Controle de tokens / custos:** **Não existe.** O retorno JSON de uso de tokens (`usage` / `usageMetadata`) das APIs não é lido nem persistido.
  - **Limites de utilização por empresa:** Existe apenas habilitação booleana do módulo `whatsapp` no plano (`PlanEntitlementEnforcementService`) e escolha no `/master` entre `IA Global` vs `Chave Própria`; não há rate limiting por loja nem cota mensal de mensagens/tokens IA.
- **Fallback:** Se a chamada OpenAI/Gemini falhar (timeout 28s, erro HTTP, quota estourada, exceção), `TryCallExternalLlmAsync` captura silenciosamente e executa o Motor Local (`GenerateSmartBotReply`) como fallback automático, garantindo que o cliente receba resposta baseada no catálogo.

---

## 8. Auditoria Multiempresa (Multi-Tenancy)

O sistema foi projetado como SaaS multi-tenant com bom nível de isolamento lógico e suporte a isolamento físico no PostgreSQL, mas apresenta **3 pontos de atenção críticos**:

### Como Funciona Hoje
- **Cadastro e Separação:** Empresas (`tenants.tenants`) pertencem a contas B2B (`master.customer_accounts`) ligadas a assinaturas (`master.subscriptions`). Cada empresa tem seu `TenantId` (`Guid`), `slug` único e opcionalmente `StoreUnit`s.
- **Identificação do Tenant (`ITenantContext` / `TenantContext`):**
  - **Rotas autenticadas:** `ApiSecurityGuard.RequireAuthenticatedUserAsync` resolve o `TenantId` **exclusivamente do usuário autenticado via JWT** (`UserScope.Establishment`). Se um cliente tentar forjar o header `X-Tenant-Id` diferente do seu token, lança `CrossTenantAccessException` (HTTP 403).
  - **Rotas públicas/webhooks:** Resolvem o `Tenant` pelo `{slug}` da URL e chamam `setter.SetTenant(tenant.Id, TenantResolutionSource.PublicStoreSlug)`.
  - **Proteção contra troca indevida:** `TenantContext.SetTenant` bloqueia troca de `TenantId` dentro do mesmo escopo HTTP sem chamada explícita a `Clear()`.
- **Camadas de Banco:** 16 módulos usam `PitakoDbContextBase` (`HasQueryFilter(e => HasResolvedTenant && e.TenantId == CurrentTenantIdOrEmpty)`) + validação de propriedade no `SaveChangesAsync` + `PostgresTenantRlsInterceptor` definindo `app.current_tenant_id` na conexão PostgreSQL (`FORCE ROW LEVEL SECURITY` criado em migrations de 17 módulos).
- **Conversas, Números e Cardápio:** `whatsapp.channel_configs`, `whatsapp.conversations`, `whatsapp.messages`, `catalog.*`, `orders.*` possuem `tenant_id`, filtros globais e RLS no PostgreSQL.

### Riscos de Vazamento e Limitações Encontradas
1. **BUG CRÍTICO — `TenantsDbContext` sem Interceptor de RLS no PostgreSQL:** Em `PitakoServiceCollectionExtensions.cs:208`, `TenantsDbContext` é registrado com `ConfigurePlainDb<TenantsDbContext>()` em vez de `ConfigureDb<TenantsDbContext>()`. Como suas migrations aplicam `FORCE ROW LEVEL SECURITY` em `tenants.store_units`, `tenants.store_visual_identities` e `tenants.store_banners`, `app.current_tenant_id` **não é setado** nessas conexões Npgsql (risco de bloqueio de queries em PostgreSQL ativo ou dependência exclusiva do filtro EF — sendo que `PostgresRlsLiveTests` está marcado como `[Skip]`!).
2. **Tabela Global Compartilhada sem RLS (`master.global_settings`):** Configurações de treinamento, FAQs, feedbacks de ouvidoria, bridge URL/API Key por loja, chave IA criptografada por loja, mídias e dados operacionais (`store_ops:{tenantId:N}`, `wa_ops:{tenantId:N}`) ficam em `master.global_settings` (sem coluna `tenant_id`, sem EF filter e sem RLS). O isolamento depende apenas de convenção de string na chave (`:{tenantId:N}`). Pior: `LoadTrainingAsync` e `LoadFeedbacksAsync` executam `settingRepo.ListAllAsync(ct)`, **carregando em memória registros de todas as empresas do SaaS a cada consulta**.
3. **Entidades filhas sem `ITenantScopedEntity`:** Em `Catalog` (`ProductImage`, `ProductVariation`, `VariationModifierRule`, `ModifierOption`, `ProductModifierLink`, `ComboItem`, `PromotionTarget`), `Tenants` (`StoreBanner`) e `Inventory`, entidades filhas não implementam `ITenantScopedEntity` (logo ficam sem filtro global EF direto se consultadas fora da entidade-pai, dependendo do PostgreSQL RLS).
4. **Injeção via Webhook WhatsApp sem Autenticação:** Qualquer terceiro que conheça o `slug` de uma loja pode enviar payloads para `/api/v1/public/whatsapp/evolution-webhook/{slug}`, gravando conversas espúrias ou consumindo cota da chave de IA da loja (ou da chave Global da plataforma!).
5. **Escopo `IgnoreQueryFilters()`:** Encontrado apenas em 4 métodos de `TenantsRepositories.cs` (deleção em cascata no Master, contagem de lojas/unidades do plano B2B e busca pública de identidade visual).

---

## 9. Integração com Cardápio e Pedidos

Levantamento completo do que o SaaS já expõe versus o que o módulo WhatsApp/IA consome hoje:

| Funcionalidade do SaaS | Status no SaaS (APIs / Serviços) | Acessível pelo WhatsApp/IA Hoje? | Observações e Limitações para Agente Autônomo |
| :--- | :--- | :--- | :--- |
| **Consulta de produtos e categorias** | **Existe** (`GET /public/store/{slug}/menu`, `ICategoryRepository`, `IProductRepository`) | **Sim (Leitura no prompt/motor local)** | IA lê até 120 produtos ativos e categorias; não consulta por demanda via tools e não respeita filtro dinâmico de horário (`AvailabilityScheduleJson`). |
| **Consulta de preços e promoções** | **Existe** (`CatalogManagementService`, `PromotionalPrice`, `promotions`) | **Parcial** | Lê `BasePrice`, `PromotionalPrice` e `Variations`, **mas ignora `catalog.combos` e `catalog.promotions` com regras/horários**. |
| **Consulta de disponibilidade / estoque** | **Parcial** (`Product.StockQuantity`, `ProductVariation.StockQuantity`, `CheckCatalogStockAvailabilityAsync`) | **Não explícito** | Produtos pausados (`Status != Active`) não entram no prompt; porém **estoque numérico** (`StockQuantity`) não é informado à IA e `Inventory` (insumos) é desabilitado por padrão. |
| **Consulta de tamanhos / variações** | **Existe** (`Product.Variations`, `acai.cup_sizes`) | **Parcial** | Lê variações de `Catalog`, **mas ignora `AcaiBuilder` (`cup_sizes` 300/500/700ml e preços)**. |
| **Complementos grátis e adicionais pagos** | **Existe** (`modifier_groups`/`modifier_options` + `VariationModifierRule`, `acai.free_toppings` / `paid_addons`) | **Parcial** | Lê até 30 grupos de `ModifierGroups` (sem as regras de override `VariationModifierRule` por tamanho!). **Ignora** complementos do `AcaiBuilder`. |
| **Cadastro de clientes (consumidor)** | **AUSENTE no SaaS** | **Não** | Não há tabela `customers` nem perfil persistente de endereços/preferências; dados são copiados em `orders.orders`. |
| **Criação de pedidos** | **Existe** (`ShoppingCartService` + `OrderManagementService.CheckoutCartAsync` via `/public/store/{slug}/checkout`) | **Não (Apenas link ou handoff)** | Existe suporte a `OrderChannel.WhatsApp` no checkout! Porém o bot não monta `ShoppingCart` nem chama `CheckoutCartAsync` — apenas envia o link do site ou transfere para humano. |
| **Alteração de pedidos** | **Parcial (Só status/pagamento; carrinho edita só catalog)** | **Não** | `Order` não possui método para editar itens, endereço ou pagamento após criado. No carrinho (`ShoppingCartService`), `UpdateCatalogProductItemAsync` edita produtos comuns, mas **não existe método de edição para item `acai`**. |
| **Consulta e status do pedido** | **Existe** (`OrderRepository`, `/orders/all`, `/public/store/{slug}/orders/{orderNumber}`) | **Sim (Último pedido por telefone)** | Carrega os últimos 40 pedidos em memória (`ListRecentAllAsync(40)`) e filtra pelo telefone do WhatsApp. |
| **Cálculo de frete** | **Existe** (`DeliveryPolicyAndFreightService.QuoteFreightAsync` em `/public/store/{slug}/delivery/quote`) | **Parcial (Só lê política base no texto)** | Se a loja usa frete por bairro/CEP (`ByNeighborhoodOrZone fixed`) ou distância (`DistanceTiered`/`FixedPlusPerKm`), a IA não invoca `QuoteFreightAsync` nem tem coordenadas do texto digitado pelo cliente. |
| **Consulta de endereço (CEP)** | **AUSENTE no SaaS** | **Não** | Não há integração com ViaCEP/BrasilAPI nem geocodificação (lat/lng). |
| **Formas de pagamento & PIX** | **Existe** (`PaymentMethod`, `PitakoPixPayloadGenerator` em `/orders/{orderNumber}/pix`) | **Parcial (Só informa em texto)** | **`/orders/{orderNumber}/pix` tem bug:** usa cidade hardcoded `"FRANCA"` e ignora `ops.PixKey` (diferente do `/public/qr/.../pay` que lê `ops.PixKey`). Verificação PIX/Cartão online confirma pagamento por clique sem validar gateway real. |

---

## 10. Painel Administrativo (WhatsApp & IA)

Levantamento de todas as telas e recursos em `src/Web/pitako-web/src/components/admin/AdminChatAndBotPanel.tsx`, `admin/page.tsx`, `master/page.tsx` e `StoreBrandShell.tsx`:

| Funcionalidade | Onde Está | Como Funciona / Limitações |
| :--- | :--- | :--- |
| **Tela de conexão** | `AdminWhatsAppBotPanel` (`AdminChatAndBotPanel.tsx`) | Configura Evolution API (URL, InstanceName, API Key), gera QR Code em tela (`qrBase64` ou matriz `qrcode`) e confirma pareamento via `/qr-session/confirm`. |
| **Gerenciamento de números** | `AdminWhatsAppBotPanel` (`PUT /whatsapp/channel`) | Gerencia apenas 1 número/instância por loja; permite ativar/desativar canal (`Conectar`/`Desconectar`). Não suporta múltiplos números simultâneos. |
| **Lista de conversas & Janela de atendimento** | `AdminCustomerChatPanel` (`AdminChatAndBotPanel.tsx`) | Lista conversas com preview, badges de status (`WaitingHuman`, `AssignedHuman`, `OpenBot`, `Resolved`), motivo de transbordo, histórico de mensagens e nome do atendente. Atualiza via polling HTTP a cada **4,5s**. |
| **Envio de mensagens & Atalhos** | `AdminCustomerChatPanel` (`POST /whatsapp/conversations/{id}/reply`) | Envia resposta humana que já encaminha para o WhatsApp real via `SendEvolutionTextAsync`. Traz atalhos (`📲 Link Cardápio`, `🧾 Fechar no Zap`, status do pedido) e disparo de mensagem de teste (`/whatsapp/test-message`). |
| **Histórico & Ouvidoria** | `AdminCustomerChatPanel` + card *Ouvidoria* em `AdminWhatsAppBotPanel` | Histórico completo fica persistido em `whatsapp.messages`. Reclamações detectadas criam itens em `wa_fb_chunk:*` com filtros, busca, paginação e ações (`Em Análise`, `Resolver`, `Excluir`). |
| **Atendimento humano** | `AdminCustomerChatPanel` | Conversas transferidas entram em `WaitingHuman`; ao responder, assumem `AssignedHuman` e pausam a IA até `Encerrar` ou cliente digitar `VOLTAR`/`SAIR`. **Falta:** botão no chat para criar pedido no PDV/Delivery diretamente a partir da conversa. |
| **Respostas automáticas & Treinamento** | `AdminWhatsAppBotPanel` (`PUT /whatsapp/training`, `/sync-catalog`, `/training/test`) | Editor de Cargo, Persona, Saudação, Instruções de Venda, Conhecimento da Loja, FAQs (com gatilhos), banner com Link Oficial do Cardápio, preset automático travado no segmento da loja, botão **Atualizar Cardápio na IA** e **Simulador ao Vivo**. **Obs.:** as regras clássicas `whatsapp.bot_rules` de `WhatsAppSupportService` não são expostas nessa UI (substituídas por `wa_faq_chunk`). |
| **Configurações Globais e por Loja** | `/master` (Abas 1 e 5) e `/admin` | Master define **IA Global** (`global` vs `custom` por loja) e **WhatsApp Bridge Global**. Loja pode sobrescrever sua própria Bridge e sua Chave IA. |
| **Notificações** | `StoreBrandShell.tsx` + `usePitakoRealtime.ts` + `PitakoRealtimeHub` | Escuta SignalR (`whatsappInboxUpdated`) + fallback polling a cada **4s** em `/api/v1/store/live-alerts`, tocando alerta sonoro, toast e abrindo popover no header. **Gap:** webhook Evolution e webchat público não disparam SignalR, dependendo do polling de 4s. |
| **Permissões** | `ApiSecurityGuard`, `RolePermissionCatalog.cs`, `admin/page.tsx` | Módulo `whatsapp` (`SystemModules.WhatsApp`) controla visibilidade no menu e acesso na API (`Administrator`, `Manager`, `Attendant`). Inconsistência menor: `WhatsAppSupportService` exige `Approve` para canal/regras (negado a `Attendant`), enquanto endpoints de `PitakoStoreSuiteEndpoints` verificam acesso ao módulo sem exigir `Approve` específico. |
| **Relatórios & Campanhas** | `AdminWhatsAppBotPanel` + `AdminReportsAndSettlementPanel` | Exibe 8 KPIs (recebidas, respostas IA, enviadas, transbordos, filtro ofensas, retornos menu, clientes base, opt-outs). **Gap crítico:** "Programação Automática Semanal" e "Campanhas LGPD" apenas gravam registro em `wa_ops` — **não existe job de disparo automático**! Compartilhamento de fechamento usa link manual `wa.me`. |

---

## 11. Segurança

| Aspecto Auditado | Implementação Atual | Fragilidades / Pontos Críticos |
| :--- | :--- | :--- |
| **Proteção de Credenciais & Segredos** | Chaves de IA (`wa_ai_secret*`, `platform.ai_api_key_protected`), API Keys da Bridge (`wa_bridge_secret*`, `platform.wa_bridge_apikey_protected`), tokens de marketplace e gateway financeiro são criptografados com **AES-256-GCM** (`v1:{base64}`, chave derivada por SHA-256 de `Security:DataEncryptionPassphrase` / `DATA_ENCRYPTION_PASSPHRASE`). | A chave global `platform.ai_api_key_protected` não tem chunking (limite de 2000 chars em `global_settings`). Chaves são passadas em querystring `?key=...` para API do Gemini (além de header `x-goog-api-key`). |
| **Tokens & Autenticação** | JWT customizado `HS256` (`HmacJwtTokenService`), validade curta de **30 minutos**, vinculado a `UserSession` no banco (`sid`) e `SecurityStamp` (`sstamp`), invalidado em logout/revogação. Senhas com **PBKDF2-HMAC-SHA256 (210.000 iterações)**. | Autenticação SignalR aceita `access_token` na query string (padrão WebSocket, exige HTTPS obrigatório para não vazar em logs de proxy). |
| **Autorização & Proteção Cross-Tenant** | `ApiSecurityGuard` valida `UserScope` (`Saas` vs `Establishment`), assinatura ativa, `Tenant.Status`, `SystemModules` e ações RBAC. Bloqueia header `X-Tenant-Id` forjado com `CrossTenantAccessException`. | Falta checagem explícita de `PermissionAction.Approve` ou `Edit` nos endpoints de escrita de WhatsApp em `PitakoStoreSuiteEndpoints.cs` (qualquer usuário com permissão `View` no módulo `whatsapp`, como um Atendente, passa no guard). |
| **Validação de Webhooks** | `UnavailableWhatsAppCloudGateway` implementa HMAC-SHA256 correto (`X-Hub-Signature-256`), e webhooks de marketplaces verificam segredos por header. | **CRÍTICO:** `POST /api/v1/public/whatsapp/evolution-webhook/{slug}` **não possui NENHUMA autenticação ou validação de secret/IP/apikey**. |
| **Proteção contra Requisições Maliciosas & Headers** | `PitakoSecurityHeadersMiddleware` injeta `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy`, `Cache-Control: no-store` em `/api`, e `PitakoExceptionHandlingMiddleware` oculta stack traces em produção. | Não há sanitização/detecção contra **Prompt Injection** antes de concatenar mensagens do cliente ou campos editáveis dentro do prompt do LLM. |
| **Rate Limiting** | ASP.NET `AddRateLimiter` (`"auth-login"`: 30 req/min) nos endpoints de login + `InMemoryLoginRateLimiter` por conta (10 tentativas / 5 min) + lockout (5 falhas / 15 min). | **Webhooks públicos, webchat público e endpoints autenticados de IA (`/training/test`) NÃO têm rate limiting!** Um atacante pode esgotar a cota financeira da chave OpenAI/Gemini enviando mensagens para `/public/whatsapp/evolution-webhook/{slug}` ou `/public/store/{slug}/chat`. Rate limiter é em memória (não compartilhado entre instâncias). |
| **LGPD & Logs de Auditoria** | Módulo `DataLifecycle` (`lgpd_data_requests`, export/anonimização, backups criptografados) + `security.security_audit_logs` + registro de consentimento LGPD no checkout + opt-out `"sair"` no WhatsApp. | Endereços e telefones ficam armazenados em texto plano dentro de pedidos, carrinhos e conversas WhatsApp; mensagens ofensivas no webchat gravam `SecurityAuditLog` como `CrossTenantAttemptBlocked` (categoria imprecisa). |

---

## 12. Escalabilidade

**Nota metodológica:** Não foram executados testes de carga neste ambiente; portanto, **não é possível afirmar capacidade numérica exata (req/s ou lojas simultâneas)**. Para medir capacidade real seriam necessários testes de carga (k6 / NBomber) medindo latência p95, conexões simultâneas no pool do PostgreSQL (Npgsql / Neon), tempo de resposta dos LLMs e uso de RAM dos containers sob concorrência.

Contudo, a auditoria do código identificou **gargalos estruturais claros** que impedem escala para centenas ou milhares de empresas no modelo atual:

1. **Processamento Síncrono em Requisições Web:** O webhook da Evolution API aguarda o carregamento do catálogo, chamada de rede à API do Gemini/OpenAI (até 28s de timeout) e envio de volta para a Evolution API (até 75s) na thread HTTP do request. Picos simultâneos esgotarão rapidamente conexões HTTP e pool do PostgreSQL.
2. **Ausência de Filas e Backplane Redis:** `ConnectionStrings:Redis` é apenas uma string vazia checada no `/health`; não há `StackExchange.Redis`, nem backplane no SignalR, nem lock distribuído, nem rate limiting distribuído. Escalar horizontalmente para 2+ instâncias quebraria o broadcast SignalR, duplicaria jobs em background (`PitakoBridgeKeepAliveService`) e dessincronizaria semáforos estáticos (`SemaphoreSlim`).
3. **Leitura Completa de `master.global_settings` (`ListAllAsync`):** `PitakoBotTrainingHelper.LoadTrainingAsync` e `LoadFeedbacksAsync` baixam **toda a tabela `global_settings` de todos os clientes** a cada interação! Com milhares de lojas salvando FAQs, feedbacks e imagens chunked ali, esse query se tornará um gargalo severo de CPU, rede e memória.
4. **Queries em Memória & N+1 nos Módulos Operacionais:**
   - `EfOrderRepository.ListRecentAllAsync` carrega **todos os pedidos + itens + histórico** do tenant antes de fazer `.OrderByDescending(...).Take(limit)`. Com milhares de pedidos históricos por loja, o consumo de RAM e I/O crescerá linearmente a cada mensagem que consulta o último pedido do cliente!
   - `CatalogManagementService.QuoteProductItemAsync` faz loop N+1 de `FindByIdAsync` para cada grupo de modificadores.
   - `DiningHall` overview faz N+1 por setor e por mesa.
5. **Concorrência e Condições de Corrida (Race Conditions):**
   - `OrderNumber` calculado via `CountAllAsync() + 1` sem `UNIQUE INDEX` ou `SEQUENCE` no banco (colide em checkouts simultâneos).
   - Ausência de `IsConcurrencyToken` / `RowVersion` nas entidades EF e em blobs JSON (`store_ops`, `wa_ops`), permitindo *lost updates*.
   - Baixa de estoque ocorre em `DbContext` separado *após* `CheckoutCartAsync`, sem transação distribuída ou bloqueio atômico no banco (`UPDATE ... WHERE stock >= qty`).
6. **Limites de Provedores e Custos de Infraestrutura:**
   - **Render Free Plan:** Hiberna em 15 min sem tráfego externo (mitigado por cron externo, porém sujeito a fila do GitHub Actions e limite de CPU/512 MB RAM na Evolution API).
   - **Evolution API / Baileys em 1 Container:** Centenas de sessões Baileys WebSocket abertas simultaneamente consomem muita RAM e conexões de banco no Prisma; em 512 MB RAM (conforme print anterior de deploy no Render), poucas dezenas de lojas conectadas simultaneamente já podem causar OOM (Out of Memory).
   - **Rate Limits de APIs de IA / WhatsApp:** Sem cache de prompt/catálogo, enviar até 120 produtos + 30 grupos como texto puro em *cada* turno de conversa consome alto volume de tokens de entrada (`input tokens`) e pode atingir limites de RPM/TPM da chave IA (especialmente com chave Global única).

---

## 13. Componentes que Podem ser Reutilizados

Para evoluir o bot para um **Agente Autônomo de IA Multi-Empresa**, os seguintes componentes já maduros do projeto podem ser aproveitados diretamente:

1. **Motor de Cotação e Montagem de Carrinho (`CatalogManagementService` + `AcaiCupAssemblyCalculator` + `ShoppingCartService`):**
   - `QuoteProductItemAsync` já valida variações, limites de modificadores (`VariationModifierRule`) e calcula preço exato.
   - `ShoppingCartService` já persiste sessão de carrinho no banco (`orders.shopping_carts`), suportando `catalog`, `combo` e `acai` além de aplicação de cupom (`ApplyCouponAsync`).
2. **Orquestrador de Pedidos (`OrderManagementService.CheckoutCartAsync`):**
   - Já aceita explicitamente `OrderChannel.WhatsApp`, valida idempotência por `IdempotencyKey`, calcula totais e publica pedido na Cozinha/Kanban/Impressão.
3. **Motor de Frete (`DeliveryPolicyAndFreightService.QuoteFreightAsync`):**
   - Suporta taxa fixa, por bairro/prefixo de CEP (`DeliveryZoneRule`) e faixas de km (`GeoDistanceCalculator`), além de frete grátis acima de valor mínimo.
4. **Motor de Cupons (`CouponsManagementService`) e Gerador BR Code PIX (`PitakoPixPayloadGenerator`):**
   - Valida elegibilidade, limites de uso e gera o payload Copia e Cola EMV.
5. **Isolamento Base & Segurança (`ITenantContext`, `PitakoDbContextBase`, `PostgresTenantRlsInterceptor`, `WhatsAppAesGcmSecretProtector`, `ApiSecurityGuard`):**
   - Base consolidada de encriptação AES-GCM e isolamento por `TenantId`.
6. **Modelo de Dados de Conversas (`WhatsAppConversation`, `WhatsAppMessage` no schema `whatsapp`):**
   - Estrutura já pronta com controle de status (`OpenBot` / `WaitingHuman` / `AssignedHuman` / `Resolved`), fila de atendimento humano e deduplicação por `ExternalMessageId`.
7. **Camada de Notificação em Tempo Real (`PitakoRealtimeHub` + `IInboxRealtimeNotifier`) e UI de Chat (`AdminChatAndBotPanel`):**
   - Toda a infraestrutura SignalR + tela de inbox/treinamento/ouvidoria já existe no Admin.

---

## 14. Funcionalidades que Precisam ser Desenvolvidas

1. **Orquestrador de Agente com Tool Calling (Function Calling):**
   - Substituir o prompt monolítico único por execução estruturada em OpenAI/Gemini com **Tools** invocando serviços internos com `ITenantContext` travado no tenant da loja: `buscar_cardapio`, `consultar_item_ou_acai`, `adicionar_ao_carrinho`, `remover_do_carrinho`, `calcular_entrega`, `aplicar_cupom`, `fechar_pedido_e_gerar_pix`, `consultar_status_pedido`, `transferir_para_humano`.
2. **Unificação do Pipeline WhatsApp (`WhatsAppSupportService` vs `PitakoStoreSuiteEndpoints`):**
   - Eliminar a bifurcação entre a arquitetura limpa (`Unavailable*`) e o código direto no endpoint, criando um `EvolutionWhatsAppGateway` (implementando `IWhatsAppCloudGateway` ou `IWhatsAppTransportGateway` unificado) e opcionalmente um `MetaCloudWhatsAppGateway` real.
3. **Cadastro Persistente de Consumidor Final (`customers`):**
   - Entidade por `(TenantId, Phone)` para lembrar nome, histórico de endereços salvos (e coordenadas já resolvidas), preferências e CPF opcional para NF/PIX.
4. **Consulta de Endereço / CEP & Geocodificação:**
   - Integração com ViaCEP / BrasilAPI e serviço de geocodificação para obter lat/lng a partir do endereço enviado em texto no WhatsApp (destravando lojas com cálculo `DistanceTiered` / `FixedPlusPerKm`).
5. **Processamento Multimídia (Áudio + Imagens):**
   - Download de mídia da Evolution API (`/chat/getBase64FromMediaMessage/{inst}`), transcrição de áudio (Whisper / Gemini multimodal nativo com áudio) e envio de fotos dos produtos/cardápio + QR Code PIX via Evolution (`/message/sendMedia/{inst}`).
6. **Fila Assíncrona de Webhooks e Mensagens + Retry/DLQ:**
   - Processar recebimento de mensagens via fila (`Channel<T>` com worker em memória para etapa inicial, evoluindo para Redis/PostgreSQL Outbox/Hangfire/RabbitMQ) para responder HTTP 200 imediatamente à Evolution API e evitar timeouts/duplicidades.
7. **Medição de Uso de Tokens, Cotas de IA e Faturamento por Empresa:**
   - Gravar `prompt_tokens`, `completion_tokens`, `model`, `estimated_cost_usd` por mensagem e loja, integrando com `CommercialPlan` (`MonthlyAiMessagesLimit` / `MonthlyAiTokensLimit`).
8. **Execução Real de Pagamentos Online (PIX Webhook PSP):**
   - Integrar `IPaymentGatewayClient` (ex.: Mercado Pago / Asaas / Efí) para gerar PIX dinâmico com webhook de confirmação automática de pagamento (substituindo a confirmação manual/trust-on-click atual).
9. **Worker Real de Campanhas e Mensagens Agendadas + Disparo WhatsApp no Status do Pedido:**
   - Implementar background worker que lê agendamentos/campanhas LGPD com rate limiting seguro e fazer `TryNotifyCustomerOrderUpdateAsync` realmente enviar via Bridge.
10. **Edição Completa de Item Açaí no Carrinho e de Pedidos Pré-Aceite:**
    - Adicionar `UpdateCustomAcaiCupItemAsync` em `ShoppingCartService` e suporte opcional a ajuste controlado antes do preparo.

---

## 15. Problemas Encontrados (Bugs e Inconsistências Reais no Código)

1. **Webhook Evolution API sem autenticação:** `POST /api/v1/public/whatsapp/evolution-webhook/{slug}` aceita qualquer requisição sabendo apenas o `slug` da loja.
2. **Idempotência quebrada no Webhook Evolution:** Gera `evo-{Guid.NewGuid()}` em vez de usar `data.key.id` da Evolution API (`PitakoStoreSuiteEndpoints.cs:1050`).
3. **`TenantsDbContext` sem RLS no PostgreSQL:** Registrado com `ConfigurePlainDb<TenantsDbContext>()` (`PitakoServiceCollectionExtensions.cs:208`), deixando suas tabelas sem `set_config('app.current_tenant_id', ...)`.
4. **Full-table scan cross-tenant em `master.global_settings`:** `LoadTrainingAsync` e `LoadFeedbacksAsync` chamam `settingRepo.ListAllAsync()` lendo registros de todas as lojas.
5. **Full-table load em `EfOrderRepository.ListRecentAllAsync` e `ListRecentAsync` de entregas:** Traz todo o histórico para memória antes de filtrar/paginar.
6. **`AiGroundingValidator` ignorado no caminho ativo:** O LLM em `PitakoBotTrainingHelper` não passa pela validação de preços e pedidos já pronta no domínio.
7. **Status de entrega fictício & Notificação de pedido muda apenas no banco:** `evolution-webhook` marca `SentToCloud` antes de tentar enviar na Bridge, e `TryNotifyCustomerOrderUpdateAsync` nunca envia mensagem na Evolution API.
8. **SignalR ignorado nos webhooks ativos:** `evolution-webhook` e `public/store/{slug}/chat` não chamam `IInboxRealtimeNotifier`, forçando dependência do polling de 4s–4.5s.
9. **PIX de checkout ignora `PixKey` cadastrada e fixa `"FRANCA"`:** `GET /public/store/{slug}/orders/{orderNumber}/pix` (`PitakoOperationsEndpoints.cs:1951`) usa `"FRANCA"` hardcoded e `tenant.Cnpj.Digits`, ignorando `store_ops.PixKey`.
10. **Pagamento online sem validação externa:** `/verify-pix` e `/pay-online-card` confirmam pagamento instantaneamente ao clique.
11. **Campanhas e Programação Semanal sem execução:** Salvam apenas configuração em JSON (`wa_ops`) sem nenhum `BackgroundService` disparador.
12. **Inconsistência em `MarketplaceHubService` e `OrderNumber`:** Webhooks de marketplaces salvam `MarketplaceInboundEvent` sem criar `Order`, e `OrderNumber` usa `CountAllAsync() + 1` sujeito a colisão concorrente.
13. **Teste Live de PostgreSQL RLS pulado (`[Skip]`):** `PostgresRlsLiveTests` não roda no CI nem nos testes locais SQLite.

---

## 16. Riscos Técnicos para a Evolução do Agente

| Risco | Severidade | Impacto | Mitigação Recomendada |
| :--- | :--- | :--- | :--- |
| **Abuso de Webhook / DDoS Financeiro em IA** | **Crítica** | Terceiros enviando posts no webhook público ou webchat consomem créditos/cota da chave OpenAI/Gemini da loja ou global. | Exigir token secreto por instância/tenant no webhook Evolution, aplicar Rate Limit por IP/telefone/tenant e cotas de tokens por plano. |
| **Alucinação de Preços, Itens ou Fechamento Indevido** | **Alta** | IA prometer preço errado, produto sem estoque ou confirmar pedido não pago/inexistente. | Substituir cálculo textual por **Tool Calling** determinístico usando `QuoteProductItemAsync` e `CheckoutCartAsync` + ativar `AiGroundingValidator` como camada final. |
| **Prompt Injection via Chat ou Campos da Loja** | **Alta** | Cliente enviar instruções maliciosas tentando alterar regras comerciais, vazar dados ou ignorar diretrizes. | Delimitar estritamente dados de usuário vs sistema, validar todos os parâmetros de tools no backend (preços sempre do banco, nunca do LLM) e exigir confirmação explícita de resumo antes do checkout. |
| **Queda de Sessão Baileys & Saturação de RAM na Evolution API** | **Alta** | Desconexões `401`/banimento de número não oficiais ou OOM ao escalar dezenas de lojas em 1 container de 512 MB. | Monitorar `CONNECTION_UPDATE` no webhook com alerta imediato ao lojista, dimensionar Evolution API horizontalmente/em VPS dedicada ou oferecer Meta Cloud API oficial como tier empresarial. |
| **Timeout / Duplicidade no Processamento Síncrono** | **Média/Alta** | Evolution API reenvia webhook se resposta demorar > timeout, gerando respostas duplicadas e chamadas dobradas ao LLM. | Responder HTTP `202` rápido após persistir `data.key.id` idempotente e enfileirar processamento do agente em background worker. |
| **Concorrência na Baixa de Estoque e Número do Pedido** | **Média** | Pedidos simultâneos (WhatsApp + Vitrine + PDV) colidirem em `OrderNumber` ou venderem item zerado. | Usar sequence/constraint única para `OrderNumber` e atualização atômica de estoque no banco. |

---

## 17. Plano Recomendado de Evolução (Roadmap Técnico)

### Fase 1 — Blindagem e Fundações Críticas (Pré-requisito para Produção em Escala)
1. Autenticar `evolution-webhook/{slug}` (header secret/apikey validado por tenant), usar `data.key.id` real para idempotência e emitir `whatsappInboxUpdated` via `IInboxRealtimeNotifier`.
2. Corrigir `ConfigureDb<TenantsDbContext>()` e executar `PostgresRlsLiveTests` em instância PostgreSQL real (CI).
3. Migrar dados por tenant atualmente salvos em `master.global_settings` (`wa_train`, `wa_faq_chunk`, `wa_fb_chunk`, `wa_qr`, `wa_bridge`, `wa_ai_secret*`, `store_ops`) para tabelas próprias no schema `whatsapp`/`tenants` com `tenant_id` e RLS (eliminando `ListAllAsync()`).
4. Corrigir `OrderNumber` concorrente, `ListRecentAllAsync` paginado no banco e uso real de `ops.PixKey` + cidade do tenant no `/orders/{orderNumber}/pix`.

### Fase 2 — Desacoplamento de Transporte, Fila e Observabilidade
5. Unificar `WhatsAppSupportService` e endpoints numa abstração única (`IWhatsAppGateway`), com implementações `EvolutionWhatsAppGateway` (suportando texto, mídia, áudio download e `MESSAGES_UPDATE` para `Delivered`/`Read` + `CONNECTION_UPDATE` real) e `MetaCloudWhatsAppGateway`.
6. Introduzir fila assíncrona para webhooks inbound e envios outbound (worker com retry/backoff e registro real de `SentToCloud`/`DeliveryFailed`), além de backplane Redis para SignalR e Rate Limiting distribuído por tenant/IP.
7. Implementar registro de consumo de tokens/custo por tenant e enforçar cotas do `CommercialPlan`.

### Fase 3 — Motor de Agente Autônomo Multi-Empresa (Tool Calling + Multimídia)
8. Criar entidade `store_customers` (`customers`) para memória de clientes finais (nome, telefone, endereços salvos) e integrar consulta de CEP/geocodificação.
9. Evoluir `PitakoBotTrainingHelper` para um `AutonomousStoreAgentService` baseado em **Tool Calling** (Gemini / OpenAI) consumindo as APIs/serviços internos já existentes (`CatalogManagementService`, `AcaiBuilder`, `ShoppingCartService`, `DeliveryPolicyAndFreightService`, `CouponsManagementService`, `OrderManagementService`, `PitakoPixPayloadGenerator`), sempre validando saídas com `AiGroundingValidator`.
10. Adicionar suporte a **áudio** (transcrição antes da entrada do agente) e envio de **fotos do cardápio e QR Code PIX** direto no WhatsApp.

---

## 18. Diagrama da Arquitetura Atual

```mermaid
flowchart LR
    WA["Cliente WhatsApp"] -->|"MESSAGES_UPSERT"| EVO["Evolution API (Baileys Externo)"]
    WEB["Cliente Vitrine / Admin (Next.js 14)"] <-->|"REST + SignalR / Polling 4s"| API["Pitako.Api (Monolito Modular .NET 8)"]
    EVO -->|"POST /public/whatsapp/evolution-webhook/{slug} (sem auth)"| API
    API -->|"POST /message/sendText (sincrono)"| EVO

    subgraph API_CORE["Pitako.Api Host & Modulos"]
        GUARD["ApiSecurityGuard / ITenantContext"]
        HOOKS["PitakoStoreSuiteEndpoints + PitakoBotTrainingHelper"]
        WAMOD["WhatsAppSupportService (Stub Unavailable* - Inativo p/ envio real)"]
        CORE["Catalog / AcaiBuilder / Orders / Delivery / Coupons (EF + PitakoDbContextBase)"]
        KV["MasterPanelDbContext (master.global_settings - Configs + Chaves + Treino)"]
        KEEP["PitakoBridgeKeepAliveService (9m)"]
    end

    API --- GUARD
    API --- HOOKS
    HOOKS -->|"Leitura catalogo / pedidos"| CORE
    HOOKS -->|"ListAllAsync() / Leitura e Gravacao"| KV
    HOOKS -->|"HTTP 28s (Texto puro, sem Tools)"| LLM["Google Gemini / OpenAI API"]
    CORE -->|"Npgsql + RLS Interceptor"| PG["PostgreSQL (19 Schemas)"]
    KV -->|"Sem RLS"| PG
```

---

## 19. Diagrama da Arquitetura Futura Recomendada (Agente Autônomo Multi-Empresa)

```mermaid
flowchart LR
    WA["Cliente WhatsApp (Texto, Audio, Clique)"] <-->|"Webhook Autenticado + SendMedia/Text"| GW["Gateway Unificado (Evolution API / Meta Cloud API)"]
    GW -->|"POST Webhook Validado + Deduplicado (key.id)"| INGEST["API Ingress HTTP 202"]
    INGEST --> QIN["Fila Assincrona (Redis / Worker)"]

    QIN --> WORKER["Agent Worker (ITenantContext Isolado)"]
    WORKER -->|"Se audioMessage"| STT["Transcricao Audio (Whisper / Gemini Audio)"]
    WORKER --> AGENT["AutonomousStoreAgentService (LLM + Tool Calling + Grounding + Cotas)"]

    subgraph TOOLS["Tools Internas Deterministicas (Por TenantId)"]
        T1["Catalogo, Fotos & AcaiBuilder"]
        T2["ShoppingCartService (Catalog/Combo/Acai)"]
        T3["CEP/Geo + DeliveryFreightQuote"]
        T4["CheckoutCart + Gateway PIX Real (Webhook PSP)"]
        T5["Clientes (customers) & Status Pedido"]
    end

    AGENT <--> TOOLS
    AGENT -->|"Quota / Tokens / Guardrail"| SEC["Rate Limit + Token Ledger + AiGroundingValidator"]
    AGENT -->|"Se humano/reclamacao"| INBOX["SignalR Hub (Redis Backplane) -> Painel Admin"]
    AGENT --> QOUT["Fila Outbound (Retry / Status Delivered/Read)"]
    QOUT --> GW
    TOOLS --> PG["PostgreSQL (Todos schemas com TenantId + RLS ativo)"]
```

---

## 20. Lista de Arquivos Importantes para a Implementação Futura

| Camada | Caminho do Arquivo | Papel na Evolução |
| :--- | :--- | :--- |
| **Multitenancy & Persistência** | `src/BuildingBlocks/Pitako.MultiTenancy/TenantContext.cs` | Resolução e trava de `TenantId` por escopo de execução/worker. |
| **Multitenancy & RLS** | `src/BuildingBlocks/Pitako.Persistence/PitakoDbContextBase.cs` | Query filters globais e validação `ITenantScopedEntity` no `SaveChanges`. |
| **Multitenancy & RLS** | `src/BuildingBlocks/Pitako.Persistence/PostgresTenantRlsInterceptor.cs` | Propagação de `app.current_tenant_id` no PostgreSQL. |
| **Composição DI** | `src/Hosts/Pitako.Api/Composition/PitakoServiceCollectionExtensions.cs` | Corrigir `TenantsDbContext` para `ConfigureDb`, registrar Redis, filas e novo gateway Evolution/Meta. |
| **Adaptadores Cross-Módulo** | `src/Hosts/Pitako.Api/Composition/CrossModuleCompositionAdapters.cs` | `SignalRRealtimeNotifiers`, `TenantKnowledgeProviderAdapter` e dispatchers reutilizáveis. |
| **Domínio WhatsApp** | `src/Modules/WhatsAppSupport/Pitako.Modules.WhatsAppSupport.Domain/WhatsAppChannelAndBot.cs` | Entidade de canal/números (`WhatsAppChannelConfig`) e modos de atendimento. |
| **Domínio WhatsApp** | `src/Modules/WhatsAppSupport/Pitako.Modules.WhatsAppSupport.Domain/WhatsAppInboxAndAiGrounding.cs` | `WhatsAppConversation`, `WhatsAppMessage`, status de entrega e `AiGroundingValidator`. |
| **Serviço & Contratos WA** | `src/Modules/WhatsAppSupport/Pitako.Modules.WhatsAppSupport.Application/WhatsAppSupportService.cs` | Orquestrador limpo a ser conectado aos gateways reais e ao novo agente. |
| **Infra & Criptografia WA** | `src/Modules/WhatsAppSupport/Pitako.Modules.WhatsAppSupport.Infrastructure/Security/WhatsAppAesGcmSecretProtector.cs` | Proteção AES-256-GCM reutilizada para segredos de bridge, tokens e chaves IA. |
| **Host WhatsApp & IA Atual** | `src/Hosts/Pitako.Api/Endpoints/PitakoBotTrainingHelper.cs` | Fonte atual de prompts, LLM (Gemini/OpenAI), Evolution HTTP calls, moderação e fallback — base para extração em serviços de aplicação. |
| **Host Endpoints WhatsApp** | `src/Hosts/Pitako.Api/Endpoints/PitakoStoreSuiteEndpoints.cs` | Webhook Evolution, chat web, painel WhatsApp, histórico e notificações. |
| **Checkout & Carrinho** | `src/Hosts/Pitako.Api/Endpoints/PitakoUniversalMenuEndpoints.cs` | Fluxo completo de `/cart/*` e `/checkout` que as Tools do agente devem consumir. |
| **Domínio & Serviço Pedidos** | `src/Modules/Orders/Pitako.Modules.Orders.Application/ShoppingCartService.cs` | Carrinho persistente (`catalog`, `combo`, `acai`) e cotação de itens. |
| **Domínio & Serviço Pedidos** | `src/Modules/Orders/Pitako.Modules.Orders.Application/OrderManagementService.cs` | Criação de pedidos (`OrderChannel.WhatsApp`) e transições de status. |
| **Cardápio & Açaí** | `src/Modules/Catalog/Pitako.Modules.Catalog.Application/CatalogAndMasterServices.cs` | `QuoteProductItemAsync` e validação/baixa de estoque. |
| **Cardápio & Açaí** | `src/Modules/AcaiBuilder/Pitako.Modules.AcaiBuilder.Domain/AcaiBuilderEntities.cs` | Regras de montagem do Açaí (ausentes no prompt atual). |
| **Entrega & Frete** | `src/Modules/DeliveryLogistics/Pitako.Modules.DeliveryLogistics.Application/DeliveryFreightAndDispatchServices.cs` | `QuoteFreightAsync` (zonas/bairros/CEP/km). |
| **Financeiro & PIX** | `src/Hosts/Pitako.Api/Endpoints/PitakoOperationsEndpoints.cs` | `PitakoPixPayloadGenerator` e confirmação de pagamento (necessita integração PSP real). |
| **Frontend Admin** | `src/Web/pitako-web/src/components/admin/AdminChatAndBotPanel.tsx` | Painel de conexão QR, Chat Clientes, Treinamento, Simulador, Métricas e Ouvidoria. |
| **Realtime UI** | `src/Web/pitako-web/src/lib/usePitakoRealtime.ts` & `src/Hosts/Pitako.Api/Realtime/PitakoRealtimeHub.cs` | Canal SignalR para atualizações instantâneas de atendimento e pedidos. |
