-- SmartSolar — simplified installation workflow and no refunds: production PREFLIGHT (read-only).
-- Migration: 20261212060559_SimplifiedInstallationStartAndNoRefund (after 20261211155912_ContractSignBeforeDepositAndDirectCash).
-- Every statement is a SELECT inside a READ ONLY transaction that is rolled back: nothing can be written.
-- Run with:  psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/simplified-installation-no-refund-preflight-readonly.sql

BEGIN TRANSACTION READ ONLY;

-- 1. Migration history: V4 (20261211155912_…) must be the latest applied; this migration must not be applied yet.
SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 5;
SELECT
    EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261211155912_ContractSignBeforeDepositAndDirectCash')   AS v4_applied,
    EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund')    AS this_migration_applied,
    to_regclass('public.unapplied_payment') IS NOT NULL                                                                             AS unapplied_payment_exists;

-- 2. Refund history (kept unchanged; nothing is refunded by the application any more).
SELECT status, count(*) AS rows, sum(original_amount) AS original_amount, sum(coalesce(approved_amount, 0)) AS approved_amount
FROM refund_record GROUP BY status ORDER BY status;
-- 2a. Unapplied money recorded as "refund requests": carried over to unapplied_payment by the migration (expected copy count).
SELECT count(*) AS unapplied_rows_to_carry_over, sum(original_amount) AS amount
FROM refund_record r
WHERE r.status = 'PENDING_APPROVAL' AND r.original_amount > 0 AND r.reason LIKE '%received but not applied%'
  AND EXISTS (SELECT 1 FROM payment_attempt a WHERE a.id = r.payment_attempt_id);
-- 2b. REPORT — refunds still "in progress" (APPROVED / PENDING_APPROVAL that are not unapplied money): the application will NOT execute them. Decide
--     outside the system; they stay in refund_record as history.
SELECT id, status, original_amount, approved_amount, service_item_id, request_id, quotation_id, payment_attempt_id, created_at, left(reason, 120) AS reason
FROM refund_record
WHERE status IN ('PENDING_APPROVAL', 'APPROVED') AND NOT (status = 'PENDING_APPROVAL' AND reason LIKE '%received but not applied%')
ORDER BY created_at;
-- 2c. Payment attempts in the historical REFUND_REQUIRED state (read like REVIEW_REQUIRED from now on; not changed).
SELECT status, count(*) AS attempts, sum(coalesce(amount_paid, 0)) AS amount_paid
FROM payment_attempt WHERE status IN ('REFUND_REQUIRED', 'REVIEW_REQUIRED') GROUP BY status;
-- 2d. Failed paid repairs with a refund status from the retired rule (history; no longer block the request closure).
SELECT financial_resolution_status, count(*) FROM equipment_pickup_item WHERE financial_resolution_status IS NOT NULL GROUP BY 1 ORDER BY 1;

-- 3. Installation readiness (retired): projects that the old gate would hold — they are no longer held by it.
SELECT coalesce(readiness_status, '(none)') AS readiness_status, status, count(*) AS projects
FROM installation_project GROUP BY 1, 2 ORDER BY 1, 2;
-- 3a. Scheduled projects and what will still block their start under the new rules (documents required, by stored flag; survey assessment).
SELECT p.id, p.status, c.status AS contract_status, c.deposit_paid_at IS NOT NULL AS deposit_paid,
       (SELECT string_agg(i.code, ',') FROM installation_checklist_item i
         WHERE i.project_id = p.id AND i.code IN ('GRID_CONNECTION_APPROVAL', 'FIRE_SAFETY_APPROVAL', 'STRUCTURAL_ASSESSMENT') AND i.status <> 'SATISFIED') AS documents_not_satisfied,
       r.installation_feasibility, r.structural_suitability, r.electrical_suitability
FROM installation_project p
JOIN customer_contract c ON c.id = p.contract_id
LEFT JOIN LATERAL (SELECT * FROM onsite_survey_report s WHERE s.survey_request_id = p.survey_request_id ORDER BY (s.status = 'COMPLETED') DESC, s.updated_at DESC LIMIT 1) r ON true
WHERE p.status IN ('SCHEDULED', 'PENDING_TECHNICIAN_ACCEPTANCE', 'PENDING_ASSIGNMENT')
ORDER BY p.status, p.created_at;
-- 3b. Default the migration drops (set by Business V3 for rollout safety).
SELECT column_default FROM information_schema.columns WHERE table_name = 'installation_project' AND column_name = 'readiness_status';

-- 4. Surveys: completed reports without the new assessment (older reports: every legal document stays required; a new survey or an amendment records it).
SELECT count(*) FILTER (WHERE status = 'COMPLETED') AS completed_reports,
       count(*) FILTER (WHERE status = 'COMPLETED' AND installation_feasibility = 'FEASIBLE_WITH_CONDITIONS') AS conditional_reports
FROM onsite_survey_report;

ROLLBACK;
