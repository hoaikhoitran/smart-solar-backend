using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PvgisDatasetSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pvgis_dataset_snapshot",
                columns: table => new
                {
                    cache_key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    payload = table.Column<byte[]>(type: "bytea", nullable: false),
                    payload_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    stored_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pvgis_dataset_snapshot", x => x.cache_key);
                    table.CheckConstraint("ck_pvgis_dataset_snapshot_kind", "kind IN ('REGIONAL_PV', 'PVCALC', 'HOURLY')");
                    table.CheckConstraint("ck_pvgis_dataset_snapshot_payload_sha256_length", "length(payload_sha256) = 64");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pvgis_dataset_snapshot");
        }
    }
}
