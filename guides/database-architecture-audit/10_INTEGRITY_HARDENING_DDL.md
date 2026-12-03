# 10 — Integrity hardening: exact proposed DDL (NOT APPLIED)

**Audience:** the backend engineer who will implement the approved migration, and the database owner reviewing it. **Status:** proposal; executed only
on disposable PostgreSQL databases during this review (see `12_FINAL_IMPLEMENTATION_PROPOSAL.md` §E). It supersedes the H/K list of
`07_PROPOSED_DATABASE_DESIGN.md`. Differences from 07:

| Item | Change and reason |
|---|---|
| H17 (IoT) | **Removed** — `iot_device_binding.customer_user_id` is a documented *historical* snapshot (`IotEntities.cs:48`). Enforcing it would forbid any future change of the project owner. Monitored by Q30 instead |
| H20 | Now pins the pointer to a `payment_attempt_item` **of that installment** (existence of the attempt alone was insufficient) |
| H21 | Split into **H21a/H21b**: both directions must name the same pair (commitment ⇄ subscription) |
| H20, H21a, H21b | `DEFERRABLE INITIALLY DEFERRED`: the two rows of each cycle are written in one `SaveChanges` (`InstallmentPaymentHandlers.cs:92` with the new attempt; `PanelCoverage.cs:181-185`), so the check must run at commit |
| Numbering | 16 parent keys K1–K16 (K7 of 07 dropped with H17; K14–K16 added) |

Conventions:
- **Order:** every statement runs **outside a transaction** and in the order given (`CREATE UNIQUE INDEX CONCURRENTLY` cannot run inside one).
- **Validation:** FKs are added `NOT VALID` and validated separately, so existing rows are checked without a long write lock.
- **Actions:** `ON UPDATE/DELETE NO ACTION` (PostgreSQL's default). Parent key columns are immutable; nothing deletes these parents.
- **NULLs:** nullable composites use `MATCH SIMPLE` (the default): a row with any NULL in the FK columns is not checked, which is the intended "not
  linked yet" semantics (late binds, optional references).
- **Unique index as FK target:** a non-partial unique index is a valid FK target in PostgreSQL. Every key includes the primary key, so it cannot fail on
  existing data.

## Phase 1 — parent keys

```sql
-- MIGRATION PHASE 1 (parent unique keys)
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_customer_contract_id_customer_survey ON customer_contract (id, customer_user_id, survey_request_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_customer_contract_id_customer ON customer_contract (id, customer_user_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_survey_request_id_property_site ON survey_request (id, property_site_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_quotation_id_customer_survey ON quotation (id, customer_user_id, survey_request_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_installation_project_id_customer_property ON installation_project (id, customer_user_id, property_site_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_installation_project_id_contract ON installation_project (id, contract_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_installed_asset_id_project ON installed_asset (id, project_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_contract_signature_set_id_contract ON contract_signature_set (id, contract_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_contract_installment_id_contract ON contract_installment (id, contract_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_service_quotation_id_request ON service_quotation (id, request_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_service_request_id_project ON service_request (id, project_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_onsite_survey_report_survey_id ON onsite_survey_report (survey_request_id, id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_technician_appointment_id_survey ON technician_appointment (id, survey_request_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_payment_attempt_item_attempt_installment ON payment_attempt_item (payment_attempt_id, contract_installment_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_service_subscription_id_package ON service_subscription (id, contract_service_package_id);
CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS ak_contract_service_package_id_subscription ON contract_service_package (id, subscription_id);
```

`ak_payment_attempt_item_attempt_installment` is non-partial. Items that are not installment items have `contract_installment_id IS NULL`, and NULLs are
distinct in a unique index, so only installment items take part. One attempt never carries two items for the same installment: the checkout builds a
single `CheckoutItem` per installment (`InstallmentPaymentHandlers.cs:82`), and `ck_payment_attempt_item_target` allows exactly one target per item.

## Phase 2 — constraints (NOT VALID)

```sql
-- MIGRATION PHASE 2 (constraints, not yet validated)
ALTER TABLE installation_project ADD CONSTRAINT fk_installation_project_contract_owner FOREIGN KEY (contract_id, customer_user_id, survey_request_id) REFERENCES customer_contract (id, customer_user_id, survey_request_id) NOT VALID;
ALTER TABLE installation_project ADD CONSTRAINT fk_installation_project_survey_site FOREIGN KEY (survey_request_id, property_site_id) REFERENCES survey_request (id, property_site_id) NOT VALID;
ALTER TABLE customer_contract ADD CONSTRAINT fk_customer_contract_quotation_owner FOREIGN KEY (quotation_id, customer_user_id, survey_request_id) REFERENCES quotation (id, customer_user_id, survey_request_id) NOT VALID;
ALTER TABLE service_request ADD CONSTRAINT fk_service_request_project_owner FOREIGN KEY (project_id, customer_user_id, property_site_id) REFERENCES installation_project (id, customer_user_id, property_site_id) NOT VALID;
ALTER TABLE service_request ADD CONSTRAINT fk_service_request_suspected_asset_project FOREIGN KEY (suspected_asset_id, project_id) REFERENCES installed_asset (id, project_id) NOT VALID;
ALTER TABLE contract_signed_page ADD CONSTRAINT fk_contract_signed_page_set_contract FOREIGN KEY (signature_set_id, contract_id) REFERENCES contract_signature_set (id, contract_id) NOT VALID;
ALTER TABLE contract_collection_case ADD CONSTRAINT fk_contract_collection_case_installment_contract FOREIGN KEY (installment_id, contract_id) REFERENCES contract_installment (id, contract_id) NOT VALID;
ALTER TABLE contract_collection_case ADD CONSTRAINT fk_contract_collection_case_contract_owner FOREIGN KEY (contract_id, customer_user_id) REFERENCES customer_contract (id, customer_user_id) NOT VALID;
ALTER TABLE service_subscription ADD CONSTRAINT fk_service_subscription_contract_owner FOREIGN KEY (contract_id, customer_user_id) REFERENCES customer_contract (id, customer_user_id) NOT VALID;
ALTER TABLE service_subscription ADD CONSTRAINT fk_service_subscription_project_contract FOREIGN KEY (project_id, contract_id) REFERENCES installation_project (id, contract_id) NOT VALID;
ALTER TABLE cash_receipt_submission ADD CONSTRAINT fk_cash_receipt_submission_installment_contract FOREIGN KEY (contract_installment_id, contract_id) REFERENCES contract_installment (id, contract_id) NOT VALID;
ALTER TABLE cash_receipt_submission ADD CONSTRAINT fk_cash_receipt_submission_quotation_request FOREIGN KEY (service_quotation_id, service_request_id) REFERENCES service_quotation (id, request_id) NOT VALID;
ALTER TABLE installation_schedule_proposal ADD CONSTRAINT fk_installation_schedule_proposal_contract_owner FOREIGN KEY (contract_id, customer_user_id, survey_request_id) REFERENCES customer_contract (id, customer_user_id, survey_request_id) NOT VALID;
ALTER TABLE installation_schedule_proposal ADD CONSTRAINT fk_installation_schedule_proposal_survey_site FOREIGN KEY (survey_request_id, property_site_id) REFERENCES survey_request (id, property_site_id) NOT VALID;
ALTER TABLE installation_schedule_proposal ADD CONSTRAINT fk_installation_schedule_proposal_project_contract FOREIGN KEY (project_id, contract_id) REFERENCES installation_project (id, contract_id) NOT VALID;
ALTER TABLE installation_equipment_substitution ADD CONSTRAINT fk_installation_equipment_substitution_project_contract FOREIGN KEY (project_id, contract_id) REFERENCES installation_project (id, contract_id) NOT VALID;
ALTER TABLE installed_asset ADD CONSTRAINT fk_installed_asset_service_request_project FOREIGN KEY (service_request_id, project_id) REFERENCES service_request (id, project_id) NOT VALID;
ALTER TABLE payment_attempt ADD CONSTRAINT fk_payment_attempt_contract_owner FOREIGN KEY (contract_id, customer_user_id) REFERENCES customer_contract (id, customer_user_id) NOT VALID;
ALTER TABLE contract_installment ADD CONSTRAINT fk_contract_installment_current_attempt_item FOREIGN KEY (current_payment_attempt_id, id) REFERENCES payment_attempt_item (payment_attempt_id, contract_installment_id) DEFERRABLE INITIALLY DEFERRED NOT VALID;
ALTER TABLE contract_service_package ADD CONSTRAINT fk_contract_service_package_subscription_pair FOREIGN KEY (subscription_id, id) REFERENCES service_subscription (id, contract_service_package_id) DEFERRABLE INITIALLY DEFERRED NOT VALID;
ALTER TABLE service_subscription ADD CONSTRAINT fk_service_subscription_package_pair FOREIGN KEY (contract_service_package_id, id) REFERENCES contract_service_package (id, subscription_id) DEFERRABLE INITIALLY DEFERRED NOT VALID;
ALTER TABLE dispatch_request ADD CONSTRAINT fk_dispatch_request_survey_site FOREIGN KEY (survey_request_id, property_site_id) REFERENCES survey_request (id, property_site_id) NOT VALID;
ALTER TABLE technician_appointment ADD CONSTRAINT fk_technician_appointment_survey_site FOREIGN KEY (survey_request_id, property_site_id) REFERENCES survey_request (id, property_site_id) NOT VALID;
ALTER TABLE quotation ADD CONSTRAINT fk_quotation_survey_report FOREIGN KEY (survey_request_id, onsite_survey_report_id) REFERENCES onsite_survey_report (survey_request_id, id) NOT VALID;
ALTER TABLE onsite_survey_report ADD CONSTRAINT fk_onsite_survey_report_appointment_survey FOREIGN KEY (appointment_id, survey_request_id) REFERENCES technician_appointment (id, survey_request_id) NOT VALID;
ALTER TABLE installed_asset ADD CONSTRAINT fk_installed_asset_replaces_project FOREIGN KEY (replaces_asset_id, project_id) REFERENCES installed_asset (id, project_id) NOT VALID;
```

## Phase 3 — validation

```sql
-- MIGRATION PHASE 3 (validate existing rows; fails if any row violates, with nothing half-applied)
ALTER TABLE installation_project VALIDATE CONSTRAINT fk_installation_project_contract_owner;
ALTER TABLE installation_project VALIDATE CONSTRAINT fk_installation_project_survey_site;
ALTER TABLE customer_contract VALIDATE CONSTRAINT fk_customer_contract_quotation_owner;
ALTER TABLE service_request VALIDATE CONSTRAINT fk_service_request_project_owner;
ALTER TABLE service_request VALIDATE CONSTRAINT fk_service_request_suspected_asset_project;
ALTER TABLE contract_signed_page VALIDATE CONSTRAINT fk_contract_signed_page_set_contract;
ALTER TABLE contract_collection_case VALIDATE CONSTRAINT fk_contract_collection_case_installment_contract;
ALTER TABLE contract_collection_case VALIDATE CONSTRAINT fk_contract_collection_case_contract_owner;
ALTER TABLE service_subscription VALIDATE CONSTRAINT fk_service_subscription_contract_owner;
ALTER TABLE service_subscription VALIDATE CONSTRAINT fk_service_subscription_project_contract;
ALTER TABLE cash_receipt_submission VALIDATE CONSTRAINT fk_cash_receipt_submission_installment_contract;
ALTER TABLE cash_receipt_submission VALIDATE CONSTRAINT fk_cash_receipt_submission_quotation_request;
ALTER TABLE installation_schedule_proposal VALIDATE CONSTRAINT fk_installation_schedule_proposal_contract_owner;
ALTER TABLE installation_schedule_proposal VALIDATE CONSTRAINT fk_installation_schedule_proposal_survey_site;
ALTER TABLE installation_schedule_proposal VALIDATE CONSTRAINT fk_installation_schedule_proposal_project_contract;
ALTER TABLE installation_equipment_substitution VALIDATE CONSTRAINT fk_installation_equipment_substitution_project_contract;
ALTER TABLE installed_asset VALIDATE CONSTRAINT fk_installed_asset_service_request_project;
ALTER TABLE payment_attempt VALIDATE CONSTRAINT fk_payment_attempt_contract_owner;
ALTER TABLE contract_installment VALIDATE CONSTRAINT fk_contract_installment_current_attempt_item;
ALTER TABLE contract_service_package VALIDATE CONSTRAINT fk_contract_service_package_subscription_pair;
ALTER TABLE service_subscription VALIDATE CONSTRAINT fk_service_subscription_package_pair;
ALTER TABLE dispatch_request VALIDATE CONSTRAINT fk_dispatch_request_survey_site;
ALTER TABLE technician_appointment VALIDATE CONSTRAINT fk_technician_appointment_survey_site;
ALTER TABLE quotation VALIDATE CONSTRAINT fk_quotation_survey_report;
ALTER TABLE onsite_survey_report VALIDATE CONSTRAINT fk_onsite_survey_report_appointment_survey;
ALTER TABLE installed_asset VALIDATE CONSTRAINT fk_installed_asset_replaces_project;
```

## Rollback (Down)

```sql
-- ROLLBACK (reverse order; instant, no data change)
ALTER TABLE installed_asset DROP CONSTRAINT IF EXISTS fk_installed_asset_replaces_project;
ALTER TABLE onsite_survey_report DROP CONSTRAINT IF EXISTS fk_onsite_survey_report_appointment_survey;
ALTER TABLE quotation DROP CONSTRAINT IF EXISTS fk_quotation_survey_report;
ALTER TABLE technician_appointment DROP CONSTRAINT IF EXISTS fk_technician_appointment_survey_site;
ALTER TABLE dispatch_request DROP CONSTRAINT IF EXISTS fk_dispatch_request_survey_site;
ALTER TABLE service_subscription DROP CONSTRAINT IF EXISTS fk_service_subscription_package_pair;
ALTER TABLE contract_service_package DROP CONSTRAINT IF EXISTS fk_contract_service_package_subscription_pair;
ALTER TABLE contract_installment DROP CONSTRAINT IF EXISTS fk_contract_installment_current_attempt_item;
ALTER TABLE payment_attempt DROP CONSTRAINT IF EXISTS fk_payment_attempt_contract_owner;
ALTER TABLE installed_asset DROP CONSTRAINT IF EXISTS fk_installed_asset_service_request_project;
ALTER TABLE installation_equipment_substitution DROP CONSTRAINT IF EXISTS fk_installation_equipment_substitution_project_contract;
ALTER TABLE installation_schedule_proposal DROP CONSTRAINT IF EXISTS fk_installation_schedule_proposal_project_contract;
ALTER TABLE installation_schedule_proposal DROP CONSTRAINT IF EXISTS fk_installation_schedule_proposal_survey_site;
ALTER TABLE installation_schedule_proposal DROP CONSTRAINT IF EXISTS fk_installation_schedule_proposal_contract_owner;
ALTER TABLE cash_receipt_submission DROP CONSTRAINT IF EXISTS fk_cash_receipt_submission_quotation_request;
ALTER TABLE cash_receipt_submission DROP CONSTRAINT IF EXISTS fk_cash_receipt_submission_installment_contract;
ALTER TABLE service_subscription DROP CONSTRAINT IF EXISTS fk_service_subscription_project_contract;
ALTER TABLE service_subscription DROP CONSTRAINT IF EXISTS fk_service_subscription_contract_owner;
ALTER TABLE contract_collection_case DROP CONSTRAINT IF EXISTS fk_contract_collection_case_contract_owner;
ALTER TABLE contract_collection_case DROP CONSTRAINT IF EXISTS fk_contract_collection_case_installment_contract;
ALTER TABLE contract_signed_page DROP CONSTRAINT IF EXISTS fk_contract_signed_page_set_contract;
ALTER TABLE service_request DROP CONSTRAINT IF EXISTS fk_service_request_suspected_asset_project;
ALTER TABLE service_request DROP CONSTRAINT IF EXISTS fk_service_request_project_owner;
ALTER TABLE customer_contract DROP CONSTRAINT IF EXISTS fk_customer_contract_quotation_owner;
ALTER TABLE installation_project DROP CONSTRAINT IF EXISTS fk_installation_project_survey_site;
ALTER TABLE installation_project DROP CONSTRAINT IF EXISTS fk_installation_project_contract_owner;
DROP INDEX CONCURRENTLY IF EXISTS ak_contract_service_package_id_subscription;
DROP INDEX CONCURRENTLY IF EXISTS ak_service_subscription_id_package;
DROP INDEX CONCURRENTLY IF EXISTS ak_payment_attempt_item_attempt_installment;
DROP INDEX CONCURRENTLY IF EXISTS ak_technician_appointment_id_survey;
DROP INDEX CONCURRENTLY IF EXISTS ak_onsite_survey_report_survey_id;
DROP INDEX CONCURRENTLY IF EXISTS ak_service_request_id_project;
DROP INDEX CONCURRENTLY IF EXISTS ak_service_quotation_id_request;
DROP INDEX CONCURRENTLY IF EXISTS ak_contract_installment_id_contract;
DROP INDEX CONCURRENTLY IF EXISTS ak_contract_signature_set_id_contract;
DROP INDEX CONCURRENTLY IF EXISTS ak_installed_asset_id_project;
DROP INDEX CONCURRENTLY IF EXISTS ak_installation_project_id_contract;
DROP INDEX CONCURRENTLY IF EXISTS ak_installation_project_id_customer_property;
DROP INDEX CONCURRENTLY IF EXISTS ak_quotation_id_customer_survey;
DROP INDEX CONCURRENTLY IF EXISTS ak_survey_request_id_property_site;
DROP INDEX CONCURRENTLY IF EXISTS ak_customer_contract_id_customer;
DROP INDEX CONCURRENTLY IF EXISTS ak_customer_contract_id_customer_survey;
```

## Mapping H → finding → decision prerequisite

| H | Constraint | Closes | Prerequisite before VALIDATE |
|---|---|---|---|
| H1 | fk_installation_project_contract_owner | F-01 | Q01, Q02 = 0 |
| H2 | fk_installation_project_survey_site | F-01 | Q03 = 0 |
| H3 | fk_customer_contract_quotation_owner | F-01 | Q04, Q05 = 0 |
| H4 | fk_service_request_project_owner | F-01 | Q08, Q09 = 0 |
| H5 | fk_service_request_suspected_asset_project | F-02 | Q10 = 0 |
| H6 | fk_contract_signed_page_set_contract | F-02 | Q15 = 0 |
| H7 | fk_contract_collection_case_installment_contract | F-02 | Q13 = 0 |
| H8 | fk_contract_collection_case_contract_owner | F-01 | Q14 = 0 |
| H9 | fk_service_subscription_contract_owner | F-01 | Q23 = 0 |
| H10 | fk_service_subscription_project_contract | F-01 | Q23 = 0 |
| H11 | fk_cash_receipt_submission_installment_contract | F-02 | Q19 = 0 |
| H12 | fk_cash_receipt_submission_quotation_request | F-02 | Q19 = 0 |
| H13 | fk_installation_schedule_proposal_contract_owner | F-01 | Q27 = 0 |
| H14 | fk_installation_schedule_proposal_survey_site | F-01 | Q27 = 0 |
| H15 | fk_installation_schedule_proposal_project_contract | F-01 | Q27 = 0 |
| H16 | fk_installation_equipment_substitution_project_contract | F-02 | Q32 = 0 |
| H18 | fk_installed_asset_service_request_project | F-02 | Q11 = 0 |
| H19 | fk_payment_attempt_contract_owner | F-01 | Q16 = 0 |
| H20 | fk_contract_installment_current_attempt_item | F-03 | Q21 = 0 |
| H21a/b | fk_contract_service_package_subscription_pair / fk_service_subscription_package_pair | F-03 | Q24, Q25 = 0 |
| H22 | fk_dispatch_request_survey_site | F-01 | Q28 = 0 |
| H23 | fk_technician_appointment_survey_site | F-01 | Q29 = 0 |
| H24 | fk_quotation_survey_report | F-02 | Q07 = 0 |
| H25 | fk_onsite_survey_report_appointment_survey | F-02 | Q29 = 0 |
| H26 | fk_installed_asset_replaces_project | F-02 | Q12 = 0 |
