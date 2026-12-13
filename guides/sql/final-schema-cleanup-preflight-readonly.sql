-- SmartSolar — final destructive schema cleanup: PREFLIGHT (read-only).
-- Baseline eaea35b: the latest applied migration is 20261212150027_ReplacementPurchaseAndPackageDisclosure (or 20261212192454_OverdueNotificationTracking
-- once step 1 is deployed). Gives the counts the owner must review before step 2 (20261212194100_FinalSchemaCleanup) drops the 9 tables and 17 columns.
-- Nothing is written: every statement is a SELECT inside a READ ONLY transaction that is rolled back.
-- Run with:  psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/final-schema-cleanup-preflight-readonly.sql > preflight-$(date +%Y%m%d-%H%M).txt
-- Supabase pooler: it ignores PGOPTIONS; the READ ONLY transaction below is what keeps the session read-only.

BEGIN TRANSACTION READ ONLY;

-- 0. Migration head (expect 20261212150027_… before step 1, 20261212192454_… between step 1 and step 2).
SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 3;

-- 1. The 9 tables step 2 drops (row counts = rows lost from the application database; export them first, plan §5).
SELECT 'contract_collection_activity' AS table_name, count(*) AS rows FROM contract_collection_activity
UNION ALL SELECT 'contract_collection_case', count(*) FROM contract_collection_case
UNION ALL SELECT 'installation_checklist_item', count(*) FROM installation_checklist_item
UNION ALL SELECT 'role_permission', count(*) FROM role_permission
UNION ALL SELECT 'permission', count(*) FROM permission
UNION ALL SELECT 'refund_record', count(*) FROM refund_record
UNION ALL SELECT 'installation_slot_offer', count(*) FROM installation_slot_offer
UNION ALL SELECT 'maintenance_entitlement', count(*) FROM maintenance_entitlement
UNION ALL SELECT 'cash_receipt_submission', count(*) FROM cash_receipt_submission
ORDER BY 1;

-- 2. GUARD — the exact counts FinalSchemaCleanup refuses to drop over (all must be 0, or the owner acknowledges the listed loss in writing).
SELECT 'open periodic-maintenance requests' AS blocker, count(*) AS n FROM service_request
 WHERE kind = 'MAINTENANCE' AND status NOT IN ('COMPLETED', 'NOT_COMPLETED', 'CANCELLED', 'CLOSED_DUPLICATE')
UNION ALL SELECT 'unused visits of paid / active maintenance terms', count(*) FROM maintenance_entitlement e JOIN service_subscription s ON s.id = e.subscription_id
 WHERE e.status IN ('AVAILABLE', 'BOOKED', 'NOT_COMPLETED') AND s.status IN ('PAID', 'ACTIVE', 'CANCELLATION_REQUESTED')
UNION ALL SELECT 'maintenance terms awaiting payment / paid / cancellation requested', count(*) FROM service_subscription
 WHERE kind = 'MAINTENANCE' AND status IN ('AWAITING_PAYMENT', 'PAID', 'CANCELLATION_REQUESTED')
UNION ALL SELECT 'unprovisioned bundled maintenance packages', count(*) FROM contract_service_package
 WHERE kind = 'MAINTENANCE' AND status IN ('COMMITTED', 'RECONCILIATION_REQUIRED')
UNION ALL SELECT 'issued quotations with a maintenance package', count(*) FROM quotation_service_package p JOIN quotation q ON q.id = p.quotation_id
 WHERE p.kind = 'MAINTENANCE' AND q.status IN ('ISSUED', 'REVISION_REQUESTED')
UNION ALL SELECT 'open refund records not carried to unapplied_payment', count(*) FROM refund_record r
 WHERE r.status IN ('PENDING_APPROVAL', 'APPROVED') AND NOT EXISTS (SELECT 1 FROM unapplied_payment u WHERE u.legacy_refund_record_id = r.id)
UNION ALL SELECT 'cash receipts still SUBMITTED', count(*) FROM cash_receipt_submission WHERE status = 'SUBMITTED';

-- 3. Collections: cases (the overdue notice marker is back-filled from the earliest opened_at), activities, evidence files, overdue installments.
SELECT status, count(*) AS cases, sum(amount_due) AS amount_due, min(opened_at) AS first_opened, max(opened_at) AS last_opened
FROM contract_collection_case GROUP BY status ORDER BY status;
SELECT kind, count(*) AS activities, count(evidence_file_ids) AS with_evidence, count(promised_payment_date) AS with_promise
FROM contract_collection_activity GROUP BY kind ORDER BY kind;
SELECT count(*) AS collection_evidence_files FROM file_reference WHERE purpose = 'COLLECTION_EVIDENCE';
SELECT count(*) AS overdue_installments, count(c.installment_id) AS with_a_case
FROM contract_installment i LEFT JOIN (SELECT DISTINCT installment_id FROM contract_collection_case) c ON c.installment_id = i.id
WHERE i.status = 'DUE' AND i.due_at < now();

-- 4. Cash receipts: statuses; payment evidence that exists ONLY in a receipt (not the evidence recorded on its payment attempt).
SELECT kind, status, count(*) AS receipts, sum(amount) AS amount FROM cash_receipt_submission GROUP BY kind, status ORDER BY kind, status;
SELECT count(*) AS receipts_whose_photo_is_not_on_the_payment,
       count(*) FILTER (WHERE r.status = 'ACCEPTED') AS accepted_ones
FROM cash_receipt_submission r JOIN payment_attempt a ON a.id = r.payment_attempt_id
WHERE a.evidence_file_id IS DISTINCT FROM r.evidence_file_id;
SELECT count(*) AS accepted_receipt_number_differs_from_payment
FROM cash_receipt_submission r JOIN payment_attempt a ON a.id = r.payment_attempt_id
WHERE r.status = 'ACCEPTED' AND a.provider_reference IS DISTINCT FROM r.receipt_number;
-- Open CASH payments (they stay open and are confirmed directly by the assigned technician after the cleanup).
SELECT count(*) AS open_cash_payments FROM payment_attempt WHERE provider = 'CASH' AND status IN ('PENDING', 'PROCESSING');

-- 5. Refund history: statuses, amounts, and which rows were already carried into unapplied_payment (2026-12-12).
SELECT r.status, count(*) AS rows, sum(r.original_amount) AS original_amount, sum(coalesce(r.approved_amount, 0)) AS approved_amount,
       count(u.id) AS carried_to_unapplied_payment
FROM refund_record r LEFT JOIN unapplied_payment u ON u.legacy_refund_record_id = r.id GROUP BY r.status ORDER BY r.status;
SELECT status, count(*) AS attempts, sum(coalesce(amount_paid, 0)) AS amount_paid FROM payment_attempt WHERE status IN ('REFUND_REQUIRED', 'REVIEW_REQUIRED') GROUP BY status;

-- 6. Slot offers: OPEN offers are dropped with the table (they hold no capacity; the technician records the agreed date as today).
SELECT o.status, count(*) AS offers, count(*) FILTER (WHERE p.status IS NOT NULL AND p.status NOT IN ('COMPLETED', 'CANCELLED')) AS on_live_projects
FROM installation_slot_offer o LEFT JOIN installation_project p ON p.contract_id = o.contract_id GROUP BY o.status ORDER BY o.status;

-- 7. Periodic maintenance: packages, terms (with visits), requests and Sales follow-ups. ONE_TIME_MAINTENANCE (paid, single) is kept.
SELECT kind, is_active, count(*) FROM service_package GROUP BY kind, is_active ORDER BY kind, is_active;
SELECT s.status, count(DISTINCT s.id) AS maintenance_terms, count(e.id) AS visits,
       count(e.id) FILTER (WHERE e.status IN ('AVAILABLE', 'BOOKED', 'NOT_COMPLETED')) AS usable_visits,
       count(e.id) FILTER (WHERE e.status = 'CONSUMED') AS consumed_visits
FROM service_subscription s LEFT JOIN maintenance_entitlement e ON e.subscription_id = s.id
WHERE s.kind = 'MAINTENANCE' GROUP BY s.status ORDER BY s.status;
SELECT kind, status, count(*) FROM service_request WHERE kind IN ('MAINTENANCE', 'ONE_TIME_MAINTENANCE') GROUP BY kind, status ORDER BY kind, status;
SELECT task_type, status, count(*) FROM sales_task WHERE task_type IN ('MAINTENANCE_FOLLOW_UP', 'MAINTENANCE_QUOTATION') GROUP BY 1, 2 ORDER BY 1, 2;
SELECT p.status, count(*) AS bundled_maintenance_packages, sum(p.total_amount) AS amount FROM contract_service_package p
WHERE p.kind = 'MAINTENANCE' GROUP BY p.status ORDER BY p.status;
SELECT count(*) AS retail_maintenance_payment_lines, sum(amount) AS amount FROM payment_attempt_item WHERE item_type = 'MAINTENANCE_PACKAGE' AND status = 'SETTLED';

-- 8. Installation checklist and the 15 retired installation / survey columns (non-null data that is dropped).
SELECT status, count(*) AS items, count(evidence_file_id) AS with_evidence, count(note) AS with_note, count(verified_at) AS verified
FROM installation_checklist_item GROUP BY status ORDER BY status;
SELECT count(*) FILTER (WHERE readiness_status IS NOT NULL)      AS readiness_status,
       count(*) FILTER (WHERE readiness_decided_at IS NOT NULL)  AS readiness_decided_at,
       count(*) FILTER (WHERE readiness_reason IS NOT NULL)      AS readiness_reason,
       count(*) FILTER (WHERE readiness_round > 0)               AS readiness_round,
       count(*) FILTER (WHERE safety_check_status IS NOT NULL)   AS safety_check_status,
       count(*) FILTER (WHERE safety_check_note IS NOT NULL)     AS safety_check_note,
       count(*) FILTER (WHERE safety_checked_at IS NOT NULL)     AS safety_checked_at
FROM installation_project;
SELECT count(*) FILTER (WHERE conditions_confirmed_at IS NOT NULL)        AS conditions_confirmed,
       count(*) FILTER (WHERE conditions_confirmation_note IS NOT NULL)   AS conditions_note,
       count(*) FILTER (WHERE required_permits IS NOT NULL)               AS required_permits
FROM onsite_survey_report;

-- 9. Permissions: seeded rows only (authorization uses role codes in the JWT).
SELECT p.code, count(rp.role_id) AS roles FROM permission p LEFT JOIN role_permission rp ON rp.permission_id = p.id GROUP BY p.code ORDER BY p.code;

-- 10. Baseline counts of KEPT tables the cleanup writes to or relies on (compare with the post-migration verification).
SELECT 'payment_event' AS table_name, count(*) AS rows FROM payment_event
UNION ALL SELECT 'after_sales_event', count(*) FROM after_sales_event
UNION ALL SELECT 'contract_event', count(*) FROM contract_event
UNION ALL SELECT 'installation_event', count(*) FROM installation_event
UNION ALL SELECT 'payment_attempt', count(*) FROM payment_attempt
UNION ALL SELECT 'unapplied_payment', count(*) FROM unapplied_payment
UNION ALL SELECT 'contract_installment', count(*) FROM contract_installment
UNION ALL SELECT 'service_subscription', count(*) FROM service_subscription
UNION ALL SELECT 'service_request', count(*) FROM service_request
UNION ALL SELECT 'sales_task', count(*) FROM sales_task
UNION ALL SELECT 'equipment_pickup_receipt', count(*) FROM equipment_pickup_receipt
ORDER BY 1;

ROLLBACK;
