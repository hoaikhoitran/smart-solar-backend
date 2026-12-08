using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AssetSerialAndOffSiteRepair : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "equipment_pickup_receipt",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    visit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purpose = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    destination_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    destination_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    manufacturer_reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    expected_return_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    picked_up_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    technician_acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    customer_acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    customer_acknowledgement_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancellation_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_equipment_pickup_receipt", x => x.id);
                    table.CheckConstraint("ck_equipment_pickup_receipt_acknowledged", "status <> 'CONFIRMED' OR customer_acknowledged_at IS NOT NULL");
                    table.CheckConstraint("ck_equipment_pickup_receipt_cancelled", "(status = 'CANCELLED') = (cancelled_at IS NOT NULL) AND (cancelled_at IS NULL OR customer_acknowledged_at IS NULL)");
                    table.CheckConstraint("ck_equipment_pickup_receipt_destination", "destination_type IN ('COMPANY_WORKSHOP', 'MANUFACTURER', 'SERVICE_CENTER')");
                    table.CheckConstraint("ck_equipment_pickup_receipt_purpose", "purpose IN ('WARRANTY', 'REPAIR')");
                    table.CheckConstraint("ck_equipment_pickup_receipt_status", "status IN ('PENDING_ACKNOWLEDGEMENT', 'CONFIRMED', 'CANCELLED')");
                    table.ForeignKey(
                        name: "fk_equipment_pickup_receipt_request",
                        column: x => x.request_id,
                        principalTable: "service_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_receipt_visit",
                        column: x => x.visit_id,
                        principalTable: "service_visit",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "equipment_pickup_item",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    original_manufacturer = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    original_model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    original_serial_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    physical_condition = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    reported_fault = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    equipment_photo_evidence_id = table.Column<Guid>(type: "uuid", nullable: false),
                    serial_label_evidence_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    repair_outcome = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    received_back_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    progress_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    replacement_required_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    outcome_evidence_id = table.Column<Guid>(type: "uuid", nullable: true),
                    original_disposition = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    replacement_manufacturer = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    replacement_model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    replacement_serial_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    replacement_specifications = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    replacement_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    replacement_evidence_id = table.Column<Guid>(type: "uuid", nullable: true),
                    replacement_approved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    replacement_approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    returned_serial_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    return_visit_id = table.Column<Guid>(type: "uuid", nullable: true),
                    return_photo_evidence_id = table.Column<Guid>(type: "uuid", nullable: true),
                    return_serial_label_evidence_id = table.Column<Guid>(type: "uuid", nullable: true),
                    returned_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reinstalled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    replacement_asset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_equipment_pickup_item", x => x.id);
                    table.CheckConstraint("ck_equipment_pickup_item_not_repaired", "repair_outcome IS NULL OR repair_outcome <> 'NOT_REPAIRED' OR (replacement_required_at IS NOT NULL AND outcome_evidence_id IS NOT NULL AND original_disposition IS NOT NULL)");
                    table.CheckConstraint("ck_equipment_pickup_item_original_serial", "length(trim(original_serial_number)) > 0");
                    table.CheckConstraint("ck_equipment_pickup_item_outcome", "repair_outcome IS NULL OR repair_outcome IN ('REPAIRED', 'REPLACED_BY_MANUFACTURER', 'NOT_REPAIRED')");
                    table.CheckConstraint("ck_equipment_pickup_item_replaced", "(status = 'REPLACED') = (replacement_asset_id IS NOT NULL) AND (status <> 'REPLACED' OR repair_outcome = 'REPLACED_BY_MANUFACTURER')");
                    table.CheckConstraint("ck_equipment_pickup_item_replacement", "(replacement_serial_number IS NULL) = (replacement_approved_at IS NULL) AND (replacement_serial_number IS NULL) = (replacement_evidence_id IS NULL) AND (replacement_serial_number IS NULL) = (replacement_approved_by_user_id IS NULL) AND (replacement_serial_number IS NULL) = (replacement_reason IS NULL) AND (replacement_serial_number IS NULL) = (replacement_manufacturer IS NULL) AND (replacement_serial_number IS NULL) = (replacement_model IS NULL) AND (replacement_serial_number IS NULL) = (repair_outcome IS NULL OR repair_outcome <> 'REPLACED_BY_MANUFACTURER')");
                    table.CheckConstraint("ck_equipment_pickup_item_returned", "status NOT IN ('RETURNED', 'REPLACED') OR (returned_serial_number IS NOT NULL AND return_visit_id IS NOT NULL AND return_photo_evidence_id IS NOT NULL AND return_serial_label_evidence_id IS NOT NULL AND returned_by_user_id IS NOT NULL AND reinstalled_at IS NOT NULL AND repair_outcome IS NOT NULL)");
                    table.CheckConstraint("ck_equipment_pickup_item_status", "status IN ('UNDER_REPAIR', 'RETURNED', 'REPLACED', 'CANCELLED')");
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_asset",
                        column: x => x.asset_id,
                        principalTable: "installed_asset",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_equipment_photo",
                        column: x => x.equipment_photo_evidence_id,
                        principalTable: "service_evidence",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_outcome_evidence",
                        column: x => x.outcome_evidence_id,
                        principalTable: "service_evidence",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_receipt",
                        column: x => x.receipt_id,
                        principalTable: "equipment_pickup_receipt",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_replacement_approved_by",
                        column: x => x.replacement_approved_by_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_replacement_asset",
                        column: x => x.replacement_asset_id,
                        principalTable: "installed_asset",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_replacement_evidence",
                        column: x => x.replacement_evidence_id,
                        principalTable: "service_evidence",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_return_photo",
                        column: x => x.return_photo_evidence_id,
                        principalTable: "service_evidence",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_return_serial_photo",
                        column: x => x.return_serial_label_evidence_id,
                        principalTable: "service_evidence",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_return_visit",
                        column: x => x.return_visit_id,
                        principalTable: "service_visit",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_returned_by",
                        column: x => x.returned_by_user_id,
                        principalTable: "technician_profile",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_serial_photo",
                        column: x => x.serial_label_evidence_id,
                        principalTable: "service_evidence",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_equipment_pickup_item_service_item",
                        column: x => x.service_item_id,
                        principalTable: "service_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_equipment_pickup_item_receipt",
                table: "equipment_pickup_item",
                column: "receipt_id");

            migrationBuilder.CreateIndex(
                name: "IX_equipment_pickup_item_replacement_approved_by_user_id",
                table: "equipment_pickup_item",
                column: "replacement_approved_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_equipment_pickup_item_return_visit_id",
                table: "equipment_pickup_item",
                column: "return_visit_id");

            migrationBuilder.CreateIndex(
                name: "IX_equipment_pickup_item_returned_by_user_id",
                table: "equipment_pickup_item",
                column: "returned_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_equipment_pickup_item_service_item",
                table: "equipment_pickup_item",
                column: "service_item_id");

            migrationBuilder.CreateIndex(
                name: "ux_equipment_pickup_item_active_asset",
                table: "equipment_pickup_item",
                column: "asset_id",
                unique: true,
                filter: "status = 'UNDER_REPAIR'");

            migrationBuilder.CreateIndex(
                name: "ux_equipment_pickup_item_equipment_photo",
                table: "equipment_pickup_item",
                column: "equipment_photo_evidence_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_equipment_pickup_item_outcome_evidence",
                table: "equipment_pickup_item",
                column: "outcome_evidence_id",
                unique: true,
                filter: "outcome_evidence_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_equipment_pickup_item_replacement_asset",
                table: "equipment_pickup_item",
                column: "replacement_asset_id",
                unique: true,
                filter: "replacement_asset_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_equipment_pickup_item_replacement_evidence",
                table: "equipment_pickup_item",
                column: "replacement_evidence_id",
                unique: true,
                filter: "replacement_evidence_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_equipment_pickup_item_replacement_serial",
                table: "equipment_pickup_item",
                columns: new[] { "replacement_manufacturer", "replacement_serial_number" },
                unique: true,
                filter: "replacement_serial_number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_equipment_pickup_item_return_photo",
                table: "equipment_pickup_item",
                column: "return_photo_evidence_id",
                unique: true,
                filter: "return_photo_evidence_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_equipment_pickup_item_return_serial_photo",
                table: "equipment_pickup_item",
                column: "return_serial_label_evidence_id",
                unique: true,
                filter: "return_serial_label_evidence_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_equipment_pickup_item_serial_photo",
                table: "equipment_pickup_item",
                column: "serial_label_evidence_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_equipment_pickup_receipt_request",
                table: "equipment_pickup_receipt",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "IX_equipment_pickup_receipt_visit_id",
                table: "equipment_pickup_receipt",
                column: "visit_id");

            migrationBuilder.CreateIndex(
                name: "ux_equipment_pickup_receipt_number",
                table: "equipment_pickup_receipt",
                column: "receipt_number",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "equipment_pickup_item");

            migrationBuilder.DropTable(
                name: "equipment_pickup_receipt");
        }
    }
}
