using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessV3StructuredWarranty : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_service_quotation_amounts",
                table: "service_quotation");

            migrationBuilder.DropCheckConstraint(
                name: "ck_file_reference_purpose",
                table: "file_reference");

            migrationBuilder.AddColumn<decimal>(
                name: "transport_amount",
                table: "service_quotation",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "chargeable_remedies",
                table: "service_item",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "coverage_decided_at",
                table: "service_item",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "coverage_decided_by_user_id",
                table: "service_item",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "diagnosed_cause",
                table: "service_item",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "diagnosis_review_note",
                table: "service_item",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "diagnosis_state",
                table: "service_item",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "eligibility_evaluated_at",
                table: "service_item",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "eligibility_json",
                table: "service_item",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "eligibility_policy_snapshot_id",
                table: "service_item",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "eligibility_result",
                table: "service_item",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "eligibility_warranty_type",
                table: "service_item",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "fault_code",
                table: "service_item",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "fault_id",
                table: "service_item",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "observed_condition",
                table: "service_item",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "repair_method",
                table: "service_item",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "repair_method_approved_at",
                table: "service_item",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "repair_method_approved_by_user_id",
                table: "service_item",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "repair_warranty_ends_at",
                table: "service_item",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "repair_warranty_months",
                table: "service_item",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "repair_warranty_snapshot_id",
                table: "service_item",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "repair_warranty_source_item_id",
                table: "service_item",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "repair_warranty_starts_at",
                table: "service_item",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ended_at",
                table: "service_coverage_allocation",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "transferred_to_allocation_id",
                table: "service_coverage_allocation",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "evidence_file_id",
                table: "refund_record",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "service_item_id",
                table: "refund_record",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "electrical_suitability",
                table: "onsite_survey_report",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "feasibility_reasons",
                table: "onsite_survey_report",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "safety_requirements",
                table: "onsite_survey_report",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "structural_assessment_notes",
                table: "onsite_survey_report",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "structural_suitability",
                table: "onsite_survey_report",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "contract_warranty_item_id",
                table: "installed_asset",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "replacement_funding",
                table: "installed_asset",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "readiness_decided_at",
                table: "installation_project",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "readiness_decided_by_user_id",
                table: "installation_project",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "readiness_reason",
                table: "installation_project",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "readiness_round",
                table: "installation_project",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "readiness_status",
                table: "installation_project",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "financial_resolution_status",
                table: "equipment_pickup_item",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "replacement_funding",
                table: "equipment_pickup_item",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "replacement_product_id",
                table: "equipment_pickup_item",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "replacement_service_item_id",
                table: "equipment_pickup_item",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "return_acknowledged_at",
                table: "equipment_pickup_item",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "return_acknowledgement_note",
                table: "equipment_pickup_item",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "unrepaired_return_authorized_at",
                table: "equipment_pickup_item",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "unrepaired_return_authorized_by_user_id",
                table: "equipment_pickup_item",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "unrepaired_return_reason",
                table: "equipment_pickup_item",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "signing_reset_reason",
                table: "customer_contract",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "signing_reset_request_id",
                table: "customer_contract",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "signing_reset_requested_at",
                table: "customer_contract",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "signing_reset_requested_by_user_id",
                table: "customer_contract",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "signing_session",
                table: "customer_contract",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "supplement_json",
                table: "customer_contract",
                type: "character varying(20000)",
                maxLength: 20000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "technical_approved_fingerprint",
                table: "customer_contract",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "technical_approved_revision",
                table: "customer_contract",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "technical_review_reason",
                table: "customer_contract",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "technical_review_round",
                table: "customer_contract",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "technical_review_status",
                table: "customer_contract",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "technical_reviewed_at",
                table: "customer_contract",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "technical_reviewed_by_user_id",
                table: "customer_contract",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "technical_submitted_at",
                table: "customer_contract",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "technical_submitted_by_user_id",
                table: "customer_contract",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "contract_final_document",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    package_json = table.Column<string>(type: "text", nullable: false),
                    package_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    document_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    approved_revision = table.Column<int>(type: "integer", nullable: false),
                    signing_session = table.Column<int>(type: "integer", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    file_id = table.Column<Guid>(type: "uuid", nullable: true),
                    pdf_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    pdf_size_bytes = table.Column<long>(type: "bigint", nullable: true),
                    renderer_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    generated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    lease_token = table.Column<Guid>(type: "uuid", nullable: true),
                    lease_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contract_final_document", x => x.id);
                    table.CheckConstraint("ck_contract_final_document_generated", "(status = 'GENERATED') = (file_id IS NOT NULL AND pdf_sha256 IS NOT NULL AND generated_at IS NOT NULL)");
                    table.CheckConstraint("ck_contract_final_document_status", "status IN ('PENDING', 'GENERATING', 'GENERATED', 'FAILED')");
                    table.ForeignKey(
                        name: "fk_contract_final_document_contract",
                        column: x => x.contract_id,
                        principalTable: "customer_contract",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_contract_final_document_file",
                        column: x => x.file_id,
                        principalTable: "file_reference",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "contract_signatory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    mandate_reference = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    authorized_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    authorized_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revoke_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contract_signatory", x => x.id);
                    table.CheckConstraint("ck_contract_signatory_revocation", "(revoked_at IS NULL) = (revoked_by_user_id IS NULL) AND (revoked_at IS NULL OR revoke_reason IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "contract_signing_snapshot",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    signing_session = table.Column<int>(type: "integer", nullable: false),
                    approved_revision = table.Column<int>(type: "integer", nullable: false),
                    content_json = table.Column<string>(type: "text", nullable: false),
                    content_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    frozen_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    frozen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contract_signing_snapshot", x => x.id);
                    table.CheckConstraint("ck_contract_signing_snapshot_hash", "length(content_sha256) = 64 AND signing_session >= 1");
                    table.ForeignKey(
                        name: "fk_contract_signing_snapshot_contract",
                        column: x => x.contract_id,
                        principalTable: "customer_contract",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "diagnostic_fault",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    applies_to = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    diagnostic_conditions = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_diagnostic_fault", x => x.id);
                    table.CheckConstraint("ck_diagnostic_fault_no_catch_all", "code NOT IN ('OTHER', 'UNKNOWN')");
                });

            migrationBuilder.CreateTable(
                name: "warranty_policy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    category = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: true),
                    provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    provider_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    duration_months = table.Column<int>(type: "integer", nullable: false),
                    start_rule = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    conditions = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    exclusions = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    required_evidence = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    remedy_scope = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    source_reference = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    activated_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    activated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    retired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_warranty_policy", x => x.id);
                    table.CheckConstraint("ck_warranty_policy_category", "category IN ('MANUFACTURER', 'INSTALLATION_WORKMANSHIP', 'REPAIR_WORKMANSHIP')");
                    table.CheckConstraint("ck_warranty_policy_duration", "duration_months BETWEEN 1 AND 600 AND version >= 1");
                    table.CheckConstraint("ck_warranty_policy_product", "(category = 'MANUFACTURER') = (product_id IS NOT NULL)");
                    table.CheckConstraint("ck_warranty_policy_provider", "provider IN ('MANUFACTURER', 'SMARTSOLAR')");
                    table.CheckConstraint("ck_warranty_policy_start_rule", "start_rule IN ('INSTALLATION_ACCEPTANCE', 'MANUFACTURER_ACTIVATION', 'HANDOVER', 'REPAIR_COMPLETION')");
                    table.CheckConstraint("ck_warranty_policy_status", "status IN ('DRAFT', 'ACTIVE', 'RETIRED')");
                    table.ForeignKey(
                        name: "fk_warranty_policy_product",
                        column: x => x.product_id,
                        principalTable: "product",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "contract_in_app_signature",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    party = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    signer_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    signer_role = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    signatory_id = table.Column<Guid>(type: "uuid", nullable: true),
                    method = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    signature_file_id = table.Column<Guid>(type: "uuid", nullable: false),
                    signature_file_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    document_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    approved_revision = table.Column<int>(type: "integer", nullable: false),
                    terms_accepted = table.Column<bool>(type: "boolean", nullable: false),
                    acceptance_statement_version = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    signed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    signing_session = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    withdrawn_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    withdrawn_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    withdrawal_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contract_in_app_signature", x => x.id);
                    table.CheckConstraint("ck_contract_in_app_signature_company", "party <> 'COMPANY' OR signatory_id IS NOT NULL");
                    table.CheckConstraint("ck_contract_in_app_signature_method", "method = 'IN_APP_HANDWRITTEN'");
                    table.CheckConstraint("ck_contract_in_app_signature_party", "party IN ('CUSTOMER', 'COMPANY')");
                    table.CheckConstraint("ck_contract_in_app_signature_status", "status IN ('VALID', 'WITHDRAWN')");
                    table.CheckConstraint("ck_contract_in_app_signature_terms", "terms_accepted AND length(document_hash) = 64 AND length(signature_file_sha256) > 0");
                    table.CheckConstraint("ck_contract_in_app_signature_withdrawal", "(status = 'WITHDRAWN') = (withdrawn_at IS NOT NULL AND withdrawn_by_user_id IS NOT NULL AND withdrawal_reason IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_contract_in_app_signature_contract",
                        column: x => x.contract_id,
                        principalTable: "customer_contract",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_contract_in_app_signature_file",
                        column: x => x.signature_file_id,
                        principalTable: "file_reference",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_contract_in_app_signature_signatory",
                        column: x => x.signatory_id,
                        principalTable: "contract_signatory",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "contract_warranty_item",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: true),
                    product_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sku = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    manufacturer = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    product_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    category = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: true),
                    policy_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    policy_version = table.Column<int>(type: "integer", nullable: true),
                    provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    provider_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    duration_months = table.Column<int>(type: "integer", nullable: true),
                    start_rule = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    conditions = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    exclusions = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    required_evidence = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    remedy_scope = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    source_reference = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    faults_json = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contract_warranty_item", x => x.id);
                    table.CheckConstraint("ck_contract_warranty_item_category", "category IN ('MANUFACTURER', 'INSTALLATION_WORKMANSHIP', 'REPAIR_WORKMANSHIP')");
                    table.CheckConstraint("ck_contract_warranty_item_policy", "(status = 'SNAPSHOTTED') = (policy_id IS NOT NULL AND duration_months IS NOT NULL AND start_rule IS NOT NULL AND remedy_scope IS NOT NULL)");
                    table.CheckConstraint("ck_contract_warranty_item_status", "status IN ('SNAPSHOTTED', 'POLICY_MISSING')");
                    table.ForeignKey(
                        name: "fk_contract_warranty_item_contract",
                        column: x => x.contract_id,
                        principalTable: "customer_contract",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_contract_warranty_item_policy",
                        column: x => x.policy_id,
                        principalTable: "warranty_policy",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "warranty_policy_fault",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fault_id = table.Column<Guid>(type: "uuid", nullable: false),
                    treatment = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_warranty_policy_fault", x => x.id);
                    table.CheckConstraint("ck_warranty_policy_fault_treatment", "treatment IN ('COVERED', 'EXCLUDED')");
                    table.ForeignKey(
                        name: "fk_warranty_policy_fault_fault",
                        column: x => x.fault_id,
                        principalTable: "diagnostic_fault",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_warranty_policy_fault_policy",
                        column: x => x.policy_id,
                        principalTable: "warranty_policy",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "service_item_fact_confirmation",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fault_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warranty_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    policy_snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fact = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    evidence_ids = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: true),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    confirmed_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    superseded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_service_item_fact_confirmation", x => x.id);
                    table.CheckConstraint("ck_service_item_fact_confirmation_fact", "fact IN ('CONDITIONS', 'EXCLUSIONS', 'EVIDENCE')");
                    table.CheckConstraint("ck_service_item_fact_confirmation_outcome", "(fact = 'CONDITIONS' AND outcome IN ('SATISFIED', 'NOT_SATISFIED')) OR (fact = 'EXCLUSIONS' AND outcome IN ('NOT_APPLICABLE', 'APPLIES')) OR (fact = 'EVIDENCE' AND outcome IN ('SUFFICIENT', 'INSUFFICIENT'))");
                    table.CheckConstraint("ck_service_item_fact_confirmation_status", "status IN ('CURRENT', 'SUPERSEDED')");
                    table.ForeignKey(
                        name: "fk_service_item_fact_confirmation_fault",
                        column: x => x.fault_id,
                        principalTable: "diagnostic_fault",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_service_item_fact_confirmation_item",
                        column: x => x.item_id,
                        principalTable: "service_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_service_item_fact_confirmation_policy_snapshot",
                        column: x => x.policy_snapshot_id,
                        principalTable: "contract_warranty_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_service_item_fact_confirmation_request",
                        column: x => x.request_id,
                        principalTable: "service_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_quotation_amounts",
                table: "service_quotation",
                sql: "parts_amount >= 0 AND labor_amount >= 0 AND transport_amount >= 0 AND total_amount = parts_amount + labor_amount + transport_amount AND total_amount > 0 AND disaster_support_amount >= 0 AND disaster_support_amount <= total_amount AND customer_amount = total_amount - disaster_support_amount");

            migrationBuilder.CreateIndex(
                name: "IX_service_item_eligibility_policy_snapshot_id",
                table: "service_item",
                column: "eligibility_policy_snapshot_id");

            migrationBuilder.CreateIndex(
                name: "ix_service_item_fault",
                table: "service_item",
                column: "fault_id");

            migrationBuilder.CreateIndex(
                name: "IX_service_item_repair_warranty_snapshot_id",
                table: "service_item",
                column: "repair_warranty_snapshot_id");

            migrationBuilder.CreateIndex(
                name: "IX_service_item_repair_warranty_source_item_id",
                table: "service_item",
                column: "repair_warranty_source_item_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_item_classified_fault",
                table: "service_item",
                sql: "diagnosis_state IS NULL OR diagnosis_state <> 'CLASSIFIED' OR fault_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_item_diagnosis_state",
                table: "service_item",
                sql: "diagnosis_state IS NULL OR diagnosis_state IN ('CLASSIFIED', 'UNRESOLVED', 'CORRECTION_REQUIRED')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_item_eligibility_result",
                table: "service_item",
                sql: "eligibility_result IS NULL OR eligibility_result IN ('ELIGIBLE', 'NOT_ELIGIBLE', 'REQUIRES_REVIEW')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_item_repair_method",
                table: "service_item",
                sql: "repair_method IS NULL OR repair_method IN ('ON_SITE', 'OFF_SITE', 'REPLACEMENT')");

            migrationBuilder.CreateIndex(
                name: "IX_service_coverage_allocation_transferred_to_allocation_id",
                table: "service_coverage_allocation",
                column: "transferred_to_allocation_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_coverage_allocation_transfer",
                table: "service_coverage_allocation",
                sql: "(ended_at IS NULL) = (transferred_to_allocation_id IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_refund_record_evidence_file_id",
                table: "refund_record",
                column: "evidence_file_id");

            migrationBuilder.CreateIndex(
                name: "ux_refund_record_service_item",
                table: "refund_record",
                column: "service_item_id",
                unique: true,
                filter: "service_item_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_onsite_survey_report_electrical_suitability",
                table: "onsite_survey_report",
                sql: "electrical_suitability IS NULL OR electrical_suitability IN ('SUITABLE', 'SUITABLE_WITH_CONDITIONS', 'NOT_SUITABLE')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_onsite_survey_report_structural_suitability",
                table: "onsite_survey_report",
                sql: "structural_suitability IS NULL OR structural_suitability IN ('SUITABLE', 'SUITABLE_WITH_CONDITIONS', 'NOT_SUITABLE')");

            migrationBuilder.CreateIndex(
                name: "ix_installed_asset_contract_warranty_item",
                table: "installed_asset",
                column: "contract_warranty_item_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_installed_asset_replacement_funding",
                table: "installed_asset",
                sql: "replacement_funding IS NULL OR replacement_funding IN ('WARRANTY', 'PURCHASED')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_installation_project_readiness_decision",
                table: "installation_project",
                sql: "readiness_status IS NULL OR readiness_status = 'PENDING' OR (readiness_decided_by_user_id IS NOT NULL AND readiness_decided_at IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_installation_project_readiness_rejection",
                table: "installation_project",
                sql: "readiness_status IS NULL OR readiness_status <> 'REJECTED' OR readiness_reason IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_installation_project_readiness_status",
                table: "installation_project",
                sql: "readiness_status IS NULL OR readiness_status IN ('PENDING', 'APPROVED', 'REJECTED')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_file_reference_purpose",
                table: "file_reference",
                sql: "purpose IN ('ONSITE_SURVEY_EVIDENCE', 'QUOTATION_DOCUMENT', 'CONTRACT_DOCUMENT', 'SIGNED_CONTRACT', 'INSTALLATION_EVIDENCE', 'KNOWLEDGE_DOCUMENT', 'PROJECT_DOCUMENT', 'SERVICE_EVIDENCE', 'PRODUCT_IMAGE', 'PACKAGE_IMAGE', 'PAYMENT_EVIDENCE', 'SIGNED_CONTRACT_PAGE', 'ACCEPTANCE_EVIDENCE', 'COLLECTION_EVIDENCE', 'CONTRACT_SIGNATURE', 'FINALIZED_CONTRACT')");

            migrationBuilder.CreateIndex(
                name: "IX_equipment_pickup_item_replacement_product_id",
                table: "equipment_pickup_item",
                column: "replacement_product_id");

            migrationBuilder.CreateIndex(
                name: "ux_equipment_pickup_item_replacement_service_item",
                table: "equipment_pickup_item",
                column: "replacement_service_item_id",
                unique: true,
                filter: "replacement_service_item_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_equipment_pickup_item_financial_resolution",
                table: "equipment_pickup_item",
                sql: "financial_resolution_status IS NULL OR financial_resolution_status IN ('UNRESOLVED_PAID_REPAIR', 'REFUND_PENDING', 'REFUNDED', 'NO_REFUND_DUE', 'REQUIRES_FINANCIAL_REVIEW')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_equipment_pickup_item_replacement_funding",
                table: "equipment_pickup_item",
                sql: "replacement_funding IS NULL OR replacement_funding IN ('WARRANTY', 'PURCHASED')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_equipment_pickup_item_unrepaired_return",
                table: "equipment_pickup_item",
                sql: "unrepaired_return_authorized_at IS NULL OR (repair_outcome = 'NOT_REPAIRED' AND unrepaired_return_authorized_by_user_id IS NOT NULL AND unrepaired_return_reason IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_customer_contract_technical_approval",
                table: "customer_contract",
                sql: "technical_review_status IS NULL OR technical_review_status <> 'APPROVED' OR (technical_reviewed_by_user_id IS NOT NULL AND technical_reviewed_at IS NOT NULL AND technical_approved_fingerprint IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_customer_contract_technical_return",
                table: "customer_contract",
                sql: "technical_review_status IS NULL OR technical_review_status <> 'RETURNED' OR technical_review_reason IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_customer_contract_technical_review_status",
                table: "customer_contract",
                sql: "technical_review_status IS NULL OR technical_review_status IN ('DRAFT', 'PENDING_REVIEW', 'APPROVED', 'RETURNED')");

            migrationBuilder.CreateIndex(
                name: "IX_contract_final_document_file_id",
                table: "contract_final_document",
                column: "file_id");

            migrationBuilder.CreateIndex(
                name: "ix_contract_final_document_pending",
                table: "contract_final_document",
                column: "status",
                filter: "status <> 'GENERATED'");

            migrationBuilder.CreateIndex(
                name: "ux_contract_final_document_contract",
                table: "contract_final_document",
                column: "contract_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_contract_in_app_signature_signatory_id",
                table: "contract_in_app_signature",
                column: "signatory_id");

            migrationBuilder.CreateIndex(
                name: "ux_contract_in_app_signature_file",
                table: "contract_in_app_signature",
                column: "signature_file_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_contract_in_app_signature_party",
                table: "contract_in_app_signature",
                columns: new[] { "contract_id", "party" },
                unique: true,
                filter: "status = 'VALID'");

            migrationBuilder.CreateIndex(
                name: "ux_contract_signatory_active_user",
                table: "contract_signatory",
                column: "user_id",
                unique: true,
                filter: "revoked_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_contract_signing_snapshot_session",
                table: "contract_signing_snapshot",
                columns: new[] { "contract_id", "signing_session" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_contract_warranty_item_policy_id",
                table: "contract_warranty_item",
                column: "policy_id");

            migrationBuilder.CreateIndex(
                name: "ux_contract_warranty_item_line",
                table: "contract_warranty_item",
                columns: new[] { "contract_id", "line_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_diagnostic_fault_code",
                table: "diagnostic_fault",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_service_item_fact_confirmation_fault_id",
                table: "service_item_fact_confirmation",
                column: "fault_id");

            migrationBuilder.CreateIndex(
                name: "IX_service_item_fact_confirmation_policy_snapshot_id",
                table: "service_item_fact_confirmation",
                column: "policy_snapshot_id");

            migrationBuilder.CreateIndex(
                name: "IX_service_item_fact_confirmation_request_id",
                table: "service_item_fact_confirmation",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "ux_service_item_fact_confirmation_current",
                table: "service_item_fact_confirmation",
                columns: new[] { "item_id", "warranty_type", "policy_snapshot_id", "fact" },
                unique: true,
                filter: "status = 'CURRENT'");

            migrationBuilder.CreateIndex(
                name: "IX_warranty_policy_product_id",
                table: "warranty_policy",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ux_warranty_policy_key_version",
                table: "warranty_policy",
                columns: new[] { "policy_key", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_warranty_policy_one_active",
                table: "warranty_policy",
                column: "policy_key",
                unique: true,
                filter: "status = 'ACTIVE'");

            migrationBuilder.CreateIndex(
                name: "ix_warranty_policy_fault_fault",
                table: "warranty_policy_fault",
                column: "fault_id");

            migrationBuilder.CreateIndex(
                name: "ux_warranty_policy_fault",
                table: "warranty_policy_fault",
                columns: new[] { "policy_id", "fault_id" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_equipment_pickup_item_replacement_product",
                table: "equipment_pickup_item",
                column: "replacement_product_id",
                principalTable: "product",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_equipment_pickup_item_replacement_service_item",
                table: "equipment_pickup_item",
                column: "replacement_service_item_id",
                principalTable: "service_item",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_installed_asset_contract_warranty_item",
                table: "installed_asset",
                column: "contract_warranty_item_id",
                principalTable: "contract_warranty_item",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_refund_record_evidence_file",
                table: "refund_record",
                column: "evidence_file_id",
                principalTable: "file_reference",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_refund_record_service_item",
                table: "refund_record",
                column: "service_item_id",
                principalTable: "service_item",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_service_coverage_allocation_transferred_to",
                table: "service_coverage_allocation",
                column: "transferred_to_allocation_id",
                principalTable: "service_coverage_allocation",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_service_item_fault",
                table: "service_item",
                column: "fault_id",
                principalTable: "diagnostic_fault",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_service_item_policy_snapshot",
                table: "service_item",
                column: "eligibility_policy_snapshot_id",
                principalTable: "contract_warranty_item",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_service_item_repair_warranty_snapshot",
                table: "service_item",
                column: "repair_warranty_snapshot_id",
                principalTable: "contract_warranty_item",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_service_item_repair_warranty_source",
                table: "service_item",
                column: "repair_warranty_source_item_id",
                principalTable: "service_item",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Rollout safety (Business V3): rows inserted WITHOUT these columns (an older API instance that does not know them) get the V3 gated
            // state; set AFTER the columns were added, so every existing (legacy) row keeps NULL. The current API always writes the columns explicitly.
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql("ALTER TABLE customer_contract ALTER COLUMN technical_review_status SET DEFAULT 'DRAFT';");
                migrationBuilder.Sql("ALTER TABLE installation_project ALTER COLUMN readiness_status SET DEFAULT 'PENDING';");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_equipment_pickup_item_replacement_product",
                table: "equipment_pickup_item");

            migrationBuilder.DropForeignKey(
                name: "fk_equipment_pickup_item_replacement_service_item",
                table: "equipment_pickup_item");

            migrationBuilder.DropForeignKey(
                name: "fk_installed_asset_contract_warranty_item",
                table: "installed_asset");

            migrationBuilder.DropForeignKey(
                name: "fk_refund_record_evidence_file",
                table: "refund_record");

            migrationBuilder.DropForeignKey(
                name: "fk_refund_record_service_item",
                table: "refund_record");

            migrationBuilder.DropForeignKey(
                name: "fk_service_coverage_allocation_transferred_to",
                table: "service_coverage_allocation");

            migrationBuilder.DropForeignKey(
                name: "fk_service_item_fault",
                table: "service_item");

            migrationBuilder.DropForeignKey(
                name: "fk_service_item_policy_snapshot",
                table: "service_item");

            migrationBuilder.DropForeignKey(
                name: "fk_service_item_repair_warranty_snapshot",
                table: "service_item");

            migrationBuilder.DropForeignKey(
                name: "fk_service_item_repair_warranty_source",
                table: "service_item");

            migrationBuilder.DropTable(
                name: "contract_final_document");

            migrationBuilder.DropTable(
                name: "contract_in_app_signature");

            migrationBuilder.DropTable(
                name: "contract_signing_snapshot");

            migrationBuilder.DropTable(
                name: "service_item_fact_confirmation");

            migrationBuilder.DropTable(
                name: "warranty_policy_fault");

            migrationBuilder.DropTable(
                name: "contract_signatory");

            migrationBuilder.DropTable(
                name: "contract_warranty_item");

            migrationBuilder.DropTable(
                name: "diagnostic_fault");

            migrationBuilder.DropTable(
                name: "warranty_policy");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_quotation_amounts",
                table: "service_quotation");

            migrationBuilder.DropIndex(
                name: "IX_service_item_eligibility_policy_snapshot_id",
                table: "service_item");

            migrationBuilder.DropIndex(
                name: "ix_service_item_fault",
                table: "service_item");

            migrationBuilder.DropIndex(
                name: "IX_service_item_repair_warranty_snapshot_id",
                table: "service_item");

            migrationBuilder.DropIndex(
                name: "IX_service_item_repair_warranty_source_item_id",
                table: "service_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_item_classified_fault",
                table: "service_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_item_diagnosis_state",
                table: "service_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_item_eligibility_result",
                table: "service_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_item_repair_method",
                table: "service_item");

            migrationBuilder.DropIndex(
                name: "IX_service_coverage_allocation_transferred_to_allocation_id",
                table: "service_coverage_allocation");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_coverage_allocation_transfer",
                table: "service_coverage_allocation");

            migrationBuilder.DropIndex(
                name: "IX_refund_record_evidence_file_id",
                table: "refund_record");

            migrationBuilder.DropIndex(
                name: "ux_refund_record_service_item",
                table: "refund_record");

            migrationBuilder.DropCheckConstraint(
                name: "ck_onsite_survey_report_electrical_suitability",
                table: "onsite_survey_report");

            migrationBuilder.DropCheckConstraint(
                name: "ck_onsite_survey_report_structural_suitability",
                table: "onsite_survey_report");

            migrationBuilder.DropIndex(
                name: "ix_installed_asset_contract_warranty_item",
                table: "installed_asset");

            migrationBuilder.DropCheckConstraint(
                name: "ck_installed_asset_replacement_funding",
                table: "installed_asset");

            migrationBuilder.DropCheckConstraint(
                name: "ck_installation_project_readiness_decision",
                table: "installation_project");

            migrationBuilder.DropCheckConstraint(
                name: "ck_installation_project_readiness_rejection",
                table: "installation_project");

            migrationBuilder.DropCheckConstraint(
                name: "ck_installation_project_readiness_status",
                table: "installation_project");

            migrationBuilder.DropCheckConstraint(
                name: "ck_file_reference_purpose",
                table: "file_reference");

            migrationBuilder.DropIndex(
                name: "IX_equipment_pickup_item_replacement_product_id",
                table: "equipment_pickup_item");

            migrationBuilder.DropIndex(
                name: "ux_equipment_pickup_item_replacement_service_item",
                table: "equipment_pickup_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_equipment_pickup_item_financial_resolution",
                table: "equipment_pickup_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_equipment_pickup_item_replacement_funding",
                table: "equipment_pickup_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_equipment_pickup_item_unrepaired_return",
                table: "equipment_pickup_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_customer_contract_technical_approval",
                table: "customer_contract");

            migrationBuilder.DropCheckConstraint(
                name: "ck_customer_contract_technical_return",
                table: "customer_contract");

            migrationBuilder.DropCheckConstraint(
                name: "ck_customer_contract_technical_review_status",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "transport_amount",
                table: "service_quotation");

            migrationBuilder.DropColumn(
                name: "chargeable_remedies",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "coverage_decided_at",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "coverage_decided_by_user_id",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "diagnosed_cause",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "diagnosis_review_note",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "diagnosis_state",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "eligibility_evaluated_at",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "eligibility_json",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "eligibility_policy_snapshot_id",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "eligibility_result",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "eligibility_warranty_type",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "fault_code",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "fault_id",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "observed_condition",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "repair_method",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "repair_method_approved_at",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "repair_method_approved_by_user_id",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "repair_warranty_ends_at",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "repair_warranty_months",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "repair_warranty_snapshot_id",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "repair_warranty_source_item_id",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "repair_warranty_starts_at",
                table: "service_item");

            migrationBuilder.DropColumn(
                name: "ended_at",
                table: "service_coverage_allocation");

            migrationBuilder.DropColumn(
                name: "transferred_to_allocation_id",
                table: "service_coverage_allocation");

            migrationBuilder.DropColumn(
                name: "evidence_file_id",
                table: "refund_record");

            migrationBuilder.DropColumn(
                name: "service_item_id",
                table: "refund_record");

            migrationBuilder.DropColumn(
                name: "electrical_suitability",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "feasibility_reasons",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "safety_requirements",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "structural_assessment_notes",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "structural_suitability",
                table: "onsite_survey_report");

            migrationBuilder.DropColumn(
                name: "contract_warranty_item_id",
                table: "installed_asset");

            migrationBuilder.DropColumn(
                name: "replacement_funding",
                table: "installed_asset");

            migrationBuilder.DropColumn(
                name: "readiness_decided_at",
                table: "installation_project");

            migrationBuilder.DropColumn(
                name: "readiness_decided_by_user_id",
                table: "installation_project");

            migrationBuilder.DropColumn(
                name: "readiness_reason",
                table: "installation_project");

            migrationBuilder.DropColumn(
                name: "readiness_round",
                table: "installation_project");

            migrationBuilder.DropColumn(
                name: "readiness_status",
                table: "installation_project");

            migrationBuilder.DropColumn(
                name: "financial_resolution_status",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "replacement_funding",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "replacement_product_id",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "replacement_service_item_id",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "return_acknowledged_at",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "return_acknowledgement_note",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "unrepaired_return_authorized_at",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "unrepaired_return_authorized_by_user_id",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "unrepaired_return_reason",
                table: "equipment_pickup_item");

            migrationBuilder.DropColumn(
                name: "signing_reset_reason",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "signing_reset_request_id",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "signing_reset_requested_at",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "signing_reset_requested_by_user_id",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "signing_session",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "supplement_json",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "technical_approved_fingerprint",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "technical_approved_revision",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "technical_review_reason",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "technical_review_round",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "technical_review_status",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "technical_reviewed_at",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "technical_reviewed_by_user_id",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "technical_submitted_at",
                table: "customer_contract");

            migrationBuilder.DropColumn(
                name: "technical_submitted_by_user_id",
                table: "customer_contract");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_quotation_amounts",
                table: "service_quotation",
                sql: "parts_amount >= 0 AND labor_amount >= 0 AND total_amount = parts_amount + labor_amount AND total_amount > 0 AND disaster_support_amount >= 0 AND disaster_support_amount <= total_amount AND customer_amount = total_amount - disaster_support_amount");

            migrationBuilder.AddCheckConstraint(
                name: "ck_file_reference_purpose",
                table: "file_reference",
                sql: "purpose IN ('ONSITE_SURVEY_EVIDENCE', 'QUOTATION_DOCUMENT', 'CONTRACT_DOCUMENT', 'SIGNED_CONTRACT', 'INSTALLATION_EVIDENCE', 'KNOWLEDGE_DOCUMENT', 'PROJECT_DOCUMENT', 'SERVICE_EVIDENCE', 'PRODUCT_IMAGE', 'PACKAGE_IMAGE', 'PAYMENT_EVIDENCE', 'SIGNED_CONTRACT_PAGE', 'ACCEPTANCE_EVIDENCE', 'COLLECTION_EVIDENCE')");
        }
    }
}
