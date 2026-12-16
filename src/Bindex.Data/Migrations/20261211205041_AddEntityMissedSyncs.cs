using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bindex.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEntityMissedSyncs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "missed_syncs",
                table: "entities",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "missed_syncs",
                table: "entities");
        }
    }
}
