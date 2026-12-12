-- SmartSolar — simplified installation workflow and no refunds: POST-MIGRATION verification (read-only).
-- Run right after 20261212060559_SimplifiedInstallationStartAndNoRefund is applied, and again after the old API instances are gone.

BEGIN TRANSACTION READ ONLY;

-- 1. The migration is recorded and is the latest.
SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 1;   -- expected: 20261212060559_SimplifiedInstallationStartAndNoRefund

-- 2. New columns, table and constraints exist.
SELECT table_name, column_name FROM information_schema.columns
WHERE (table_name = 'onsite_survey_report' AND column_name IN ('fire_safety_suitability', 'required_permits', 'conditions_confirmed_version',
                                                               'conditions_confirmed_at', 'conditions_confirmed_by_user_id', 'conditions_confirmation_note'))
   OR (table_name = 'installation_project' AND column_name IN ('safety_check_status', 'safety_checked_at', 'safety_checked_by_user_id',
                                                               'safety_check_assignment_id', 'safety_check_note'))
ORDER BY 1, 2;                                                                                  -- expected: 11 rows
SELECT to_regclass('public.unapplied_payment') IS NOT NULL AS unapplied_payment_exists;        -- expected: true
SELECT conname FROM pg_constraint WHERE conname IN ('ck_onsite_survey_report_fire_safety_suitability', 'ck_onsite_survey_report_conditions_confirmation',
    'ck_installation_project_safety_check', 'ck_unapplied_payment_amount', 'fk_unapplied_payment_payment_attempt', 'fk_installation_project_safety_check_assignment')
ORDER BY 1;                                                                                     -- expected: 6 rows

-- 3. Unapplied money carried over exactly once (count equal to preflight 2a; 0 duplicates), refund history unchanged (compare with preflight 2).
SELECT count(*) AS carried_over, sum(amount) AS amount FROM unapplied_payment WHERE legacy_refund_record_id IS NOT NULL;
SELECT legacy_refund_record_id, count(*) FROM unapplied_payment WHERE legacy_refund_record_id IS NOT NULL GROUP BY 1 HAVING count(*) > 1;   -- expected: 0 rows
SELECT status, count(*) AS rows, sum(original_amount) AS original_amount FROM refund_record GROUP BY status ORDER BY status;

-- 4. No new refund is ever written (re-run after the rollout window): no refund_record row and no REFUND_REQUIRED attempt from the last hour.
SELECT count(*) AS new_refund_rows FROM refund_record WHERE created_at > now() - interval '1 hour';   -- expected after the rollout window: 0
SELECT count(*) AS new_refund_required_attempts FROM payment_attempt
WHERE status = 'REFUND_REQUIRED' AND updated_at > now() - interval '1 hour';                     -- expected after the rollout window: 0

-- 5. The retired readiness default is gone; new projects carry no readiness status.
SELECT coalesce(column_default, '(none)') AS readiness_default FROM information_schema.columns
WHERE table_name = 'installation_project' AND column_name = 'readiness_status';                -- expected: (none)
SELECT count(*) AS new_projects_with_readiness FROM installation_project
WHERE created_at > now() - interval '1 hour' AND readiness_status IS NOT NULL;                 -- expected after the rollout window: 0

ROLLBACK;
