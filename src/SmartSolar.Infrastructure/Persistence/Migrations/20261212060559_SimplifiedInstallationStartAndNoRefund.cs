using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Simplified installation workflow and no refunds (2026-12-12).
    /// <list type="bullet">
    /// <item>The survey carries the technician's fire-safety (PCCC) assessment, the legal documents the site needs and the confirmation of a conditional conclusion.</item>
    /// <item>The project carries the technician's on-site safety check; the retired Manager readiness columns stay as history (their V3 default is dropped).</item>
    /// <item>Money received but not applied is recorded in <c>unapplied_payment</c> (a record, not a refund). The historical unapplied rows of
    /// <c>refund_record</c> (PENDING_APPROVAL "received but not applied") are carried over with their id; <c>refund_record</c> itself is not changed or
    /// deleted (history, including any Business V3 failed-repair refund still APPROVED: reported by the preflight, never executed).</item>
    /// </list>
    /// Additive and backward compatible with the previous API (nullable columns, new table). Down is refused once new-model data exists.
    /// </summary>
    public partial class SimplifiedInstallationStartAndNoRefund : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "conditions_confirmation_note",
                table: "onsite_survey_report",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "conditions_confirmed_at",
                table: "onsite_survey_report",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "conditions_confirmed_by_user_id",
                table: "onsite_survey_report",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "conditions_confirmed_version",
                table: "onsite_survey_report",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "fire_safety_suitability",
                table: "onsite_survey_report",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "required_permits",
                table: "onsite_survey_report",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "safety_check_assignment_id",
                table: "installation_project",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "safety_check_note",
                table: "installation_project",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "safety_check_status",
                table: "installation_project",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "safety_checked_at",
                table: "installation_project",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "safety_checked_by_user_id",
                table: "installation_project",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "unapplied_payment",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    payment_attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payment_attempt_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: true),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quotation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    legacy_refund_record_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_unapplied_payment", x => x.id);
                    table.CheckConstraint("ck_unapplied_payment_amount", "amount > 0");
                    table.ForeignKey(
                        name: "fk_unapplied_payment_customer",
                        column: x => x.customer_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_unapplied_payment_payment_attempt",
                        column: x => x.payment_attempt_id,
                        principalTable: "payment_attempt",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_unapplied_payment_payment_attempt_item",
                        column: x => x.payment_attempt_item_id,
                        principalTable: "payment_attempt_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_onsite_survey_report_conditions_confirmed_by_user_id",
                table: "onsite_survey_report",
                column: "conditions_confirmed_by_user_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_onsite_survey_report_conditions_confirmation",
                table: "onsite_survey_report",
                sql: "(conditions_confirmed_version IS NULL) = (conditions_confirmed_at IS NULL) AND (conditions_confirmed_version IS NULL) = (conditions_confirmed_by_user_id IS NULL) AND (conditions_confirmed_version IS NULL OR (conditions_confirmed_version BETWEEN 1 AND version AND conditions_confirmation_note IS NOT NULL))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_onsite_survey_report_fire_safety_suitability",
                table: "onsite_survey_report",
                sql: "fire_safety_suitability IS NULL OR fire_safety_suitability IN ('SUITABLE', 'SUITABLE_WITH_CONDITIONS', 'NOT_SUITABLE')");

            migrationBuilder.CreateIndex(
                name: "IX_installation_project_safety_check_assignment_id",
                table: "installation_project",
                column: "safety_check_assignment_id");

            migrationBuilder.CreateIndex(
                name: "IX_installation_project_safety_checked_by_user_id",
                table: "installation_project",
                column: "safety_checked_by_user_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_installation_project_safety_check",
                table: "installation_project",
                sql: "safety_check_status IS NULL OR (safety_check_status IN ('CONFIRMED', 'ISSUE_REPORTED') AND safety_checked_at IS NOT NULL AND safety_checked_by_user_id IS NOT NULL AND safety_check_assignment_id IS NOT NULL AND (safety_check_status <> 'ISSUE_REPORTED' OR safety_check_note IS NOT NULL))");

            migrationBuilder.CreateIndex(
                name: "IX_unapplied_payment_customer_user_id",
                table: "unapplied_payment",
                column: "customer_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_unapplied_payment_payment_attempt",
                table: "unapplied_payment",
                column: "payment_attempt_id");

            migrationBuilder.CreateIndex(
                name: "IX_unapplied_payment_payment_attempt_item_id",
                table: "unapplied_payment",
                column: "payment_attempt_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_unapplied_payment_recorded_at",
                table: "unapplied_payment",
                columns: new[] { "recorded_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ux_unapplied_payment_legacy_refund_record",
                table: "unapplied_payment",
                column: "legacy_refund_record_id",
                unique: true,
                filter: "legacy_refund_record_id IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_installation_project_safety_check_assignment",
                table: "installation_project",
                column: "safety_check_assignment_id",
                principalTable: "installation_assignment",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_installation_project_safety_checked_by",
                table: "installation_project",
                column: "safety_checked_by_user_id",
                principalTable: "user_account",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_onsite_survey_report_conditions_confirmed_by",
                table: "onsite_survey_report",
                column: "conditions_confirmed_by_user_id",
                principalTable: "user_account",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                // The retired readiness gate no longer applies: new projects carry no readiness status (the column stays as history).
                migrationBuilder.Sql("ALTER TABLE installation_project ALTER COLUMN readiness_status DROP DEFAULT;");
                // Historical unapplied money (written as refund_record "refund requests" before 2026-12-12) is carried over to the ledger; idempotent.
                migrationBuilder.Sql(@"
INSERT INTO unapplied_payment (id, payment_attempt_id, payment_attempt_item_id, customer_user_id, contract_id, subscription_id, quotation_id, amount, reason,
                               recorded_at, legacy_refund_record_id)
SELECT gen_random_uuid(), r.payment_attempt_id, NULL, r.customer_user_id, a.contract_id, r.subscription_id, r.quotation_id, r.original_amount,
       left(r.reason, 1000), r.created_at, r.id
FROM refund_record r
JOIN payment_attempt a ON a.id = r.payment_attempt_id
WHERE r.status = 'PENDING_APPROVAL' AND r.original_amount > 0 AND r.reason LIKE '%received but not applied%'
  AND NOT EXISTS (SELECT 1 FROM unapplied_payment u WHERE u.legacy_refund_record_id = r.id);");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                // Lossless only while nothing of the new model exists: carried-over ledger rows are still in refund_record, anything else would be lost.
                migrationBuilder.Sql(@"
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM unapplied_payment WHERE legacy_refund_record_id IS NULL)
       OR EXISTS (SELECT 1 FROM installation_project WHERE safety_check_status IS NOT NULL)
       OR EXISTS (SELECT 1 FROM onsite_survey_report
                  WHERE fire_safety_suitability IS NOT NULL OR required_permits IS NOT NULL OR conditions_confirmed_version IS NOT NULL) THEN
        RAISE EXCEPTION 'SimplifiedInstallationStartAndNoRefund Down refused: unapplied payments, site safety checks or survey assessments of the simplified workflow exist'
            USING ERRCODE = 'check_violation';
    END IF;
END $$;");
                migrationBuilder.Sql("ALTER TABLE installation_project ALTER COLUMN readiness_status SET DEFAULT 'PENDING';");
            }

            migrationBuilder.DropForeignKey(
                name: "fk_installation_project_safety_check_assignment",
                table: "installation_project");

            migrationBuilder.DropForeignKey(
                name: "fk_installation_project_safety_checked_by",
                table: "installation_project");

            migrationBuilder.DropForeignKey(
                name: "fk_onsite_survey_report_conditions_confirmed_by",
                table: "onsite_survey_report");

            migrationBuilder.DropTable(
                name: "unapplied_payment");

            migrationBuilder.DropIndex(
                name: "IX_onsite_survey_report_conditions_confirmed_by_user_id",
                table: "onsite_survey_report");

            migrationBuilder.DropCheckConstraint(
                name: "ck_onsite_survey_report_conditions_confirmation",
                table: "onsite_survey_report");

            migrationBuilder.DropCheckConstraint(
                name: "ck_onsite_survey_report_fire_safety_suitability",
                table: "onsite_survey_report");

            migrationBuilder.DropIndex(
                name: "IX_installation_project_safety_check_assignment_id",
                table: "installation_project");

            migrationBuilder.DropIndex(
                name: "IX_installation_project_safety_checked_by_user_id",
                table: "installation_project");

            migrationBuilder.DropCheckConstraint(
                name: "ck_installation_project_safety_check",
                table: "installation_project");

            migrationBuilder.DropColumn(
                name: "conditions_confirmation_note",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "conditions_confirmed_at",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "conditions_confirmed_by_user_id",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "conditions_confirmed_version",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "fire_safety_suitability",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "required_permits",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "safety_check_assignment_id",
                table: "installation_project");

            migrationBuilder.DropColumn(
                name: "safety_check_note",
                table: "installation_project");

            migrationBuilder.DropColumn(
                name: "safety_check_status",
                table: "installation_project");

            migrationBuilder.DropColumn(
                name: "safety_checked_at",
                table: "installation_project");

            migrationBuilder.DropColumn(
                name: "safety_checked_by_user_id",
                table: "installation_project");
        }
    }
}
