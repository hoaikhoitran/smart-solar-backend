-- SmartSolar — final destructive schema cleanup: POST-MIGRATION VERIFICATION (read-only).
-- Run after step 2 (20261212194100_FinalSchemaCleanup). Every check returns ok = true; anything else stops the release (plan §6).
-- Run with:  psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/final-schema-cleanup-postmigration-verify-readonly.sql > verify-$(date +%Y%m%d-%H%M).txt

BEGIN TRANSACTION READ ONLY;

-- 1. Migration head.
SELECT 'migration head is FinalSchemaCleanup' AS check_name,
       (SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 1) = '20261212194100_FinalSchemaCleanup' AS ok
UNION ALL
-- 2. The 9 tables are gone.
SELECT 'dropped tables absent', bool_and(to_regclass(t) IS NULL)
FROM unnest(ARRAY['contract_collection_activity', 'contract_collection_case', 'installation_checklist_item', 'role_permission', 'permission', 'refund_record',
                  'installation_slot_offer', 'maintenance_entitlement', 'cash_receipt_submission']) AS t
UNION ALL
-- 3. The 17 columns are gone (15 retired installation / survey columns + the two maintenance links).
SELECT 'dropped columns absent', NOT EXISTS (
    SELECT 1 FROM information_schema.columns c
    WHERE c.table_schema = 'public' AND (c.table_name, c.column_name) IN (
        ('installation_project', 'readiness_status'), ('installation_project', 'readiness_decided_at'), ('installation_project', 'readiness_decided_by_user_id'),
        ('installation_project', 'readiness_reason'), ('installation_project', 'readiness_round'), ('installation_project', 'safety_check_status'),
        ('installation_project', 'safety_check_note'), ('installation_project', 'safety_checked_at'), ('installation_project', 'safety_checked_by_user_id'),
        ('installation_project', 'safety_check_assignment_id'), ('onsite_survey_report', 'conditions_confirmed_at'),
        ('onsite_survey_report', 'conditions_confirmed_by_user_id'), ('onsite_survey_report', 'conditions_confirmed_version'),
        ('onsite_survey_report', 'conditions_confirmation_note'), ('onsite_survey_report', 'required_permits'),
        ('service_request', 'maintenance_entitlement_id'), ('sales_task', 'entitlement_id')))
UNION ALL
-- 4. The overdue notice marker exists, and every installment whose collection case was archived is marked notified (never notified twice).
SELECT 'overdue_notified_at present', EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'contract_installment' AND column_name = 'overdue_notified_at')
UNION ALL
SELECT 'every archived collection case installment is marked notified', NOT EXISTS (
    SELECT 1 FROM contract_event e
    JOIN contract_installment i ON i.id = substring(e.detail FROM 'installment ([0-9a-f-]{36})')::uuid
    WHERE e.event_type = 'COLLECTION_CASE_ARCHIVED' AND i.overdue_notified_at IS NULL)
UNION ALL
-- 5. No constraint or index still names a dropped object (no dangling FK, no CASCADE was needed).
SELECT 'no constraint references a dropped object', NOT EXISTS (
    SELECT 1 FROM pg_constraint WHERE connamespace = 'public'::regnamespace
      AND (conname LIKE '%collection%' OR conname LIKE '%checklist%' OR conname LIKE '%permission%' OR conname LIKE '%refund_record%'
           OR conname LIKE '%slot_offer%' OR conname LIKE '%entitlement%' OR conname LIKE '%cash_receipt%' OR conname LIKE '%readiness%'
           OR conname LIKE '%safety_check%' OR conname LIKE '%conditions_confirm%'))
UNION ALL
SELECT 'no index references a dropped object', NOT EXISTS (
    SELECT 1 FROM pg_indexes WHERE schemaname = 'public'
      AND (indexname LIKE '%collection%' OR indexname LIKE '%checklist%' OR indexname LIKE '%permission%' OR indexname LIKE '%refund_record%'
           OR indexname LIKE '%slot_offer%' OR indexname LIKE '%entitlement%' OR indexname LIKE '%cash_receipt%' OR indexname LIKE '%safety_check%'
           OR indexname LIKE '%conditions_confirmed%' OR indexname = 'ix_knowledge_document_status')
      -- kept: unapplied_payment.legacy_refund_record_id traces the rows carried over on 2026-12-12 to the refund export
      AND indexname <> 'ux_unapplied_payment_legacy_refund_record')
UNION ALL
-- 6. Periodic maintenance is no longer sold.
SELECT 'no active MAINTENANCE package', NOT EXISTS (SELECT 1 FROM service_package WHERE kind = 'MAINTENANCE' AND is_active)
UNION ALL
-- 7. Kept objects that the cleanup must not touch are present.
SELECT 'kept tables present', bool_and(to_regclass(t) IS NOT NULL)
FROM unnest(ARRAY['equipment_pickup_receipt', 'equipment_pickup_item', 'unapplied_payment', 'payment_attempt', 'payment_attempt_item', 'payment_event',
                  'payment_webhook_event', 'contract_installment', 'service_package', 'service_subscription', 'service_request', 'sales_task', 'role',
                  'user_role', 'contract_signature_set', 'contract_signed_page', 'contract_signature_submission', 'installation_schedule_proposal']) AS t;

-- 8. Rows copied into existing audit tables before the drops (compare with preflight §1: receipts, refunds, visits, cases, decided checklist items).
SELECT event_type, count(*) AS rows FROM payment_event WHERE event_type = 'CASH_RECEIPT_ARCHIVED' GROUP BY event_type
UNION ALL SELECT event_type, count(*) FROM after_sales_event WHERE event_type IN ('REFUND_RECORD_ARCHIVED', 'MAINTENANCE_VISIT_ARCHIVED') GROUP BY event_type
UNION ALL SELECT event_type, count(*) FROM contract_event WHERE event_type = 'COLLECTION_CASE_ARCHIVED' GROUP BY event_type
UNION ALL SELECT event_type, count(*) FROM installation_event WHERE event_type = 'CHECKLIST_ITEM_ARCHIVED' GROUP BY event_type
ORDER BY 1;

-- 9. Overdue installments now (each is notified once by the worker; notified_at is the first notice).
SELECT count(*) AS overdue_installments, count(overdue_notified_at) AS already_notified FROM contract_installment WHERE status = 'DUE' AND due_at < now();

-- 10. Schema inventory after the cleanup (application tables exclude the EF history table).
SELECT (SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE' AND table_name <> '__EFMigrationsHistory') AS tables,
       (SELECT count(*) FROM pg_indexes WHERE schemaname = 'public') AS indexes,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f') AS foreign_keys,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'c') AS check_constraints;

-- 11. Kept table counts (compare with preflight §10; only the audit tables grow, by the rows of §8).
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
