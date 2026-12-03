# 08 — Read-only verification queries

**Audience:** backend engineers and the database owner. **Scope:** SELECT-only. Every query returns the *offending* rows, so an empty
result means the invariant holds.

> **Update 2026-12-03 (final pre-implementation review):** superseded where it conflicts with `10_INTEGRITY_HARDENING_DDL.md`, `11_LIVE_READ_ONLY_PREFLIGHT.md`, `12_FINAL_IMPLEMENTATION_PROPOSAL.md` and `13_LEGACY_CLEANUP_PLAN.md`. Use document 11 for live runs. Q20, Q21, Q22, Q24, Q25, Q29 and Q33 are corrected there.

**How to run against a live database (only with explicit owner approval):**

```sql
BEGIN;
SET TRANSACTION READ ONLY;            -- the Supabase pooler ignores PGOPTIONS; set it inside the session
-- run one query at a time
ROLLBACK;
```

**Validation status.**
- **Q01–Q34:** executed on 2026-12-03 against a disposable PostgreSQL 17 database. It was migrated to
  `20261130175622_InstallationMaterialUsageAndRequestKeys` and populated by the production handlers. Each query ran successfully and returned 0 rows on
  consistent data. For the cross-entity checks, a deliberately inconsistent row was then written inside a rolled-back transaction: the database
  **accepted** it and the matching query **returned it**. The outcome of each probe is recorded in
  `05_NORMALIZATION_AND_INTEGRITY_FINDINGS.md` (section "Reproduction").
- **Q40–Q43 (statistics):** run on the same disposable database during the baseline count.
- **Q44–Q45:** syntax-checked in a read-only session on the migrated disposable database (empty legacy tables).
- **Live database:** none of these queries has been run against the shared Supabase or production database.

Conventions: `canonical owner of a survey` = `survey_request → property_site → customer → user_account`.

---

## A. Installation project vs its contract (finding F-01)

```sql
-- Q01 installation_project.customer_user_id differs from its contract's customer
SELECT p.id AS project_id, p.customer_user_id AS project_customer, c.customer_user_id AS contract_customer
FROM installation_project p JOIN customer_contract c ON c.id = p.contract_id
WHERE p.customer_user_id <> c.customer_user_id;
```

```sql
-- Q02 installation_project.survey_request_id differs from its contract's survey request
SELECT p.id AS project_id, p.survey_request_id, c.survey_request_id AS contract_survey_request_id
FROM installation_project p JOIN customer_contract c ON c.id = p.contract_id
WHERE p.survey_request_id <> c.survey_request_id;
```

```sql
-- Q03 installation_project.property_site_id differs from the property of its survey request
SELECT p.id AS project_id, p.property_site_id, s.property_site_id AS survey_property_site_id
FROM installation_project p JOIN survey_request s ON s.id = p.survey_request_id
WHERE p.property_site_id <> s.property_site_id;
```

## B. Contract vs quotation vs survey ownership (finding F-02)

```sql
-- Q04 customer_contract.survey_request_id differs from the survey request of its quotation
SELECT c.id AS contract_id, c.survey_request_id, q.survey_request_id AS quotation_survey_request_id
FROM customer_contract c JOIN quotation q ON q.id = c.quotation_id
WHERE c.survey_request_id <> q.survey_request_id;
```

```sql
-- Q05 customer_contract.customer_user_id differs from its quotation's customer
SELECT c.id AS contract_id, c.customer_user_id, q.customer_user_id AS quotation_customer
FROM customer_contract c JOIN quotation q ON q.id = c.quotation_id
WHERE c.customer_user_id <> q.customer_user_id;
```

```sql
-- Q06 quotation.customer_user_id differs from the canonical owner of its survey request
SELECT q.id AS quotation_id, q.customer_user_id, cu.user_id AS survey_owner
FROM quotation q
JOIN survey_request s ON s.id = q.survey_request_id
JOIN property_site ps ON ps.id = s.property_site_id
JOIN customer cu ON cu.id = ps.customer_id
WHERE q.customer_user_id <> cu.user_id;
```

```sql
-- Q07 quotation.onsite_survey_report_id belongs to another survey request
SELECT q.id AS quotation_id, q.survey_request_id, r.survey_request_id AS report_survey_request_id
FROM quotation q JOIN onsite_survey_report r ON r.id = q.onsite_survey_report_id
WHERE q.survey_request_id <> r.survey_request_id;
```

## C. After-sales request vs installation (finding F-03)

```sql
-- Q08 service_request.customer_user_id differs from its project's customer
SELECT r.id AS request_id, r.customer_user_id, p.customer_user_id AS project_customer
FROM service_request r JOIN installation_project p ON p.id = r.project_id
WHERE r.customer_user_id <> p.customer_user_id;
```

```sql
-- Q09 service_request.property_site_id differs from its project's property
SELECT r.id AS request_id, r.property_site_id, p.property_site_id AS project_property_site_id
FROM service_request r JOIN installation_project p ON p.id = r.project_id
WHERE r.property_site_id <> p.property_site_id;
```

```sql
-- Q10 service_request.suspected_asset_id points at an asset of another project
SELECT r.id AS request_id, r.project_id, a.project_id AS asset_project_id
FROM service_request r JOIN installed_asset a ON a.id = r.suspected_asset_id
WHERE a.project_id <> r.project_id;
```

```sql
-- Q11 installed_asset.service_request_id (replacement) belongs to a request of another project
SELECT a.id AS asset_id, a.project_id, r.project_id AS request_project_id
FROM installed_asset a JOIN service_request r ON r.id = a.service_request_id
WHERE a.project_id <> r.project_id;
```

```sql
-- Q12 installed_asset.replaces_asset_id points at an asset of another project
SELECT a.id AS asset_id, a.project_id, o.project_id AS replaced_asset_project_id
FROM installed_asset a JOIN installed_asset o ON o.id = a.replaces_asset_id
WHERE a.project_id <> o.project_id;
```

## D. Contract finance (findings F-04, F-05, F-06)

```sql
-- Q13 contract_collection_case.installment_id belongs to another contract
SELECT k.id AS case_id, k.contract_id, i.contract_id AS installment_contract_id
FROM contract_collection_case k JOIN contract_installment i ON i.id = k.installment_id
WHERE k.contract_id <> i.contract_id;
```

```sql
-- Q14 contract_collection_case.customer_user_id differs from its contract's customer
SELECT k.id AS case_id, k.customer_user_id, c.customer_user_id AS contract_customer
FROM contract_collection_case k JOIN customer_contract c ON c.id = k.contract_id
WHERE k.customer_user_id <> c.customer_user_id;
```

```sql
-- Q15 contract_signed_page.contract_id differs from the contract of its signature set
SELECT g.id AS page_id, g.contract_id, s.contract_id AS set_contract_id
FROM contract_signed_page g JOIN contract_signature_set s ON s.id = g.signature_set_id
WHERE g.contract_id <> s.contract_id;
```

```sql
-- Q16 payment_attempt.customer_user_id differs from its contract's customer (contract-bound attempts only)
SELECT a.id AS attempt_id, a.customer_user_id, c.customer_user_id AS contract_customer
FROM payment_attempt a JOIN customer_contract c ON c.id = a.contract_id
WHERE a.customer_user_id <> c.customer_user_id;
```

```sql
-- Q17 CONTRACT_INSTALLMENT items: the attempt's customer differs from the customer of the installment's contract
--     (an installment item carries only contract_installment_id: ck_payment_attempt_item_target allows exactly one target, and
--      trg_payment_attempt_payment_plan_guard forbids contract_id on attempts of a 30/70 contract)
SELECT l.id AS item_id, a.customer_user_id AS attempt_customer, c.customer_user_id AS contract_customer
FROM payment_attempt_item l JOIN payment_attempt a ON a.id = l.payment_attempt_id
JOIN contract_installment i ON i.id = l.contract_installment_id JOIN customer_contract c ON c.id = i.contract_id
WHERE a.customer_user_id <> c.customer_user_id;
```

```sql
-- Q18 payment_attempt_item pays a subscription / service quotation / installation quotation of another customer than the attempt
SELECT l.id AS item_id, a.customer_user_id AS attempt_customer, 'subscription' AS item_kind, s.customer_user_id AS item_customer
FROM payment_attempt_item l JOIN payment_attempt a ON a.id = l.payment_attempt_id JOIN service_subscription s ON s.id = l.subscription_id
WHERE s.customer_user_id <> a.customer_user_id
UNION ALL
SELECT l.id, a.customer_user_id, 'service_quotation', r.customer_user_id
FROM payment_attempt_item l JOIN payment_attempt a ON a.id = l.payment_attempt_id
JOIN service_quotation q ON q.id = l.quotation_id JOIN service_request r ON r.id = q.request_id
WHERE r.customer_user_id <> a.customer_user_id
UNION ALL
SELECT l.id, a.customer_user_id, 'installation_quotation', q.customer_user_id
FROM payment_attempt_item l JOIN payment_attempt a ON a.id = l.payment_attempt_id JOIN quotation q ON q.id = l.installation_quotation_id
WHERE q.customer_user_id <> a.customer_user_id;
```

```sql
-- Q19 cash_receipt_submission: installment of another contract, or service quotation of another request
SELECT x.id AS receipt_id, x.kind, x.contract_id, i.contract_id AS installment_contract_id, x.service_request_id, q.request_id AS quotation_request_id
FROM cash_receipt_submission x
LEFT JOIN contract_installment i ON i.id = x.contract_installment_id
LEFT JOIN service_quotation q ON q.id = x.service_quotation_id
WHERE (x.contract_installment_id IS NOT NULL AND i.contract_id <> x.contract_id)
   OR (x.service_quotation_id IS NOT NULL AND q.request_id <> x.service_request_id);
```

```sql
-- Q20 cash_receipt_submission whose payment attempt carries a line for another installment / quotation than the receipt
SELECT x.id AS receipt_id, x.kind, l.id AS item_id, l.contract_installment_id, l.quotation_id
FROM cash_receipt_submission x JOIN payment_attempt_item l ON l.payment_attempt_id = x.payment_attempt_id
WHERE (x.kind = 'INSTALLMENT' AND l.contract_installment_id IS DISTINCT FROM x.contract_installment_id)
   OR (x.kind = 'SERVICE_QUOTATION' AND l.quotation_id IS DISTINCT FROM x.service_quotation_id);
```

```sql
-- Q21 contract_installment.current_payment_attempt_id: dangling or attempt of another contract (no physical FK)
SELECT i.id AS installment_id, i.contract_id, i.current_payment_attempt_id, a.contract_id AS attempt_contract_id
FROM contract_installment i LEFT JOIN payment_attempt a ON a.id = i.current_payment_attempt_id
WHERE i.current_payment_attempt_id IS NOT NULL AND (a.id IS NULL OR a.contract_id IS DISTINCT FROM i.contract_id);
```

```sql
-- Q22 contract_installment.settled_payment_attempt_id dangling (no physical FK; the settlement trigger checks it on write)
SELECT i.id AS installment_id, i.settled_payment_attempt_id
FROM contract_installment i LEFT JOIN payment_attempt a ON a.id = i.settled_payment_attempt_id
WHERE i.settled_payment_attempt_id IS NOT NULL AND a.id IS NULL;
```

## E. Packages and subscriptions (findings F-07, F-08)

```sql
-- Q23 service_subscription customer / project inconsistent with its contract
SELECT s.id AS subscription_id, s.customer_user_id, c.customer_user_id AS contract_customer, s.project_id, p.id AS contract_project_id
FROM service_subscription s JOIN customer_contract c ON c.id = s.contract_id
LEFT JOIN installation_project p ON p.contract_id = s.contract_id
WHERE s.customer_user_id <> c.customer_user_id OR (s.project_id IS NOT NULL AND s.project_id IS DISTINCT FROM p.id);
```

```sql
-- Q24 contract_service_package: dangling subscription/quotation/package ids, or snapshot quotation differs from its quotation package
SELECT k.id AS commitment_id, k.subscription_id, k.quotation_id, qp.quotation_id AS package_quotation_id, k.package_id
FROM contract_service_package k
JOIN quotation_service_package qp ON qp.id = k.quotation_service_package_id
LEFT JOIN service_subscription s ON s.id = k.subscription_id
LEFT JOIN quotation q ON q.id = k.quotation_id
LEFT JOIN service_package sp ON sp.id = k.package_id
WHERE (k.subscription_id IS NOT NULL AND s.id IS NULL) OR q.id IS NULL OR sp.id IS NULL OR k.quotation_id <> qp.quotation_id
   OR k.package_id <> qp.package_id;
```

```sql
-- Q25 contract_service_package.subscription_id and service_subscription.contract_service_package_id disagree
SELECT k.id AS commitment_id, k.subscription_id, s.contract_service_package_id
FROM contract_service_package k JOIN service_subscription s ON s.id = k.subscription_id
WHERE s.contract_service_package_id IS DISTINCT FROM k.id;
```

```sql
-- Q26 disaster_claim: subscription of another contract than the request's project
SELECT d.id AS claim_id, s.contract_id AS subscription_contract_id, p.contract_id AS request_contract_id
FROM disaster_claim d JOIN service_subscription s ON s.id = d.subscription_id
JOIN service_request r ON r.id = d.request_id JOIN installation_project p ON p.id = r.project_id
WHERE s.contract_id <> p.contract_id;
```

## F. Scheduling, dispatch, IoT, sales tasks, refunds (findings F-03, F-09)

```sql
-- Q27 installation_schedule_proposal customer / survey / property / project inconsistent with its contract
SELECT x.id AS proposal_id
FROM installation_schedule_proposal x JOIN customer_contract c ON c.id = x.contract_id JOIN survey_request s ON s.id = c.survey_request_id
LEFT JOIN installation_project p ON p.id = x.project_id
WHERE x.customer_user_id <> c.customer_user_id OR x.survey_request_id <> c.survey_request_id OR x.property_site_id <> s.property_site_id
   OR (x.project_id IS NOT NULL AND p.contract_id <> x.contract_id);
```

```sql
-- Q28 dispatch_request customer / property inconsistent with its survey request
SELECT d.id AS dispatch_id
FROM dispatch_request d JOIN survey_request s ON s.id = d.survey_request_id
JOIN property_site ps ON ps.id = s.property_site_id JOIN customer cu ON cu.id = ps.customer_id
WHERE d.property_site_id <> s.property_site_id OR d.customer_user_id <> cu.user_id;
```

```sql
-- Q29 technician_appointment property differs from its survey request; on-site report appointment of another request
SELECT 'appointment' AS kind, t.id FROM technician_appointment t JOIN survey_request s ON s.id = t.survey_request_id
WHERE t.property_site_id <> s.property_site_id
UNION ALL
SELECT 'onsite_report', r.id FROM onsite_survey_report r JOIN technician_appointment t ON t.id = r.appointment_id
WHERE r.survey_request_id <> t.survey_request_id;
```

```sql
-- Q30 iot_device_binding.customer_user_id differs from its project's customer
SELECT b.id AS binding_id, b.customer_user_id, p.customer_user_id AS project_customer
FROM iot_device_binding b JOIN installation_project p ON p.id = b.project_id
WHERE b.customer_user_id <> p.customer_user_id;
```

```sql
-- Q31 sales_task / refund_record customer differs from the customer of the record it points at
SELECT 'sales_task' AS kind, t.id FROM sales_task t JOIN service_request r ON r.id = t.request_id WHERE t.customer_user_id <> r.customer_user_id
UNION ALL
SELECT 'refund_attempt', f.id FROM refund_record f JOIN payment_attempt a ON a.id = f.payment_attempt_id WHERE f.customer_user_id <> a.customer_user_id
UNION ALL
SELECT 'refund_subscription', f.id FROM refund_record f JOIN service_subscription s ON s.id = f.subscription_id WHERE f.customer_user_id <> s.customer_user_id
UNION ALL
SELECT 'refund_request', f.id FROM refund_record f JOIN service_request r ON r.id = f.request_id WHERE f.customer_user_id <> r.customer_user_id;
```

```sql
-- Q32 installation_equipment_substitution contract / quotation inconsistent with its project
SELECT e.id AS substitution_id, e.contract_id, p.contract_id AS project_contract_id, e.quotation_id, c.quotation_id AS contract_quotation_id
FROM installation_equipment_substitution e JOIN installation_project p ON p.id = e.project_id JOIN customer_contract c ON c.id = p.contract_id
WHERE e.contract_id <> p.contract_id OR e.quotation_id <> c.quotation_id;
```

## G. Role and identity columns (finding F-10)

```sql
-- Q33 "technician" columns that point at a user without a technician profile
SELECT 'installation_project.responsible_technician_user_id' AS col, p.responsible_technician_user_id AS user_id
FROM installation_project p LEFT JOIN technician_profile t ON t.user_id = p.responsible_technician_user_id
WHERE p.responsible_technician_user_id IS NOT NULL AND t.user_id IS NULL
UNION ALL
SELECT 'installation_assignment.technician_user_id', a.technician_user_id
FROM installation_assignment a LEFT JOIN technician_profile t ON t.user_id = a.technician_user_id WHERE t.user_id IS NULL
UNION ALL
SELECT 'service_visit.technician_user_id', v.technician_user_id
FROM service_visit v LEFT JOIN technician_profile t ON t.user_id = v.technician_user_id WHERE v.technician_user_id IS NOT NULL AND t.user_id IS NULL;
```

```sql
-- Q34 user_account.avatar_file_id dangling (column without FK and without application use)
SELECT u.id, u.avatar_file_id FROM user_account u LEFT JOIN file_reference f ON f.id = u.avatar_file_id
WHERE u.avatar_file_id IS NOT NULL AND f.id IS NULL;
```

## H. Schema statistics (baseline reproduction)

```sql
-- Q40 physical tables (application schema)
SELECT count(*) FROM pg_tables WHERE schemaname = 'public' AND tablename <> '__EFMigrationsHistory';
```

```sql
-- Q41 foreign keys, foreign keys to user_account, distinct referencing tables
SELECT count(*) FILTER (WHERE true) AS fks,
       count(*) FILTER (WHERE confrelid = 'public.user_account'::regclass) AS fks_to_user_account,
       count(DISTINCT conrelid) FILTER (WHERE confrelid = 'public.user_account'::regclass) AS tables_to_user_account
FROM pg_constraint c JOIN pg_namespace n ON n.oid = c.connamespace WHERE n.nspname = 'public' AND c.contype = 'f';
```

```sql
-- Q42 composite foreign keys, exclusion constraints, user triggers
SELECT conname, conrelid::regclass, pg_get_constraintdef(oid) FROM pg_constraint
WHERE connamespace = 'public'::regnamespace AND ((contype = 'f' AND array_length(conkey, 1) > 1) OR contype = 'x');
```

```sql
-- Q43 user triggers
SELECT tgname, tgrelid::regclass FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid
WHERE c.relnamespace = 'public'::regnamespace AND NOT t.tgisinternal;
```

## I. Retained legacy schema and FK-less identifiers (findings F-04, F-08)

```sql
-- Q44 rows still stored in the retained legacy tables and columns (run on the live database before any cleanup decision)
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
UNION ALL SELECT 'installation_project.service_area_id IS NOT NULL', count(*) FROM installation_project WHERE service_area_id IS NOT NULL
UNION ALL SELECT 'technician_appointment.service_area_id IS NOT NULL', count(*) FROM technician_appointment WHERE service_area_id IS NOT NULL
UNION ALL SELECT 'product.image_url IS NOT NULL', count(*) FROM product WHERE image_url IS NOT NULL
UNION ALL SELECT 'property_site.district_code/ward_code IS NOT NULL', count(*) FROM property_site WHERE district_code IS NOT NULL OR ward_code IS NOT NULL
UNION ALL SELECT 'technician_profile base_* IS NOT NULL', count(*) FROM technician_profile WHERE base_label IS NOT NULL OR base_latitude IS NOT NULL OR base_longitude IS NOT NULL OR earliest_base_departure IS NOT NULL;
```

```sql
-- Q45 FK-less actor / user identifiers that point at no user (dispatch_event, technician_appointment_event, technician_unavailable_period, user_role, rag_usage_daily, contract_access_audit)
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
