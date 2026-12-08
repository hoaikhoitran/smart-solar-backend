-- Extended FK normalization preflight: TechnicianActorForeignKeyNormalization (9 FKs -> technician_profile.user_id) and
-- CustomerDomainForeignKeyNormalization (7 FKs -> customer.user_id; IX_customer_user_id becomes the unique constraint of the same name).
-- SELECT-only. Every block runs in its own READ ONLY transaction that is rolled back. Counts only, no customer data.
-- Run after 18a (same conventions):  psql "$DB_URI" --no-psqlrc -X -v ON_ERROR_STOP=0 -f 19a_extended_fk_normalization_preflight_readonly.sql
-- Expected results are on each block's comment; anything else = NO-GO.
\set QUIET on
\pset pager off
SET SESSION CHARACTERISTICS AS TRANSACTION READ ONLY;
SET default_transaction_read_only = on;
SET statement_timeout = '60s';
SET lock_timeout = '1s';
SET application_name = 'smartsolar-extended-fk-preflight';
\set QUIET off

\echo '===== X00 migration state ====='
BEGIN READ ONLY;
-- X00 expected before the window: technician_domain_applied = 1 (or 0 if 18 is deployed in the same window), extended_applied = 0
SELECT current_setting('transaction_read_only') AS ro,
       (SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%\_TechnicianDomainForeignKeyNormalization') AS technician_domain_applied,
       (SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" ~ '_(TechnicianActorForeignKeyNormalization|CustomerDomainForeignKeyNormalization)$') AS extended_applied;
ROLLBACK;

\echo '===== X01 current definition of the 16 constraints (expected: 16 rows, all -> user_account, RESTRICT / NO ACTION, validated, no comment) ====='
BEGIN READ ONLY;
SELECT c.name, k.conrelid::regclass AS tbl, k.confrelid::regclass AS principal, k.confdeltype, k.confupdtype, k.convalidated, k.condeferrable,
       obj_description(k.oid, 'pg_constraint') IS NOT NULL AS has_comment
FROM (VALUES ('fk_cash_receipt_submission_collected_by'), ('fk_installation_material_usage_recorded_by'), ('fk_installation_material_usage_updated_by'),
             ('FK_onsite_survey_amendment_user_account_author_user_id'), ('FK_onsite_survey_attachment_user_account_added_by_user_id'),
             ('fk_installation_evidence_added_by'), ('FK_installed_asset_user_account_registered_by_user_id'),
             ('FK_installation_acceptance_user_account_requested_by_user_id'), ('fk_service_item_reported_by'),
             ('FK_dispatch_request_user_account_customer_user_id'), ('fk_installation_equipment_substitution_customer'),
             ('FK_payment_attempt_user_account_customer_user_id'), ('FK_quotation_user_account_customer_user_id'), ('fk_refund_record_customer'),
             ('fk_sales_task_customer'), ('fk_selected_simulation_user_account')) c(name)
LEFT JOIN pg_constraint k ON k.conname = c.name AND k.connamespace = 'public'::regnamespace
ORDER BY 1;
ROLLBACK;

\echo '===== X02 values without technician_profile (expected: 0 in every row) ====='
BEGIN READ ONLY;
SELECT 'cash_receipt_submission.collected_by_user_id' AS col, count(*) FROM cash_receipt_submission t WHERE NOT EXISTS (SELECT 1 FROM technician_profile p WHERE p.user_id = t.collected_by_user_id)
UNION ALL SELECT 'installation_material_usage.recorded_by_user_id', count(*) FROM installation_material_usage t WHERE NOT EXISTS (SELECT 1 FROM technician_profile p WHERE p.user_id = t.recorded_by_user_id)
UNION ALL SELECT 'installation_material_usage.updated_by_user_id', count(*) FROM installation_material_usage t WHERE NOT EXISTS (SELECT 1 FROM technician_profile p WHERE p.user_id = t.updated_by_user_id)
UNION ALL SELECT 'onsite_survey_amendment.author_user_id', count(*) FROM onsite_survey_amendment t WHERE NOT EXISTS (SELECT 1 FROM technician_profile p WHERE p.user_id = t.author_user_id)
UNION ALL SELECT 'onsite_survey_attachment.added_by_user_id', count(*) FROM onsite_survey_attachment t WHERE NOT EXISTS (SELECT 1 FROM technician_profile p WHERE p.user_id = t.added_by_user_id)
UNION ALL SELECT 'installation_evidence.added_by_user_id', count(*) FROM installation_evidence t WHERE NOT EXISTS (SELECT 1 FROM technician_profile p WHERE p.user_id = t.added_by_user_id)
UNION ALL SELECT 'installed_asset.registered_by_user_id', count(*) FROM installed_asset t WHERE NOT EXISTS (SELECT 1 FROM technician_profile p WHERE p.user_id = t.registered_by_user_id)
UNION ALL SELECT 'installation_acceptance.requested_by_user_id', count(*) FROM installation_acceptance t WHERE NOT EXISTS (SELECT 1 FROM technician_profile p WHERE p.user_id = t.requested_by_user_id)
UNION ALL SELECT 'service_item.reported_by_user_id', count(*) FROM service_item t WHERE NOT EXISTS (SELECT 1 FROM technician_profile p WHERE p.user_id = t.reported_by_user_id);
ROLLBACK;

\echo '===== X03 values without a customer row (expected: 0 in every row) ====='
BEGIN READ ONLY;
SELECT 'dispatch_request.customer_user_id' AS col, count(*) FROM dispatch_request t WHERE NOT EXISTS (SELECT 1 FROM customer c WHERE c.user_id = t.customer_user_id)
UNION ALL SELECT 'installation_equipment_substitution.customer_user_id', count(*) FROM installation_equipment_substitution t WHERE t.customer_user_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM customer c WHERE c.user_id = t.customer_user_id)
UNION ALL SELECT 'payment_attempt.customer_user_id', count(*) FROM payment_attempt t WHERE NOT EXISTS (SELECT 1 FROM customer c WHERE c.user_id = t.customer_user_id)
UNION ALL SELECT 'quotation.customer_user_id', count(*) FROM quotation t WHERE NOT EXISTS (SELECT 1 FROM customer c WHERE c.user_id = t.customer_user_id)
UNION ALL SELECT 'refund_record.customer_user_id', count(*) FROM refund_record t WHERE NOT EXISTS (SELECT 1 FROM customer c WHERE c.user_id = t.customer_user_id)
UNION ALL SELECT 'sales_task.customer_user_id', count(*) FROM sales_task t WHERE NOT EXISTS (SELECT 1 FROM customer c WHERE c.user_id = t.customer_user_id)
UNION ALL SELECT 'selected_simulation.selected_by_user_id', count(*) FROM selected_simulation t WHERE NOT EXISTS (SELECT 1 FROM customer c WHERE c.user_id = t.selected_by_user_id)
-- Sources the code relies on (all values derive from survey-request / property-site / pre-survey owners): expected 0 as well.
-- (property_site.customer_id references customer(id) by FK, and survey requests take their owner from the property site, so those sources are
-- customer rows by construction.)
UNION ALL SELECT 'customer_contract.customer_user_id (source)', count(*) FROM customer_contract t WHERE NOT EXISTS (SELECT 1 FROM customer c WHERE c.user_id = t.customer_user_id);
ROLLBACK;

\echo '===== X04 customer(user_id) key (expected: index_ok = t, constraint_exists = f, customer_fk_ok = t, reserved_names_taken = 0) ====='
BEGIN READ ONLY;
SELECT EXISTS (SELECT 1 FROM pg_index x JOIN pg_class ic ON ic.oid = x.indexrelid
               WHERE ic.relname = 'IX_customer_user_id' AND x.indrelid = 'public.customer'::regclass AND x.indisunique AND x.indisvalid
                 AND pg_get_indexdef(x.indexrelid) = 'CREATE UNIQUE INDEX "IX_customer_user_id" ON public.customer USING btree (user_id)') AS index_ok,
       EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'IX_customer_user_id') AS constraint_exists,
       EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'FK_customer_user_account_user_id' AND conrelid = 'public.customer'::regclass
               AND confrelid = 'public.user_account'::regclass AND convalidated) AS customer_fk_ok,
       (SELECT count(*) FROM pg_constraint WHERE conname LIKE 'fkrt\_%') AS reserved_names_taken;
ROLLBACK;

\echo '===== X05 lock risk on the affected tables just before the window (expected: sessions = 0 with oldest_xact_age > 5s) ====='
BEGIN READ ONLY;
SELECT count(DISTINCT a.pid) AS sessions, max(now() - a.xact_start) AS oldest_xact_age
FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid
WHERE l.locktype = 'relation' AND a.pid <> pg_backend_pid()
  AND l.relation::regclass::text IN ('user_account', 'technician_profile', 'customer', 'cash_receipt_submission', 'installation_material_usage',
      'onsite_survey_amendment', 'onsite_survey_attachment', 'installation_evidence', 'installed_asset', 'installation_acceptance', 'service_item',
      'dispatch_request', 'installation_equipment_substitution', 'payment_attempt', 'quotation', 'refund_record', 'sales_task', 'selected_simulation');
ROLLBACK;
