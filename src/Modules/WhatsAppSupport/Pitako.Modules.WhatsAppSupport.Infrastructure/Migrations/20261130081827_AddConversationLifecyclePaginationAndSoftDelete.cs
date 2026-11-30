using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pitako.Modules.WhatsAppSupport.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddConversationLifecyclePaginationAndSoftDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_conversations_tenant_id_channel_config_id_customer_phone",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "archived_at_utc",
                schema: "whatsapp",
                table: "conversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deleted_at_utc",
                schema: "whatsapp",
                table: "conversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by_user_id",
                schema: "whatsapp",
                table: "conversations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "deletion_reason",
                schema: "whatsapp",
                table: "conversations",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_archived",
                schema: "whatsapp",
                table: "conversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "is_deleted",
                schema: "whatsapp",
                table: "conversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "legal_retention_hold",
                schema: "whatsapp",
                table: "conversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reopened_at_utc",
                schema: "whatsapp",
                table: "conversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "reopened_by_user_id",
                schema: "whatsapp",
                table: "conversations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "resolved_by_user_id",
                schema: "whatsapp",
                table: "conversations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "resolved_by_user_name",
                schema: "whatsapp",
                table: "conversations",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "subject_key",
                schema: "whatsapp",
                table: "conversations",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_conversations_tenant_id_channel_config_id_customer_phone_is~",
                schema: "whatsapp",
                table: "conversations",
                columns: new[] { "tenant_id", "channel_config_id", "customer_phone", "is_deleted" });

            migrationBuilder.CreateIndex(
                name: "IX_conversations_tenant_id_is_deleted_is_archived_status_last_~",
                schema: "whatsapp",
                table: "conversations",
                columns: new[] { "tenant_id", "is_deleted", "is_archived", "status", "last_interaction_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_conversations_tenant_id_channel_config_id_customer_phone_is~",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropIndex(
                name: "IX_conversations_tenant_id_is_deleted_is_archived_status_last_~",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "archived_at_utc",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "deleted_at_utc",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "deleted_by_user_id",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "deletion_reason",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "is_archived",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "is_deleted",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "legal_retention_hold",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "reopened_at_utc",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "reopened_by_user_id",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "resolved_by_user_id",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "resolved_by_user_name",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "subject_key",
                schema: "whatsapp",
                table: "conversations");

            migrationBuilder.CreateIndex(
                name: "IX_conversations_tenant_id_channel_config_id_customer_phone",
                schema: "whatsapp",
                table: "conversations",
                columns: new[] { "tenant_id", "channel_config_id", "customer_phone" },
                unique: true);
        }
    }
}
