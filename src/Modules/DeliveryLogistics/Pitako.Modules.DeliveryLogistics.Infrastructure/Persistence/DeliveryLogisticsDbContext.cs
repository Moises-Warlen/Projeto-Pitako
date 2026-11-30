using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pitako.Modules.DeliveryLogistics.Domain;
using Pitako.MultiTenancy;
using Pitako.Persistence;
using Pitako.SharedKernel.Time;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Modules.DeliveryLogistics.Infrastructure.Persistence;

/// <summary>
/// Contexto de persistência do módulo de Delivery Próprio e Logística com isolamento multi-tenant.
/// </summary>
public sealed class DeliveryLogisticsDbContext : PitakoDbContextBase
{
    public const string SchemaName = "delivery";

    public DeliveryLogisticsDbContext(
        DbContextOptions<DeliveryLogisticsDbContext> options,
        ITenantContext tenantContext,
        IClock clock) : base(options, tenantContext, clock)
    {
    }

    public DbSet<DeliveryPolicy> DeliveryPolicies => Set<DeliveryPolicy>();
    public DbSet<DeliveryDistanceTier> DistanceTiers => Set<DeliveryDistanceTier>();
    public DbSet<DeliveryZoneRule> ZoneRules => Set<DeliveryZoneRule>();
    public DbSet<DeliveryCourier> Couriers => Set<DeliveryCourier>();
    public DbSet<DeliveryDispatchRun> DispatchRuns => Set<DeliveryDispatchRun>();
    public DbSet<DeliveryRunStop> RunStops => Set<DeliveryRunStop>();
    public DbSet<CourierGpsPing> GpsPings => Set<CourierGpsPing>();
    public DbSet<DeliveryHubSettings> HubSettings => Set<DeliveryHubSettings>();
    public DbSet<DeliveryShift> Shifts => Set<DeliveryShift>();
    public DbSet<DeliveryChatMessage> ChatMessages => Set<DeliveryChatMessage>();
    public DbSet<DeliveryConfirmation> Confirmations => Set<DeliveryConfirmation>();
    public DbSet<DeliveryOccurrence> Occurrences => Set<DeliveryOccurrence>();
    public DbSet<DeliveryTransferLog> TransferLogs => Set<DeliveryTransferLog>();
    public DbSet<DeliveryFinancialAdjustment> FinancialAdjustments => Set<DeliveryFinancialAdjustment>();
    public DbSet<DeliveryCourierSettlement> CourierSettlements => Set<DeliveryCourierSettlement>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(SchemaName);

        modelBuilder.ApplyConfiguration(new DeliveryPolicyConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryDistanceTierConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryZoneRuleConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryCourierConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryDispatchRunConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryRunStopConfiguration());
        modelBuilder.ApplyConfiguration(new CourierGpsPingConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryHubSettingsConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryShiftConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryChatMessageConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryConfirmationConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryOccurrenceConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryTransferLogConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryFinancialAdjustmentConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryCourierSettlementConfiguration());

        base.OnModelCreating(modelBuilder);
    }
}

internal static class DeliveryMoneyMapping
{
    public static void ConfigureRequired<T>(OwnedNavigationBuilder<T, Money> money, string amountCol, string currencyCol) where T : class
    {
        money.Property(p => p.Amount).HasColumnName(amountCol).HasPrecision(18, 2).IsRequired();
        money.Property(p => p.Currency).HasColumnName(currencyCol).HasMaxLength(3).IsRequired();
    }

    public static void ConfigureOptional<T>(OwnedNavigationBuilder<T, Money> money, string amountCol, string currencyCol) where T : class
    {
        money.Property(p => p.Amount).HasColumnName(amountCol).HasPrecision(18, 2);
        money.Property(p => p.Currency).HasColumnName(currencyCol).HasMaxLength(3);
    }
}

internal sealed class DeliveryPolicyConfiguration : IEntityTypeConfiguration<DeliveryPolicy>
{
    public void Configure(EntityTypeBuilder<DeliveryPolicy> builder)
    {
        builder.ToTable("delivery_policies");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.StoreUnitId).HasColumnName("store_unit_id");
        builder.Property(x => x.OriginLatitude).HasColumnName("origin_latitude").IsRequired();
        builder.Property(x => x.OriginLongitude).HasColumnName("origin_longitude").IsRequired();
        builder.Property(x => x.MaxRadiusKm).HasColumnName("max_radius_km").HasPrecision(10, 2).IsRequired();
        builder.Property(x => x.CalculationMode).HasColumnName("calculation_mode").IsRequired();
        builder.Property(x => x.IncludedKm).HasColumnName("included_km").HasPrecision(10, 2).IsRequired();
        builder.Property(x => x.BaseEstimatedMinutes).HasColumnName("base_estimated_minutes").IsRequired();
        builder.Property(x => x.IsDeliveryEnabled).HasColumnName("is_delivery_enabled").IsRequired();
        builder.Property(x => x.AllowPickup).HasColumnName("allow_pickup").IsRequired();
        builder.Property(x => x.IsTemporarilyPaused).HasColumnName("is_temporarily_paused").IsRequired();
        builder.Property(x => x.PauseReason).HasColumnName("pause_reason").HasMaxLength(240);
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.OwnsOne(x => x.BaseFee, m => DeliveryMoneyMapping.ConfigureRequired(m, "base_fee_amount", "base_fee_currency"));
        builder.OwnsOne(x => x.FeePerKm, m => DeliveryMoneyMapping.ConfigureRequired(m, "fee_per_km_amount", "fee_per_km_currency"));
        builder.OwnsOne(x => x.MinimumOrderAmount, m => DeliveryMoneyMapping.ConfigureRequired(m, "minimum_order_amount", "minimum_order_currency"));
        builder.OwnsOne(x => x.FreeShippingThreshold, m => DeliveryMoneyMapping.ConfigureOptional(m, "free_shipping_threshold_amount", "free_shipping_threshold_currency"));

        builder.HasMany(x => x.DistanceTiers).WithOne().HasForeignKey(t => t.DeliveryPolicyId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.DistanceTiers).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(x => x.ZoneRules).WithOne().HasForeignKey(z => z.DeliveryPolicyId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.ZoneRules).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => new { x.TenantId, x.StoreUnitId });
    }
}

internal sealed class DeliveryDistanceTierConfiguration : IEntityTypeConfiguration<DeliveryDistanceTier>
{
    public void Configure(EntityTypeBuilder<DeliveryDistanceTier> builder)
    {
        builder.ToTable("delivery_distance_tiers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.DeliveryPolicyId).HasColumnName("delivery_policy_id").IsRequired();
        builder.Property(x => x.MinKm).HasColumnName("min_km").HasPrecision(10, 2).IsRequired();
        builder.Property(x => x.MaxKm).HasColumnName("max_km").HasPrecision(10, 2).IsRequired();
        builder.Property(x => x.EstimatedMinutes).HasColumnName("estimated_minutes").IsRequired();
        builder.OwnsOne(x => x.Fee, m => DeliveryMoneyMapping.ConfigureRequired(m, "fee_amount", "fee_currency"));
        builder.HasIndex(x => new { x.TenantId, x.DeliveryPolicyId, x.MinKm });
    }
}

internal sealed class DeliveryZoneRuleConfiguration : IEntityTypeConfiguration<DeliveryZoneRule>
{
    public void Configure(EntityTypeBuilder<DeliveryZoneRule> builder)
    {
        builder.ToTable("delivery_zone_rules");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.DeliveryPolicyId).HasColumnName("delivery_policy_id").IsRequired();
        builder.Property(x => x.ZoneName).HasColumnName("zone_name").HasMaxLength(140).IsRequired();
        builder.Property(x => x.ZipCodePrefix).HasColumnName("zip_code_prefix").HasMaxLength(16);
        builder.Property(x => x.EstimatedMinutes).HasColumnName("estimated_minutes").IsRequired();
        builder.Property(x => x.IsBlocked).HasColumnName("is_blocked").IsRequired();
        builder.OwnsOne(x => x.Fee, m => DeliveryMoneyMapping.ConfigureRequired(m, "fee_amount", "fee_currency"));
        builder.HasIndex(x => new { x.TenantId, x.DeliveryPolicyId, x.ZoneName });
    }
}

internal sealed class DeliveryCourierConfiguration : IEntityTypeConfiguration<DeliveryCourier>
{
    public void Configure(EntityTypeBuilder<DeliveryCourier> builder)
    {
        builder.ToTable("delivery_couriers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.LinkedUserId).HasColumnName("linked_user_id");
        builder.Property(x => x.FullName).HasColumnName("full_name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.Phone).HasColumnName("phone").HasMaxLength(40).IsRequired();
        builder.Property(x => x.VehicleType).HasColumnName("vehicle_type").IsRequired();
        builder.Property(x => x.LicensePlate).HasColumnName("license_plate").HasMaxLength(20);
        builder.Property(x => x.DocumentNumber).HasColumnName("document_number").HasMaxLength(32);
        builder.Property(x => x.PhotoUrl).HasColumnName("photo_url").HasMaxLength(500);
        builder.Property(x => x.CommissionMode).HasColumnName("commission_mode").IsRequired();
        builder.Property(x => x.FreightCommissionPercentage).HasColumnName("freight_commission_percentage").HasPrecision(5, 2).IsRequired();
        builder.Property(x => x.Availability).HasColumnName("availability").IsRequired();
        builder.Property(x => x.IsActive).HasColumnName("is_active").HasDefaultValue(true).IsRequired();
        builder.Property(x => x.LastKnownLatitude).HasColumnName("last_known_latitude");
        builder.Property(x => x.LastKnownLongitude).HasColumnName("last_known_longitude");
        builder.Property(x => x.LastLocationAtUtc).HasColumnName("last_location_at_utc");
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.OwnsOne(x => x.FixedCommission, m => DeliveryMoneyMapping.ConfigureRequired(m, "fixed_commission_amount", "fixed_commission_currency"));
        builder.OwnsOne(x => x.DailyRate, m => DeliveryMoneyMapping.ConfigureRequired(m, "daily_rate_amount", "daily_rate_currency"));
        builder.OwnsOne(x => x.PerKmRate, m => DeliveryMoneyMapping.ConfigureRequired(m, "per_km_rate_amount", "per_km_rate_currency"));
        builder.HasIndex(x => new { x.TenantId, x.Availability });
        builder.HasIndex(x => new { x.TenantId, x.IsActive });
    }
}

internal sealed class DeliveryDispatchRunConfiguration : IEntityTypeConfiguration<DeliveryDispatchRun>
{
    public void Configure(EntityTypeBuilder<DeliveryDispatchRun> builder)
    {
        builder.ToTable("delivery_dispatch_runs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.CourierId).HasColumnName("courier_id").IsRequired();
        builder.Property(x => x.RunCode).HasColumnName("run_code").HasMaxLength(32).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").IsRequired();
        builder.Property(x => x.TotalEstimatedDistanceKm).HasColumnName("total_estimated_distance_km").HasPrecision(10, 2).IsRequired();
        builder.Property(x => x.AssignedAtUtc).HasColumnName("assigned_at_utc").IsRequired();
        builder.Property(x => x.DispatchedAtUtc).HasColumnName("dispatched_at_utc");
        builder.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc");
        builder.Property(x => x.CancelledAtUtc).HasColumnName("cancelled_at_utc");
        builder.Property(x => x.CancelledByUserId).HasColumnName("cancelled_by_user_id");
        builder.Property(x => x.CancellationReason).HasColumnName("cancellation_reason").HasMaxLength(300);
        builder.Property(x => x.Notes).HasColumnName("notes").HasMaxLength(400);
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.OwnsOne(x => x.TotalCommission, m => DeliveryMoneyMapping.ConfigureRequired(m, "total_commission_amount", "total_commission_currency"));

        builder.HasMany(x => x.Stops).WithOne().HasForeignKey(s => s.DeliveryDispatchRunId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Stops).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => new { x.TenantId, x.CourierId, x.AssignedAtUtc });
        builder.HasIndex(x => new { x.TenantId, x.RunCode }).IsUnique();
    }
}

internal sealed class DeliveryRunStopConfiguration : IEntityTypeConfiguration<DeliveryRunStop>
{
    public void Configure(EntityTypeBuilder<DeliveryRunStop> builder)
    {
        builder.ToTable("delivery_run_stops");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.DeliveryDispatchRunId).HasColumnName("delivery_dispatch_run_id").IsRequired();
        builder.Property(x => x.OrderId).HasColumnName("order_id").IsRequired();
        builder.Property(x => x.OrderNumberSnapshot).HasColumnName("order_number_snapshot").HasMaxLength(32).IsRequired();
        builder.Property(x => x.CustomerNameSnapshot).HasColumnName("customer_name_snapshot").HasMaxLength(160).IsRequired();
        builder.Property(x => x.DestinationAddress).HasColumnName("destination_address").HasMaxLength(400).IsRequired();
        builder.Property(x => x.DestinationLatitude).HasColumnName("destination_latitude").IsRequired();
        builder.Property(x => x.DestinationLongitude).HasColumnName("destination_longitude").IsRequired();
        builder.Property(x => x.StopSequence).HasColumnName("stop_sequence").IsRequired();
        builder.Property(x => x.LegDistanceKm).HasColumnName("leg_distance_km").HasPrecision(10, 2).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").IsRequired();
        builder.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc");
        builder.Property(x => x.ResolutionNotes).HasColumnName("resolution_notes").HasMaxLength(300);

        builder.OwnsOne(x => x.DeliveryFeeSnapshot, m => DeliveryMoneyMapping.ConfigureRequired(m, "delivery_fee_amount", "delivery_fee_currency"));
        builder.OwnsOne(x => x.CourierCommission, m => DeliveryMoneyMapping.ConfigureRequired(m, "courier_commission_amount", "courier_commission_currency"));

        builder.HasIndex(x => new { x.TenantId, x.DeliveryDispatchRunId, x.StopSequence });
        builder.HasIndex(x => new { x.TenantId, x.OrderId })
            .IsUnique()
            .HasFilter("status = 1");
    }
}

internal sealed class CourierGpsPingConfiguration : IEntityTypeConfiguration<CourierGpsPing>
{
    public void Configure(EntityTypeBuilder<CourierGpsPing> builder)
    {
        builder.ToTable("courier_gps_pings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.CourierId).HasColumnName("courier_id").IsRequired();
        builder.Property(x => x.ActiveDispatchRunId).HasColumnName("active_dispatch_run_id");
        builder.Property(x => x.Latitude).HasColumnName("latitude").IsRequired();
        builder.Property(x => x.Longitude).HasColumnName("longitude").IsRequired();
        builder.Property(x => x.SpeedKmh).HasColumnName("speed_kmh").HasPrecision(6, 2);
        builder.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.HasIndex(x => new { x.TenantId, x.CourierId, x.RecordedAtUtc });
    }
}

internal sealed class DeliveryHubSettingsConfiguration : IEntityTypeConfiguration<DeliveryHubSettings>
{
    public void Configure(EntityTypeBuilder<DeliveryHubSettings> builder)
    {
        builder.ToTable("delivery_hub_settings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.AutoDispatchEnabled).HasColumnName("auto_dispatch_enabled").IsRequired();
        builder.Property(x => x.SlaTargetMinutes).HasColumnName("sla_target_minutes").IsRequired();
        builder.Property(x => x.AutoSyncMarketplaces).HasColumnName("auto_sync_marketplaces").IsRequired();
        builder.Property(x => x.RequireDeliveryPin).HasColumnName("require_delivery_pin").IsRequired();
        builder.Property(x => x.RequireDeliveryPhoto).HasColumnName("require_delivery_photo").IsRequired();
        builder.Property(x => x.WhatsappNotifyOnDispatch).HasColumnName("whatsapp_notify_on_dispatch").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.HasIndex(x => x.TenantId).IsUnique();
    }
}

internal sealed class DeliveryShiftConfiguration : IEntityTypeConfiguration<DeliveryShift>
{
    public void Configure(EntityTypeBuilder<DeliveryShift> builder)
    {
        builder.ToTable("delivery_shifts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.CourierId).HasColumnName("courier_id");
        builder.Property(x => x.CourierName).HasColumnName("courier_name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.ShiftWindow).HasColumnName("shift_window").HasMaxLength(80).IsRequired();
        builder.Property(x => x.DaysCsv).HasColumnName("days_csv").HasMaxLength(120).IsRequired();
        builder.Property(x => x.Active).HasColumnName("active").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.OwnsOne(x => x.DailyRate, m => DeliveryMoneyMapping.ConfigureRequired(m, "daily_rate_amount", "daily_rate_currency"));
        builder.HasIndex(x => new { x.TenantId, x.Active });
    }
}

internal sealed class DeliveryChatMessageConfiguration : IEntityTypeConfiguration<DeliveryChatMessage>
{
    public void Configure(EntityTypeBuilder<DeliveryChatMessage> builder)
    {
        builder.ToTable("delivery_chat_messages");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.CourierId).HasColumnName("courier_id");
        builder.Property(x => x.SenderUserId).HasColumnName("sender_user_id");
        builder.Property(x => x.CourierName).HasColumnName("courier_name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.SenderRole).HasColumnName("sender_role").HasMaxLength(60).IsRequired();
        builder.Property(x => x.OrderNumber).HasColumnName("order_number").HasMaxLength(40);
        builder.Property(x => x.Message).HasColumnName("message").HasMaxLength(1000).IsRequired();
        builder.Property(x => x.SentAtUtc).HasColumnName("sent_at_utc").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.HasIndex(x => new { x.TenantId, x.SentAtUtc });
    }
}

internal sealed class DeliveryConfirmationConfiguration : IEntityTypeConfiguration<DeliveryConfirmation>
{
    public void Configure(EntityTypeBuilder<DeliveryConfirmation> builder)
    {
        builder.ToTable("delivery_confirmations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.OrderId).HasColumnName("order_id").IsRequired();
        builder.Property(x => x.DispatchRunId).HasColumnName("dispatch_run_id");
        builder.Property(x => x.CourierId).HasColumnName("courier_id");
        builder.Property(x => x.OrderNumber).HasColumnName("order_number").HasMaxLength(40).IsRequired();
        builder.Property(x => x.ConfirmationCode).HasColumnName("confirmation_code").HasMaxLength(64).IsRequired();
        builder.Property(x => x.PinVerified).HasColumnName("pin_verified").IsRequired();
        builder.Property(x => x.PhotoUrl).HasColumnName("photo_url").HasMaxLength(500);
        builder.Property(x => x.Latitude).HasColumnName("latitude");
        builder.Property(x => x.Longitude).HasColumnName("longitude");
        builder.Property(x => x.Notes).HasColumnName("notes").HasMaxLength(400).IsRequired();
        builder.Property(x => x.ConfirmedAtUtc).HasColumnName("confirmed_at_utc").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.HasIndex(x => new { x.TenantId, x.ConfirmedAtUtc });
        builder.HasIndex(x => new { x.TenantId, x.OrderId });
    }
}

internal sealed class DeliveryOccurrenceConfiguration : IEntityTypeConfiguration<DeliveryOccurrence>
{
    public void Configure(EntityTypeBuilder<DeliveryOccurrence> builder)
    {
        builder.ToTable("delivery_occurrences");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.OrderId).HasColumnName("order_id").IsRequired();
        builder.Property(x => x.DispatchRunId).HasColumnName("dispatch_run_id").IsRequired();
        builder.Property(x => x.StopId).HasColumnName("stop_id").IsRequired();
        builder.Property(x => x.CourierId).HasColumnName("courier_id").IsRequired();
        builder.Property(x => x.OrderNumber).HasColumnName("order_number").HasMaxLength(40).IsRequired();
        builder.Property(x => x.CourierName).HasColumnName("courier_name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.ReasonCode).HasColumnName("reason_code").IsRequired();
        builder.Property(x => x.ReasonLabel).HasColumnName("reason_label").HasMaxLength(160).IsRequired();
        builder.Property(x => x.Details).HasColumnName("details").HasMaxLength(500).IsRequired();
        builder.Property(x => x.PhotoUrl).HasColumnName("photo_url").HasMaxLength(500);
        builder.Property(x => x.Latitude).HasColumnName("latitude");
        builder.Property(x => x.Longitude).HasColumnName("longitude");
        builder.Property(x => x.ResolutionStatus).HasColumnName("resolution_status").IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc").IsRequired();
        builder.Property(x => x.ResolvedAtUtc).HasColumnName("resolved_at_utc");
        builder.Property(x => x.ResolutionNotes).HasColumnName("resolution_notes").HasMaxLength(400);
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.HasIndex(x => new { x.TenantId, x.OccurredAtUtc });
        builder.HasIndex(x => new { x.TenantId, x.OrderId });
    }
}

internal sealed class DeliveryTransferLogConfiguration : IEntityTypeConfiguration<DeliveryTransferLog>
{
    public void Configure(EntityTypeBuilder<DeliveryTransferLog> builder)
    {
        builder.ToTable("delivery_transfer_logs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.OrderId).HasColumnName("order_id").IsRequired();
        builder.Property(x => x.OrderNumber).HasColumnName("order_number").HasMaxLength(40).IsRequired();
        builder.Property(x => x.FromRunId).HasColumnName("from_run_id").IsRequired();
        builder.Property(x => x.ToRunId).HasColumnName("to_run_id").IsRequired();
        builder.Property(x => x.FromCourierId).HasColumnName("from_courier_id").IsRequired();
        builder.Property(x => x.ToCourierId).HasColumnName("to_courier_id").IsRequired();
        builder.Property(x => x.FromCourierName).HasColumnName("from_courier_name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.ToCourierName).HasColumnName("to_courier_name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(300).IsRequired();
        builder.Property(x => x.TransferredAtUtc).HasColumnName("transferred_at_utc").IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.HasIndex(x => new { x.TenantId, x.TransferredAtUtc });
    }
}

internal sealed class DeliveryFinancialAdjustmentConfiguration : IEntityTypeConfiguration<DeliveryFinancialAdjustment>
{
    public void Configure(EntityTypeBuilder<DeliveryFinancialAdjustment> builder)
    {
        builder.ToTable("delivery_financial_adjustments");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.CourierId).HasColumnName("courier_id").IsRequired();
        builder.Property(x => x.Kind).HasColumnName("kind").IsRequired();
        builder.Property(x => x.Description).HasColumnName("description").HasMaxLength(240).IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc").IsRequired();
        builder.Property(x => x.CreatedByUserId).HasColumnName("created_by_user_id");
        builder.Property(x => x.SettlementId).HasColumnName("settlement_id");
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.OwnsOne(x => x.Amount, m => DeliveryMoneyMapping.ConfigureRequired(m, "amount", "currency"));
        builder.HasIndex(x => new { x.TenantId, x.CourierId, x.OccurredAtUtc });
    }
}

internal sealed class DeliveryCourierSettlementConfiguration : IEntityTypeConfiguration<DeliveryCourierSettlement>
{
    public void Configure(EntityTypeBuilder<DeliveryCourierSettlement> builder)
    {
        builder.ToTable("delivery_courier_settlements");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.CourierId).HasColumnName("courier_id").IsRequired();
        builder.Property(x => x.CourierName).HasColumnName("courier_name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.PeriodStartUtc).HasColumnName("period_start_utc").IsRequired();
        builder.Property(x => x.PeriodEndUtc).HasColumnName("period_end_utc").IsRequired();
        builder.Property(x => x.DeliveriesCount).HasColumnName("deliveries_count").IsRequired();
        builder.Property(x => x.TotalDistanceKm).HasColumnName("total_distance_km").HasPrecision(10, 2).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").IsRequired();
        builder.Property(x => x.PaidAtUtc).HasColumnName("paid_at_utc");
        builder.Property(x => x.PaidByUserId).HasColumnName("paid_by_user_id");
        builder.Property(x => x.Notes).HasColumnName("notes").HasMaxLength(400);
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        builder.OwnsOne(x => x.CommissionTotal, m => DeliveryMoneyMapping.ConfigureRequired(m, "commission_total_amount", "commission_total_currency"));
        builder.OwnsOne(x => x.ShiftsTotal, m => DeliveryMoneyMapping.ConfigureRequired(m, "shifts_total_amount", "shifts_total_currency"));
        builder.OwnsOne(x => x.BonusesTotal, m => DeliveryMoneyMapping.ConfigureRequired(m, "bonuses_total_amount", "bonuses_total_currency"));
        builder.OwnsOne(x => x.DeductionsTotal, m => DeliveryMoneyMapping.ConfigureRequired(m, "deductions_total_amount", "deductions_total_currency"));
        builder.OwnsOne(x => x.AdvancesTotal, m => DeliveryMoneyMapping.ConfigureRequired(m, "advances_total_amount", "advances_total_currency"));
        builder.OwnsOne(x => x.NetPayable, m => DeliveryMoneyMapping.ConfigureRequired(m, "net_payable_amount", "net_payable_currency"));
        builder.HasIndex(x => new { x.TenantId, x.CourierId, x.PeriodEndUtc });
    }
}
