using Bindex.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bindex.Data.Migrations
{
    /// <summary>
    /// Trigram indexes so that searching by part of a name or key ("smith", "CAM-001") uses an index instead of
    /// reading every entity. Needs the pg_trgm extension, which ships with PostgreSQL and which a database owner
    /// may enable (it is a trusted extension). The indexes are outside the EF model, so model changes never drop them.
    /// </summary>
    [DbContext(typeof(BindexDbContext))]
    [Migration("20261221210000_AddSearchIndexes")]
    public partial class AddSearchIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS pg_trgm;");
            migrationBuilder.Sql(
                "CREATE INDEX IF NOT EXISTS ix_entity_versions_current_display_name_trgm " +
                "ON entity_versions USING gin (display_name gin_trgm_ops) WHERE valid_to IS NULL;");
            migrationBuilder.Sql(
                "CREATE INDEX IF NOT EXISTS ix_entities_canonical_key_trgm " +
                "ON entities USING gin (canonical_key gin_trgm_ops);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS ix_entities_canonical_key_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS ix_entity_versions_current_display_name_trgm;");
        }
    }
}
