# 11 — Live read-only preflight (consolidated, corrected)

**Audience:** the database owner who will run the preflight, with approval, on each live database before any hardening or cleanup migration.
**Supersedes** Q01–Q45 of `08_READ_ONLY_VERIFICATION_QUERIES.md`; query ids are kept where the meaning is unchanged.

| Query | Correction |
|---|---|
| **Q20** | Now reports missing, unexpected **and** mismatched items |
| **Q21** | Respects the 30/70 model (installment attempts have `contract_id = NULL`): it checks that the pointed attempt carries an item **for that installment** |
| **Q24 / Q25** | Check the commitment ⇄ subscription link in both directions |
| **Q29** | Used `<>` and missed NULL survey ids; now `IS DISTINCT FROM`, only for survey appointments |
| **Q33** | Covers all 11 technician columns proposed for retargeting |

**Validation:** every query below was executed on a disposable PostgreSQL 17 database holding a broad legitimate fixture built by the production
handlers *with the hardening constraints active* (see `12_FINAL_IMPLEMENTATION_PROPOSAL.md` §E). Every integrity query returned **0 rows** there, so
legitimate current data does not produce false positives. Schema and grant queries were checked for syntax on the same database.

**Running it (only with explicit approval; never against production without it):**

```sql
BEGIN;
SET TRANSACTION READ ONLY;         -- the Supabase pooler ignores PGOPTIONS: set it inside the session
SET LOCAL statement_timeout = '60s';
-- run the queries one at a time; ROLLBACK at the end
ROLLBACK;
```

Every integrity query returns *offending rows*: empty means the invariant holds. **Do not repair data automatically.** Each non-empty result goes to the
owner with the row ids.

---

## A. Schema, migrations and constraints

```sql
-- P01 applied migrations (latest last) and the presence of the hardening objects
SELECT "MigrationId", "ProductVersion" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";
```

```sql
-- P02 table / FK / FK-to-user_account / composite / exclusion / trigger counts
SELECT (SELECT count(*) FROM pg_tables WHERE schemaname = 'public' AND tablename <> '__EFMigrationsHistory') AS tables,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f') AS fks,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f' AND confrelid = 'public.user_account'::regclass) AS fks_to_user_account,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f' AND array_length(conkey, 1) > 1) AS composite_fks,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'x') AS exclusion_constraints,
       (SELECT count(*) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid WHERE c.relnamespace = 'public'::regnamespace AND NOT t.tgisinternal) AS triggers;
```

```sql
-- P03 constraints that are NOT VALID or deferrable, and invalid indexes (expected: none before the hardening; after it, none NOT VALID)
SELECT conname, conrelid::regclass, convalidated, condeferrable FROM pg_constraint
WHERE connamespace = 'public'::regnamespace AND (NOT convalidated OR condeferrable)
UNION ALL
SELECT i.indexrelid::regclass::text, i.indrelid::regclass, i.indisvalid, false FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid
WHERE c.relnamespace = 'public'::regnamespace AND NOT i.indisvalid;
```

```sql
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
```

```sql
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
```

```sql
-- P06 row-level security and policies on every application table
SELECT c.relname, c.relrowsecurity, c.relforcerowsecurity, (SELECT count(*) FROM pg_policy p WHERE p.polrelid = c.oid) AS policies
FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' ORDER BY c.relrowsecurity, c.relname;
```

```sql
-- P07 table privileges granted to roles other than the owner (Supabase Data API roles anon / authenticated must have none on these tables)
SELECT grantee, table_name, string_agg(privilege_type, ',' ORDER BY privilege_type) AS privileges
FROM information_schema.role_table_grants
WHERE table_schema = 'public' AND grantee NOT IN (SELECT tableowner FROM pg_tables WHERE schemaname = 'public' LIMIT 1)
GROUP BY grantee, table_name ORDER BY grantee, table_name;
```

## B. Ownership consistency (F-01)

```sql
-- Q01 installation_project.customer_user_id differs from its contract's customer
SELECT p.id FROM installation_project p JOIN customer_contract c ON c.id = p.contract_id WHERE p.customer_user_id <> c.customer_user_id;
```

```sql
-- Q02 installation_project.survey_request_id differs from its contract's survey request
SELECT p.id FROM installation_project p JOIN customer_contract c ON c.id = p.contract_id WHERE p.survey_request_id <> c.survey_request_id;
```

```sql
-- Q03 installation_project.property_site_id differs from the property of its survey request
SELECT p.id FROM installation_project p JOIN survey_request s ON s.id = p.survey_request_id WHERE p.property_site_id <> s.property_site_id;
```

```sql
-- Q04 customer_contract.survey_request_id differs from the survey request of its quotation
SELECT c.id FROM customer_contract c JOIN quotation q ON q.id = c.quotation_id WHERE c.survey_request_id <> q.survey_request_id;
```

```sql
-- Q05 customer_contract.customer_user_id differs from its quotation's customer
SELECT c.id FROM customer_contract c JOIN quotation q ON q.id = c.quotation_id WHERE c.customer_user_id <> q.customer_user_id;
```

```sql
-- Q06 quotation.customer_user_id differs from the owner of its survey's property (2 hops; monitoring only)
SELECT q.id FROM quotation q JOIN survey_request s ON s.id = q.survey_request_id JOIN property_site ps ON ps.id = s.property_site_id
JOIN customer cu ON cu.id = ps.customer_id WHERE q.customer_user_id <> cu.user_id;
```

```sql
-- Q07 quotation.onsite_survey_report_id belongs to another survey request
SELECT q.id FROM quotation q JOIN onsite_survey_report r ON r.id = q.onsite_survey_report_id WHERE q.survey_request_id <> r.survey_request_id;
```

```sql
-- Q08 service_request.customer_user_id differs from its project's customer
SELECT r.id FROM service_request r JOIN installation_project p ON p.id = r.project_id WHERE r.customer_user_id <> p.customer_user_id;
```

```sql
-- Q09 service_request.property_site_id differs from its project's property
SELECT r.id FROM service_request r JOIN installation_project p ON p.id = r.project_id WHERE r.property_site_id <> p.property_site_id;
```

```sql
-- Q14 contract_collection_case.customer_user_id differs from its contract's customer
SELECT k.id FROM contract_collection_case k JOIN customer_contract c ON c.id = k.contract_id WHERE k.customer_user_id <> c.customer_user_id;
```

```sql
-- Q16 contract-bound payment_attempt (legacy 100% payment or paid-before-contract binding) of another customer
SELECT a.id FROM payment_attempt a JOIN customer_contract c ON c.id = a.contract_id WHERE a.customer_user_id <> c.customer_user_id;
```

```sql
-- Q23 service_subscription customer / project inconsistent with its contract
SELECT s.id FROM service_subscription s JOIN customer_contract c ON c.id = s.contract_id
LEFT JOIN installation_project p ON p.contract_id = s.contract_id
WHERE s.customer_user_id <> c.customer_user_id OR (s.project_id IS NOT NULL AND s.project_id IS DISTINCT FROM p.id);
```

```sql
-- Q27 installation_schedule_proposal customer / survey / property / project inconsistent with its contract
SELECT x.id FROM installation_schedule_proposal x JOIN customer_contract c ON c.id = x.contract_id JOIN survey_request s ON s.id = c.survey_request_id
LEFT JOIN installation_project p ON p.id = x.project_id
WHERE x.customer_user_id <> c.customer_user_id OR x.survey_request_id <> c.survey_request_id OR x.property_site_id <> s.property_site_id
   OR (x.project_id IS NOT NULL AND p.contract_id IS DISTINCT FROM x.contract_id);
```

```sql
-- Q28 dispatch_request property differs from its survey (H22); customer differs from the survey owner (2 hops; monitoring only)
SELECT d.id, d.property_site_id <> s.property_site_id AS property_mismatch, d.customer_user_id <> cu.user_id AS owner_mismatch
FROM dispatch_request d JOIN survey_request s ON s.id = d.survey_request_id JOIN property_site ps ON ps.id = s.property_site_id JOIN customer cu ON cu.id = ps.customer_id
WHERE d.property_site_id <> s.property_site_id OR d.customer_user_id <> cu.user_id;
```

```sql
-- Q29 survey appointments whose property differs from their survey request (H23); on-site reports whose appointment belongs to another survey (H25)
SELECT 'appointment' AS kind, t.id FROM technician_appointment t JOIN survey_request s ON s.id = t.survey_request_id
WHERE t.property_site_id <> s.property_site_id
UNION ALL
SELECT 'onsite_report', r.id FROM onsite_survey_report r JOIN technician_appointment t ON t.id = r.appointment_id
WHERE t.survey_request_id IS DISTINCT FROM r.survey_request_id;
```

```sql
-- Q30 iot_device_binding owner snapshot differs from the project's current owner (H17 deferred: monitoring only; a difference is history, not an error)
SELECT b.id FROM iot_device_binding b JOIN installation_project p ON p.id = b.project_id WHERE b.customer_user_id <> p.customer_user_id;
```

```sql
-- Q31 sales_task / refund_record customer differs from the record it points at
SELECT 'sales_task', t.id FROM sales_task t JOIN service_request r ON r.id = t.request_id WHERE t.customer_user_id <> r.customer_user_id
UNION ALL SELECT 'refund_attempt', f.id FROM refund_record f JOIN payment_attempt a ON a.id = f.payment_attempt_id WHERE f.customer_user_id <> a.customer_user_id
UNION ALL SELECT 'refund_subscription', f.id FROM refund_record f JOIN service_subscription s ON s.id = f.subscription_id WHERE f.customer_user_id <> s.customer_user_id
UNION ALL SELECT 'refund_request', f.id FROM refund_record f JOIN service_request r ON r.id = f.request_id WHERE f.customer_user_id <> r.customer_user_id;
```

## C. Cross-record references (F-02)

```sql
-- Q10 service_request.suspected_asset_id points at an asset of another project
SELECT r.id FROM service_request r JOIN installed_asset a ON a.id = r.suspected_asset_id WHERE a.project_id <> r.project_id;
```

```sql
-- Q11 installed_asset.service_request_id (replacement) belongs to a request of another project
SELECT a.id FROM installed_asset a JOIN service_request r ON r.id = a.service_request_id WHERE a.project_id <> r.project_id;
```

```sql
-- Q12 installed_asset.replaces_asset_id points at an asset of another project
SELECT a.id FROM installed_asset a JOIN installed_asset o ON o.id = a.replaces_asset_id WHERE a.project_id <> o.project_id;
```

```sql
-- Q13 contract_collection_case.installment_id belongs to another contract
SELECT k.id FROM contract_collection_case k JOIN contract_installment i ON i.id = k.installment_id WHERE k.contract_id <> i.contract_id;
```

```sql
-- Q15 contract_signed_page.contract_id differs from the contract of its signature set (replaced pages included)
SELECT g.id FROM contract_signed_page g JOIN contract_signature_set s ON s.id = g.signature_set_id WHERE g.contract_id <> s.contract_id;
```

```sql
-- Q19 cash_receipt_submission: installment of another contract, or service quotation of another request
SELECT x.id FROM cash_receipt_submission x
LEFT JOIN contract_installment i ON i.id = x.contract_installment_id LEFT JOIN service_quotation q ON q.id = x.service_quotation_id
WHERE (x.contract_installment_id IS NOT NULL AND i.contract_id IS DISTINCT FROM x.contract_id)
   OR (x.service_quotation_id IS NOT NULL AND q.request_id IS DISTINCT FROM x.service_request_id);
```

```sql
-- Q20 cash receipts whose payment attempt has no item for the receipt's target, or has items for anything else (missing / unexpected / mismatched items)
SELECT x.id, x.kind, count(l.id) AS items,
       count(l.id) FILTER (WHERE (x.kind = 'INSTALLMENT' AND l.contract_installment_id = x.contract_installment_id)
                              OR (x.kind = 'SERVICE_QUOTATION' AND l.quotation_id = x.service_quotation_id)) AS matching_items
FROM cash_receipt_submission x LEFT JOIN payment_attempt_item l ON l.payment_attempt_id = x.payment_attempt_id
GROUP BY x.id, x.kind
HAVING count(l.id) = 0
    OR count(l.id) FILTER (WHERE (x.kind = 'INSTALLMENT' AND l.contract_installment_id = x.contract_installment_id)
                              OR (x.kind = 'SERVICE_QUOTATION' AND l.quotation_id = x.service_quotation_id)) <> count(l.id);
```

```sql
-- Q32 installation_equipment_substitution contract / quotation inconsistent with its project
SELECT e.id FROM installation_equipment_substitution e JOIN installation_project p ON p.id = e.project_id JOIN customer_contract c ON c.id = p.contract_id
WHERE e.contract_id <> p.contract_id OR e.quotation_id <> c.quotation_id;
```

## D. Payment consistency (F-03)

```sql
-- Q17 installment items whose attempt payer differs from the customer of the installment's contract (2 hops; monitoring only)
SELECT l.id FROM payment_attempt_item l JOIN payment_attempt a ON a.id = l.payment_attempt_id
JOIN contract_installment i ON i.id = l.contract_installment_id JOIN customer_contract c ON c.id = i.contract_id
WHERE a.customer_user_id <> c.customer_user_id;
```

```sql
-- Q18 items paying a subscription / service quotation / installation quotation of another customer than the attempt
SELECT l.id, 'subscription' FROM payment_attempt_item l JOIN payment_attempt a ON a.id = l.payment_attempt_id JOIN service_subscription s ON s.id = l.subscription_id
WHERE s.customer_user_id <> a.customer_user_id
UNION ALL SELECT l.id, 'service_quotation' FROM payment_attempt_item l JOIN payment_attempt a ON a.id = l.payment_attempt_id
JOIN service_quotation q ON q.id = l.quotation_id JOIN service_request r ON r.id = q.request_id WHERE r.customer_user_id <> a.customer_user_id
UNION ALL SELECT l.id, 'installation_quotation' FROM payment_attempt_item l JOIN payment_attempt a ON a.id = l.payment_attempt_id
JOIN quotation q ON q.id = l.installation_quotation_id WHERE q.customer_user_id <> a.customer_user_id;
```

```sql
-- Q21 contract_installment.current_payment_attempt_id: missing attempt, or an attempt without an item for THIS installment (H20)
--     (30/70 attempts carry contract_id = NULL; the item is the link. A cancelled/expired pointed attempt is legitimate: it still has the item.)
SELECT i.id FROM contract_installment i
WHERE i.current_payment_attempt_id IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM payment_attempt_item l WHERE l.payment_attempt_id = i.current_payment_attempt_id AND l.contract_installment_id = i.id);
```

```sql
-- Q22 contract_installment.settled_payment_attempt_id: missing attempt, not PAID, or without exactly one item for this installment (the deferred trigger checks it on write)
SELECT i.id FROM contract_installment i LEFT JOIN payment_attempt a ON a.id = i.settled_payment_attempt_id
WHERE i.settled_payment_attempt_id IS NOT NULL
  AND (a.id IS NULL OR a.status <> 'PAID'
       OR (SELECT count(*) FROM payment_attempt_item l WHERE l.payment_attempt_id = a.id AND l.contract_installment_id = i.id) <> 1);
```

```sql
-- Q24 commitment → subscription: dangling subscription, or a subscription that names another commitment (H21a); snapshot ids differ from the quotation package
SELECT k.id FROM contract_service_package k JOIN quotation_service_package qp ON qp.id = k.quotation_service_package_id
LEFT JOIN service_subscription s ON s.id = k.subscription_id
WHERE (k.subscription_id IS NOT NULL AND (s.id IS NULL OR s.contract_service_package_id IS DISTINCT FROM k.id))
   OR k.quotation_id <> qp.quotation_id OR k.package_id <> qp.package_id
   OR NOT EXISTS (SELECT 1 FROM quotation q WHERE q.id = k.quotation_id) OR NOT EXISTS (SELECT 1 FROM service_package p WHERE p.id = k.package_id);
```

```sql
-- Q25 subscription → commitment: a subscription provisioned from a commitment whose back-pointer names another (or no) subscription (H21b)
SELECT s.id FROM service_subscription s JOIN contract_service_package k ON k.id = s.contract_service_package_id
WHERE k.subscription_id IS DISTINCT FROM s.id;
```

```sql
-- Q26 disaster_claim subscription of another contract than the request's project (2 hops; monitoring only)
SELECT d.id FROM disaster_claim d JOIN service_subscription s ON s.id = d.subscription_id
JOIN service_request r ON r.id = d.request_id JOIN installation_project p ON p.id = r.project_id WHERE s.contract_id <> p.contract_id;
```

## E. Identity references (F-06, F-07, F-08)

```sql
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
```

```sql
-- Q34 user_account.avatar_file_id set (the column is unused by the application) and whether it points anywhere
SELECT u.id, u.avatar_file_id, f.id IS NOT NULL AS file_exists FROM user_account u LEFT JOIN file_reference f ON f.id = u.avatar_file_id
WHERE u.avatar_file_id IS NOT NULL;
```

```sql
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
```

## F. Legacy schema (for the separate cleanup)

```sql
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
```

```sql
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
```
