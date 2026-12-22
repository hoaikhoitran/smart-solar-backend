using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// 2026-12-21 replacement purchase survey reuse: a customer-paid replacement's survey is the original installation's completed survey, reused when the
    /// purchase opens, with no survey appointment (none takes place). Additive and backward compatible with the deployed API:
    /// <list type="bullet">
    /// <item>onsite_survey_report.appointment_id becomes nullable. The composite FK fk_onsite_survey_report_appointment_survey (MATCH SIMPLE) still checks every
    /// report that has an appointment.</item>
    /// <item>reused_from_report_id (restrict FK to onsite_survey_report, indexed) and reused_from_version name the reused survey and its version, paired by a
    /// CHECK. A report without an appointment must be a COMPLETED reuse (ck_onsite_survey_report_appointment_or_reuse), so no survey can be in progress
    /// without an appointment.</item>
    /// <item>fk_onsite_survey_report_survey_request (restrict, raw SQL): onsite_survey_report.survey_request_id → survey_request(id). The FK normalization
    /// (RedundantForeignKeyReduction) removed the single-column FK because the composite appointment FK covered it; MATCH SIMPLE skips that FK for a
    /// report without an appointment, so the direct FK keeps the purchase's report, quotation and contract chains enforced. Existing rows satisfy it
    /// (they satisfied the covering chain).</item>
    /// </list>
    /// An older API build inserts reports with an appointment and without the new columns: every new CHECK accepts them. It cannot read a report without
    /// an appointment (EF maps a non-nullable Guid), which only exists once this build opens a purchase. Down refuses while such a report exists, because
    /// the previous schema cannot represent it; nothing is deleted.
    /// </summary>
    public partial class ReplacementSurveyReuse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.AlterColumn<Guid>(
                name: "appointment_id",
                table: "onsite_survey_report",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "reused_from_report_id",
                table: "onsite_survey_report",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "reused_from_version",
                table: "onsite_survey_report",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_onsite_survey_report_reused_from",
                table: "onsite_survey_report",
                column: "reused_from_report_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_onsite_survey_report_appointment_or_reuse",
                table: "onsite_survey_report",
                sql: "appointment_id IS NOT NULL OR (reused_from_report_id IS NOT NULL AND status = 'COMPLETED')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_onsite_survey_report_reuse_not_self",
                table: "onsite_survey_report",
                sql: "reused_from_report_id IS NULL OR reused_from_report_id <> id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_onsite_survey_report_reuse_paired",
                table: "onsite_survey_report",
                sql: "(reused_from_report_id IS NULL) = (reused_from_version IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_onsite_survey_report_reuse_version",
                table: "onsite_survey_report",
                sql: "reused_from_version IS NULL OR reused_from_version >= 1");

            migrationBuilder.AddForeignKey(
                name: "fk_onsite_survey_report_reused_from",
                table: "onsite_survey_report",
                column: "reused_from_report_id",
                principalTable: "onsite_survey_report",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                ALTER TABLE public.onsite_survey_report ADD CONSTRAINT fk_onsite_survey_report_survey_request
                    FOREIGN KEY (survey_request_id) REFERENCES public.survey_request (id) ON DELETE RESTRICT;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The previous schema cannot represent a reused survey without an appointment: refuse instead of deleting or corrupting it.
            migrationBuilder.Sql("""
                SET LOCAL lock_timeout = '5s';
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM public.onsite_survey_report WHERE appointment_id IS NULL) THEN
                        RAISE EXCEPTION 'onsite_survey_report holds replacement purchase surveys without an appointment; the previous schema cannot represent them.';
                    END IF;
                END $$;
                ALTER TABLE public.onsite_survey_report DROP CONSTRAINT IF EXISTS fk_onsite_survey_report_survey_request;
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_onsite_survey_report_reused_from",
                table: "onsite_survey_report");

            migrationBuilder.DropIndex(
                name: "ix_onsite_survey_report_reused_from",
                table: "onsite_survey_report");

            migrationBuilder.DropCheckConstraint(
                name: "ck_onsite_survey_report_appointment_or_reuse",
                table: "onsite_survey_report");

            migrationBuilder.DropCheckConstraint(
                name: "ck_onsite_survey_report_reuse_not_self",
                table: "onsite_survey_report");

            migrationBuilder.DropCheckConstraint(
                name: "ck_onsite_survey_report_reuse_paired",
                table: "onsite_survey_report");

            migrationBuilder.DropCheckConstraint(
                name: "ck_onsite_survey_report_reuse_version",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "reused_from_report_id",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "reused_from_version",
                table: "onsite_survey_report");

            migrationBuilder.AlterColumn<Guid>(
                name: "appointment_id",
                table: "onsite_survey_report",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
