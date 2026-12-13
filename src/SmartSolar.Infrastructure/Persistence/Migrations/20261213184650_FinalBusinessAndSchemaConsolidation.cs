using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Final business and schema consolidation (2026-12-14, REVIEW BEFORE APPLYING — not applied to any shared database). The only schema change the final
    /// business needs: SmartSolar uses the CURRENT administrative catalog only, so the pre-2025 conversion table <c>administrative_legacy_commune_map</c>
    /// (backing the removed <c>GET /api/administrative-units/legacy-lookup</c>) and the import-history table <c>administrative_catalog_import</c> are
    /// dropped. administrative_province / administrative_commune / operational_zone / operational_zone_commune / technician_zone_membership, every property
    /// site, address code and reference point are untouched. The automatic disaster-protection entitlement needs NO schema change (disaster_claim keeps its
    /// statuses, history and support ledger; pending claims are re-evaluated by the application, never approved here).
    /// DATA LOSS: every row of the two tables (measure with guides/sql/FINAL_BUSINESS_AND_SCHEMA_CONSOLIDATION_PREFLIGHT_READONLY.sql; export them first
    /// if they must be kept). Down re-creates both tables EMPTY: their rows are not restorable (the conversion data stays in git history; re-run an import
    /// with an older build to repopulate). Rolling deploy: an API build older than this change reads the legacy map on the legacy-lookup route and
    /// writes the import history in the catalog CLI — apply only when no older build serves the database.
    /// </summary>
    public partial class FinalBusinessAndSchemaConsolidation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "administrative_catalog_import");

            migrationBuilder.DropTable(
                name: "administrative_legacy_commune_map");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "administrative_catalog_import",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    applied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    applied_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    counts = table.Column<string>(type: "jsonb", nullable: false),
                    dataset_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    files_sha256 = table.Column<string>(type: "jsonb", nullable: false),
                    notes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    source_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    source_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    validated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_administrative_catalog_import", x => x.id);
                    table.CheckConstraint("ck_administrative_catalog_import_applied", "(status = 'APPLIED') = (applied_at IS NOT NULL)");
                    table.CheckConstraint("ck_administrative_catalog_import_status", "status IN ('VALIDATED', 'APPLIED', 'REJECTED')");
                });

            migrationBuilder.CreateTable(
                name: "administrative_legacy_commune_map",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    commune_code = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                    dataset_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    legacy_commune_code = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: true),
                    legacy_commune_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    legacy_commune_search_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    legacy_district_code = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    legacy_district_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    legacy_district_search_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    legacy_province_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    legacy_province_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    match_key = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    merge_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    source_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_administrative_legacy_commune_map", x => x.id);
                    table.CheckConstraint("ck_administrative_legacy_commune_map_commune_pair", "(legacy_commune_code IS NULL) = (legacy_commune_name IS NULL) AND (legacy_commune_name IS NULL) = (legacy_commune_search_name IS NULL)");
                    table.CheckConstraint("ck_administrative_legacy_commune_map_legacy_commune_code", "legacy_commune_code IS NULL OR (length(legacy_commune_code) = 5 AND substr(legacy_commune_code, 1, 1) BETWEEN '0' AND '9' AND substr(legacy_commune_code, 2, 1) BETWEEN '0' AND '9' AND substr(legacy_commune_code, 3, 1) BETWEEN '0' AND '9' AND substr(legacy_commune_code, 4, 1) BETWEEN '0' AND '9' AND substr(legacy_commune_code, 5, 1) BETWEEN '0' AND '9')");
                    table.CheckConstraint("ck_administrative_legacy_commune_map_legacy_district_code", "length(legacy_district_code) = 3 AND substr(legacy_district_code, 1, 1) BETWEEN '0' AND '9' AND substr(legacy_district_code, 2, 1) BETWEEN '0' AND '9' AND substr(legacy_district_code, 3, 1) BETWEEN '0' AND '9'");
                    table.CheckConstraint("ck_administrative_legacy_commune_map_legacy_province_code", "length(legacy_province_code) = 2 AND substr(legacy_province_code, 1, 1) BETWEEN '0' AND '9' AND substr(legacy_province_code, 2, 1) BETWEEN '0' AND '9'");
                    table.CheckConstraint("ck_administrative_legacy_commune_map_match_key", "match_key = legacy_district_code || ':' || COALESCE(legacy_commune_code, '-')");
                    table.CheckConstraint("ck_administrative_legacy_commune_map_merge_type", "merge_type IN ('WHOLE', 'PARTIAL', 'UNCHANGED')");
                    table.ForeignKey(
                        name: "fk_administrative_legacy_commune_map_commune",
                        column: x => x.commune_code,
                        principalTable: "administrative_commune",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_administrative_catalog_import_dataset_key",
                table: "administrative_catalog_import",
                column: "dataset_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_administrative_legacy_commune_map_commune_search_name",
                table: "administrative_legacy_commune_map",
                column: "legacy_commune_search_name");

            migrationBuilder.CreateIndex(
                name: "ix_administrative_legacy_commune_map_district_search_name",
                table: "administrative_legacy_commune_map",
                column: "legacy_district_search_name");

            migrationBuilder.CreateIndex(
                name: "ix_administrative_legacy_commune_map_legacy_commune_code",
                table: "administrative_legacy_commune_map",
                column: "legacy_commune_code");

            migrationBuilder.CreateIndex(
                name: "ix_administrative_legacy_commune_map_legacy_district_code",
                table: "administrative_legacy_commune_map",
                column: "legacy_district_code");

            migrationBuilder.CreateIndex(
                name: "ux_administrative_legacy_commune_map_commune_match_key",
                table: "administrative_legacy_commune_map",
                columns: new[] { "commune_code", "match_key" },
                unique: true);
        }
    }
}
