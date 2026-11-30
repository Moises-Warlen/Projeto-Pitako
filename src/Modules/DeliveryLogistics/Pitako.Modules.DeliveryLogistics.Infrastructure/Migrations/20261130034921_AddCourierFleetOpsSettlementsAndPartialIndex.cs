using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Pitako.Modules.DeliveryLogistics.Infrastructure.Persistence;
using Pitako.Persistence;

#nullable disable

namespace Pitako.Modules.DeliveryLogistics.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCourierFleetOpsSettlementsAndPartialIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "cancellation_reason",
                schema: "delivery",
                table: "delivery_dispatch_runs",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancelled_at_utc",
                schema: "delivery",
                table: "delivery_dispatch_runs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "cancelled_by_user_id",
                schema: "delivery",
                table: "delivery_dispatch_runs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "daily_rate_amount",
                schema: "delivery",
                table: "delivery_couriers",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "daily_rate_currency",
                schema: "delivery",
                table: "delivery_couriers",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "document_number",
                schema: "delivery",
                table: "delivery_couriers",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_active",
                schema: "delivery",
                table: "delivery_couriers",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<decimal>(
                name: "per_km_rate_amount",
                schema: "delivery",
                table: "delivery_couriers",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "per_km_rate_currency",
                schema: "delivery",
                table: "delivery_couriers",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "photo_url",
                schema: "delivery",
                table: "delivery_couriers",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "delivery_courier_settlements",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    courier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    courier_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    period_start_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    period_end_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deliveries_count = table.Column<int>(type: "integer", nullable: false),
                    total_distance_km = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    commission_total_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    commission_total_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    shifts_total_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    shifts_total_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    bonuses_total_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    bonuses_total_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    deductions_total_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    deductions_total_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    advances_total_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    advances_total_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    net_payable_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    net_payable_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    paid_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    paid_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notes = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_delivery_courier_settlements", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "delivery_financial_adjustments",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    courier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    description = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    settlement_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_delivery_financial_adjustments", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "delivery_occurrences",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dispatch_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stop_id = table.Column<Guid>(type: "uuid", nullable: false),
                    courier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    courier_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    reason_code = table.Column<int>(type: "integer", nullable: false),
                    reason_label = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    details = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    photo_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    latitude = table.Column<double>(type: "double precision", nullable: true),
                    longitude = table.Column<double>(type: "double precision", nullable: true),
                    resolution_status = table.Column<int>(type: "integer", nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    resolved_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolution_notes = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_delivery_occurrences", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "delivery_transfer_logs",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    from_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    to_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_courier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    to_courier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_courier_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    to_courier_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    transferred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_delivery_transfer_logs", x => x.id);
                });

            if (string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                migrationBuilder.Sql("""
                    UPDATE delivery.delivery_run_stops
                    SET status = 4,
                        resolution_notes = COALESCE(resolution_notes, 'Ajuste automático pré-índice único de rota ativa')
                    WHERE id IN (
                        SELECT id FROM (
                            SELECT id, ROW_NUMBER() OVER (PARTITION BY tenant_id, order_id ORDER BY id DESC) AS rn
                            FROM delivery.delivery_run_stops
                            WHERE status = 1
                        ) sub
                        WHERE sub.rn > 1
                    );

                    UPDATE delivery.delivery_dispatch_runs r
                    SET run_code = LEFT(r.run_code || '-' || SUBSTRING(r.id::text, 1, 6), 32)
                    WHERE r.id IN (
                        SELECT id FROM (
                            SELECT id, ROW_NUMBER() OVER (PARTITION BY tenant_id, run_code ORDER BY assigned_at_utc DESC, id DESC) AS rn
                            FROM delivery.delivery_dispatch_runs
                        ) sub
                        WHERE sub.rn > 1
                    );
                    """);
            }

            migrationBuilder.CreateIndex(
                name: "IX_delivery_run_stops_tenant_id_order_id",
                schema: "delivery",
                table: "delivery_run_stops",
                columns: new[] { "tenant_id", "order_id" },
                unique: true,
                filter: "status = 1");

            migrationBuilder.CreateIndex(
                name: "IX_delivery_dispatch_runs_tenant_id_run_code",
                schema: "delivery",
                table: "delivery_dispatch_runs",
                columns: new[] { "tenant_id", "run_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_delivery_couriers_tenant_id_is_active",
                schema: "delivery",
                table: "delivery_couriers",
                columns: new[] { "tenant_id", "is_active" });

            migrationBuilder.CreateIndex(
                name: "IX_delivery_courier_settlements_tenant_id_courier_id_period_en~",
                schema: "delivery",
                table: "delivery_courier_settlements",
                columns: new[] { "tenant_id", "courier_id", "period_end_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_delivery_financial_adjustments_tenant_id_courier_id_occurre~",
                schema: "delivery",
                table: "delivery_financial_adjustments",
                columns: new[] { "tenant_id", "courier_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_delivery_occurrences_tenant_id_occurred_at_utc",
                schema: "delivery",
                table: "delivery_occurrences",
                columns: new[] { "tenant_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_delivery_occurrences_tenant_id_order_id",
                schema: "delivery",
                table: "delivery_occurrences",
                columns: new[] { "tenant_id", "order_id" });

            migrationBuilder.CreateIndex(
                name: "IX_delivery_transfer_logs_tenant_id_transferred_at_utc",
                schema: "delivery",
                table: "delivery_transfer_logs",
                columns: new[] { "tenant_id", "transferred_at_utc" });

            if (string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                foreach (var table in NewFleetTables)
                    migrationBuilder.Sql(PostgresRlsSqlGenerator.BuildEnableTenantRlsSql(DeliveryLogisticsDbContext.SchemaName, table));
            }
        }

        private static readonly string[] NewFleetTables =
        [
            "delivery_occurrences",
            "delivery_transfer_logs",
            "delivery_financial_adjustments",
            "delivery_courier_settlements"
        ];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                foreach (var table in NewFleetTables)
                    migrationBuilder.Sql(PostgresRlsSqlGenerator.BuildDisableTenantRlsSql(DeliveryLogisticsDbContext.SchemaName, table));
            }
            migrationBuilder.DropTable(
                name: "delivery_courier_settlements",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "delivery_financial_adjustments",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "delivery_occurrences",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "delivery_transfer_logs",
                schema: "delivery");

            migrationBuilder.DropIndex(
                name: "IX_delivery_run_stops_tenant_id_order_id",
                schema: "delivery",
                table: "delivery_run_stops");

            migrationBuilder.DropIndex(
                name: "IX_delivery_dispatch_runs_tenant_id_run_code",
                schema: "delivery",
                table: "delivery_dispatch_runs");

            migrationBuilder.DropIndex(
                name: "IX_delivery_couriers_tenant_id_is_active",
                schema: "delivery",
                table: "delivery_couriers");

            migrationBuilder.DropColumn(
                name: "cancellation_reason",
                schema: "delivery",
                table: "delivery_dispatch_runs");

            migrationBuilder.DropColumn(
                name: "cancelled_at_utc",
                schema: "delivery",
                table: "delivery_dispatch_runs");

            migrationBuilder.DropColumn(
                name: "cancelled_by_user_id",
                schema: "delivery",
                table: "delivery_dispatch_runs");

            migrationBuilder.DropColumn(
                name: "daily_rate_amount",
                schema: "delivery",
                table: "delivery_couriers");

            migrationBuilder.DropColumn(
                name: "daily_rate_currency",
                schema: "delivery",
                table: "delivery_couriers");

            migrationBuilder.DropColumn(
                name: "document_number",
                schema: "delivery",
                table: "delivery_couriers");

            migrationBuilder.DropColumn(
                name: "is_active",
                schema: "delivery",
                table: "delivery_couriers");

            migrationBuilder.DropColumn(
                name: "per_km_rate_amount",
                schema: "delivery",
                table: "delivery_couriers");

            migrationBuilder.DropColumn(
                name: "per_km_rate_currency",
                schema: "delivery",
                table: "delivery_couriers");

            migrationBuilder.DropColumn(
                name: "photo_url",
                schema: "delivery",
                table: "delivery_couriers");
        }
    }
}
