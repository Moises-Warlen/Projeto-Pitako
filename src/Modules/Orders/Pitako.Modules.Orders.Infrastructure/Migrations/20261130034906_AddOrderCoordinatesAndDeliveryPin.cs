using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pitako.Modules.Orders.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderCoordinatesAndDeliveryPin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "delivery_pin_code",
                schema: "orders",
                table: "orders",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "delivery_pin_consumed_at_utc",
                schema: "orders",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "delivery_pin_expires_at_utc",
                schema: "orders",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "delivery_pin_failed_attempts",
                schema: "orders",
                table: "orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "delivery_pin_locked_until_utc",
                schema: "orders",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "destination_latitude",
                schema: "orders",
                table: "orders",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "destination_longitude",
                schema: "orders",
                table: "orders",
                type: "double precision",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "delivery_pin_code",
                schema: "orders",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "delivery_pin_consumed_at_utc",
                schema: "orders",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "delivery_pin_expires_at_utc",
                schema: "orders",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "delivery_pin_failed_attempts",
                schema: "orders",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "delivery_pin_locked_until_utc",
                schema: "orders",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "destination_latitude",
                schema: "orders",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "destination_longitude",
                schema: "orders",
                table: "orders");
        }
    }
}
