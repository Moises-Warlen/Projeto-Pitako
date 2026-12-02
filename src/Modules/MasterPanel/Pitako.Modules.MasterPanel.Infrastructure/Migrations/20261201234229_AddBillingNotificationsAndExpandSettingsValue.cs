using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pitako.Modules.MasterPanel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBillingNotificationsAndExpandSettingsValue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "value",
                schema: "master",
                table: "global_settings",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(2000)",
                oldMaxLength: 2000);

            migrationBuilder.CreateTable(
                name: "billing_notifications",
                schema: "master",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: true),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notice_kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    notice_date_key = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    legacy_setting_key = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    channel = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    recipient = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    subject = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    body_text = table.Column<string>(type: "text", nullable: false),
                    delivery_status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    error_detail = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    is_legacy_migrated = table.Column<bool>(type: "boolean", nullable: false),
                    is_read = table.Column<bool>(type: "boolean", nullable: false),
                    sent_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_billing_notifications", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_billing_notifications_channel_sent_at_utc",
                schema: "master",
                table: "billing_notifications",
                columns: new[] { "channel", "sent_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_billing_notifications_legacy_setting_key",
                schema: "master",
                table: "billing_notifications",
                column: "legacy_setting_key",
                unique: true,
                filter: "\"legacy_setting_key\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_billing_notifications_sent_at_utc",
                schema: "master",
                table: "billing_notifications",
                column: "sent_at_utc");

            migrationBuilder.CreateIndex(
                name: "IX_billing_notifications_subscription_id_notice_kind_notice_da~",
                schema: "master",
                table: "billing_notifications",
                columns: new[] { "subscription_id", "notice_kind", "notice_date_key", "channel" },
                unique: true,
                filter: "\"subscription_id\" IS NOT NULL AND \"notice_date_key\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "billing_notifications",
                schema: "master");

            // Mantém master.global_settings.value como TEXT no rollback para evitar erro de estouro (>2000 caracteres)
            // ou truncamento destrutivo caso já existam JSONs extensos salvos (ex.: segmentos customizados / templates).
        }
    }
}
