using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Final destructive schema cleanup (2026-12-13; guides/SMARTSOLAR_FINAL_SCHEMA_CLEANUP_PLAN.md). Applied after the additive
    /// <c>OverdueNotificationTracking</c> and only once the previous API is stopped (it maps every object dropped here). PostgreSQL steps, in one transaction:
    /// a guard that refuses to run while customer rights or open money states would be lost (unless the owner acknowledged it in the session), the repeated
    /// overdue back-fill, a copy of the facts that exist nowhere else into existing audit tables, the deactivation of the discontinued MAINTENANCE packages,
    /// then the drops (dependants first, never CASCADE). Down recreates the empty objects only: dropped rows come back only from the backup / CSV export.
    /// </summary>
    public partial class FinalSchemaCleanup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql(@"
-- ===== 1. Guard: stop before anything is changed when customer rights or open money states would be lost silently.
DO $guard$
DECLARE
    ack text := coalesce(current_setting('smartsolar.final_cleanup_ack', true), '');
    m_requests int; m_visits int; m_terms int; m_commitments int; m_quotations int; r_open int; c_open int;
BEGIN
    SELECT count(*) INTO m_requests FROM service_request
     WHERE kind = 'MAINTENANCE' AND status NOT IN ('COMPLETED', 'NOT_COMPLETED', 'CANCELLED', 'CLOSED_DUPLICATE');
    SELECT count(*) INTO m_visits FROM maintenance_entitlement e JOIN service_subscription s ON s.id = e.subscription_id
     WHERE e.status IN ('AVAILABLE', 'BOOKED', 'NOT_COMPLETED') AND s.status IN ('PAID', 'ACTIVE', 'CANCELLATION_REQUESTED');
    SELECT count(*) INTO m_terms FROM service_subscription
     WHERE kind = 'MAINTENANCE' AND status IN ('AWAITING_PAYMENT', 'PAID', 'CANCELLATION_REQUESTED');
    SELECT count(*) INTO m_commitments FROM contract_service_package
     WHERE kind = 'MAINTENANCE' AND status IN ('COMMITTED', 'RECONCILIATION_REQUIRED');
    SELECT count(*) INTO m_quotations FROM quotation_service_package p JOIN quotation q ON q.id = p.quotation_id
     WHERE p.kind = 'MAINTENANCE' AND q.status IN ('ISSUED', 'REVISION_REQUESTED');
    SELECT count(*) INTO r_open FROM refund_record r
     WHERE r.status IN ('PENDING_APPROVAL', 'APPROVED') AND NOT EXISTS (SELECT 1 FROM unapplied_payment u WHERE u.legacy_refund_record_id = r.id);
    SELECT count(*) INTO c_open FROM cash_receipt_submission WHERE status = 'SUBMITTED';
    IF m_requests + m_visits + m_terms + m_commitments + m_quotations + r_open + c_open > 0 AND ack <> 'ACCEPT_LISTED_LOSSES' THEN
        RAISE EXCEPTION USING
            MESSAGE = format('FinalSchemaCleanup blocked: open periodic-maintenance requests %s, unused visits of paid/active terms %s, maintenance terms awaiting payment/paid/cancellation %s, '
                || 'unprovisioned bundled maintenance packages %s, issued quotations with a maintenance package %s, open refund records not in unapplied_payment %s, '
                || 'cash receipts still SUBMITTED %s.', m_requests, m_visits, m_terms, m_commitments, m_quotations, r_open, c_open),
            HINT = 'Resolve them (see guides/SMARTSOLAR_FINAL_SCHEMA_CLEANUP_PLAN.md), or, with the owner''s written approval of the loss, run SET smartsolar.final_cleanup_ack = ''ACCEPT_LISTED_LOSSES''; in the same session first.';
    END IF;
END
$guard$;

-- ===== 2. Overdue notice guard: repeat the back-fill (cases opened by the previous API after OverdueNotificationTracking).
UPDATE contract_installment i
SET overdue_notified_at = c.first_opened_at
FROM (SELECT installment_id, min(opened_at) AS first_opened_at FROM contract_collection_case GROUP BY installment_id) c
WHERE c.installment_id = i.id AND i.overdue_notified_at IS NULL;

-- ===== 3. Facts that exist nowhere else are copied into existing audit tables (idempotent: one row per source row).
-- 3a. Technician cash receipts -> payment_event of their payment attempt (accepted receipts' number, photo and confirmer are already on payment_attempt).
INSERT INTO payment_event (id, payment_attempt_id, contract_id, event_type, from_status, to_status, source, detail, created_at)
SELECT gen_random_uuid(), r.payment_attempt_id, a.contract_id, 'CASH_RECEIPT_ARCHIVED', r.status, NULL, 'SYSTEM',
       left(format('receipt %s no %s %s VND collected by %s %s UTC; photo %s; reviewed by %s %s: %s',
                   r.id, r.receipt_number, r.amount::numeric(18,0), r.collected_by_user_id, to_char(r.collected_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'),
                   r.evidence_file_id, coalesce(r.reviewed_by_user_id::text, '-'), coalesce(to_char(r.reviewed_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'), '-'),
                   coalesce(r.review_reason, r.note, '')), 300),
       r.submitted_at
FROM cash_receipt_submission r
JOIN payment_attempt a ON a.id = r.payment_attempt_id
WHERE NOT EXISTS (SELECT 1 FROM payment_event e WHERE e.event_type = 'CASH_RECEIPT_ARCHIVED' AND e.payment_attempt_id = r.payment_attempt_id
                  AND e.detail LIKE 'receipt ' || r.id::text || '%');

-- 3b. Historical refund records -> after_sales_event (subject REFUND, the subject of the older refund history rows).
INSERT INTO after_sales_event (id, subject_type, subject_id, event_type, actor_user_id, detail, created_at)
SELECT gen_random_uuid(), 'REFUND', r.id, 'REFUND_RECORD_ARCHIVED', coalesce(r.approved_by_user_id, r.recorded_by_user_id),
       left(jsonb_build_object('customer', r.customer_user_id, 'paymentAttempt', r.payment_attempt_id, 'subscription', r.subscription_id,
            'quotation', r.quotation_id, 'request', r.request_id, 'serviceItem', r.service_item_id, 'originalAmount', r.original_amount,
            'approvedAmount', r.approved_amount, 'status', r.status, 'approvedBy', r.approved_by_user_id, 'approvedAt', r.approved_at,
            'recordedBy', r.recorded_by_user_id, 'refundedAt', r.refunded_at, 'refundReference', r.refund_reference, 'evidenceFile', r.evidence_file_id,
            'updatedAt', r.updated_at, 'decisionNote', left(r.decision_note, 300), 'reason', left(r.reason, 600))::text, 2000),
       r.created_at
FROM refund_record r
WHERE NOT EXISTS (SELECT 1 FROM after_sales_event e WHERE e.event_type = 'REFUND_RECORD_ARCHIVED' AND e.subject_id = r.id);

-- 3c. Periodic maintenance visits (entitlements) -> after_sales_event of their subscription.
INSERT INTO after_sales_event (id, subject_type, subject_id, event_type, actor_user_id, detail, created_at)
SELECT gen_random_uuid(), 'SUBSCRIPTION', m.subscription_id, 'MAINTENANCE_VISIT_ARCHIVED', NULL,
       jsonb_build_object('entitlement', m.id, 'planMonth', m.plan_month, 'periodStartsAt', m.period_starts_at, 'periodEndsAt', m.period_ends_at,
            'status', m.status, 'currentRequest', m.current_request_id, 'extendedUntil', m.extended_until, 'notifiedAt', m.notified_at,
            'followUpCreatedAt', m.follow_up_created_at, 'consumedAt', m.consumed_at)::text,
       m.updated_at
FROM maintenance_entitlement m
WHERE NOT EXISTS (SELECT 1 FROM after_sales_event e WHERE e.event_type = 'MAINTENANCE_VISIT_ARCHIVED' AND e.subject_id = m.subscription_id
                  AND e.detail LIKE '%' || m.id::text || '%');

-- 3d. Collection cases (with their activities' promised dates and evidence files) -> contract_event.
INSERT INTO contract_event (id, contract_id, event_type, from_status, to_status, actor_user_id, detail, created_at)
SELECT gen_random_uuid(), c.contract_id, 'COLLECTION_CASE_ARCHIVED', c.status, NULL, coalesce(c.resolved_by_user_id, c.customer_user_id),
       left(format('case %s installment %s: %s VND due %s, opened %s UTC; promised %s; resolved %s: %s; %s activities; evidence %s',
                   c.id, c.installment_id, c.amount_due::numeric(18,0), to_char(c.due_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'),
                   to_char(c.opened_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'), coalesce(c.promised_payment_date::text, '-'),
                   coalesce(to_char(c.resolved_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'), '-'), coalesce(c.resolution, '-'),
                   (SELECT count(*) FROM contract_collection_activity x WHERE x.case_id = c.id),
                   coalesce((SELECT string_agg(x.evidence_file_ids::text, ' ') FROM contract_collection_activity x
                             WHERE x.case_id = c.id AND x.evidence_file_ids IS NOT NULL), '-')), 500),
       c.opened_at
FROM contract_collection_case c
WHERE NOT EXISTS (SELECT 1 FROM contract_event e WHERE e.event_type = 'COLLECTION_CASE_ARCHIVED' AND e.contract_id = c.contract_id
                  AND e.detail LIKE 'case ' || c.id::text || '%');

-- 3e. Decided legal-document checklist items (status, evidence file, note) -> installation_event.
INSERT INTO installation_event (id, project_id, event_type, actor_user_id, from_status, to_status, detail, created_at)
SELECT gen_random_uuid(), i.project_id, 'CHECKLIST_ITEM_ARCHIVED', coalesce(i.verified_by_user_id, p.customer_user_id), i.status, NULL,
       left(format('item %s %s ""%s"" (required %s): %s; evidence %s; verified %s UTC; %s', i.id, i.code, i.title, i.is_required, i.status,
                   coalesce(i.evidence_file_id::text, '-'), coalesce(to_char(i.verified_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'), '-'), coalesce(i.note, '')), 500),
       coalesce(i.verified_at, p.created_at)
FROM installation_checklist_item i
JOIN installation_project p ON p.id = i.project_id
WHERE (i.status <> 'PENDING' OR i.evidence_file_id IS NOT NULL OR i.note IS NOT NULL)
  AND NOT EXISTS (SELECT 1 FROM installation_event e WHERE e.event_type = 'CHECKLIST_ITEM_ARCHIVED' AND e.project_id = i.project_id
                  AND e.detail LIKE 'item ' || i.id::text || '%');

-- ===== 4. Periodic maintenance is no longer sold: historical MAINTENANCE packages become inactive (rows kept as catalog history).
UPDATE service_package SET is_active = false, updated_at = now(), revision = revision + 1 WHERE kind = 'MAINTENANCE' AND is_active;
");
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

            migrationBuilder.DropForeignKey(
                name: "fk_sales_task_entitlement",
                table: "sales_task");

            migrationBuilder.DropForeignKey(
                name: "fk_service_request_entitlement",
                table: "service_request");

            migrationBuilder.DropTable(
                name: "cash_receipt_submission");

            migrationBuilder.DropTable(
                name: "contract_collection_activity");

            migrationBuilder.DropTable(
                name: "installation_checklist_item");

            migrationBuilder.DropTable(
                name: "installation_slot_offer");

            migrationBuilder.DropTable(
                name: "maintenance_entitlement");

            migrationBuilder.DropTable(
                name: "refund_record");

            migrationBuilder.DropTable(
                name: "role_permission");

            migrationBuilder.DropTable(
                name: "contract_collection_case");

            migrationBuilder.DropTable(
                name: "permission");

            migrationBuilder.DropIndex(
                name: "ux_service_request_live_entitlement",
                table: "service_request");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_request_maintenance_link",
                table: "service_request");

            migrationBuilder.DropIndex(
                name: "ux_sales_task_open_entitlement",
                table: "sales_task");

            migrationBuilder.DropIndex(
                name: "IX_onsite_survey_report_conditions_confirmed_by_user_id",
                table: "onsite_survey_report");

            migrationBuilder.DropCheckConstraint(
                name: "ck_onsite_survey_report_conditions_confirmation",
                table: "onsite_survey_report");

            migrationBuilder.DropIndex(
                name: "ix_knowledge_document_status",
                table: "knowledge_document");

            migrationBuilder.DropIndex(
                name: "IX_installation_project_safety_check_assignment_id",
                table: "installation_project");

            migrationBuilder.DropIndex(
                name: "IX_installation_project_safety_checked_by_user_id",
                table: "installation_project");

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
                name: "ck_installation_project_safety_check",
                table: "installation_project");

            migrationBuilder.DropColumn(
                name: "maintenance_entitlement_id",
                table: "service_request");

            migrationBuilder.DropColumn(
                name: "entitlement_id",
                table: "sales_task");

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
                name: "required_permits",
                table: "onsite_survey_report");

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

        /// <summary>Schema rollback only (empty tables and null columns); the copied audit rows stay. Data is restored from the backup, never here.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "maintenance_entitlement_id",
                table: "service_request",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "entitlement_id",
                table: "sales_task",
                type: "uuid",
                nullable: true);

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
                name: "required_permits",
                table: "onsite_survey_report",
                type: "character varying(200)",
                maxLength: 200,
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
                name: "cash_receipt_submission",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    collected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    collected_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: true),
                    contract_installment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    evidence_file_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "INSTALLMENT"),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    payment_attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    review_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reviewed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    service_quotation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    service_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cash_receipt_submission", x => x.id);
                    table.CheckConstraint("ck_cash_receipt_submission_amount", "amount > 0");
                    table.CheckConstraint("ck_cash_receipt_submission_context", "(kind = 'INSTALLMENT' AND contract_id IS NOT NULL AND contract_installment_id IS NOT NULL AND service_quotation_id IS NULL AND service_request_id IS NULL) OR (kind = 'SERVICE_QUOTATION' AND service_quotation_id IS NOT NULL AND service_request_id IS NOT NULL AND contract_id IS NULL AND contract_installment_id IS NULL) OR (kind = 'SERVICE_PACKAGE' AND contract_id IS NOT NULL AND contract_installment_id IS NULL AND service_quotation_id IS NULL AND service_request_id IS NULL)");
                    table.CheckConstraint("ck_cash_receipt_submission_number", "length(trim(receipt_number)) > 0");
                    table.CheckConstraint("ck_cash_receipt_submission_review", "(status = 'SUBMITTED') = (reviewed_at IS NULL) AND (status NOT IN ('ACCEPTED', 'REJECTED') OR reviewed_by_user_id IS NOT NULL) AND (status <> 'REJECTED' OR length(trim(coalesce(review_reason, ''))) > 0)");
                    table.CheckConstraint("ck_cash_receipt_submission_status", "status IN ('SUBMITTED', 'ACCEPTED', 'REJECTED', 'WITHDRAWN')");
                    table.ForeignKey(
                        name: "fk_cash_receipt_submission_attempt",
                        column: x => x.payment_attempt_id,
                        principalTable: "payment_attempt",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cash_receipt_submission_collected_by",
                        column: x => x.collected_by_user_id,
                        principalTable: "technician_profile",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cash_receipt_submission_contract",
                        column: x => x.contract_id,
                        principalTable: "customer_contract",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cash_receipt_submission_evidence_file",
                        column: x => x.evidence_file_id,
                        principalTable: "file_reference",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cash_receipt_submission_installment",
                        column: x => x.contract_installment_id,
                        principalTable: "contract_installment",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cash_receipt_submission_reviewed_by",
                        column: x => x.reviewed_by_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cash_receipt_submission_service_quotation",
                        column: x => x.service_quotation_id,
                        principalTable: "service_quotation",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cash_receipt_submission_service_request",
                        column: x => x.service_request_id,
                        principalTable: "service_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "contract_collection_case",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount_due = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    installment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    promised_payment_date = table.Column<DateOnly>(type: "date", nullable: true),
                    resolution = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contract_collection_case", x => x.id);
                    table.CheckConstraint("ck_contract_collection_case_amount", "amount_due > 0");
                    table.CheckConstraint("ck_contract_collection_case_resolved", "(status = 'RESOLVED') = (resolved_at IS NOT NULL AND resolution IS NOT NULL)");
                    table.CheckConstraint("ck_contract_collection_case_status", "status IN ('OVERDUE', 'SALES_CONTACT_REQUIRED', 'CONTACTED', 'NEGOTIATION_IN_PROGRESS', 'AGREEMENT_RECORDED', 'ESCALATED_TO_MANAGER', 'LEGAL_REVIEW_REQUIRED', 'RESOLVED')");
                    table.ForeignKey(
                        name: "fk_contract_collection_case_contract",
                        column: x => x.contract_id,
                        principalTable: "customer_contract",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_contract_collection_case_customer",
                        column: x => x.customer_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_contract_collection_case_installment",
                        column: x => x.installment_id,
                        principalTable: "contract_installment",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_contract_collection_case_resolved_by",
                        column: x => x.resolved_by_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "installation_checklist_item",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    evidence_file_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_required = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    verified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    verified_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_installation_checklist_item", x => x.id);
                    table.CheckConstraint("ck_installation_checklist_item_status", "status IN ('PENDING', 'SATISFIED', 'NOT_APPLICABLE')");
                    table.ForeignKey(
                        name: "FK_installation_checklist_item_file_reference_evidence_file_id",
                        column: x => x.evidence_file_id,
                        principalTable: "file_reference",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_installation_checklist_item_installation_project_project_id",
                        column: x => x.project_id,
                        principalTable: "installation_project",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_installation_checklist_item_user_account_verified_by_user_id",
                        column: x => x.verified_by_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "installation_slot_offer",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    selected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    selected_schedule_id = table.Column<Guid>(type: "uuid", nullable: true),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    technician_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    withdrawn_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    withdrawn_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_installation_slot_offer", x => x.id);
                    table.CheckConstraint("ck_installation_slot_offer_interval", "ends_at > starts_at");
                    table.CheckConstraint("ck_installation_slot_offer_selected", "(status = 'SELECTED') = (selected_at IS NOT NULL AND selected_schedule_id IS NOT NULL)");
                    table.CheckConstraint("ck_installation_slot_offer_status", "status IN ('OPEN', 'SELECTED', 'WITHDRAWN')");
                    table.CheckConstraint("ck_installation_slot_offer_withdrawn", "(status = 'WITHDRAWN') = (withdrawn_at IS NOT NULL AND withdrawn_reason IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_installation_slot_offer_contract",
                        column: x => x.contract_id,
                        principalTable: "customer_contract",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_installation_slot_offer_created_by",
                        column: x => x.created_by_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_installation_slot_offer_selected_schedule",
                        column: x => x.selected_schedule_id,
                        principalTable: "installation_schedule_proposal",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_installation_slot_offer_technician",
                        column: x => x.technician_user_id,
                        principalTable: "technician_profile",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_entitlement",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    current_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    extended_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    follow_up_created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    notified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    period_ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    period_starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    plan_month = table.Column<int>(type: "integer", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_maintenance_entitlement", x => x.id);
                    table.CheckConstraint("ck_maintenance_entitlement_consumed", "(status = 'CONSUMED') = (consumed_at IS NOT NULL)");
                    table.CheckConstraint("ck_maintenance_entitlement_period", "plan_month >= 1 AND period_ends_at > period_starts_at");
                    table.CheckConstraint("ck_maintenance_entitlement_status", "status IN ('AVAILABLE', 'BOOKED', 'CONSUMED', 'NOT_COMPLETED', 'EXPIRED', 'EXPIRED_UNFULFILLED')");
                    table.ForeignKey(
                        name: "fk_maintenance_entitlement_current_request",
                        column: x => x.current_request_id,
                        principalTable: "service_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_maintenance_entitlement_subscription",
                        column: x => x.subscription_id,
                        principalTable: "service_subscription",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "permission",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    module = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_permission", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "refund_record",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    approved_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    approved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    customer_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decision_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    evidence_file_id = table.Column<Guid>(type: "uuid", nullable: true),
                    original_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    payment_attempt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quotation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    refund_reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    refunded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    service_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_refund_record", x => x.id);
                    table.CheckConstraint("ck_refund_record_amounts", "original_amount >= 0 AND (approved_amount IS NULL OR approved_amount BETWEEN 0 AND original_amount)");
                    table.CheckConstraint("ck_refund_record_refunded", "status <> 'REFUNDED' OR (refunded_at IS NOT NULL AND recorded_by_user_id IS NOT NULL AND approved_amount IS NOT NULL AND approved_by_user_id IS NOT NULL)");
                    table.CheckConstraint("ck_refund_record_status", "status IN ('PENDING_APPROVAL', 'APPROVED', 'REJECTED', 'REFUNDED')");
                    table.ForeignKey(
                        name: "fk_refund_record_approved_by",
                        column: x => x.approved_by_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_refund_record_customer",
                        column: x => x.customer_user_id,
                        principalTable: "customer",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_refund_record_evidence_file",
                        column: x => x.evidence_file_id,
                        principalTable: "file_reference",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_refund_record_payment_attempt",
                        column: x => x.payment_attempt_id,
                        principalTable: "payment_attempt",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_refund_record_quotation",
                        column: x => x.quotation_id,
                        principalTable: "service_quotation",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_refund_record_recorded_by",
                        column: x => x.recorded_by_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_refund_record_request",
                        column: x => x.request_id,
                        principalTable: "service_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_refund_record_service_item",
                        column: x => x.service_item_id,
                        principalTable: "service_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_refund_record_subscription",
                        column: x => x.subscription_id,
                        principalTable: "service_subscription",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "contract_collection_activity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    evidence_file_ids = table.Column<string>(type: "jsonb", nullable: true),
                    from_status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    promised_payment_date = table.Column<DateOnly>(type: "date", nullable: true),
                    summary = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    to_status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contract_collection_activity", x => x.id);
                    table.CheckConstraint("ck_contract_collection_activity_kind", "kind IN ('OPENED', 'CONTACT', 'NEGOTIATION', 'AGREEMENT', 'NOTE', 'ESCALATE', 'LEGAL_REVIEW', 'RESOLVE', 'PAID')");
                    table.ForeignKey(
                        name: "fk_contract_collection_activity_actor",
                        column: x => x.actor_user_id,
                        principalTable: "user_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_contract_collection_activity_case",
                        column: x => x.case_id,
                        principalTable: "contract_collection_case",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "role_permission",
                columns: table => new
                {
                    role_id = table.Column<Guid>(type: "uuid", nullable: false),
                    permission_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_role_permission", x => new { x.role_id, x.permission_id });
                    table.ForeignKey(
                        name: "FK_role_permission_permission_permission_id",
                        column: x => x.permission_id,
                        principalTable: "permission",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_role_permission_role_role_id",
                        column: x => x.role_id,
                        principalTable: "role",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_service_request_live_entitlement",
                table: "service_request",
                column: "maintenance_entitlement_id",
                unique: true,
                filter: "maintenance_entitlement_id IS NOT NULL AND status NOT IN ('COMPLETED', 'NOT_COMPLETED', 'CANCELLED', 'CLOSED_DUPLICATE')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_request_maintenance_link",
                table: "service_request",
                sql: "(kind = 'MAINTENANCE') = (maintenance_entitlement_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ux_sales_task_open_entitlement",
                table: "sales_task",
                columns: new[] { "entitlement_id", "task_type" },
                unique: true,
                filter: "entitlement_id IS NOT NULL AND status IN ('OPEN', 'CLAIMED', 'IN_PROGRESS')");

            migrationBuilder.CreateIndex(
                name: "IX_onsite_survey_report_conditions_confirmed_by_user_id",
                table: "onsite_survey_report",
                column: "conditions_confirmed_by_user_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_onsite_survey_report_conditions_confirmation",
                table: "onsite_survey_report",
                sql: "(conditions_confirmed_version IS NULL) = (conditions_confirmed_at IS NULL) AND (conditions_confirmed_version IS NULL) = (conditions_confirmed_by_user_id IS NULL) AND (conditions_confirmed_version IS NULL OR (conditions_confirmed_version BETWEEN 1 AND version AND conditions_confirmation_note IS NOT NULL))");

            migrationBuilder.CreateIndex(
                name: "ix_knowledge_document_status",
                table: "knowledge_document",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "IX_installation_project_safety_check_assignment_id",
                table: "installation_project",
                column: "safety_check_assignment_id");

            migrationBuilder.CreateIndex(
                name: "IX_installation_project_safety_checked_by_user_id",
                table: "installation_project",
                column: "safety_checked_by_user_id");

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
                name: "ck_installation_project_safety_check",
                table: "installation_project",
                sql: "safety_check_status IS NULL OR (safety_check_status IN ('CONFIRMED', 'ISSUE_REPORTED') AND safety_checked_at IS NOT NULL AND safety_checked_by_user_id IS NOT NULL AND safety_check_assignment_id IS NOT NULL AND (safety_check_status <> 'ISSUE_REPORTED' OR safety_check_note IS NOT NULL))");

            migrationBuilder.CreateIndex(
                name: "IX_cash_receipt_submission_collected_by_user_id",
                table: "cash_receipt_submission",
                column: "collected_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_cash_receipt_submission_contract_id",
                table: "cash_receipt_submission",
                column: "contract_id");

            migrationBuilder.CreateIndex(
                name: "IX_cash_receipt_submission_evidence_file_id",
                table: "cash_receipt_submission",
                column: "evidence_file_id");

            migrationBuilder.CreateIndex(
                name: "ix_cash_receipt_submission_installment",
                table: "cash_receipt_submission",
                column: "contract_installment_id");

            migrationBuilder.CreateIndex(
                name: "IX_cash_receipt_submission_reviewed_by_user_id",
                table: "cash_receipt_submission",
                column: "reviewed_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_cash_receipt_submission_service_quotation",
                table: "cash_receipt_submission",
                column: "service_quotation_id");

            migrationBuilder.CreateIndex(
                name: "ix_cash_receipt_submission_service_request_status",
                table: "cash_receipt_submission",
                columns: new[] { "service_request_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_cash_receipt_submission_status_submitted_at",
                table: "cash_receipt_submission",
                columns: new[] { "status", "submitted_at" });

            migrationBuilder.CreateIndex(
                name: "ux_cash_receipt_submission_live_number",
                table: "cash_receipt_submission",
                column: "receipt_number",
                unique: true,
                filter: "status IN ('SUBMITTED', 'ACCEPTED')");

            migrationBuilder.CreateIndex(
                name: "ux_cash_receipt_submission_one_accepted",
                table: "cash_receipt_submission",
                columns: new[] { "payment_attempt_id", "status" },
                unique: true,
                filter: "status = 'ACCEPTED'");

            migrationBuilder.CreateIndex(
                name: "ux_cash_receipt_submission_one_open",
                table: "cash_receipt_submission",
                column: "payment_attempt_id",
                unique: true,
                filter: "status = 'SUBMITTED'");

            migrationBuilder.CreateIndex(
                name: "IX_contract_collection_activity_actor_user_id",
                table: "contract_collection_activity",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_contract_collection_activity_case",
                table: "contract_collection_activity",
                columns: new[] { "case_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_contract_collection_case_contract",
                table: "contract_collection_case",
                column: "contract_id");

            migrationBuilder.CreateIndex(
                name: "IX_contract_collection_case_customer_user_id",
                table: "contract_collection_case",
                column: "customer_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_contract_collection_case_resolved_by_user_id",
                table: "contract_collection_case",
                column: "resolved_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_contract_collection_case_status_opened",
                table: "contract_collection_case",
                columns: new[] { "status", "opened_at" });

            migrationBuilder.CreateIndex(
                name: "ux_contract_collection_case_one_open",
                table: "contract_collection_case",
                column: "installment_id",
                unique: true,
                filter: "status <> 'RESOLVED'");

            migrationBuilder.CreateIndex(
                name: "IX_installation_checklist_item_evidence_file_id",
                table: "installation_checklist_item",
                column: "evidence_file_id");

            migrationBuilder.CreateIndex(
                name: "IX_installation_checklist_item_verified_by_user_id",
                table: "installation_checklist_item",
                column: "verified_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_installation_checklist_item_project_code",
                table: "installation_checklist_item",
                columns: new[] { "project_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_installation_slot_offer_contract_status",
                table: "installation_slot_offer",
                columns: new[] { "contract_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_installation_slot_offer_created_by_user_id",
                table: "installation_slot_offer",
                column: "created_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_installation_slot_offer_technician_status",
                table: "installation_slot_offer",
                columns: new[] { "technician_user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_installation_slot_offer_open_interval",
                table: "installation_slot_offer",
                columns: new[] { "contract_id", "starts_at", "ends_at" },
                unique: true,
                filter: "status = 'OPEN'");

            migrationBuilder.CreateIndex(
                name: "ux_installation_slot_offer_selected_schedule",
                table: "installation_slot_offer",
                column: "selected_schedule_id",
                unique: true,
                filter: "selected_schedule_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_maintenance_entitlement_current_request_id",
                table: "maintenance_entitlement",
                column: "current_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_entitlement_status_period",
                table: "maintenance_entitlement",
                columns: new[] { "status", "period_starts_at" });

            migrationBuilder.CreateIndex(
                name: "ux_maintenance_entitlement_subscription_month",
                table: "maintenance_entitlement",
                columns: new[] { "subscription_id", "plan_month" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_refund_record_approved_by_user_id",
                table: "refund_record",
                column: "approved_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_refund_record_customer_user_id",
                table: "refund_record",
                column: "customer_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_refund_record_evidence_file_id",
                table: "refund_record",
                column: "evidence_file_id");

            migrationBuilder.CreateIndex(
                name: "IX_refund_record_payment_attempt_id",
                table: "refund_record",
                column: "payment_attempt_id");

            migrationBuilder.CreateIndex(
                name: "IX_refund_record_quotation_id",
                table: "refund_record",
                column: "quotation_id");

            migrationBuilder.CreateIndex(
                name: "IX_refund_record_recorded_by_user_id",
                table: "refund_record",
                column: "recorded_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_refund_record_refunded_at",
                table: "refund_record",
                column: "refunded_at");

            migrationBuilder.CreateIndex(
                name: "IX_refund_record_request_id",
                table: "refund_record",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "ix_refund_record_status_created_at",
                table: "refund_record",
                columns: new[] { "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_refund_record_subscription_id",
                table: "refund_record",
                column: "subscription_id");

            migrationBuilder.CreateIndex(
                name: "ux_refund_record_service_item",
                table: "refund_record",
                column: "service_item_id",
                unique: true,
                filter: "service_item_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_role_permission_permission_id",
                table: "role_permission",
                column: "permission_id");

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

            migrationBuilder.AddForeignKey(
                name: "fk_sales_task_entitlement",
                table: "sales_task",
                column: "entitlement_id",
                principalTable: "maintenance_entitlement",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_service_request_entitlement",
                table: "service_request",
                column: "maintenance_entitlement_id",
                principalTable: "maintenance_entitlement",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
