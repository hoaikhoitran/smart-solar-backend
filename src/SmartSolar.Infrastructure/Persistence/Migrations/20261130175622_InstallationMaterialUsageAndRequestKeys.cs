using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InstallationMaterialUsageAndRequestKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "installation_material_usage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    contracted = table.Column<bool>(type: "boolean", nullable: false),
                    unit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_installation_material_usage", x => x.id);
                    table.CheckConstraint("ck_installation_material_usage_quantity", "quantity >= 0 AND quantity <= 1000000");
                    table.ForeignKey(
                        name: "fk_installation_material_usage_product",
                        column: x => x.product_id,
                        principalTable: "product",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_installation_material_usage_project",
                        column: x => x.project_id,
                        principalTable: "installation_project",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_installation_material_usage_recorded_by",
                        column: x => x.recorded_by_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_installation_material_usage_updated_by",
                        column: x => x.updated_by_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "installation_request_key",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    request_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    request_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    result_revision = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_installation_request_key", x => x.id);
                    table.CheckConstraint("ck_installation_request_key_operation", "operation IN ('REGISTER_ASSETS')");
                    table.ForeignKey(
                        name: "fk_installation_request_key_actor",
                        column: x => x.actor_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_installation_request_key_project",
                        column: x => x.project_id,
                        principalTable: "installation_project",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_installation_material_usage_product",
                table: "installation_material_usage",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "IX_installation_material_usage_recorded_by_user_id",
                table: "installation_material_usage",
                column: "recorded_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_installation_material_usage_updated_by_user_id",
                table: "installation_material_usage",
                column: "updated_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_installation_material_usage_project_product",
                table: "installation_material_usage",
                columns: new[] { "project_id", "product_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_installation_request_key_project",
                table: "installation_request_key",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ux_installation_request_key_scope",
                table: "installation_request_key",
                columns: new[] { "actor_user_id", "project_id", "operation", "request_key" },
                unique: true);

            // Same as every application table: no access through the Supabase Data API roles (the API connects as the owner).
            migrationBuilder.Sql("ALTER TABLE public.installation_material_usage ENABLE ROW LEVEL SECURITY;");
            migrationBuilder.Sql("ALTER TABLE public.installation_request_key ENABLE ROW LEVEL SECURITY;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "installation_material_usage");

            migrationBuilder.DropTable(
                name: "installation_request_key");
        }
    }
}
