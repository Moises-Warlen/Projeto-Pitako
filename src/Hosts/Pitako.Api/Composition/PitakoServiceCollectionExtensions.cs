
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Pitako.Api.Bootstrap;
using Pitako.Api.Security;
using Pitako.Api.Services;
using Pitako.Modules.AcaiBuilder.Application.Abstractions;
using Pitako.Modules.AcaiBuilder.Application.Services;
using Pitako.Modules.AcaiBuilder.Infrastructure.Persistence;
using Pitako.Modules.Catalog.Application.Abstractions;
using Pitako.Modules.Catalog.Application.Services;
using Pitako.Modules.Catalog.Infrastructure.Persistence;
using Pitako.Modules.Coupons.Application.Abstractions;
using Pitako.Modules.Coupons.Application.Services;
using Pitako.Modules.Coupons.Infrastructure.Persistence;
using Pitako.Modules.DataLifecycle.Application.Abstractions;
using Pitako.Modules.DataLifecycle.Application.Services;
using Pitako.Modules.DataLifecycle.Infrastructure.Persistence;
using Pitako.Modules.DataLifecycle.Infrastructure.Security;
using Pitako.Modules.DeliveryLogistics.Application.Abstractions;
using Pitako.Modules.DeliveryLogistics.Application.Services;
using Pitako.Modules.DeliveryLogistics.Infrastructure.Persistence;
using Pitako.Modules.DiningHall.Application.Abstractions;
using Pitako.Modules.DiningHall.Application.Services;
using Pitako.Modules.DiningHall.Infrastructure.Persistence;
using Pitako.Modules.Finance.Application.Abstractions;
using Pitako.Modules.Finance.Application.Services;
using Pitako.Modules.Finance.Infrastructure.Gateways;
using Pitako.Modules.Finance.Infrastructure.Persistence;
using Pitako.Modules.Finance.Infrastructure.Security;
using Pitako.Modules.Inventory.Application.Abstractions;
using Pitako.Modules.Inventory.Application.Services;
using Pitako.Modules.Inventory.Infrastructure.Persistence;
using Pitako.Modules.Marketplaces.Application.Abstractions;
using Pitako.Modules.Marketplaces.Application.Connectors;
using Pitako.Modules.Marketplaces.Application.Services;
using Pitako.Modules.Marketplaces.Infrastructure.Gateways;
using Pitako.Modules.Marketplaces.Infrastructure.Persistence;
using Pitako.Modules.Marketplaces.Infrastructure.Security;
using Pitako.Modules.MasterPanel.Application.Abstractions;
using Pitako.Modules.MasterPanel.Application.Services;
using Pitako.Modules.MasterPanel.Infrastructure.Persistence;
using Pitako.Modules.OfflineSync.Application.Abstractions;
using Pitako.Modules.OfflineSync.Application.Services;
using Pitako.Modules.OfflineSync.Infrastructure.Persistence;
using Pitako.Modules.Orders.Application.Abstractions;
using Pitako.Modules.Orders.Application.Services;
using Pitako.Modules.Orders.Infrastructure.Persistence;
using Pitako.Modules.PdvCashier.Application.Abstractions;
using Pitako.Modules.PdvCashier.Application.Services;
using Pitako.Modules.PdvCashier.Infrastructure.Persistence;
using Pitako.Modules.Printing.Application.Abstractions;
using Pitako.Modules.Printing.Application.Services;
using Pitako.Modules.Printing.Infrastructure.Hardware;
using Pitako.Modules.Printing.Infrastructure.Persistence;
using Pitako.Modules.Reports.Application.Abstractions;
using Pitako.Modules.Reports.Application.Services;
using Pitako.Modules.Reports.Infrastructure.Persistence;
using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Application.Services;
using Pitako.Modules.Security.Infrastructure.Crypto;
using Pitako.Modules.Security.Infrastructure.Persistence;
using Pitako.Modules.Security.Infrastructure.RateLimiting;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Application.Services;
using Pitako.Modules.Tenants.Infrastructure;
using Pitako.Modules.Weighing.Application.Abstractions;
using Pitako.Modules.Weighing.Application.Services;
using Pitako.Modules.Weighing.Infrastructure.Hardware;
using Pitako.Modules.Weighing.Infrastructure.Persistence;
using Pitako.Modules.WhatsAppSupport.Application.Abstractions;
using Pitako.Modules.WhatsAppSupport.Application.Services;
using Pitako.Modules.WhatsAppSupport.Infrastructure.Gateways;
using Pitako.Modules.WhatsAppSupport.Infrastructure.Persistence;
using Pitako.Modules.WhatsAppSupport.Infrastructure.Security;
using Pitako.MultiTenancy;
using Pitako.Persistence;
using Pitako.SharedKernel.Time;

namespace Pitako.Api.Composition;

public static class PitakoServiceCollectionExtensions
{
    public static IServiceCollection AddPitakoModularMonolith(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        DbConnection? sharedSqliteConnection = null)
    {
        var provider = configuration["DatabaseProvider"] ?? "PostgreSql";

        // PostgreSQL: tenta obter a conexão pelos caminhos disponíveis.
        var rawPostgres = configuration.GetConnectionString("PitakoPostgres");

        if (string.IsNullOrWhiteSpace(rawPostgres))
            rawPostgres = configuration["DATABASE_URL"];

        if (string.IsNullOrWhiteSpace(rawPostgres))
            rawPostgres = Environment.GetEnvironmentVariable("DATABASE_URL");

        var normalizedPostgres = NormalizePostgresConnectionString(rawPostgres);
        var postgresConn = string.IsNullOrWhiteSpace(normalizedPostgres)
            ? normalizedPostgres
            : AppendNpgsqlPoolDefaults(normalizedPostgres);

        var sqliteConn = configuration.GetConnectionString("PitakoSqlite")
            ?? "Data Source=pitako_local.db";

        var useSqlite =
            string.Equals(provider, "Sqlite", StringComparison.OrdinalIgnoreCase)
            || sharedSqliteConnection is not null;

        if (!useSqlite && string.IsNullOrWhiteSpace(postgresConn))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:PitakoPostgres (ou DATABASE_URL) não configurada e DatabaseProvider não definido como Sqlite.");
        }

        // JWT: tenta obter a chave por todos os caminhos possíveis.
        var jwtSigningKey = configuration["Security:JwtSigningKey"];

        if (string.IsNullOrWhiteSpace(jwtSigningKey))
            jwtSigningKey = configuration["JWT_SIGNING_KEY"];

        if (string.IsNullOrWhiteSpace(jwtSigningKey))
            jwtSigningKey = Environment.GetEnvironmentVariable("JWT_SIGNING_KEY");

        jwtSigningKey = jwtSigningKey?.Trim();

        if (string.IsNullOrWhiteSpace(jwtSigningKey) || jwtSigningKey.Length < 32)
        {
            if (environment.IsDevelopment() || sharedSqliteConnection is not null)
                jwtSigningKey = "pitako-dev-only-jwt-signing-key-32bytes!";
            else
                throw new InvalidOperationException(
                    "Security:JwtSigningKey obrigatória (>= 32 caracteres) em produção.");
        }

        // Criptografia: tenta obter a chave por todos os caminhos possíveis.
        var encPassphrase = configuration["Security:DataEncryptionPassphrase"];

        if (string.IsNullOrWhiteSpace(encPassphrase))
            encPassphrase = configuration["DATA_ENCRYPTION_PASSPHRASE"];

        if (string.IsNullOrWhiteSpace(encPassphrase))
            encPassphrase = Environment.GetEnvironmentVariable("DATA_ENCRYPTION_PASSPHRASE");

        encPassphrase = encPassphrase?.Trim();

        if (string.IsNullOrWhiteSpace(encPassphrase))
        {
            if (environment.IsDevelopment() || sharedSqliteConnection is not null)
                encPassphrase = "pitako-dev-only-aes-gcm-passphrase";
            else
                throw new InvalidOperationException(
                    "Security:DataEncryptionPassphrase obrigatória em produção.");
        }

        // BuildingBlocks
        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<ITenantContextSetter>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<PostgresTenantRlsInterceptor>();
        services.AddScoped<ApiSecurityGuard>();

        void ConfigureDb<TDbContext>() where TDbContext : PitakoDbContextBase
        {
            services.AddDbContext<TDbContext>((sp, options) =>
            {
                if (useSqlite)
                {
                    if (sharedSqliteConnection is not null)
                        options.UseSqlite(sharedSqliteConnection);
                    else
                        options.UseSqlite(sqliteConn);
                }
                else
                {
                    options.UseNpgsql(postgresConn);
                    options.AddInterceptors(
                        sp.GetRequiredService<PostgresTenantRlsInterceptor>());
                }
            });
        }

        void ConfigurePlainDb<TDbContext>() where TDbContext : DbContext
        {
            services.AddDbContext<TDbContext>((_, options) =>
            {
                if (useSqlite)
                {
                    if (sharedSqliteConnection is not null)
                        options.UseSqlite(sharedSqliteConnection);
                    else
                        options.UseSqlite(sqliteConn);
                }
                else
                {
                    options.UseNpgsql(postgresConn);
                }
            });
        }

        // 19 DbContexts dos módulos
        ConfigurePlainDb<SecurityDbContext>();
        ConfigurePlainDb<MasterPanelDbContext>();
        ConfigureDb<TenantsDbContext>();
        ConfigureDb<CatalogDbContext>();
        ConfigureDb<InventoryDbContext>();
        ConfigureDb<AcaiBuilderDbContext>();
        ConfigureDb<WeighingDbContext>();
        ConfigureDb<CouponsDbContext>();
        ConfigureDb<OrdersDbContext>();
        ConfigureDb<DeliveryLogisticsDbContext>();
        ConfigureDb<PdvCashierDbContext>();
        ConfigureDb<DiningHallDbContext>();
        ConfigureDb<PrintingDbContext>();
        ConfigureDb<MarketplacesDbContext>();
        ConfigureDb<WhatsAppDbContext>();
        ConfigureDb<ReportsDbContext>();
        ConfigureDb<DataLifecycleDbContext>();
        ConfigureDb<OfflineSyncDbContext>();
        ConfigureDb<FinanceDbContext>();

        // Security
        services.AddSingleton(new JwtSettings { SigningKey = jwtSigningKey });
        services.AddSingleton<SecurityPolicyOptions>();
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<IPasswordStrengthValidator, DefaultPasswordStrengthValidator>();
        services.AddSingleton<ITokenGenerator, CryptoTokenGenerator>();
        services.AddSingleton<IAccessTokenService, HmacJwtTokenService>();
        services.AddSingleton<ILoginRateLimiter, InMemoryLoginRateLimiter>();
        services.AddSingleton<Pitako.Api.Realtime.PitakoRealtimeConnectionRegistry>();
        services.AddSingleton<PitakoSecurityAlertService>();
        services.AddSingleton<ISecurityAuditNotificationSink>(sp => sp.GetRequiredService<PitakoSecurityAlertService>());
        services.AddScoped<IUserRepository, EfUserRepository>();
        services.AddScoped<ISecurityAuditRepository, EfSecurityAuditRepository>();
        services.AddScoped<ISessionQuotaPolicy, CommercialPlanSessionQuotaPolicy>();
        services.AddScoped<AuthenticationService>();
        services.AddScoped<PasswordRecoveryService>();
        services.AddScoped<UserAuthorizationService>();
        services.AddScoped<PitakoEmailService>();

        // MasterPanel & Tenants
        services.AddScoped<ICommercialPlanRepository, EfCommercialPlanRepository>();
        services.AddScoped<IMasterCustomerRepository, EfMasterCustomerRepository>();
        services.AddScoped<ISubscriptionRepository, EfSubscriptionRepository>();
        services.AddScoped<ISupportTicketRepository, EfSupportTicketRepository>();
        services.AddScoped<IGlobalSettingRepository, EfGlobalSettingRepository>();
        services.AddScoped<IBillingNotificationRepository, EfBillingNotificationRepository>();
        services.AddScoped<IBillingWebhookEventRepository, EfBillingWebhookEventRepository>();
        services.AddScoped<ISaasFinanceRepository, EfSaasFinanceRepository>();
        services.AddScoped<SaasFinanceService>();
        services.AddScoped<SaasAnalyticsService>();
        services.AddScoped<SaasBillingGatewayService>();
        services.AddScoped<ISaasBillingGateway>(sp => sp.GetRequiredService<SaasBillingGatewayService>());
        services.AddScoped<PlanEntitlementEnforcementService>();
        services.AddScoped<MasterPlanAndSubscriptionService>();
        services.AddScoped<MasterOperationsAndDashboardService>();
        services.AddScoped<IPlanQuotaPolicyChecker, MasterPlanQuotaPolicyChecker>();

        services.AddScoped<ITenantRepository, EfTenantRepository>();
        services.AddScoped<IStoreUnitRepository, EfStoreUnitRepository>();
        services.AddScoped<IStoreVisualIdentityRepository, EfStoreVisualIdentityRepository>();
        services.AddScoped<TenantProvisioningService>();
        services.AddScoped<StoreBrandingService>();

        // Catalog & AcaiBuilder & Coupons & Inventory & Weighing
        services.AddScoped<ICategoryRepository, EfCategoryRepository>();
        services.AddScoped<IProductRepository, EfProductRepository>();
        services.AddScoped<IModifierGroupRepository, EfModifierGroupRepository>();
        services.AddScoped<IComboRepository, EfComboRepository>();
        services.AddScoped<IPromotionRepository, EfPromotionRepository>();
        services.AddScoped<IProductHistoryReferenceChecker, OrderProductHistoryReferenceChecker>();
        services.AddScoped<ICatalogSupplyCostLookup, CatalogSupplyCostLookupAdapter>();
        services.AddScoped<CatalogManagementService>();
        services.AddScoped<IUniversalCatalogQuoteService>(
            sp => sp.GetRequiredService<CatalogManagementService>());
        services.AddScoped<ICatalogItemPricingService>(
            sp => sp.GetRequiredService<CatalogManagementService>());
        services.AddScoped<SegmentCatalogTemplateService>();

        services.AddScoped<IAcaiCupSizeRepository, EfAcaiCupSizeRepository>();
        services.AddScoped<IAcaiBaseFlavorRepository, EfAcaiBaseFlavorRepository>();
        services.AddScoped<IAcaiFreeToppingRepository, EfAcaiFreeToppingRepository>();
        services.AddScoped<IAcaiPaidAddonRepository, EfAcaiPaidAddonRepository>();
        services.AddScoped<IAcaiAddonCategoryRepository, EfAcaiAddonCategoryRepository>();
        services.AddScoped<AcaiBuilderManagementService>();
        services.AddScoped<IAcaiAssemblyPricingService>(
            sp => sp.GetRequiredService<AcaiBuilderManagementService>());

        services.AddScoped<ICouponRepository, EfCouponRepository>();
        services.AddScoped<CouponsManagementService>();
        services.AddScoped<ICouponValidationService>(
            sp => sp.GetRequiredService<CouponsManagementService>());

        services.AddScoped<ITenantCustomUnitRepository, EfTenantCustomUnitRepository>();
        services.AddScoped<ISupplyItemRepository, EfSupplyItemRepository>();
        services.AddScoped<ITechnicalSheetRepository, EfTechnicalSheetRepository>();
        services.AddScoped<IStockBalanceRepository, EfStockBalanceRepository>();
        services.AddScoped<IPurchaseReceiptRepository, EfPurchaseReceiptRepository>();
        services.AddScoped<IProductionOrderRepository, EfProductionOrderRepository>();
        services.AddScoped<SuppliesAndTechnicalSheetService>();
        services.AddScoped<InventoryStockAndProductionService>();
        var enableOrderStockDeduction = configuration.GetValue<bool?>("Inventory:EnableOrderStockDeduction") ?? true;
        if (enableOrderStockDeduction)
        {
            services.AddScoped<IInventoryOrderDeductionService>(
                sp => sp.GetRequiredService<InventoryStockAndProductionService>());
        }
        else
        {
            services.AddScoped<IInventoryOrderDeductionService, DisabledInventoryOrderDeductionAdapter>();
        }

        services.AddScoped<IScaleDeviceRepository, EfScaleDeviceRepository>();
        services.AddScoped<ITarePresetRepository, EfTarePresetRepository>();
        services.AddScoped<IWeighingRecordRepository, EfWeighingRecordRepository>();
        services.AddSingleton<IScaleTransport, UnavailablePhysicalScaleTransport>();
        services.AddScoped<WeighingService>();
        services.AddScoped<IWeighingOrderAttachmentService>(
            sp => sp.GetRequiredService<WeighingService>());

        // DeliveryLogistics, Orders, PdvCashier, DiningHall, Printing
        services.AddScoped<IDeliveryPolicyRepository, EfDeliveryPolicyRepository>();
        services.AddScoped<IDeliveryCourierRepository, EfDeliveryCourierRepository>();
        services.AddScoped<IDeliveryDispatchRunRepository, EfDeliveryDispatchRunRepository>();
        services.AddScoped<ICourierGpsPingRepository, EfCourierGpsPingRepository>();
        services.AddScoped<IDeliveryHubRepository, EfDeliveryHubRepository>();
        services.AddScoped<DeliveryPolicyAndFreightService>();
        services.AddScoped<IDeliveryFreightQuoteService>(
            sp => sp.GetRequiredService<DeliveryPolicyAndFreightService>());
        services.AddScoped<CourierDispatchAndGpsService>();

        services.AddScoped<IShoppingCartRepository, EfShoppingCartRepository>();
        services.AddScoped<IOrderRepository, EfOrderRepository>();
        services.AddScoped<ShoppingCartService>();
        services.AddScoped<OrderManagementService>();

        services.AddScoped<ICashRegisterRepository, EfCashRegisterRepository>();
        services.AddScoped<IPdvSaleRepository, EfPdvSaleRepository>();
        services.AddScoped<PdvCashierService>();

        services.AddScoped<IDiningSectorRepository, EfDiningSectorRepository>();
        services.AddScoped<IDiningTableRepository, EfDiningTableRepository>();
        services.AddScoped<ITableReservationRepository, EfTableReservationRepository>();
        services.AddScoped<IDiningTabRepository, EfDiningTabRepository>();
        services.AddScoped<IQrTableSessionRepository, EfQrTableSessionRepository>();
        services.AddScoped<IWaiterCallRepository, EfWaiterCallRepository>();
        services.AddScoped<ITotemTerminalRepository, EfTotemTerminalRepository>();
        services.AddScoped<ITotemOrderSessionRepository, EfTotemOrderSessionRepository>();
        services.AddScoped<DiningHallManagementService>();
        services.AddScoped<QrTableSelfServiceService>();
        services.AddScoped<TotemSelfServiceService>();

        services.AddScoped<IPrinterProfileRepository, EfPrinterProfileRepository>();
        services.AddScoped<ISectorRoutingRuleRepository, EfSectorRoutingRuleRepository>();
        services.AddScoped<IPrintJobRepository, EfPrintJobRepository>();
        services.AddSingleton<IThermalPrinterTransport, UnavailablePhysicalPrinterTransport>();
        services.AddScoped<PrintingManagementService>();

        // Marketplaces & WhatsAppSupport
        services.AddScoped<IMarketplacePartnerAccountRepository, EfMarketplacePartnerAccountRepository>();
        services.AddScoped<IMarketplaceStoreBindingRepository, EfMarketplaceStoreBindingRepository>();
        services.AddScoped<IMarketplaceInboundEventRepository, EfMarketplaceInboundEventRepository>();
        services.AddScoped<IMarketplaceCatalogMappingRepository, EfMarketplaceCatalogMappingRepository>();
        services.AddScoped<IMarketplaceBulkJobRepository, EfMarketplaceBulkJobRepository>();
        services.AddSingleton<ISecretProtector>(
            _ => AesGcmSecretProtector.FromPassphrase(encPassphrase));
        services.AddHttpClient("ifood", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        });
        services.AddSingleton<IIFoodPlatformClient>(sp =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
            return new IFoodHttpApiClient(() => httpFactory.CreateClient("ifood"), cfg["IFood:BaseUrl"]);
        });
        services.AddSingleton<IMarketplaceRemoteGateway>(sp =>
            new HybridExternalMarketplaceGateway(
                sp.GetRequiredService<IIFoodPlatformClient>(),
                sp.GetRequiredService<ISecretProtector>()));
        services.AddScoped<IFoodIntegrationCoordinator>();
        services.AddSingleton<IMarketplaceConnector, IFoodConnector>();
        services.AddSingleton<IMarketplaceConnector, RappiConnector>();
        services.AddSingleton<IMarketplaceConnector, AiqfomeConnector>();
        services.AddSingleton<IMarketplaceConnector, DeliveryMuchConnector>();
        services.AddSingleton<IMarketplaceConnector, Food99Connector>();
        services.AddSingleton<IMarketplaceConnector, KeetaConnector>();
        services.AddSingleton<IMarketplaceConnector, FoodToSaveConnector>();
        services.AddSingleton<MarketplaceConnectorRegistry>();
        services.AddScoped<MarketplaceHubService>();
        services.AddScoped<MarketplaceBulkSyncService>();

        services.AddScoped<IWhatsAppChannelConfigRepository, EfWhatsAppChannelConfigRepository>();
        services.AddScoped<ITraditionalMenuBotRuleRepository, EfTraditionalMenuBotRuleRepository>();
        services.AddScoped<IWhatsAppConversationRepository, EfWhatsAppConversationRepository>();
        services.AddSingleton<IWhatsAppSecretProtector>(
            _ => WhatsAppAesGcmSecretProtector.FromPassphrase(encPassphrase));
        services.AddSingleton<IWhatsAppCloudGateway, UnavailableWhatsAppCloudGateway>();
        services.AddSingleton<IAiAssistantGateway, UnavailableExternalAiGateway>();
        services.AddScoped<WhatsAppSupportService>();
        services.AddScoped<PitakoWhatsAppSalesAgentService>();

        // Reports, DataLifecycle, OfflineSync, Finance
        services.AddScoped<IReportExportAuditRepository, EfReportExportAuditRepository>();
        services.AddScoped<ReportingManagementService>();

        services.AddScoped<IDataMigrationJobRepository, EfDataMigrationJobRepository>();
        services.AddScoped<ITenantBackupRepository, EfTenantBackupRepository>();
        services.AddScoped<ILgpdDataRequestRepository, EfLgpdDataRequestRepository>();
        services.AddSingleton<IBackupEncryptionProvider>(
            _ => BackupAesGcmEncryptionProvider.FromPassphrase(encPassphrase));
        services.AddScoped<DataLifecycleService>();

        services.AddScoped<IOfflineTerminalRepository, EfOfflineTerminalRepository>();
        services.AddScoped<IOfflineSyncOperationRepository, EfOfflineSyncOperationRepository>();
        services.AddScoped<OfflineSynchronizationService>();

        services.AddScoped<IFinancialEntryRepository, EfFinancialEntryRepository>();
        services.AddScoped<ICashFlowLedgerRepository, EfCashFlowLedgerRepository>();
        services.AddScoped<IPaymentGatewayConfigRepository, EfPaymentGatewayConfigRepository>();
        services.AddScoped<IPaymentTransactionRepository, EfPaymentTransactionRepository>();
        services.AddScoped<IReconciliationBatchRepository, EfReconciliationBatchRepository>();
        services.AddSingleton<IFinanceSecretProtector>(
            _ => FinanceAesGcmSecretProtector.FromPassphrase(encPassphrase));
        services.AddSingleton<IPaymentGatewayClient, UnavailablePaymentGatewayClient>();
        services.AddScoped<FinanceManagementService>();

        // Cross-Module Composition Adapters
        services.AddScoped<SignalRRealtimeNotifiers>();
        services.AddScoped<IOrderRealtimeNotifier>(
            sp => sp.GetRequiredService<SignalRRealtimeNotifiers>());
        services.AddScoped<ICourierGpsRealtimeNotifier>(
            sp => sp.GetRequiredService<SignalRRealtimeNotifiers>());
        services.AddScoped<IWaiterCallRealtimeNotifier>(
            sp => sp.GetRequiredService<SignalRRealtimeNotifiers>());
        services.AddScoped<IInboxRealtimeNotifier>(
            sp => sp.GetRequiredService<SignalRRealtimeNotifiers>());

        services.AddScoped<TenantStoreBrandingAndPrintAdapter>();
        services.AddScoped<ISelfServiceBrandingProvider>(
            sp => sp.GetRequiredService<TenantStoreBrandingAndPrintAdapter>());
        services.AddScoped<IStorePrintIdentityProvider>(
            sp => sp.GetRequiredService<TenantStoreBrandingAndPrintAdapter>());

        services.AddScoped<ISelfServiceOrderDispatcher, SelfServiceOrderDispatcherAdapter>();
        services.AddScoped<ITenantKnowledgeProvider, TenantKnowledgeProviderAdapter>();
        services.AddScoped<IReportDataAggregator, MultiModuleReportDataAggregator>();
        services.AddScoped<ITenantDataLifecycleGateway, MultiModuleTenantDataLifecycleGateway>();
        services.AddScoped<IOfflineOperationServerApplier, OfflineOperationServerApplierAdapter>();
        services.AddScoped<StoreStarterProvisioner>();
        services.AddSingleton<IMercadoPagoTransport, SsrfSafeMercadoPagoTransport>();
        services.AddScoped<PitakoMercadoPagoService>();
        services.AddScoped<SaasBillingLifecycleCoordinator>();
        services.AddHostedService<SaasBillingBackgroundService>();
        services.AddHostedService<WhatsAppInactivityWorkerService>();
        if (sharedSqliteConnection is null || configuration.GetValue<bool>("IFood:EnableBackgroundPolling"))
            services.AddHostedService<IFoodPollingBackgroundService>();

        return services;
    }

    /// <summary>
    /// Inicializa tabelas em desenvolvimento/testes SQLite para todos os 19 DbContexts isolados.
    /// Em PostgreSQL utiliza Migrations versionadas oficiais com RLS.
    /// </summary>
    public static async Task EnsureDatabaseInitializedAsync(
        this IServiceProvider services,
        bool useSqlite,
        CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var setter = sp.GetRequiredService<ITenantContextSetter>();
        setter.SetMasterScope();

        var dbTypes = new[]
        {
            typeof(SecurityDbContext),
            typeof(MasterPanelDbContext),
            typeof(TenantsDbContext),
            typeof(CatalogDbContext),
            typeof(InventoryDbContext),
            typeof(AcaiBuilderDbContext),
            typeof(WeighingDbContext),
            typeof(CouponsDbContext),
            typeof(OrdersDbContext),
            typeof(DeliveryLogisticsDbContext),
            typeof(PdvCashierDbContext),
            typeof(DiningHallDbContext),
            typeof(PrintingDbContext),
            typeof(MarketplacesDbContext),
            typeof(WhatsAppDbContext),
            typeof(ReportsDbContext),
            typeof(DataLifecycleDbContext),
            typeof(OfflineSyncDbContext),
            typeof(FinanceDbContext)
        };

        foreach (var dbType in dbTypes)
        {
            var db = (DbContext)sp.GetRequiredService(dbType);

            if (!useSqlite)
            {
                await db.Database.MigrateAsync(ct);
                continue;
            }

            var creator = db.GetService<IRelationalDatabaseCreator>();

            if (!await creator.ExistsAsync(ct))
                await creator.CreateAsync(ct);

            var tableNames = db.Model.GetEntityTypes()
                .Select(e => e.GetTableName())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Cast<string>()
                .ToList();

            if (tableNames.Count == 0)
                continue;

            var conn = (SqliteConnection)db.Database.GetDbConnection();

            if (conn.State != System.Data.ConnectionState.Open)
                await conn.OpenAsync(ct);

            var anyExists = false;
            foreach (var tbl in tableNames)
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
                cmd.Parameters.AddWithValue("$name", tbl);
                if (Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0)
                {
                    anyExists = true;
                    break;
                }
            }

            if (!anyExists)
                await creator.CreateTablesAsync(ct);

            if (db is SecurityDbContext)
            {
                await EnsureSqliteColumnAsync(conn, "user_sessions", "session_family_id", "TEXT NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000'", ct);
                await EnsureSqliteColumnAsync(conn, "user_sessions", "replaced_by_session_id", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "user_sessions", "refresh_token_expires_at_utc", "TEXT NOT NULL DEFAULT ''", ct);
                await EnsureSqliteColumnAsync(conn, "user_sessions", "last_activity_utc", "TEXT NULL", ct);

                await using var backfillCmd = conn.CreateCommand();
                backfillCmd.CommandText = """
                    UPDATE "user_sessions"
                    SET "session_family_id" = "id"
                    WHERE "session_family_id" IS NULL OR "session_family_id" = '' OR "session_family_id" = '00000000-0000-0000-0000-000000000000';
                    UPDATE "user_sessions"
                    SET "refresh_token_expires_at_utc" = "expires_at_utc"
                    WHERE "refresh_token_expires_at_utc" IS NULL OR "refresh_token_expires_at_utc" = '';
                    CREATE INDEX IF NOT EXISTS "IX_user_sessions_tenant_id_revoked_at_utc" ON "user_sessions" ("tenant_id", "revoked_at_utc");
                    CREATE INDEX IF NOT EXISTS "IX_user_sessions_session_family_id" ON "user_sessions" ("session_family_id");
                    """;
                await backfillCmd.ExecuteNonQueryAsync(ct);
            }
            else if (db is MasterPanelDbContext)
            {
                await EnsureSqliteTableAsync(conn, "billing_notifications", """
                    CREATE TABLE IF NOT EXISTS "billing_notifications" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_billing_notifications" PRIMARY KEY,
                        "subscription_id" TEXT NULL,
                        "invoice_id" TEXT NULL,
                        "customer_account_id" TEXT NULL,
                        "notice_kind" TEXT NOT NULL,
                        "notice_date_key" TEXT NULL,
                        "legacy_setting_key" TEXT NULL,
                        "channel" TEXT NOT NULL,
                        "recipient" TEXT NOT NULL,
                        "subject" TEXT NOT NULL,
                        "body_text" TEXT NOT NULL,
                        "delivery_status" TEXT NOT NULL,
                        "error_detail" TEXT NULL,
                        "attempts" INTEGER NOT NULL,
                        "is_legacy_migrated" INTEGER NOT NULL,
                        "is_read" INTEGER NOT NULL,
                        "sent_at_utc" TEXT NOT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "updated_at_utc" TEXT NULL
                    );
                    CREATE INDEX IF NOT EXISTS "IX_billing_notifications_sent_at_utc" ON "billing_notifications" ("sent_at_utc");
                    CREATE INDEX IF NOT EXISTS "IX_billing_notifications_channel_sent_at_utc" ON "billing_notifications" ("channel", "sent_at_utc");
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_billing_notifications_legacy_setting_key" ON "billing_notifications" ("legacy_setting_key") WHERE "legacy_setting_key" IS NOT NULL;
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_billing_notifications_subscription_id_notice_kind_notice_date_key_channel" ON "billing_notifications" ("subscription_id", "notice_kind", "notice_date_key", "channel") WHERE "subscription_id" IS NOT NULL AND "notice_date_key" IS NOT NULL;
                    """, ct);

                await using var masterIdxCmd = conn.CreateCommand();
                masterIdxCmd.CommandText = """
                    CREATE INDEX IF NOT EXISTS "IX_customer_accounts_status_name" ON "customer_accounts" ("status", "name");
                    CREATE INDEX IF NOT EXISTS "IX_customer_accounts_billing_email" ON "customer_accounts" ("billing_email");
                    CREATE INDEX IF NOT EXISTS "IX_subscription_invoices_status_due_date_utc" ON "subscription_invoices" ("status", "due_date_utc");
                    """;
                await masterIdxCmd.ExecuteNonQueryAsync(ct);

                await EnsureSqliteColumnAsync(conn, "subscriptions", "auto_renew", "INTEGER NOT NULL DEFAULT 1", ct);
                await EnsureSqliteColumnAsync(conn, "subscriptions", "grace_period_days", "INTEGER NOT NULL DEFAULT 2", ct);
                await EnsureSqliteColumnAsync(conn, "subscriptions", "next_billing_attempt_utc", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "subscriptions", "last_notified_due_key", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "subscriptions", "billing_payment_mode", "TEXT NOT NULL DEFAULT 'PixOrBoleto'", ct);
                await EnsureSqliteColumnAsync(conn, "subscriptions", "gateway_customer_id", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "subscriptions", "recurring_card_token_id", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "subscriptions", "recurring_card_last4", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "subscriptions", "recurring_card_brand", "TEXT NULL", ct);

                await EnsureSqliteColumnAsync(conn, "subscription_invoices", "payment_gateway_provider", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "subscription_invoices", "external_payment_url", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "subscription_invoices", "pix_copy_paste", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "subscription_invoices", "boleto_digitable_line", "TEXT NULL", ct);

                await EnsureSqliteTableAsync(conn, "billing_webhook_events", """
                    CREATE TABLE IF NOT EXISTS "billing_webhook_events" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_billing_webhook_events" PRIMARY KEY,
                        "provider" TEXT NOT NULL,
                        "external_event_id" TEXT NOT NULL,
                        "payload_hash" TEXT NOT NULL,
                        "signature_valid" INTEGER NOT NULL,
                        "event_type" TEXT NOT NULL,
                        "status" INTEGER NOT NULL,
                        "subscription_id" TEXT NULL,
                        "invoice_id" TEXT NULL,
                        "error_message" TEXT NULL,
                        "received_at_utc" TEXT NOT NULL,
                        "processed_at_utc" TEXT NULL
                    );
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_billing_webhook_events_provider_external_event_id" ON "billing_webhook_events" ("provider", "external_event_id");
                    CREATE INDEX IF NOT EXISTS "IX_billing_webhook_events_received_at_utc" ON "billing_webhook_events" ("received_at_utc");
                    """, ct);

                await EnsureSqliteTableAsync(conn, "saas_financial_entries", """
                    CREATE TABLE IF NOT EXISTS "saas_financial_entries" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_saas_financial_entries" PRIMARY KEY,
                        "kind" INTEGER NOT NULL,
                        "category" INTEGER NOT NULL,
                        "description" TEXT NOT NULL,
                        "counterparty_name" TEXT NOT NULL,
                        "document_reference" TEXT NULL,
                        "amount" REAL NOT NULL,
                        "currency" TEXT NOT NULL,
                        "due_date_utc" TEXT NOT NULL,
                        "status" INTEGER NOT NULL,
                        "settled_at_utc" TEXT NULL,
                        "payment_method" TEXT NULL,
                        "source_invoice_id" TEXT NULL,
                        "customer_account_id" TEXT NULL,
                        "notes" TEXT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "updated_at_utc" TEXT NULL
                    );
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_saas_financial_entries_source_invoice_id" ON "saas_financial_entries" ("source_invoice_id") WHERE "source_invoice_id" IS NOT NULL;
                    CREATE INDEX IF NOT EXISTS "IX_saas_financial_entries_kind_status_due_date_utc" ON "saas_financial_entries" ("kind", "status", "due_date_utc");
                    CREATE INDEX IF NOT EXISTS "IX_saas_financial_entries_customer_account_id" ON "saas_financial_entries" ("customer_account_id");
                    """, ct);

                await EnsureSqliteTableAsync(conn, "saas_cash_flow_ledger", """
                    CREATE TABLE IF NOT EXISTS "saas_cash_flow_ledger" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_saas_cash_flow_ledger" PRIMARY KEY,
                        "financial_entry_id" TEXT NULL,
                        "invoice_id" TEXT NULL,
                        "direction" INTEGER NOT NULL,
                        "category" INTEGER NOT NULL,
                        "description" TEXT NOT NULL,
                        "amount" REAL NOT NULL,
                        "currency" TEXT NOT NULL,
                        "occurred_at_utc" TEXT NOT NULL,
                        "payment_method" TEXT NOT NULL
                    );
                    CREATE INDEX IF NOT EXISTS "IX_saas_cash_flow_ledger_occurred_at_utc_direction" ON "saas_cash_flow_ledger" ("occurred_at_utc", "direction");
                    CREATE INDEX IF NOT EXISTS "IX_saas_cash_flow_ledger_financial_entry_id" ON "saas_cash_flow_ledger" ("financial_entry_id");
                    """, ct);

                await EnsureSqliteTableAsync(conn, "saas_financial_audit_logs", """
                    CREATE TABLE IF NOT EXISTS "saas_financial_audit_logs" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_saas_financial_audit_logs" PRIMARY KEY,
                        "entity_type" TEXT NOT NULL,
                        "entity_id" TEXT NULL,
                        "action" TEXT NOT NULL,
                        "actor_user_id" TEXT NOT NULL,
                        "before_json" TEXT NULL,
                        "after_json" TEXT NOT NULL,
                        "reason" TEXT NOT NULL,
                        "ip_address" TEXT NULL,
                        "occurred_at_utc" TEXT NOT NULL
                    );
                    CREATE INDEX IF NOT EXISTS "IX_saas_financial_audit_logs_occurred_at_utc" ON "saas_financial_audit_logs" ("occurred_at_utc");
                    CREATE INDEX IF NOT EXISTS "IX_saas_financial_audit_logs_entity_type_entity_id" ON "saas_financial_audit_logs" ("entity_type", "entity_id");
                    """, ct);
            }
            else if (db is TenantsDbContext)
            {
                await using var tenantIdxCmd = conn.CreateCommand();
                tenantIdxCmd.CommandText = """
                    CREATE INDEX IF NOT EXISTS "IX_tenants_status_segment_code_trade_name" ON "tenants" ("status", "segment_code", "trade_name");
                    """;
                await tenantIdxCmd.ExecuteNonQueryAsync(ct);
            }
            else if (db is CatalogDbContext)
            {
                await EnsureSqliteColumnAsync(conn, "categories", "template_kind", "INTEGER NOT NULL DEFAULT 1", ct);
                await EnsureSqliteColumnAsync(conn, "categories", "availability_schedule_json", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "products", "promotional_price_amount", "REAL NULL", ct);
                await EnsureSqliteColumnAsync(conn, "products", "promotional_price_currency", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "products", "track_inventory", "INTEGER NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "products", "stock_quantity", "INTEGER NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "products", "auto_pause_on_zero_stock", "INTEGER NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "products", "serves_people_count", "INTEGER NULL", ct);
                await EnsureSqliteColumnAsync(conn, "products", "dietary_tags_csv", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "products", "availability_schedule_json", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "product_variations", "cost_price_amount", "REAL NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "product_variations", "cost_price_currency", "TEXT NOT NULL DEFAULT 'BRL'", ct);
                await EnsureSqliteColumnAsync(conn, "product_variations", "track_inventory", "INTEGER NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "product_variations", "stock_quantity", "INTEGER NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "modifier_options", "cost_price_amount", "REAL NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "modifier_options", "cost_price_currency", "TEXT NOT NULL DEFAULT 'BRL'", ct);
                await EnsureSqliteColumnAsync(conn, "modifier_options", "image_url", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "modifier_options", "sku", "TEXT NULL", ct);
            }
            else if (db is AcaiBuilderDbContext)
            {
                await EnsureSqliteTableAsync(conn, "addon_categories", """
                    CREATE TABLE IF NOT EXISTS "addon_categories" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_addon_categories" PRIMARY KEY,
                        "tenant_id" TEXT NOT NULL,
                        "name" TEXT NOT NULL,
                        "kind" INTEGER NOT NULL,
                        "is_free_by_default" INTEGER NOT NULL,
                        "description" TEXT NULL,
                        "display_order" INTEGER NOT NULL,
                        "is_active" INTEGER NOT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "updated_at_utc" TEXT NULL
                    );
                    CREATE INDEX IF NOT EXISTS "IX_addon_categories_tenant_id_display_order" ON "addon_categories" ("tenant_id", "display_order");
                    """, ct);

                await EnsureSqliteColumnAsync(conn, "cup_sizes", "description", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "cup_sizes", "cost_price_amount", "REAL NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "cup_sizes", "cost_price_currency", "TEXT NOT NULL DEFAULT 'BRL'", ct);
                await EnsureSqliteColumnAsync(conn, "cup_sizes", "allow_free_toppings", "INTEGER NOT NULL DEFAULT 1", ct);
                await EnsureSqliteColumnAsync(conn, "cup_sizes", "allow_paid_addons", "INTEGER NOT NULL DEFAULT 1", ct);

                await EnsureSqliteColumnAsync(conn, "free_toppings", "description", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "free_toppings", "addon_category_id", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "free_toppings", "category_name", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "free_toppings", "cost_price_amount", "REAL NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "free_toppings", "cost_price_currency", "TEXT NOT NULL DEFAULT 'BRL'", ct);

                await EnsureSqliteColumnAsync(conn, "paid_addons", "description", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "paid_addons", "addon_category_id", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "paid_addons", "category_name", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "paid_addons", "cost_price_amount", "REAL NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "paid_addons", "cost_price_currency", "TEXT NOT NULL DEFAULT 'BRL'", ct);
            }
            else if (db is OrdersDbContext)
            {
                await EnsureSqliteColumnAsync(conn, "orders", "destination_latitude", "REAL NULL", ct);
                await EnsureSqliteColumnAsync(conn, "orders", "destination_longitude", "REAL NULL", ct);
                await EnsureSqliteColumnAsync(conn, "orders", "delivery_pin_code", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "orders", "delivery_pin_expires_at_utc", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "orders", "delivery_pin_failed_attempts", "INTEGER NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "orders", "delivery_pin_locked_until_utc", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "orders", "delivery_pin_consumed_at_utc", "TEXT NULL", ct);
            }
            else if (db is WhatsAppDbContext)
            {
                await EnsureSqliteColumnAsync(conn, "conversations", "resolved_by_user_id", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "conversations", "resolved_by_user_name", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "conversations", "is_archived", "INTEGER NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "conversations", "archived_at_utc", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "conversations", "reopened_at_utc", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "conversations", "reopened_by_user_id", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "conversations", "subject_key", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "conversations", "is_deleted", "INTEGER NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "conversations", "deleted_at_utc", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "conversations", "deleted_by_user_id", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "conversations", "deletion_reason", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "conversations", "legal_retention_hold", "INTEGER NOT NULL DEFAULT 0", ct);

                await using var dropIdx = conn.CreateCommand();
                dropIdx.CommandText = """DROP INDEX IF EXISTS "IX_conversations_tenant_id_channel_config_id_customer_phone";""";
                await dropIdx.ExecuteNonQueryAsync(ct);
            }
            else if (db is DeliveryLogisticsDbContext)
            {
                await EnsureSqliteColumnAsync(conn, "delivery_couriers", "document_number", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "delivery_couriers", "photo_url", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "delivery_couriers", "daily_rate_amount", "TEXT NOT NULL DEFAULT '0'", ct);
                await EnsureSqliteColumnAsync(conn, "delivery_couriers", "daily_rate_currency", "TEXT NOT NULL DEFAULT 'BRL'", ct);
                await EnsureSqliteColumnAsync(conn, "delivery_couriers", "per_km_rate_amount", "TEXT NOT NULL DEFAULT '0'", ct);
                await EnsureSqliteColumnAsync(conn, "delivery_couriers", "per_km_rate_currency", "TEXT NOT NULL DEFAULT 'BRL'", ct);
                await EnsureSqliteColumnAsync(conn, "delivery_couriers", "is_active", "INTEGER NOT NULL DEFAULT 1", ct);

                await EnsureSqliteColumnAsync(conn, "delivery_dispatch_runs", "cancelled_at_utc", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "delivery_dispatch_runs", "cancelled_by_user_id", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "delivery_dispatch_runs", "cancellation_reason", "TEXT NULL", ct);

                await EnsureSqliteTableAsync(conn, "delivery_hub_settings", """
                    CREATE TABLE IF NOT EXISTS "delivery_hub_settings" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_delivery_hub_settings" PRIMARY KEY,
                        "auto_dispatch_enabled" INTEGER NOT NULL,
                        "sla_target_minutes" INTEGER NOT NULL,
                        "auto_sync_marketplaces" INTEGER NOT NULL,
                        "require_delivery_pin" INTEGER NOT NULL,
                        "require_delivery_photo" INTEGER NOT NULL,
                        "whatsapp_notify_on_dispatch" INTEGER NOT NULL,
                        "tenant_id" TEXT NOT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "updated_at_utc" TEXT NULL
                    );
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_delivery_hub_settings_tenant_id" ON "delivery_hub_settings" ("tenant_id");
                    """, ct);

                await EnsureSqliteTableAsync(conn, "delivery_shifts", """
                    CREATE TABLE IF NOT EXISTS "delivery_shifts" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_delivery_shifts" PRIMARY KEY,
                        "courier_id" TEXT NULL,
                        "courier_name" TEXT NOT NULL,
                        "shift_window" TEXT NOT NULL,
                        "daily_rate_amount" TEXT NOT NULL,
                        "daily_rate_currency" TEXT NOT NULL,
                        "days_csv" TEXT NOT NULL,
                        "active" INTEGER NOT NULL,
                        "tenant_id" TEXT NOT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "updated_at_utc" TEXT NULL
                    );
                    CREATE INDEX IF NOT EXISTS "IX_delivery_shifts_tenant_id_active" ON "delivery_shifts" ("tenant_id", "active");
                    """, ct);

                await EnsureSqliteTableAsync(conn, "delivery_chat_messages", """
                    CREATE TABLE IF NOT EXISTS "delivery_chat_messages" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_delivery_chat_messages" PRIMARY KEY,
                        "courier_id" TEXT NULL,
                        "sender_user_id" TEXT NULL,
                        "courier_name" TEXT NOT NULL,
                        "sender_role" TEXT NOT NULL,
                        "order_number" TEXT NULL,
                        "message" TEXT NOT NULL,
                        "sent_at_utc" TEXT NOT NULL,
                        "tenant_id" TEXT NOT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "updated_at_utc" TEXT NULL
                    );
                    CREATE INDEX IF NOT EXISTS "IX_delivery_chat_messages_tenant_id_sent_at_utc" ON "delivery_chat_messages" ("tenant_id", "sent_at_utc");
                    """, ct);

                await EnsureSqliteTableAsync(conn, "delivery_confirmations", """
                    CREATE TABLE IF NOT EXISTS "delivery_confirmations" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_delivery_confirmations" PRIMARY KEY,
                        "order_id" TEXT NOT NULL,
                        "dispatch_run_id" TEXT NULL,
                        "courier_id" TEXT NULL,
                        "order_number" TEXT NOT NULL,
                        "confirmation_code" TEXT NOT NULL,
                        "pin_verified" INTEGER NOT NULL,
                        "photo_url" TEXT NULL,
                        "latitude" REAL NULL,
                        "longitude" REAL NULL,
                        "notes" TEXT NOT NULL,
                        "confirmed_at_utc" TEXT NOT NULL,
                        "tenant_id" TEXT NOT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "updated_at_utc" TEXT NULL
                    );
                    CREATE INDEX IF NOT EXISTS "IX_delivery_confirmations_tenant_id_confirmed_at_utc" ON "delivery_confirmations" ("tenant_id", "confirmed_at_utc");
                    CREATE INDEX IF NOT EXISTS "IX_delivery_confirmations_tenant_id_order_id" ON "delivery_confirmations" ("tenant_id", "order_id");
                    """, ct);

                await EnsureSqliteTableAsync(conn, "delivery_occurrences", """
                    CREATE TABLE IF NOT EXISTS "delivery_occurrences" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_delivery_occurrences" PRIMARY KEY,
                        "order_id" TEXT NOT NULL,
                        "dispatch_run_id" TEXT NOT NULL,
                        "stop_id" TEXT NOT NULL,
                        "courier_id" TEXT NOT NULL,
                        "order_number" TEXT NOT NULL,
                        "courier_name" TEXT NOT NULL,
                        "reason_code" INTEGER NOT NULL,
                        "reason_label" TEXT NOT NULL,
                        "details" TEXT NOT NULL,
                        "photo_url" TEXT NULL,
                        "latitude" REAL NULL,
                        "longitude" REAL NULL,
                        "resolution_status" INTEGER NOT NULL,
                        "occurred_at_utc" TEXT NOT NULL,
                        "resolved_at_utc" TEXT NULL,
                        "resolution_notes" TEXT NULL,
                        "tenant_id" TEXT NOT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "updated_at_utc" TEXT NULL
                    );
                    CREATE INDEX IF NOT EXISTS "IX_delivery_occurrences_tenant_id_occurred_at_utc" ON "delivery_occurrences" ("tenant_id", "occurred_at_utc");
                    CREATE INDEX IF NOT EXISTS "IX_delivery_occurrences_tenant_id_order_id" ON "delivery_occurrences" ("tenant_id", "order_id");
                    """, ct);

                await EnsureSqliteTableAsync(conn, "delivery_transfer_logs", """
                    CREATE TABLE IF NOT EXISTS "delivery_transfer_logs" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_delivery_transfer_logs" PRIMARY KEY,
                        "order_id" TEXT NOT NULL,
                        "order_number" TEXT NOT NULL,
                        "from_run_id" TEXT NOT NULL,
                        "to_run_id" TEXT NOT NULL,
                        "from_courier_id" TEXT NOT NULL,
                        "to_courier_id" TEXT NOT NULL,
                        "from_courier_name" TEXT NOT NULL,
                        "to_courier_name" TEXT NOT NULL,
                        "actor_user_id" TEXT NULL,
                        "reason" TEXT NOT NULL,
                        "transferred_at_utc" TEXT NOT NULL,
                        "tenant_id" TEXT NOT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "updated_at_utc" TEXT NULL
                    );
                    CREATE INDEX IF NOT EXISTS "IX_delivery_transfer_logs_tenant_id_transferred_at_utc" ON "delivery_transfer_logs" ("tenant_id", "transferred_at_utc");
                    """, ct);

                await EnsureSqliteTableAsync(conn, "delivery_financial_adjustments", """
                    CREATE TABLE IF NOT EXISTS "delivery_financial_adjustments" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_delivery_financial_adjustments" PRIMARY KEY,
                        "courier_id" TEXT NOT NULL,
                        "kind" INTEGER NOT NULL,
                        "amount" TEXT NOT NULL,
                        "currency" TEXT NOT NULL,
                        "description" TEXT NOT NULL,
                        "occurred_at_utc" TEXT NOT NULL,
                        "created_by_user_id" TEXT NULL,
                        "settlement_id" TEXT NULL,
                        "tenant_id" TEXT NOT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "updated_at_utc" TEXT NULL
                    );
                    CREATE INDEX IF NOT EXISTS "IX_delivery_financial_adjustments_tenant_id_courier_id_occurred_at_utc" ON "delivery_financial_adjustments" ("tenant_id", "courier_id", "occurred_at_utc");
                    """, ct);

                await EnsureSqliteTableAsync(conn, "delivery_courier_settlements", """
                    CREATE TABLE IF NOT EXISTS "delivery_courier_settlements" (
                        "id" TEXT NOT NULL CONSTRAINT "PK_delivery_courier_settlements" PRIMARY KEY,
                        "courier_id" TEXT NOT NULL,
                        "courier_name" TEXT NOT NULL,
                        "period_start_utc" TEXT NOT NULL,
                        "period_end_utc" TEXT NOT NULL,
                        "deliveries_count" INTEGER NOT NULL,
                        "total_distance_km" TEXT NOT NULL,
                        "commission_total_amount" TEXT NOT NULL,
                        "commission_total_currency" TEXT NOT NULL,
                        "shifts_total_amount" TEXT NOT NULL,
                        "shifts_total_currency" TEXT NOT NULL,
                        "bonuses_total_amount" TEXT NOT NULL,
                        "bonuses_total_currency" TEXT NOT NULL,
                        "deductions_total_amount" TEXT NOT NULL,
                        "deductions_total_currency" TEXT NOT NULL,
                        "advances_total_amount" TEXT NOT NULL,
                        "advances_total_currency" TEXT NOT NULL,
                        "net_payable_amount" TEXT NOT NULL,
                        "net_payable_currency" TEXT NOT NULL,
                        "status" INTEGER NOT NULL,
                        "paid_at_utc" TEXT NULL,
                        "paid_by_user_id" TEXT NULL,
                        "notes" TEXT NULL,
                        "tenant_id" TEXT NOT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "updated_at_utc" TEXT NULL
                    );
                    CREATE INDEX IF NOT EXISTS "IX_delivery_courier_settlements_tenant_id_courier_id_period_end_utc" ON "delivery_courier_settlements" ("tenant_id", "courier_id", "period_end_utc");
                    """, ct);
            }
            else if (db is PdvCashierDbContext)
            {
                await EnsureSqliteColumnAsync(conn, "pdv_sales", "customer_name", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "pdv_sales", "customer_cpf", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "pdv_sales", "operator_name", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "pdv_sales", "items_snapshot_json", "TEXT NULL", ct);
            }
            else if (db is WeighingDbContext)
            {
                await EnsureSqliteColumnAsync(conn, "scale_devices", "connection_status", "INTEGER NOT NULL DEFAULT 0", ct);
                await EnsureSqliteColumnAsync(conn, "scale_devices", "last_checked_at_utc", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "scale_devices", "last_connected_at_utc", "TEXT NULL", ct);
                await EnsureSqliteColumnAsync(conn, "scale_devices", "last_weight_grams", "REAL NULL", ct);
                await EnsureSqliteColumnAsync(conn, "scale_devices", "last_status_message", "TEXT NULL", ct);
            }
        }

        var alertService = sp.GetService<PitakoSecurityAlertService>();
        if (alertService is not null)
            await alertService.WarmCacheAsync(sp, ct);
    }

    private static async Task EnsureSqliteColumnAsync(
        SqliteConnection conn,
        string tableName,
        string columnName,
        string columnDefinition,
        CancellationToken ct)
    {
        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        await using var reader = await checkCmd.ExecuteReaderAsync(ct);
        var exists = false;
        while (await reader.ReadAsync(ct))
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                exists = true;
                break;
            }
        }
        await reader.CloseAsync();

        if (!exists)
        {
            await using var alterCmd = conn.CreateCommand();
            alterCmd.CommandText = $"ALTER TABLE \"{tableName}\" ADD COLUMN \"{columnName}\" {columnDefinition};";
            await alterCmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task EnsureSqliteTableAsync(
        SqliteConnection conn,
        string tableName,
        string createSql,
        CancellationToken ct)
    {
        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        checkCmd.Parameters.AddWithValue("$name", tableName);
        var exists = Convert.ToInt32(await checkCmd.ExecuteScalarAsync(ct)) > 0;
        if (!exists)
        {
            await using var createCmd = conn.CreateCommand();
            createCmd.CommandText = createSql;
            await createCmd.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>
    /// Converte URIs no formato Neon/Render para connection string Npgsql padrão.
    /// </summary>
    public static string? NormalizePostgresConnectionString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return raw;

        var trimmed = raw.Trim();

        if (!trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        var uri = new Uri(trimmed);
        var userInfo = uri.UserInfo.Split(':', 2);

        var username = Uri.UnescapeDataString(userInfo[0]);
        var password = userInfo.Length > 1
            ? Uri.UnescapeDataString(userInfo[1])
            : string.Empty;

        var database = uri.AbsolutePath.TrimStart('/');
        var port = uri.Port > 0 ? uri.Port : 5432;
        var sslMode = "Require";
        var query = uri.Query;
        if (!string.IsNullOrWhiteSpace(query))
        {
            foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2);
                if (kv.Length == 2 && string.Equals(kv[0], "sslmode", StringComparison.OrdinalIgnoreCase))
                {
                    var v = Uri.UnescapeDataString(kv[1]).Trim().ToLowerInvariant();
                    sslMode = v switch
                    {
                        "disable" => "Disable",
                        "allow" => "Allow",
                        "prefer" => "Prefer",
                        "require" => "Require",
                        "verify-ca" => "VerifyCA",
                        "verify-full" => "VerifyFull",
                        _ => sslMode
                    };
                }
            }
        }
        else if (uri.Host is "localhost" or "127.0.0.1" or "postgres")
        {
            sslMode = "Prefer";
        }

        var trustFlag = sslMode is "VerifyCA" or "VerifyFull" ? string.Empty : "Trust Server Certificate=true;";
        return $"Host={uri.Host};Port={port};Database={database};Username={username};Password={password};SSL Mode={sslMode};{trustFlag}";
    }

    internal static string AppendNpgsqlPoolDefaults(string conn)
    {
        var result = conn.TrimEnd().TrimEnd(';');
        if (!conn.Contains("Max Pool Size", StringComparison.OrdinalIgnoreCase) &&
            !conn.Contains("MaxPoolSize", StringComparison.OrdinalIgnoreCase))
        {
            result += ";MinPoolSize=0;MaxPoolSize=30;Multiplexing=false";
        }
        return result + ";";
    }
}
