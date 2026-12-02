using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pitako.Modules.MasterPanel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMasterEvolutionBillingGatewayAndSaasFinance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "auto_renew",
                schema: "master",
                table: "subscriptions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "grace_period_days",
                schema: "master",
                table: "subscriptions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "last_notified_due_key",
                schema: "master",
                table: "subscriptions",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "next_billing_attempt_utc",
                schema: "master",
                table: "subscriptions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "boleto_digitable_line",
                schema: "master",
                table: "subscription_invoices",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_payment_url",
                schema: "master",
                table: "subscription_invoices",
                type: "character varying(600)",
                maxLength: 600,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "payment_gateway_provider",
                schema: "master",
                table: "subscription_invoices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pix_copy_paste",
                schema: "master",
                table: "subscription_invoices",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "billing_webhook_events",
                schema: "master",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    external_event_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    signature_valid = table.Column<bool>(type: "boolean", nullable: false),
                    event_type = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: true),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    error_message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    received_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    processed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_billing_webhook_events", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "saas_cash_flow_ledger",
                schema: "master",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    financial_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    direction = table.Column<int>(type: "integer", nullable: false),
                    category = table.Column<int>(type: "integer", nullable: false),
                    description = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    payment_method = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_saas_cash_flow_ledger", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "saas_financial_audit_logs",
                schema: "master",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    entity_type = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    before_json = table.Column<string>(type: "text", nullable: true),
                    after_json = table.Column<string>(type: "text", nullable: false),
                    reason = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    ip_address = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_saas_financial_audit_logs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "saas_financial_entries",
                schema: "master",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    category = table.Column<int>(type: "integer", nullable: false),
                    description = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    counterparty_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    document_reference = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    due_date_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    settled_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    payment_method = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    source_invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_saas_financial_entries", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_billing_webhook_events_provider_external_event_id",
                schema: "master",
                table: "billing_webhook_events",
                columns: new[] { "provider", "external_event_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_billing_webhook_events_received_at_utc",
                schema: "master",
                table: "billing_webhook_events",
                column: "received_at_utc");

            migrationBuilder.CreateIndex(
                name: "IX_saas_cash_flow_ledger_financial_entry_id",
                schema: "master",
                table: "saas_cash_flow_ledger",
                column: "financial_entry_id");

            migrationBuilder.CreateIndex(
                name: "IX_saas_cash_flow_ledger_occurred_at_utc_direction",
                schema: "master",
                table: "saas_cash_flow_ledger",
                columns: new[] { "occurred_at_utc", "direction" });

            migrationBuilder.CreateIndex(
                name: "IX_saas_financial_audit_logs_entity_type_entity_id",
                schema: "master",
                table: "saas_financial_audit_logs",
                columns: new[] { "entity_type", "entity_id" });

            migrationBuilder.CreateIndex(
                name: "IX_saas_financial_audit_logs_occurred_at_utc",
                schema: "master",
                table: "saas_financial_audit_logs",
                column: "occurred_at_utc");

            migrationBuilder.CreateIndex(
                name: "IX_saas_financial_entries_customer_account_id",
                schema: "master",
                table: "saas_financial_entries",
                column: "customer_account_id");

            migrationBuilder.CreateIndex(
                name: "IX_saas_financial_entries_kind_status_due_date_utc",
                schema: "master",
                table: "saas_financial_entries",
                columns: new[] { "kind", "status", "due_date_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_saas_financial_entries_source_invoice_id",
                schema: "master",
                table: "saas_financial_entries",
                column: "source_invoice_id",
                unique: true,
                filter: "\"source_invoice_id\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "billing_webhook_events",
                schema: "master");

            migrationBuilder.DropTable(
                name: "saas_cash_flow_ledger",
                schema: "master");

            migrationBuilder.DropTable(
                name: "saas_financial_audit_logs",
                schema: "master");

            migrationBuilder.DropTable(
                name: "saas_financial_entries",
                schema: "master");

            migrationBuilder.DropColumn(
                name: "auto_renew",
                schema: "master",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "grace_period_days",
                schema: "master",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "last_notified_due_key",
                schema: "master",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "next_billing_attempt_utc",
                schema: "master",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "boleto_digitable_line",
                schema: "master",
                table: "subscription_invoices");

            migrationBuilder.DropColumn(
                name: "external_payment_url",
                schema: "master",
                table: "subscription_invoices");

            migrationBuilder.DropColumn(
                name: "payment_gateway_provider",
                schema: "master",
                table: "subscription_invoices");

            migrationBuilder.DropColumn(
                name: "pix_copy_paste",
                schema: "master",
                table: "subscription_invoices");
        }
    }
}
