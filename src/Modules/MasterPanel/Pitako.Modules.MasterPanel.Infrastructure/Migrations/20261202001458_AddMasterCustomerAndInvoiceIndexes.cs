using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pitako.Modules.MasterPanel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMasterCustomerAndInvoiceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_subscription_invoices_status_due_date_utc",
                schema: "master",
                table: "subscription_invoices",
                columns: new[] { "status", "due_date_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_customer_accounts_billing_email",
                schema: "master",
                table: "customer_accounts",
                column: "billing_email");

            migrationBuilder.CreateIndex(
                name: "IX_customer_accounts_status_name",
                schema: "master",
                table: "customer_accounts",
                columns: new[] { "status", "name" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_subscription_invoices_status_due_date_utc",
                schema: "master",
                table: "subscription_invoices");

            migrationBuilder.DropIndex(
                name: "IX_customer_accounts_billing_email",
                schema: "master",
                table: "customer_accounts");

            migrationBuilder.DropIndex(
                name: "IX_customer_accounts_status_name",
                schema: "master",
                table: "customer_accounts");
        }
    }
}
