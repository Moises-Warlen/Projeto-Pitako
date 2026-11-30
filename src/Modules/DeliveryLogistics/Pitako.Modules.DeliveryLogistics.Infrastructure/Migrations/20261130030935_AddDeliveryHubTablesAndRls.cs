using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Pitako.Modules.DeliveryLogistics.Infrastructure.Persistence;
using Pitako.Persistence;

#nullable disable

namespace Pitako.Modules.DeliveryLogistics.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDeliveryHubTablesAndRls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "delivery_chat_messages",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    courier_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sender_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    courier_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    sender_role = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    order_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    sent_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_delivery_chat_messages", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "delivery_confirmations",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dispatch_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    courier_id = table.Column<Guid>(type: "uuid", nullable: true),
                    order_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    confirmation_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    pin_verified = table.Column<bool>(type: "boolean", nullable: false),
                    photo_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    latitude = table.Column<double>(type: "double precision", nullable: true),
                    longitude = table.Column<double>(type: "double precision", nullable: true),
                    notes = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    confirmed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_delivery_confirmations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "delivery_hub_settings",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    auto_dispatch_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    sla_target_minutes = table.Column<int>(type: "integer", nullable: false),
                    auto_sync_marketplaces = table.Column<bool>(type: "boolean", nullable: false),
                    require_delivery_pin = table.Column<bool>(type: "boolean", nullable: false),
                    require_delivery_photo = table.Column<bool>(type: "boolean", nullable: false),
                    whatsapp_notify_on_dispatch = table.Column<bool>(type: "boolean", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_delivery_hub_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "delivery_shifts",
                schema: "delivery",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    courier_id = table.Column<Guid>(type: "uuid", nullable: true),
                    courier_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    shift_window = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    daily_rate_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    daily_rate_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    days_csv = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_delivery_shifts", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_delivery_chat_messages_tenant_id_sent_at_utc",
                schema: "delivery",
                table: "delivery_chat_messages",
                columns: new[] { "tenant_id", "sent_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_delivery_confirmations_tenant_id_confirmed_at_utc",
                schema: "delivery",
                table: "delivery_confirmations",
                columns: new[] { "tenant_id", "confirmed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_delivery_confirmations_tenant_id_order_id",
                schema: "delivery",
                table: "delivery_confirmations",
                columns: new[] { "tenant_id", "order_id" });

            migrationBuilder.CreateIndex(
                name: "IX_delivery_hub_settings_tenant_id",
                schema: "delivery",
                table: "delivery_hub_settings",
                column: "tenant_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_delivery_shifts_tenant_id_active",
                schema: "delivery",
                table: "delivery_shifts",
                columns: new[] { "tenant_id", "active" });

            if (string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                foreach (var table in HubTables)
                    migrationBuilder.Sql(PostgresRlsSqlGenerator.BuildEnableTenantRlsSql(DeliveryLogisticsDbContext.SchemaName, table));
            }
        }

        private static readonly string[] HubTables =
        [
            "delivery_hub_settings",
            "delivery_shifts",
            "delivery_chat_messages",
            "delivery_confirmations"
        ];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                foreach (var table in HubTables)
                    migrationBuilder.Sql(PostgresRlsSqlGenerator.BuildDisableTenantRlsSql(DeliveryLogisticsDbContext.SchemaName, table));
            }
            migrationBuilder.DropTable(
                name: "delivery_chat_messages",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "delivery_confirmations",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "delivery_hub_settings",
                schema: "delivery");

            migrationBuilder.DropTable(
                name: "delivery_shifts",
                schema: "delivery");
        }
    }
}
