using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pitako.Modules.Weighing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddScaleConnectionStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "connection_status",
                schema: "weighing",
                table: "scale_devices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_checked_at_utc",
                schema: "weighing",
                table: "scale_devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_connected_at_utc",
                schema: "weighing",
                table: "scale_devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_status_message",
                schema: "weighing",
                table: "scale_devices",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "last_weight_grams",
                schema: "weighing",
                table: "scale_devices",
                type: "numeric(18,3)",
                precision: 18,
                scale: 3,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "connection_status",
                schema: "weighing",
                table: "scale_devices");

            migrationBuilder.DropColumn(
                name: "last_checked_at_utc",
                schema: "weighing",
                table: "scale_devices");

            migrationBuilder.DropColumn(
                name: "last_connected_at_utc",
                schema: "weighing",
                table: "scale_devices");

            migrationBuilder.DropColumn(
                name: "last_status_message",
                schema: "weighing",
                table: "scale_devices");

            migrationBuilder.DropColumn(
                name: "last_weight_grams",
                schema: "weighing",
                table: "scale_devices");
        }
    }
}
