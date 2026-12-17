using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bindex.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSourceRegistry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "connection_ref",
                table: "sources",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "enabled",
                table: "sources",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "last_error",
                table: "sources",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_status",
                table: "sources",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_sync_at",
                table: "sources",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "mapping_yaml",
                table: "sources",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "paused_reason",
                table: "sources",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "schedule_minutes",
                table: "sources",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "schema_fingerprint",
                table: "sources",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "settings",
                table: "sources",
                type: "jsonb",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "connection_ref",
                table: "sources");

            migrationBuilder.DropColumn(
                name: "enabled",
                table: "sources");

            migrationBuilder.DropColumn(
                name: "last_error",
                table: "sources");

            migrationBuilder.DropColumn(
                name: "last_status",
                table: "sources");

            migrationBuilder.DropColumn(
                name: "last_sync_at",
                table: "sources");

            migrationBuilder.DropColumn(
                name: "mapping_yaml",
                table: "sources");

            migrationBuilder.DropColumn(
                name: "paused_reason",
                table: "sources");

            migrationBuilder.DropColumn(
                name: "schedule_minutes",
                table: "sources");

            migrationBuilder.DropColumn(
                name: "schema_fingerprint",
                table: "sources");

            migrationBuilder.DropColumn(
                name: "settings",
                table: "sources");
        }
    }
}
