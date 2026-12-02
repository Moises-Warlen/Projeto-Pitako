using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pitako.Modules.Tenants.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTenantSearchIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_tenants_status_segment_code_trade_name",
                schema: "tenants",
                table: "tenants",
                columns: new[] { "status", "segment_code", "trade_name" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_tenants_status_segment_code_trade_name",
                schema: "tenants",
                table: "tenants");
        }
    }
}
