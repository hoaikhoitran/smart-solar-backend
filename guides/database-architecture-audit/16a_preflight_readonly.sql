-- 16a — SmartSolar live read-only preflight script (generated from 11_LIVE_READ_ONLY_PREFLIGHT.md + P00, P08–P15, Q47).
-- SELECT-only. Every query runs in its own READ ONLY transaction that is rolled back. Nothing is written, locked for long, or repaired.
-- Run:  env -u PGHOST -u PGPORT -u PGDATABASE -u PGUSER -u PGPASSWORD -u PGSERVICE psql "$PROD_DB_URI" --no-psqlrc -X -v ON_ERROR_STOP=0 -f 16a_preflight_readonly.sql
--       $PROD_DB_URI is a libpq URI WITHOUT password (password from ~/.pgpass); see 15 §Connections and 16 §2.
-- An error in one query (e.g. a table that does not exist on an older schema) is printed and the script continues with the next query.
\set QUIET on
\pset pager off
\pset null '(null)'
SET SESSION CHARACTERISTICS AS TRANSACTION READ ONLY;
SET default_transaction_read_only = on;
SET statement_timeout = '60s';
SET lock_timeout = '1s';
SET idle_in_transaction_session_timeout = '120s';
SET application_name = 'smartsolar-readonly-preflight';
\set QUIET off

\echo '===== P00 ====='
BEGIN READ ONLY;
-- P00 target identity and session safety (expected: transaction_read_only = on). Redact host/addresses before sharing.
SELECT current_database() AS database, current_user AS login_role, current_setting('server_version') AS server_version,
       pg_is_in_recovery() AS is_replica, current_setting('transaction_read_only') AS transaction_read_only,
       current_setting('default_transaction_read_only') AS default_read_only, pg_postmaster_start_time() AS postmaster_start,
       (SELECT count(*) FROM "__EFMigrationsHistory") AS applied_migrations,
       (SELECT max("MigrationId") FROM "__EFMigrationsHistory") AS last_migration;
ROLLBACK;

\echo '===== P01 ====='
BEGIN READ ONLY;
-- P01 applied migrations (latest last) and the presence of the hardening objects
SELECT "MigrationId", "ProductVersion" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";
ROLLBACK;

\echo '===== P02 ====='
BEGIN READ ONLY;
-- P02 table / FK / FK-to-user_account / composite / exclusion / trigger counts
SELECT (SELECT count(*) FROM pg_tables WHERE schemaname = 'public' AND tablename <> '__EFMigrationsHistory') AS tables,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f') AS fks,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f' AND confrelid = 'public.user_account'::regclass) AS fks_to_user_account,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f' AND array_length(conkey, 1) > 1) AS composite_fks,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'x') AS exclusion_constraints,
       (SELECT count(*) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid WHERE c.relnamespace = 'public'::regnamespace AND NOT t.tgisinternal) AS triggers;
ROLLBACK;

\echo '===== P03 ====='
BEGIN READ ONLY;
-- P03 constraints that are NOT VALID or deferrable, and invalid indexes (expected: none before the hardening; after it, none NOT VALID)
SELECT conname, conrelid::regclass, convalidated, condeferrable FROM pg_constraint
WHERE connamespace = 'public'::regnamespace AND (NOT convalidated OR condeferrable)
UNION ALL
SELECT i.indexrelid::regclass::text, i.indrelid::regclass, i.indisvalid, false FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid
WHERE c.relnamespace = 'public'::regnamespace AND NOT i.indisvalid;
ROLLBACK;

\echo '===== P04 ====='
BEGIN READ ONLY;
-- P04 hardening names already present (must be empty before the hardening migration)
SELECT conname FROM pg_constraint WHERE conname IN (
 'fk_installation_project_contract_owner','fk_installation_project_survey_site','fk_customer_contract_quotation_owner','fk_service_request_project_owner',
 'fk_service_request_suspected_asset_project','fk_contract_signed_page_set_contract','fk_contract_collection_case_installment_contract',
 'fk_contract_collection_case_contract_owner','fk_service_subscription_contract_owner','fk_service_subscription_project_contract',
 'fk_cash_receipt_submission_installment_contract','fk_cash_receipt_submission_quotation_request','fk_installation_schedule_proposal_contract_owner',
 'fk_installation_schedule_proposal_survey_site','fk_installation_schedule_proposal_project_contract','fk_installation_equipment_substitution_project_contract',
 'fk_installed_asset_service_request_project','fk_payment_attempt_contract_owner','fk_contract_installment_current_attempt_item',
 'fk_contract_service_package_subscription_pair','fk_service_subscription_package_pair','fk_dispatch_request_survey_site',
 'fk_technician_appointment_survey_site','fk_quotation_survey_report','fk_onsite_survey_report_appointment_survey','fk_installed_asset_replaces_project')
UNION ALL SELECT indexname FROM pg_indexes WHERE schemaname = 'public' AND indexname LIKE 'ak\_%' ESCAPE '\' AND indexname IN (
 'ak_customer_contract_id_customer_survey','ak_customer_contract_id_customer','ak_survey_request_id_property_site','ak_quotation_id_customer_survey',
 'ak_installation_project_id_customer_property','ak_installation_project_id_contract','ak_installed_asset_id_project','ak_contract_signature_set_id_contract',
 'ak_contract_installment_id_contract','ak_service_quotation_id_request','ak_service_request_id_project','ak_onsite_survey_report_survey_id',
 'ak_technician_appointment_id_survey','ak_payment_attempt_item_attempt_installment','ak_service_subscription_id_package','ak_contract_service_package_id_subscription');
ROLLBACK;

\echo '===== P05 ====='
BEGIN READ ONLY;
-- P05 objects (views, materialized views, functions, triggers, rules) that depend on the legacy tables or columns (must be empty before the cleanup)
SELECT DISTINCT dep.classid::regclass AS kind, COALESCE(v.relname, p.proname, t.tgname, r.rulename) AS object, ref.relname AS legacy_table
FROM pg_depend dep JOIN pg_class ref ON ref.oid = dep.refobjid
LEFT JOIN pg_rewrite r ON dep.classid = 'pg_rewrite'::regclass AND r.oid = dep.objid LEFT JOIN pg_class v ON v.oid = r.ev_class
LEFT JOIN pg_proc p ON dep.classid = 'pg_proc'::regclass AND p.oid = dep.objid
LEFT JOIN pg_trigger t ON dep.classid = 'pg_trigger'::regclass AND t.oid = dep.objid
WHERE ref.relname IN ('installation_milestone','installation_milestone_evidence','installation_shift','installation_shift_assignment','installation_team_member',
  'service_area','solar_simulation','technician_schedule_recalculation','technician_service_area','technician_travel_estimate')
  AND dep.classid IN ('pg_rewrite'::regclass, 'pg_proc'::regclass, 'pg_trigger'::regclass) AND (t.oid IS NULL OR NOT t.tgisinternal)
UNION ALL
SELECT 'pg_proc'::regclass, p.proname, 'source mentions a legacy table' FROM pg_proc p
WHERE p.pronamespace = 'public'::regnamespace AND p.prosrc ~ '(installation_milestone|installation_shift|installation_team_member|service_area|solar_simulation|technician_schedule_recalculation|technician_service_area|technician_travel_estimate)'
UNION ALL
SELECT 'pg_views'::regclass, viewname, 'definition mentions a legacy table' FROM pg_views
WHERE schemaname = 'public' AND definition ~ '(installation_milestone|installation_shift|installation_team_member|service_area|solar_simulation|technician_schedule_recalculation|technician_service_area|technician_travel_estimate|avatar_file_id)';
ROLLBACK;

\echo '===== P06 ====='
BEGIN READ ONLY;
-- P06 row-level security and policies on every application table
SELECT c.relname, c.relrowsecurity, c.relforcerowsecurity, (SELECT count(*) FROM pg_policy p WHERE p.polrelid = c.oid) AS policies
FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' ORDER BY c.relrowsecurity, c.relname;
ROLLBACK;

\echo '===== P07 ====='
BEGIN READ ONLY;
-- P07 table privileges granted to roles other than the owner (Supabase Data API roles anon / authenticated must have none on these tables)
SELECT grantee, table_name, string_agg(privilege_type, ',' ORDER BY privilege_type) AS privileges
FROM information_schema.role_table_grants
WHERE table_schema = 'public' AND grantee NOT IN (SELECT tableowner FROM pg_tables WHERE schemaname = 'public' LIMIT 1)
GROUP BY grantee, table_name ORDER BY grantee, table_name;
ROLLBACK;

\echo '===== P08 ====='
BEGIN READ ONLY;
-- P08 columns required by the hardening that are missing or not uuid on the target (expected: empty)
SELECT v.table_name, v.column_name, c.data_type
FROM (VALUES
  ('cash_receipt_submission','contract_id'),
  ('cash_receipt_submission','contract_installment_id'),
  ('cash_receipt_submission','service_quotation_id'),
  ('cash_receipt_submission','service_request_id'),
  ('contract_collection_case','contract_id'),
  ('contract_collection_case','customer_user_id'),
  ('contract_collection_case','installment_id'),
  ('contract_installment','contract_id'),
  ('contract_installment','current_payment_attempt_id'),
  ('contract_installment','id'),
  ('contract_service_package','id'),
  ('contract_service_package','subscription_id'),
  ('contract_signature_set','contract_id'),
  ('contract_signature_set','id'),
  ('contract_signed_page','contract_id'),
  ('contract_signed_page','signature_set_id'),
  ('customer_contract','customer_user_id'),
  ('customer_contract','id'),
  ('customer_contract','quotation_id'),
  ('customer_contract','survey_request_id'),
  ('dispatch_request','property_site_id'),
  ('dispatch_request','survey_request_id'),
  ('installation_equipment_substitution','contract_id'),
  ('installation_equipment_substitution','project_id'),
  ('installation_project','contract_id'),
  ('installation_project','customer_user_id'),
  ('installation_project','id'),
  ('installation_project','property_site_id'),
  ('installation_project','survey_request_id'),
  ('installation_schedule_proposal','contract_id'),
  ('installation_schedule_proposal','customer_user_id'),
  ('installation_schedule_proposal','project_id'),
  ('installation_schedule_proposal','property_site_id'),
  ('installation_schedule_proposal','survey_request_id'),
  ('installed_asset','id'),
  ('installed_asset','project_id'),
  ('installed_asset','replaces_asset_id'),
  ('installed_asset','service_request_id'),
  ('onsite_survey_report','appointment_id'),
  ('onsite_survey_report','id'),
  ('onsite_survey_report','survey_request_id'),
  ('payment_attempt','contract_id'),
  ('payment_attempt','customer_user_id'),
  ('payment_attempt_item','contract_installment_id'),
  ('payment_attempt_item','payment_attempt_id'),
  ('quotation','customer_user_id'),
  ('quotation','id'),
  ('quotation','onsite_survey_report_id'),
  ('quotation','survey_request_id'),
  ('service_quotation','id'),
  ('service_quotation','request_id'),
  ('service_request','customer_user_id'),
  ('service_request','id'),
  ('service_request','project_id'),
  ('service_request','property_site_id'),
  ('service_request','suspected_asset_id'),
  ('service_subscription','contract_id'),
  ('service_subscription','contract_service_package_id'),
  ('service_subscription','customer_user_id'),
  ('service_subscription','id'),
  ('service_subscription','project_id'),
  ('survey_request','id'),
  ('survey_request','property_site_id'),
  ('technician_appointment','id'),
  ('technician_appointment','property_site_id'),
  ('technician_appointment','survey_request_id')
) v(table_name, column_name)
LEFT JOIN information_schema.columns c ON c.table_schema = 'public' AND c.table_name = v.table_name AND c.column_name = v.column_name
WHERE c.column_name IS NULL OR c.data_type <> 'uuid';
ROLLBACK;

\echo '===== P09 ====='
BEGIN READ ONLY;
-- P09 schema statistics: tables, constraints by type, indexes (total / unique / invalid), not-validated and deferrable constraints
SELECT (SELECT count(*) FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relkind IN ('r','p')) AS tables_incl_history,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'p') AS primary_keys,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'u') AS unique_constraints,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'c') AS check_constraints,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f') AS foreign_keys,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'x') AS exclusion_constraints,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND NOT convalidated) AS not_validated,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND condeferrable) AS deferrable,
       (SELECT count(*) FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid WHERE c.relnamespace = 'public'::regnamespace) AS indexes,
       (SELECT count(*) FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid WHERE c.relnamespace = 'public'::regnamespace AND i.indisunique) AS unique_indexes,
       (SELECT count(*) FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid WHERE c.relnamespace = 'public'::regnamespace AND NOT i.indisvalid) AS invalid_indexes,
       (SELECT count(*) FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid WHERE c.relnamespace = 'public'::regnamespace AND NOT i.indisready) AS not_ready_indexes;
ROLLBACK;

\echo '===== P10 ====='
BEGIN READ ONLY;
-- P10 RLS policies in detail (names, commands and roles only; no data)
SELECT schemaname, tablename, policyname, permissive, roles, cmd FROM pg_policies WHERE schemaname = 'public' ORDER BY tablename, policyname;
ROLLBACK;

\echo '===== P11 ====='
BEGIN READ ONLY;
-- P11 effective privileges of the Supabase Data API roles on public tables and sequences (expected: empty), schema usage, default privileges
SELECT r.rolname, c.relkind::text AS kind, c.relname,
       has_table_privilege(r.oid, c.oid, 'SELECT') AS sel, has_table_privilege(r.oid, c.oid, 'INSERT') AS ins,
       has_table_privilege(r.oid, c.oid, 'UPDATE') AS upd, has_table_privilege(r.oid, c.oid, 'DELETE') AS del
FROM pg_roles r CROSS JOIN pg_class c
WHERE r.rolname IN ('anon', 'authenticated') AND c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r','p','v','m')
  AND (has_table_privilege(r.oid, c.oid, 'SELECT') OR has_table_privilege(r.oid, c.oid, 'INSERT')
       OR has_table_privilege(r.oid, c.oid, 'UPDATE') OR has_table_privilege(r.oid, c.oid, 'DELETE'))
UNION ALL
SELECT r.rolname, 'S', c.relname, has_sequence_privilege(r.oid, c.oid, 'SELECT'), false, has_sequence_privilege(r.oid, c.oid, 'UPDATE'), false
FROM pg_roles r CROSS JOIN pg_class c
WHERE r.rolname IN ('anon', 'authenticated') AND c.relnamespace = 'public'::regnamespace AND c.relkind = 'S'
  AND (has_sequence_privilege(r.oid, c.oid, 'USAGE') OR has_sequence_privilege(r.oid, c.oid, 'SELECT') OR has_sequence_privilege(r.oid, c.oid, 'UPDATE'))
ORDER BY 1, 2, 3;
ROLLBACK;

\echo '===== P12 ====='
BEGIN READ ONLY;
-- P12 schema usage and default privileges in public (who would receive grants on future tables)
SELECT r.rolname, has_schema_privilege(r.oid, 'public', 'USAGE') AS usage, has_schema_privilege(r.oid, 'public', 'CREATE') AS create_priv
FROM pg_roles r WHERE r.rolname IN ('anon', 'authenticated', 'service_role', 'public') ORDER BY 1;
ROLLBACK;

\echo '===== P12b ====='
BEGIN READ ONLY;
-- P12b default privileges in public (grants future tables would receive)
SELECT pg_get_userbyid(d.defaclrole) AS owner_role, d.defaclobjtype AS object_type, d.defaclacl::text AS default_acl
FROM pg_default_acl d WHERE d.defaclnamespace IN (0, 'public'::regnamespace) ORDER BY 1, 2;
ROLLBACK;

\echo '===== P13 ====='
BEGIN READ ONLY;
-- P13 connected clients (aggregated; no query text). Through the Supabase pooler client_addr is the pooler, not the API host.
SELECT usename, application_name, client_addr, state, count(*) AS sessions, min(backend_start) AS oldest_backend, max(backend_start) AS newest_backend
FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid() AND backend_type = 'client backend'
GROUP BY usename, application_name, client_addr, state ORDER BY usename, application_name, client_addr, state;
ROLLBACK;

\echo '===== P14 ====='
BEGIN READ ONLY;
-- P14 lock-risk indicators: open transactions older than 1 minute and sessions idle in transaction (they would make a 5 s lock_timeout fail)
SELECT state, count(*) AS sessions, max(now() - xact_start) AS longest_open_transaction
FROM pg_stat_activity WHERE datname = current_database() AND xact_start IS NOT NULL AND pid <> pg_backend_pid() AND now() - xact_start > interval '1 minute'
GROUP BY state;
ROLLBACK;

\echo '===== P15 ====='
BEGIN READ ONLY;
-- P15 size of the tables the hardening reads or locks (bounds index-build and validation time; estimates only, no row data)
SELECT c.relname, c.reltuples::bigint AS estimated_rows, pg_size_pretty(pg_total_relation_size(c.oid)) AS total_size
FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' AND c.relname IN ('cash_receipt_submission','contract_collection_case','contract_installment','contract_service_package','contract_signature_set','contract_signed_page','customer_contract','dispatch_request','installation_equipment_substitution','installation_project','installation_schedule_proposal','installed_asset','onsite_survey_report','payment_attempt','payment_attempt_item','quotation','service_quotation','service_request','service_subscription','survey_request','technician_appointment')
ORDER BY pg_total_relation_size(c.oid) DESC;
ROLLBACK;

\echo '===== Q01 ====='
BEGIN READ ONLY;
-- Q01 installation_project.customer_user_id differs from its contract's customer
SELECT p.id FROM installation_project p JOIN customer_contract c ON c.id = p.contract_id WHERE p.customer_user_id <> c.customer_user_id;
ROLLBACK;

\echo '===== Q02 ====='
BEGIN READ ONLY;
-- Q02 installation_project.survey_request_id differs from its contract's survey request
SELECT p.id FROM installation_project p JOIN customer_contract c ON c.id = p.contract_id WHERE p.survey_request_id <> c.survey_request_id;
ROLLBACK;

\echo '===== Q03 ====='
BEGIN READ ONLY;
-- Q03 installation_project.property_site_id differs from the property of its survey request
SELECT p.id FROM installation_project p JOIN survey_request s ON s.id = p.survey_request_id WHERE p.property_site_id <> s.property_site_id;
ROLLBACK;

\echo '===== Q04 ====='
BEGIN READ ONLY;
-- Q04 customer_contract.survey_request_id differs from the survey request of its quotation
SELECT c.id FROM customer_contract c JOIN quotation q ON q.id = c.quotation_id WHERE c.survey_request_id <> q.survey_request_id;
ROLLBACK;

\echo '===== Q05 ====='
BEGIN READ ONLY;
-- Q05 customer_contract.customer_user_id differs from its quotation's customer
SELECT c.id FROM customer_contract c JOIN quotation q ON q.id = c.quotation_id WHERE c.customer_user_id <> q.customer_user_id;
ROLLBACK;

\echo '===== Q06 ====='
BEGIN READ ONLY;
-- Q06 quotation.customer_user_id differs from the owner of its survey's property (2 hops; monitoring only)
SELECT q.id FROM quotation q JOIN survey_request s ON s.id = q.survey_request_id JOIN property_site ps ON ps.id = s.property_site_id
JOIN customer cu ON cu.id = ps.customer_id WHERE q.customer_user_id <> cu.user_id;
ROLLBACK;

\echo '===== Q07 ====='
BEGIN READ ONLY;
-- Q07 quotation.onsite_survey_report_id belongs to another survey request
SELECT q.id FROM quotation q JOIN onsite_survey_report r ON r.id = q.onsite_survey_report_id WHERE q.survey_request_id <> r.survey_request_id;
ROLLBACK;

\echo '===== Q08 ====='
BEGIN READ ONLY;
-- Q08 service_request.customer_user_id differs from its project's customer
SELECT r.id FROM service_request r JOIN installation_project p ON p.id = r.project_id WHERE r.customer_user_id <> p.customer_user_id;
ROLLBACK;

\echo '===== Q09 ====='
BEGIN READ ONLY;
-- Q09 service_request.property_site_id differs from its project's property
SELECT r.id FROM service_request r JOIN installation_project p ON p.id = r.project_id WHERE r.property_site_id <> p.property_site_id;
ROLLBACK;

\echo '===== Q14 ====='
BEGIN READ ONLY;
-- Q14 contract_collection_case.customer_user_id differs from its contract's customer
SELECT k.id FROM contract_collection_case k JOIN customer_contract c ON c.id = k.contract_id WHERE k.customer_user_id <> c.customer_user_id;
ROLLBACK;

\echo '===== Q16 ====='
BEGIN READ ONLY;
-- Q16 contract-bound payment_attempt (legacy 100% payment or paid-before-contract binding) of another customer
SELECT a.id FROM payment_attempt a JOIN customer_contract c ON c.id = a.contract_id WHERE a.customer_user_id <> c.customer_user_id;
ROLLBACK;

\echo '===== Q23 ====='
BEGIN READ ONLY;
-- Q23 service_subscription customer / project inconsistent with its contract
SELECT s.id FROM service_subscription s JOIN customer_contract c ON c.id = s.contract_id
LEFT JOIN installation_project p ON p.contract_id = s.contract_id
WHERE s.customer_user_id <> c.customer_user_id OR (s.project_id IS NOT NULL AND s.project_id IS DISTINCT FROM p.id);
ROLLBACK;

\echo '===== Q27 ====='
BEGIN READ ONLY;
-- Q27 installation_schedule_proposal customer / survey / property / project inconsistent with its contract
SELECT x.id FROM installation_schedule_proposal x JOIN customer_contract c ON c.id = x.contract_id JOIN survey_request s ON s.id = c.survey_request_id
LEFT JOIN installation_project p ON p.id = x.project_id
WHERE x.customer_user_id <> c.customer_user_id OR x.survey_request_id <> c.survey_request_id OR x.property_site_id <> s.property_site_id
   OR (x.project_id IS NOT NULL AND p.contract_id IS DISTINCT FROM x.contract_id);
ROLLBACK;

\echo '===== Q28 ====='
BEGIN READ ONLY;
-- Q28 dispatch_request property differs from its survey (H22); customer differs from the survey owner (2 hops; monitoring only)
SELECT d.id, d.property_site_id <> s.property_site_id AS property_mismatch, d.customer_user_id <> cu.user_id AS owner_mismatch
FROM dispatch_request d JOIN survey_request s ON s.id = d.survey_request_id JOIN property_site ps ON ps.id = s.property_site_id JOIN customer cu ON cu.id = ps.customer_id
WHERE d.property_site_id <> s.property_site_id OR d.customer_user_id <> cu.user_id;
ROLLBACK;

\echo '===== Q29 ====='
BEGIN READ ONLY;
-- Q29 survey appointments whose property differs from their survey request (H23); on-site reports whose appointment belongs to another survey (H25)
SELECT 'appointment' AS kind, t.id FROM technician_appointment t JOIN survey_request s ON s.id = t.survey_request_id
WHERE t.property_site_id <> s.property_site_id
UNION ALL
SELECT 'onsite_report', r.id FROM onsite_survey_report r JOIN technician_appointment t ON t.id = r.appointment_id
WHERE t.survey_request_id IS DISTINCT FROM r.survey_request_id;
ROLLBACK;

\echo '===== Q30 ====='
BEGIN READ ONLY;
-- Q30 iot_device_binding owner snapshot differs from the project's current owner (H17 deferred: monitoring only; a difference is history, not an error)
SELECT b.id FROM iot_device_binding b JOIN installation_project p ON p.id = b.project_id WHERE b.customer_user_id <> p.customer_user_id;
ROLLBACK;

\echo '===== Q31 ====='
BEGIN READ ONLY;
-- Q31 sales_task / refund_record customer differs from the record it points at
SELECT 'sales_task', t.id FROM sales_task t JOIN service_request r ON r.id = t.request_id WHERE t.customer_user_id <> r.customer_user_id
UNION ALL SELECT 'refund_attempt', f.id FROM refund_record f JOIN payment_attempt a ON a.id = f.payment_attempt_id WHERE f.customer_user_id <> a.customer_user_id
UNION ALL SELECT 'refund_subscription', f.id FROM refund_record f JOIN service_subscription s ON s.id = f.subscription_id WHERE f.customer_user_id <> s.customer_user_id
UNION ALL SELECT 'refund_request', f.id FROM refund_record f JOIN service_request r ON r.id = f.request_id WHERE f.customer_user_id <> r.customer_user_id;
ROLLBACK;

\echo '===== Q10 ====='
BEGIN READ ONLY;
-- Q10 service_request.suspected_asset_id points at an asset of another project
SELECT r.id FROM service_request r JOIN installed_asset a ON a.id = r.suspected_asset_id WHERE a.project_id <> r.project_id;
ROLLBACK;

\echo '===== Q11 ====='
BEGIN READ ONLY;
-- Q11 installed_asset.service_request_id (replacement) belongs to a request of another project
SELECT a.id FROM installed_asset a JOIN service_request r ON r.id = a.service_request_id WHERE a.project_id <> r.project_id;
ROLLBACK;

\echo '===== Q12 ====='
BEGIN READ ONLY;
-- Q12 installed_asset.replaces_asset_id points at an asset of another project
SELECT a.id FROM installed_asset a JOIN installed_asset o ON o.id = a.replaces_asset_id WHERE a.project_id <> o.project_id;
ROLLBACK;

\echo '===== Q13 ====='
BEGIN READ ONLY;
-- Q13 contract_collection_case.installment_id belongs to another contract
SELECT k.id FROM contract_collection_case k JOIN contract_installment i ON i.id = k.installment_id WHERE k.contract_id <> i.contract_id;
ROLLBACK;

\echo '===== Q15 ====='
BEGIN READ ONLY;
-- Q15 contract_signed_page.contract_id differs from the contract of its signature set (replaced pages included)
SELECT g.id FROM contract_signed_page g JOIN contract_signature_set s ON s.id = g.signature_set_id WHERE g.contract_id <> s.contract_id;
ROLLBACK;

\echo '===== Q19 ====='
BEGIN READ ONLY;
-- Q19 cash_receipt_submission: installment of another contract, or service quotation of another request
SELECT x.id FROM cash_receipt_submission x
LEFT JOIN contract_installment i ON i.id = x.contract_installment_id LEFT JOIN service_quotation q ON q.id = x.service_quotation_id
WHERE (x.contract_installment_id IS NOT NULL AND i.contract_id IS DISTINCT FROM x.contract_id)
   OR (x.service_quotation_id IS NOT NULL AND q.request_id IS DISTINCT FROM x.service_request_id);
ROLLBACK;

\echo '===== Q20 ====='
BEGIN READ ONLY;
-- Q20 cash receipts whose payment attempt has no item for the receipt's target, or has items for anything else (missing / unexpected / mismatched items)
SELECT x.id, x.kind, count(l.id) AS items,
       count(l.id) FILTER (WHERE (x.kind = 'INSTALLMENT' AND l.contract_installment_id = x.contract_installment_id)
                              OR (x.kind = 'SERVICE_QUOTATION' AND l.quotation_id = x.service_quotation_id)) AS matching_items
FROM cash_receipt_submission x LEFT JOIN payment_attempt_item l ON l.payment_attempt_id = x.payment_attempt_id
GROUP BY x.id, x.kind
HAVING count(l.id) = 0
    OR count(l.id) FILTER (WHERE (x.kind = 'INSTALLMENT' AND l.contract_installment_id = x.contract_installment_id)
                              OR (x.kind = 'SERVICE_QUOTATION' AND l.quotation_id = x.service_quotation_id)) <> count(l.id);
ROLLBACK;

\echo '===== Q32 ====='
BEGIN READ ONLY;
-- Q32 installation_equipment_substitution contract / quotation inconsistent with its project
SELECT e.id FROM installation_equipment_substitution e JOIN installation_project p ON p.id = e.project_id JOIN customer_contract c ON c.id = p.contract_id
WHERE e.contract_id <> p.contract_id OR e.quotation_id <> c.quotation_id;
ROLLBACK;

\echo '===== Q17 ====='
BEGIN READ ONLY;
-- Q17 installment items whose attempt payer differs from the customer of the installment's contract (2 hops; monitoring only)
SELECT l.id FROM payment_attempt_item l JOIN payment_attempt a ON a.id = l.payment_attempt_id
JOIN contract_installment i ON i.id = l.contract_installment_id JOIN customer_contract c ON c.id = i.contract_id
WHERE a.customer_user_id <> c.customer_user_id;
ROLLBACK;

\echo '===== Q18 ====='
BEGIN READ ONLY;
-- Q18 items paying a subscription / service quotation / installation quotation of another customer than the attempt
SELECT l.id, 'subscription' FROM payment_attempt_item l JOIN payment_attempt a ON a.id = l.payment_attempt_id JOIN service_subscription s ON s.id = l.subscription_id
WHERE s.customer_user_id <> a.customer_user_id
UNION ALL SELECT l.id, 'service_quotation' FROM payment_attempt_item l JOIN payment_attempt a ON a.id = l.payment_attempt_id
JOIN service_quotation q ON q.id = l.quotation_id JOIN service_request r ON r.id = q.request_id WHERE r.customer_user_id <> a.customer_user_id
UNION ALL SELECT l.id, 'installation_quotation' FROM payment_attempt_item l JOIN payment_attempt a ON a.id = l.payment_attempt_id
JOIN quotation q ON q.id = l.installation_quotation_id WHERE q.customer_user_id <> a.customer_user_id;
ROLLBACK;

\echo '===== Q21 ====='
BEGIN READ ONLY;
-- Q21 contract_installment.current_payment_attempt_id: missing attempt, or an attempt without an item for THIS installment (H20)
--     (30/70 attempts carry contract_id = NULL; the item is the link. A cancelled/expired pointed attempt is legitimate: it still has the item.)
SELECT i.id FROM contract_installment i
WHERE i.current_payment_attempt_id IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM payment_attempt_item l WHERE l.payment_attempt_id = i.current_payment_attempt_id AND l.contract_installment_id = i.id);
ROLLBACK;

\echo '===== Q22 ====='
BEGIN READ ONLY;
-- Q22 contract_installment.settled_payment_attempt_id: missing attempt, not PAID, or without exactly one item for this installment (the deferred trigger checks it on write)
SELECT i.id FROM contract_installment i LEFT JOIN payment_attempt a ON a.id = i.settled_payment_attempt_id
WHERE i.settled_payment_attempt_id IS NOT NULL
  AND (a.id IS NULL OR a.status <> 'PAID'
       OR (SELECT count(*) FROM payment_attempt_item l WHERE l.payment_attempt_id = a.id AND l.contract_installment_id = i.id) <> 1);
ROLLBACK;

\echo '===== Q24 ====='
BEGIN READ ONLY;
-- Q24 commitment → subscription: dangling subscription, or a subscription that names another commitment (H21a); snapshot ids differ from the quotation package
SELECT k.id FROM contract_service_package k JOIN quotation_service_package qp ON qp.id = k.quotation_service_package_id
LEFT JOIN service_subscription s ON s.id = k.subscription_id
WHERE (k.subscription_id IS NOT NULL AND (s.id IS NULL OR s.contract_service_package_id IS DISTINCT FROM k.id))
   OR k.quotation_id <> qp.quotation_id OR k.package_id <> qp.package_id
   OR NOT EXISTS (SELECT 1 FROM quotation q WHERE q.id = k.quotation_id) OR NOT EXISTS (SELECT 1 FROM service_package p WHERE p.id = k.package_id);
ROLLBACK;

\echo '===== Q25 ====='
BEGIN READ ONLY;
-- Q25 subscription → commitment: a subscription provisioned from a commitment whose back-pointer names another (or no) subscription (H21b)
SELECT s.id FROM service_subscription s JOIN contract_service_package k ON k.id = s.contract_service_package_id
WHERE k.subscription_id IS DISTINCT FROM s.id;
ROLLBACK;

\echo '===== Q26 ====='
BEGIN READ ONLY;
-- Q26 disaster_claim subscription of another contract than the request's project (2 hops; monitoring only)
SELECT d.id FROM disaster_claim d JOIN service_subscription s ON s.id = d.subscription_id
JOIN service_request r ON r.id = d.request_id JOIN installation_project p ON p.id = r.project_id WHERE s.contract_id <> p.contract_id;
ROLLBACK;

\echo '===== Q33 ====='
BEGIN READ ONLY;
-- Q33 all 11 technician columns proposed for retargeting (R2): users without a technician_profile
SELECT col, user_id FROM (
  SELECT 'cross_zone_authorization.technician_user_id' AS col, technician_user_id AS user_id FROM cross_zone_authorization
  UNION ALL SELECT 'dispatch_proposal.technician_user_id', technician_user_id FROM dispatch_proposal
  UNION ALL SELECT 'installation_project.responsible_technician_user_id', responsible_technician_user_id FROM installation_project
  UNION ALL SELECT 'installation_schedule_proposal.technician_user_id', technician_user_id FROM installation_schedule_proposal
  UNION ALL SELECT 'installation_slot_offer.technician_user_id', technician_user_id FROM installation_slot_offer
  UNION ALL SELECT 'onsite_survey_report.technician_user_id', technician_user_id FROM onsite_survey_report
  UNION ALL SELECT 'service_visit.technician_user_id', technician_user_id FROM service_visit
  UNION ALL SELECT 'technician_appointment.assigned_technician_user_id', assigned_technician_user_id FROM technician_appointment
  UNION ALL SELECT 'technician_appointment.reserved_technician_user_id', reserved_technician_user_id FROM technician_appointment
  UNION ALL SELECT 'technician_schedule_conflict.technician_user_id', technician_user_id FROM technician_schedule_conflict
  UNION ALL SELECT 'technician_unavailable_period.technician_user_id', technician_user_id FROM technician_unavailable_period
) x WHERE user_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM technician_profile t WHERE t.user_id = x.user_id);
ROLLBACK;

\echo '===== Q34 ====='
BEGIN READ ONLY;
-- Q34 user_account.avatar_file_id set (the column is unused by the application) and whether it points anywhere
SELECT u.id, u.avatar_file_id, f.id IS NOT NULL AS file_exists FROM user_account u LEFT JOIN file_reference f ON f.id = u.avatar_file_id
WHERE u.avatar_file_id IS NOT NULL;
ROLLBACK;

\echo '===== Q45 ====='
BEGIN READ ONLY;
-- Q45 FK-less actor / user identifiers that point at no user
SELECT 'dispatch_event.actor_user_id' AS col, count(*) FROM dispatch_event e WHERE e.actor_user_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM user_account u WHERE u.id = e.actor_user_id)
UNION ALL SELECT 'technician_appointment_event.actor_user_id', count(*) FROM technician_appointment_event e WHERE e.actor_user_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM user_account u WHERE u.id = e.actor_user_id)
UNION ALL SELECT 'technician_appointment_event.previous/new_technician_user_id', count(*) FROM technician_appointment_event e
  WHERE (e.previous_technician_user_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM user_account u WHERE u.id = e.previous_technician_user_id))
     OR (e.new_technician_user_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM user_account u WHERE u.id = e.new_technician_user_id))
UNION ALL SELECT 'technician_unavailable_period.created_by_user_id', count(*) FROM technician_unavailable_period p WHERE p.created_by_user_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM user_account u WHERE u.id = p.created_by_user_id)
UNION ALL SELECT 'user_role.assigned_by', count(*) FROM user_role r WHERE r.assigned_by IS NOT NULL AND NOT EXISTS (SELECT 1 FROM user_account u WHERE u.id = r.assigned_by)
UNION ALL SELECT 'rag_usage_daily.user_id', count(*) FROM rag_usage_daily d WHERE NOT EXISTS (SELECT 1 FROM user_account u WHERE u.id = d.user_id)
UNION ALL SELECT 'contract_access_audit.actor_user_id', count(*) FROM contract_access_audit a WHERE NOT EXISTS (SELECT 1 FROM user_account u WHERE u.id = a.actor_user_id);
ROLLBACK;

\echo '===== Q47 ====='
BEGIN READ ONLY;
-- Q47 duplicate non-null (payment_attempt_id, contract_installment_id) pairs: the new unique key ak_payment_attempt_item_attempt_installment does NOT
--     contain the primary key, so duplicates here would make its build fail (expected: empty)
SELECT payment_attempt_id, contract_installment_id, count(*) AS items FROM payment_attempt_item
WHERE contract_installment_id IS NOT NULL GROUP BY payment_attempt_id, contract_installment_id HAVING count(*) > 1;
ROLLBACK;

\echo '===== Q44 ====='
BEGIN READ ONLY;
-- Q44 rows in the legacy tables and non-null legacy column values
SELECT 'installation_milestone' AS object, count(*) FROM installation_milestone
UNION ALL SELECT 'installation_milestone_evidence', count(*) FROM installation_milestone_evidence
UNION ALL SELECT 'installation_shift', count(*) FROM installation_shift
UNION ALL SELECT 'installation_shift_assignment', count(*) FROM installation_shift_assignment
UNION ALL SELECT 'installation_team_member', count(*) FROM installation_team_member
UNION ALL SELECT 'service_area', count(*) FROM service_area
UNION ALL SELECT 'solar_simulation', count(*) FROM solar_simulation
UNION ALL SELECT 'technician_schedule_recalculation', count(*) FROM technician_schedule_recalculation
UNION ALL SELECT 'technician_service_area', count(*) FROM technician_service_area
UNION ALL SELECT 'technician_travel_estimate', count(*) FROM technician_travel_estimate
UNION ALL SELECT 'installation_project.service_area_id', count(*) FROM installation_project WHERE service_area_id IS NOT NULL
UNION ALL SELECT 'technician_appointment.service_area_id', count(*) FROM technician_appointment WHERE service_area_id IS NOT NULL
UNION ALL SELECT 'product.image_url', count(*) FROM product WHERE image_url IS NOT NULL
UNION ALL SELECT 'property_site.district_code', count(*) FROM property_site WHERE district_code IS NOT NULL
UNION ALL SELECT 'property_site.ward_code', count(*) FROM property_site WHERE ward_code IS NOT NULL
UNION ALL SELECT 'technician_profile.base_label', count(*) FROM technician_profile WHERE base_label IS NOT NULL
UNION ALL SELECT 'technician_profile.base_latitude', count(*) FROM technician_profile WHERE base_latitude IS NOT NULL
UNION ALL SELECT 'technician_profile.base_longitude', count(*) FROM technician_profile WHERE base_longitude IS NOT NULL
UNION ALL SELECT 'technician_profile.earliest_base_departure', count(*) FROM technician_profile WHERE earliest_base_departure IS NOT NULL
UNION ALL SELECT 'user_account.avatar_file_id', count(*) FROM user_account WHERE avatar_file_id IS NOT NULL;
ROLLBACK;

\echo '===== Q46 ====='
BEGIN READ ONLY;
-- Q46 every constraint, index and inbound FK attached to the legacy objects (what the cleanup will remove)
SELECT 'constraint' AS kind, conname AS name, conrelid::regclass::text AS on_table, contype::text AS detail FROM pg_constraint
WHERE conrelid::regclass::text IN ('installation_milestone','installation_milestone_evidence','installation_shift','installation_shift_assignment','installation_team_member',
 'service_area','solar_simulation','technician_schedule_recalculation','technician_service_area','technician_travel_estimate')
   OR confrelid::regclass::text IN ('installation_milestone','installation_shift','service_area','solar_simulation')
   OR conname IN ('fk_installation_project_service_area','fk_technician_appointment_service_area')
UNION ALL
SELECT 'index', indexname, tablename, indexdef FROM pg_indexes WHERE schemaname = 'public'
  AND (tablename IN ('installation_milestone','installation_milestone_evidence','installation_shift','installation_shift_assignment','installation_team_member',
       'service_area','solar_simulation','technician_schedule_recalculation','technician_service_area','technician_travel_estimate')
       OR indexdef ~ '(service_area_id|image_url|district_code|ward_code|base_label|base_latitude|base_longitude|earliest_base_departure|avatar_file_id)')
ORDER BY 1, 3, 2;
ROLLBACK;
