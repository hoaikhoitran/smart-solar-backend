using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// 2026-12-18 hotfix: <c>selected_simulation.algorithm_version</c> varchar(30) → varchar(64). <c>AlgorithmVersions.Current</c>
    /// ("layout-v2+shading-v1+hcm2025-regional-v1", 40 characters) did not fit, so selecting a simulation failed with PostgreSQL 22001 (HTTP 500).
    /// Non-destructive: widening a varchar is a catalog-only change in PostgreSQL (no table rewrite, no row changed), and older API builds keep working.
    /// Down refuses — instead of truncating — while a longer version string is stored.
    /// </summary>
    public partial class SelectedSimulationAlgorithmVersionLength : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "algorithm_version",
                table: "selected_simulation",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(30)",
                oldMaxLength: 30);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Never truncate the stored algorithm version on rollback.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM selected_simulation WHERE char_length(algorithm_version) > 30) THEN
                        RAISE EXCEPTION 'selected_simulation.algorithm_version holds values longer than 30 characters; rolling back to varchar(30) would truncate them.';
                    END IF;
                END $$;
                """);
            migrationBuilder.AlterColumn<string>(
                name: "algorithm_version",
                table: "selected_simulation",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64);
        }
    }
}
