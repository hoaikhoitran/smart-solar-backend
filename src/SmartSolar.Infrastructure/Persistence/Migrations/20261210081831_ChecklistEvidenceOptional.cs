using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChecklistEvidenceOptional : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_installation_checklist_item_evidence",
                table: "installation_checklist_item");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_installation_checklist_item_evidence",
                table: "installation_checklist_item",
                sql: "status <> 'SATISFIED' OR evidence_file_id IS NOT NULL");
        }
    }
}
