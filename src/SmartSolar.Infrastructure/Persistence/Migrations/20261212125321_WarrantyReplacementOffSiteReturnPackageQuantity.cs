using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WarrantyReplacementOffSiteReturnPackageQuantity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_service_item_fact_confirmation_fact",
                table: "service_item_fact_confirmation");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_item_fact_confirmation_outcome",
                table: "service_item_fact_confirmation");

            migrationBuilder.DropCheckConstraint(
                name: "ck_equipment_pickup_item_not_repaired",
                table: "equipment_pickup_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_equipment_pickup_item_returned",
                table: "equipment_pickup_item");

            migrationBuilder.AddColumn<bool>(
                name: "replacement_eligible",
                table: "warranty_policy_fault",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "replacement_conditions",
                table: "warranty_policy",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "replacement_duration_months",
                table: "warranty_policy",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "replacement_exclusions",
                table: "warranty_policy",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "replacement_terms_model",
                table: "warranty_policy",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "LEGACY_REMEDY_SCOPE");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "replacement_eligibility_evaluated_at",
                table: "service_item",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "replacement_eligibility_json",
                table: "service_item",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "replacement_eligibility_result",
                table: "service_item",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "covered_serial_number",
                table: "service_coverage_allocation",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "non_operational_reason",
                table: "installed_asset",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "non_operational_since",
                table: "installed_asset",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "handed_back_at",
                table: "equipment_pickup_item",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "return_booked_at",
                table: "equipment_pickup_item",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "return_booking_id",
                table: "equipment_pickup_item",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "return_preferred_starts_at",
                table: "equipment_pickup_item",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "return_ready_at",
                table: "equipment_pickup_item",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "replacement_conditions",
                table: "contract_warranty_item",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "replacement_duration_months",
                table: "contract_warranty_item",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "replacement_exclusions",
                table: "contract_warranty_item",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "replacement_terms_model",
                table: "contract_warranty_item",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "LEGACY_REMEDY_SCOPE");

            migrationBuilder.AddCheckConstraint(
                name: "ck_warranty_policy_fault_replacement",
                table: "warranty_policy_fault",
                sql: "NOT replacement_eligible OR treatment = 'COVERED'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_warranty_policy_replacement",
                table: "warranty_policy",
                sql: "(replacement_duration_months IS NULL AND replacement_conditions IS NULL AND replacement_exclusions IS NULL) OR (category = 'MANUFACTURER' AND replacement_terms_model = 'INDEPENDENT' AND replacement_duration_months BETWEEN 1 AND 600)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_warranty_policy_replacement_model",
                table: "warranty_policy",
                sql: "replacement_terms_model IN ('LEGACY_REMEDY_SCOPE', 'INDEPENDENT')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_item_fact_confirmation_fact",
                table: "service_item_fact_confirmation",
                sql: "fact IN ('CONDITIONS', 'EXCLUSIONS', 'EVIDENCE', 'DEFECT_CAUSE', 'REPLACE_CONDITIONS', 'REPLACE_EXCLUSIONS')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_item_fact_confirmation_outcome",
                table: "service_item_fact_confirmation",
                sql: "(fact = 'CONDITIONS' AND outcome IN ('SATISFIED', 'NOT_SATISFIED')) OR (fact = 'EXCLUSIONS' AND outcome IN ('NOT_APPLICABLE', 'APPLIES')) OR (fact = 'EVIDENCE' AND outcome IN ('SUFFICIENT', 'INSUFFICIENT')) OR (fact = 'DEFECT_CAUSE' AND outcome IN ('PRODUCT_DEFECT', 'NOT_PRODUCT_DEFECT')) OR (fact = 'REPLACE_CONDITIONS' AND outcome IN ('SATISFIED', 'NOT_SATISFIED')) OR (fact = 'REPLACE_EXCLUSIONS' AND outcome IN ('NOT_APPLICABLE', 'APPLIES'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_equipment_pickup_item_not_repaired",
                table: "equipment_pickup_item",
                sql: "repair_outcome IS NULL OR repair_outcome <> 'NOT_REPAIRED' OR (outcome_evidence_id IS NOT NULL AND original_disposition IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_equipment_pickup_item_return_booking",
                table: "equipment_pickup_item",
                sql: "(return_booked_at IS NULL) = (return_preferred_starts_at IS NULL) AND (return_booked_at IS NULL) = (return_booking_id IS NULL) AND (return_booked_at IS NULL OR return_ready_at IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_equipment_pickup_item_returned",
                table: "equipment_pickup_item",
                sql: "status NOT IN ('RETURNED', 'REPLACED') OR (returned_serial_number IS NOT NULL AND return_visit_id IS NOT NULL AND return_photo_evidence_id IS NOT NULL AND return_serial_label_evidence_id IS NOT NULL AND returned_by_user_id IS NOT NULL AND (reinstalled_at IS NOT NULL OR unrepaired_return_authorized_at IS NOT NULL) AND repair_outcome IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_contract_warranty_item_replacement",
                table: "contract_warranty_item",
                sql: "(replacement_duration_months IS NULL AND replacement_conditions IS NULL AND replacement_exclusions IS NULL) OR (status = 'SNAPSHOTTED' AND category = 'MANUFACTURER' AND replacement_terms_model = 'INDEPENDENT' AND replacement_duration_months BETWEEN 1 AND 600)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_contract_warranty_item_replacement_model",
                table: "contract_warranty_item",
                sql: "replacement_terms_model IN ('LEGACY_REMEDY_SCOPE', 'INDEPENDENT')");

            // ---- Legacy data. Operational state only: no contract snapshot, policy, payment, subscription or allocation is modified. Existing policies and
            // contract snapshots get replacement_terms_model = LEGACY_REMEDY_SCOPE from the column default (the previous replacement right is kept as agreed).

            // 1. Off-site devices (acknowledged receipt, still off site) whose return was already decided before customer booking existed are ready to return.
            migrationBuilder.Sql(@"
UPDATE equipment_pickup_item p
SET return_ready_at = COALESCE(p.replacement_approved_at, p.unrepaired_return_authorized_at, p.received_back_at, p.updated_at)
FROM equipment_pickup_receipt r
WHERE r.id = p.receipt_id AND r.status = 'CONFIRMED' AND p.status = 'UNDER_REPAIR' AND p.return_ready_at IS NULL
  AND ((p.repair_outcome = 'REPAIRED' AND p.received_back_at IS NOT NULL)
       OR (p.repair_outcome = 'REPLACED_BY_MANUFACTURER' AND p.replacement_approved_at IS NOT NULL)
       OR (p.repair_outcome = 'NOT_REPAIRED' AND p.unrepaired_return_authorized_at IS NOT NULL));");

            // 2. A repair / rework visit already scheduled or started on such a request stays as it is and IS their return appointment: the ready devices are
            //    recorded as booked on it (booking id = that visit's id), so the customer is not asked to book again and no second visit is created.
            migrationBuilder.Sql(@"
UPDATE equipment_pickup_item p
SET return_booking_id = v.id, return_booked_at = v.created_at, return_preferred_starts_at = v.starts_at
FROM equipment_pickup_receipt r,
     (SELECT DISTINCT ON (request_id) id, request_id, created_at, starts_at
      FROM service_visit
      WHERE status IN ('SCHEDULED', 'IN_PROGRESS') AND purpose IN ('REPAIR', 'REWORK')
      ORDER BY request_id, starts_at DESC) v
WHERE r.id = p.receipt_id AND v.request_id = r.request_id AND r.status = 'CONFIRMED'
  AND p.status = 'UNDER_REPAIR' AND p.return_ready_at IS NOT NULL AND p.return_booked_at IS NULL;");

            // 3. Returns verified before handed_back_at existed: the verification time.
            migrationBuilder.Sql(@"
UPDATE equipment_pickup_item SET handed_back_at = reinstalled_at
WHERE status IN ('RETURNED', 'REPLACED') AND handed_back_at IS NULL AND reinstalled_at IS NOT NULL;");

            // 4. Devices whose latest off-site outcome was a hand-back unrepaired, still ACTIVE and not repaired since (no later DONE item on the device), are
            //    confirmed non-operational: excluded from per-panel package sales.
            migrationBuilder.Sql(@"
UPDATE installed_asset a
SET non_operational_since = p.reinstalled_at,
    non_operational_reason = left('Off-site repair failed: ' || coalesce(p.unrepaired_return_reason, 'returned unrepaired'), 1000)
FROM (SELECT DISTINCT ON (asset_id) asset_id, status, unrepaired_return_authorized_at, unrepaired_return_reason, reinstalled_at
      FROM equipment_pickup_item WHERE status IN ('RETURNED', 'REPLACED')
      ORDER BY asset_id, updated_at DESC) p
WHERE a.id = p.asset_id AND a.status = 'ACTIVE' AND a.non_operational_since IS NULL
  AND p.status = 'RETURNED' AND p.unrepaired_return_authorized_at IS NOT NULL AND p.reinstalled_at IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM service_item si WHERE si.asset_id = a.id AND si.status = 'DONE' AND si.updated_at > p.reinstalled_at);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_warranty_policy_fault_replacement",
                table: "warranty_policy_fault");

            migrationBuilder.DropCheckConstraint(
                name: "ck_warranty_policy_replacement",
                table: "warranty_policy");

            migrationBuilder.DropCheckConstraint(
                name: "ck_warranty_policy_replacement_model",
                table: "warranty_policy");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_item_fact_confirmation_fact",
                table: "service_item_fact_confirmation");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_item_fact_confirmation_outcome",
                table: "service_item_fact_confirmation");

            migrationBuilder.DropCheckConstraint(
                name: "ck_equipment_pickup_item_not_repaired",
                table: "equipment_pickup_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_equipment_pickup_item_return_booking",
                table: "equipment_pickup_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_equipment_pickup_item_returned",
                table: "equipment_pickup_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_contract_warranty_item_replacement",
                table: "contract_warranty_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_contract_warranty_item_replacement_model",
                table: "contract_warranty_item");

            migrationBuilder.DropColumn(
                name: "replacement_eligible",
                table: "warranty_policy_fault");

            migrationBuilder.DropColumn(
                name: "replacement_conditions",
                table: "warranty_policy");

            migrationBuilder.DropColumn(
                name: "replacement_duration_months",
                table: "warranty_policy");

            migrationBuilder.DropColumn(
                name: "replacement_exclusions",
                table: "warranty_policy");

            migrationBuilder.DropColumn(
                name: "replacement_terms_model",
                table: "warranty_policy");

            migrationBuilder.DropColumn(
                name: "replacement_eligibility_evaluated_at",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "replacement_eligibility_json",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "replacement_eligibility_result",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "covered_serial_number",
                table: "service_coverage_allocation");

            migrationBuilder.DropColumn(
                name: "non_operational_reason",
                table: "installed_asset");

            migrationBuilder.DropColumn(
                name: "non_operational_since",
                table: "installed_asset");

            migrationBuilder.DropColumn(
                name: "handed_back_at",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "return_booked_at",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "return_booking_id",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "return_preferred_starts_at",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "return_ready_at",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "replacement_conditions",
                table: "contract_warranty_item");

            migrationBuilder.DropColumn(
                name: "replacement_duration_months",
                table: "contract_warranty_item");

            migrationBuilder.DropColumn(
                name: "replacement_exclusions",
                table: "contract_warranty_item");

            migrationBuilder.DropColumn(
                name: "replacement_terms_model",
                table: "contract_warranty_item");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_item_fact_confirmation_fact",
                table: "service_item_fact_confirmation",
                sql: "fact IN ('CONDITIONS', 'EXCLUSIONS', 'EVIDENCE')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_item_fact_confirmation_outcome",
                table: "service_item_fact_confirmation",
                sql: "(fact = 'CONDITIONS' AND outcome IN ('SATISFIED', 'NOT_SATISFIED')) OR (fact = 'EXCLUSIONS' AND outcome IN ('NOT_APPLICABLE', 'APPLIES')) OR (fact = 'EVIDENCE' AND outcome IN ('SUFFICIENT', 'INSUFFICIENT'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_equipment_pickup_item_not_repaired",
                table: "equipment_pickup_item",
                sql: "repair_outcome IS NULL OR repair_outcome <> 'NOT_REPAIRED' OR (replacement_required_at IS NOT NULL AND outcome_evidence_id IS NOT NULL AND original_disposition IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_equipment_pickup_item_returned",
                table: "equipment_pickup_item",
                sql: "status NOT IN ('RETURNED', 'REPLACED') OR (returned_serial_number IS NOT NULL AND return_visit_id IS NOT NULL AND return_photo_evidence_id IS NOT NULL AND return_serial_label_evidence_id IS NOT NULL AND returned_by_user_id IS NOT NULL AND reinstalled_at IS NOT NULL AND repair_outcome IS NOT NULL)");
        }
    }
}
