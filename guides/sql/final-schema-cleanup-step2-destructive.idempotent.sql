-- SmartSolar — final schema cleanup, STEP 2 (DESTRUCTIVE): 20261212194100_FinalSchemaCleanup.
-- Generated with: dotnet ef migrations script 20261212192454_OverdueNotificationTracking 20261212194100_FinalSchemaCleanup --idempotent
-- PRECONDITIONS (plan §6): owner approval; previous API STOPPED (it maps the dropped objects); full pg_dump backup + CSV exports verified; preflight run.
-- In one transaction: guard (refuses while customer rights / open money states would be lost) -> overdue back-fill again -> copy of facts that exist
-- nowhere else into payment_event / after_sales_event / contract_event / installation_event -> MAINTENANCE packages inactive -> drops (no CASCADE).
-- If the guard lists blockers and the owner accepts the listed loss IN WRITING, run in the same session first:
--     SET smartsolar.final_cleanup_ack = 'ACCEPT_LISTED_LOSSES';
-- Re-running after success is a no-op. Rollback = restore from backup (Down recreates empty objects only).
-- Run with:  psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/final-schema-cleanup-step2-destructive.idempotent.sql

START TRANSACTION;


DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN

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
           left(format('item %s %s "%s" (required %s): %s; evidence %s; verified %s UTC; %s', i.id, i.code, i.title, i.is_required, i.status,
                       coalesce(i.evidence_file_id::text, '-'), coalesce(to_char(i.verified_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI'), '-'), coalesce(i.note, '')), 500),
           coalesce(i.verified_at, p.created_at)
    FROM installation_checklist_item i
    JOIN installation_project p ON p.id = i.project_id
    WHERE (i.status <> 'PENDING' OR i.evidence_file_id IS NOT NULL OR i.note IS NOT NULL)
      AND NOT EXISTS (SELECT 1 FROM installation_event e WHERE e.event_type = 'CHECKLIST_ITEM_ARCHIVED' AND e.project_id = i.project_id
                      AND e.detail LIKE 'item ' || i.id::text || '%');

    -- ===== 4. Periodic maintenance is no longer sold: historical MAINTENANCE packages become inactive (rows kept as catalog history).
    UPDATE service_package SET is_active = false, updated_at = now(), revision = revision + 1 WHERE kind = 'MAINTENANCE' AND is_active;

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP CONSTRAINT fk_installation_project_safety_check_assignment;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP CONSTRAINT fk_installation_project_safety_checked_by;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE onsite_survey_report DROP CONSTRAINT fk_onsite_survey_report_conditions_confirmed_by;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE sales_task DROP CONSTRAINT fk_sales_task_entitlement;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE service_request DROP CONSTRAINT fk_service_request_entitlement;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP TABLE cash_receipt_submission;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP TABLE contract_collection_activity;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP TABLE installation_checklist_item;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP TABLE installation_slot_offer;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP TABLE maintenance_entitlement;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP TABLE refund_record;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP TABLE role_permission;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP TABLE contract_collection_case;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP TABLE permission;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP INDEX ux_service_request_live_entitlement;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE service_request DROP CONSTRAINT ck_service_request_maintenance_link;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP INDEX ux_sales_task_open_entitlement;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP INDEX "IX_onsite_survey_report_conditions_confirmed_by_user_id";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE onsite_survey_report DROP CONSTRAINT ck_onsite_survey_report_conditions_confirmation;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP INDEX ix_knowledge_document_status;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP INDEX "IX_installation_project_safety_check_assignment_id";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    DROP INDEX "IX_installation_project_safety_checked_by_user_id";
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP CONSTRAINT ck_installation_project_readiness_decision;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP CONSTRAINT ck_installation_project_readiness_rejection;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP CONSTRAINT ck_installation_project_readiness_status;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP CONSTRAINT ck_installation_project_safety_check;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE service_request DROP COLUMN maintenance_entitlement_id;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE sales_task DROP COLUMN entitlement_id;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE onsite_survey_report DROP COLUMN conditions_confirmation_note;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE onsite_survey_report DROP COLUMN conditions_confirmed_at;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE onsite_survey_report DROP COLUMN conditions_confirmed_by_user_id;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE onsite_survey_report DROP COLUMN conditions_confirmed_version;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE onsite_survey_report DROP COLUMN required_permits;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP COLUMN readiness_decided_at;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP COLUMN readiness_decided_by_user_id;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP COLUMN readiness_reason;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP COLUMN readiness_round;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP COLUMN readiness_status;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP COLUMN safety_check_assignment_id;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP COLUMN safety_check_note;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP COLUMN safety_check_status;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP COLUMN safety_checked_at;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    ALTER TABLE installation_project DROP COLUMN safety_checked_by_user_id;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212194100_FinalSchemaCleanup') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261212194100_FinalSchemaCleanup', '8.0.34');
    END IF;
END $EF$;
COMMIT;

