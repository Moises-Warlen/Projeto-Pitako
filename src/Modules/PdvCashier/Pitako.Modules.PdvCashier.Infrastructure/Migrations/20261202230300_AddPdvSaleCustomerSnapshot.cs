using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pitako.Modules.PdvCashier.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPdvSaleCustomerSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "customer_cpf",
                schema: "pdv",
                table: "pdv_sales",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "customer_name",
                schema: "pdv",
                table: "pdv_sales",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "items_snapshot_json",
                schema: "pdv",
                table: "pdv_sales",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "operator_name",
                schema: "pdv",
                table: "pdv_sales",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "customer_cpf",
                schema: "pdv",
                table: "pdv_sales");

            migrationBuilder.DropColumn(
                name: "customer_name",
                schema: "pdv",
                table: "pdv_sales");

            migrationBuilder.DropColumn(
                name: "items_snapshot_json",
                schema: "pdv",
                table: "pdv_sales");

            migrationBuilder.DropColumn(
                name: "operator_name",
                schema: "pdv",
                table: "pdv_sales");
        }
    }
}
