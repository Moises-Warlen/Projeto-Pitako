using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pitako.Modules.MasterPanel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRecurringCardPaymentToSubscriptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "billing_payment_mode",
                schema: "master",
                table: "subscriptions",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "PixOrBoleto");

            migrationBuilder.AddColumn<string>(
                name: "gateway_customer_id",
                schema: "master",
                table: "subscriptions",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "recurring_card_brand",
                schema: "master",
                table: "subscriptions",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "recurring_card_last4",
                schema: "master",
                table: "subscriptions",
                type: "character varying(4)",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "recurring_card_token_id",
                schema: "master",
                table: "subscriptions",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "billing_payment_mode",
                schema: "master",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "gateway_customer_id",
                schema: "master",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "recurring_card_brand",
                schema: "master",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "recurring_card_last4",
                schema: "master",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "recurring_card_token_id",
                schema: "master",
                table: "subscriptions");
        }
    }
}
