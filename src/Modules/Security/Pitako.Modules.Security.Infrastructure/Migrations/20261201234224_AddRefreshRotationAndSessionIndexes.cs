using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pitako.Modules.Security.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRefreshRotationAndSessionIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_activity_utc",
                schema: "security",
                table: "user_sessions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "refresh_token_expires_at_utc",
                schema: "security",
                table: "user_sessions",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<Guid>(
                name: "replaced_by_session_id",
                schema: "security",
                table: "user_sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "session_family_id",
                schema: "security",
                table: "user_sessions",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateIndex(
                name: "IX_user_sessions_session_family_id",
                schema: "security",
                table: "user_sessions",
                column: "session_family_id");

            migrationBuilder.CreateIndex(
                name: "IX_user_sessions_tenant_id_revoked_at_utc",
                schema: "security",
                table: "user_sessions",
                columns: new[] { "tenant_id", "revoked_at_utc" });

            migrationBuilder.Sql("""
                UPDATE security.user_sessions
                SET session_family_id = id
                WHERE session_family_id = '00000000-0000-0000-0000-000000000000';

                UPDATE security.user_sessions
                SET refresh_token_expires_at_utc = expires_at_utc
                WHERE refresh_token_expires_at_utc <= '1900-01-01T00:00:00Z';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_user_sessions_session_family_id",
                schema: "security",
                table: "user_sessions");

            migrationBuilder.DropIndex(
                name: "IX_user_sessions_tenant_id_revoked_at_utc",
                schema: "security",
                table: "user_sessions");

            migrationBuilder.DropColumn(
                name: "last_activity_utc",
                schema: "security",
                table: "user_sessions");

            migrationBuilder.DropColumn(
                name: "refresh_token_expires_at_utc",
                schema: "security",
                table: "user_sessions");

            migrationBuilder.DropColumn(
                name: "replaced_by_session_id",
                schema: "security",
                table: "user_sessions");

            migrationBuilder.DropColumn(
                name: "session_family_id",
                schema: "security",
                table: "user_sessions");
        }
    }
}
