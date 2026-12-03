# 07 — Proposed database design (justified changes only)

**Audience:** the database owner and backend leads. **Status:** PROPOSAL — nothing here is implemented. Sections marked **CURRENT** describe the
schema at HEAD `23b54a7` / migration `20261130175622_InstallationMaterialUsageAndRequestKeys`; sections marked **PROPOSED** describe changes that need
owner approval.

The repository already uses the proposed technique:
- `payment_attempt_item(payment_attempt_id, contract_id) → payment_attempt(id, contract_id)` (raw-SQL composite FK plus unique index
  `ux_payment_attempt_id_contract`);
- `pre_survey(id, selected_simulation_id) → selected_simulation(pre_survey_id, simulation_id)` (EF alternate key).

A composite FK pins a copied column to the value of its parent. Because every parent column involved is immutable, no `ON UPDATE CASCADE` is needed.
Nullable composites use PostgreSQL's default `MATCH SIMPLE`, so a row whose optional reference is `NULL` is not checked.

> **Update 2026-12-03 (final pre-implementation review):** superseded where it conflicts with `10_INTEGRITY_HARDENING_DDL.md`, `11_LIVE_READ_ONLY_PREFLIGHT.md`, `12_FINAL_IMPLEMENTATION_PROPOSAL.md` and `13_LEGACY_CLEANUP_PLAN.md`. The H/K list below is superseded by document 10:
> - H17 removed;
> - H20 and H21 redefined;
> - K14–K16 added.

## 1. CURRENT — ownership chain and copies

```text
user_account ◄── customer.user_id (1:1)
                     ▲
property_site.customer_id ──► customer
        ▲
survey_request.property_site_id
        ▲                                   (every arrow below is a separate single-column FK;
quotation.survey_request_id                  nothing ties the copied values together)
quotation.customer_user_id ───────────────► user_account   (copy of the survey owner, 2 hops)
        ▲
customer_contract.quotation_id
customer_contract.survey_request_id ──────► survey_request (copy of quotation.survey_request_id)
customer_contract.customer_user_id ───────► user_account   (copy of quotation.customer_user_id)
        ▲  (1:1, ux_installation_project_contract)
installation_project.contract_id
installation_project.survey_request_id ───► survey_request (copy)
installation_project.customer_user_id ────► user_account   (copy)  ← authorization
installation_project.property_site_id ────► property_site  (copy)
        ▲
service_request.project_id
service_request.customer_user_id ─────────► user_account   (copy)  ← authorization
service_request.property_site_id ─────────► property_site  (copy)
service_request.suspected_asset_id ───────► installed_asset (any project)
```

## 2. PROPOSED — Scenario 1: integrity hardening (columns and APIs unchanged)

### 2.1 Parent unique keys (new unique constraints / indexes)

| Key | On | Needed by |
|---|---|---|
| K1 | `customer_contract (id, customer_user_id, survey_request_id)` | H1, H13 |
| K2 | `customer_contract (id, customer_user_id)` | H8, H9, H19 |
| K3 | `survey_request (id, property_site_id)` | H2, H14, H22, H23 |
| K4 | `quotation (id, customer_user_id, survey_request_id)` | H3 |
| K5 | `installation_project (id, customer_user_id, property_site_id)` | H4 |
| K6 | `installation_project (id, contract_id)` | H10, H15, H16 |
| K7 | `installation_project (id, customer_user_id)` | H17 |
| K8 | `installed_asset (id, project_id)` | H5, H26 |
| K9 | `contract_signature_set (id, contract_id)` | H6 |
| K10 | `contract_installment (id, contract_id)` | H7, H11 |
| K11 | `service_quotation (id, request_id)` | H12 |
| K12 | `service_request (id, project_id)` | H18 |
| K13 | `onsite_survey_report (survey_request_id, id)` | H24 |
| K14 | `technician_appointment (id, survey_request_id)` | H25 |

Each key is a superset of the primary key, so it is unique by construction. Creating it cannot fail on existing data; it costs one extra index per key.

### 2.2 Hardening constraints

| ID | Constraint (child columns → parent key) | Closes finding |
|---|---|---|
| H1 | `installation_project (contract_id, customer_user_id, survey_request_id)` → K1 | F-01 |
| H2 | `installation_project (survey_request_id, property_site_id)` → K3 | F-01 |
| H3 | `customer_contract (quotation_id, customer_user_id, survey_request_id)` → K4 | F-01 |
| H4 | `service_request (project_id, customer_user_id, property_site_id)` → K5 | F-01 |
| H5 | `service_request (suspected_asset_id, project_id)` → K8 | F-02 |
| H6 | `contract_signed_page (signature_set_id, contract_id)` → K9 | F-02 |
| H7 | `contract_collection_case (installment_id, contract_id)` → K10 | F-02 |
| H8 | `contract_collection_case (contract_id, customer_user_id)` → K2 | F-01 |
| H9 | `service_subscription (contract_id, customer_user_id)` → K2 | F-01 |
| H10 | `service_subscription (project_id, contract_id)` → K6 (nullable: MATCH SIMPLE) | F-01 |
| H11 | `cash_receipt_submission (contract_installment_id, contract_id)` → K10 (nullable) | F-02 |
| H12 | `cash_receipt_submission (service_quotation_id, service_request_id)` → K11 (nullable) | F-02 |
| H13 | `installation_schedule_proposal (contract_id, customer_user_id, survey_request_id)` → K1 | F-01 |
| H14 | `installation_schedule_proposal (survey_request_id, property_site_id)` → K3 | F-01 |
| H15 | `installation_schedule_proposal (project_id, contract_id)` → K6 (nullable) | F-01 |
| H16 | `installation_equipment_substitution (project_id, contract_id)` → K6 | F-02 |
| H17 | `iot_device_binding (project_id, customer_user_id)` → K7 | F-01 (the snapshot equals the immutable owner) |
| H18 | `installed_asset (service_request_id, project_id)` → K12 (nullable) | F-02 |
| H19 | `payment_attempt (contract_id, customer_user_id)` → K2 (nullable contract) | F-01 |
| H20 | `contract_installment.current_payment_attempt_id` → `payment_attempt(id)` + index | F-03 |
| H21 | `contract_service_package.subscription_id` → `service_subscription(id)` + index | F-03 |
| H22 | `dispatch_request (survey_request_id, property_site_id)` → K3 | F-01 |
| H23 | `technician_appointment (survey_request_id, property_site_id)` → K3 | F-01 |
| H24 | `quotation (survey_request_id, onsite_survey_report_id)` → K13 | F-02 |
| H25 | `onsite_survey_report (appointment_id, survey_request_id)` → K14 | F-02 |
| H26 | `installed_asset (replaces_asset_id, project_id)` → K8 (nullable) | F-02 |
| T1 (optional trigger) | `quotation.customer_user_id` / `dispatch_request.customer_user_id` = owner of the survey's property (2 hops) | F-01 |

**Not covered by a composite FK** (2 hops), monitored by queries instead:
- `payment_attempt_item` installment vs payer (Q17);
- `disaster_claim` subscription vs request contract (Q26).

**Delivery pattern:**
1. Run Q01–Q34 read-only on each live database; every query must return 0 rows, otherwise repair the data first.
2. Create the keys K1–K14 with `CREATE UNIQUE INDEX CONCURRENTLY` (outside the EF transaction), then `ALTER TABLE … ADD CONSTRAINT … UNIQUE USING INDEX`.
3. Add H-constraints as `NOT VALID`, then `VALIDATE CONSTRAINT`. Validation scans without blocking writes.

Mapping options:
- **EF alternate keys + composite `HasForeignKey`**: the model knows them, and `has-pending-model-changes` covers them.
- **Raw SQL like the existing composite**: invisible to EF.

Recommendation: EF mapping where it is an aggregate relationship already modelled (H1–H4, H9, H10), raw SQL for the rest.

**After S1 (calculated):** FKs 332 → **358** (+26), FKs to `user_account` **128** (unchanged: the composites reference business tables), tables **118**,
+14 unique indexes.

Optional, not counted: each composite H subsumes the single-column FKs on its own columns. For example H1 implies the existence checks of
`installation_project.contract_id`, `.customer_user_id` and `.survey_request_id`. Those single FKs may be dropped later. They are kept in S1 because EF
navigations and existing constraint names use them.

### 2.3 Diagram after S1 (same columns, values now tied together)

```text
customer_contract ──K1(id, customer_user_id, survey_request_id)──┐
        ▲ H3 (quotation_id, customer_user_id, survey_request_id) → quotation K4
        │
installation_project (contract_id, customer_user_id, survey_request_id) ──H1──► K1
installation_project (survey_request_id, property_site_id) ──────────────H2──► survey_request K3
        ▲ K5(id, customer_user_id, property_site_id)
service_request (project_id, customer_user_id, property_site_id) ───────H4──► K5
service_request (suspected_asset_id, project_id) ───────────────────────H5──► installed_asset K8
```

## 3. PROPOSED — legacy cleanup L1 (separate approval)

Drop the 10 legacy tables and 9 legacy columns listed in F-04:

| Before | After |
|---|---|
| 118 tables / 332 FKs / 128 FKs to `user_account` | 108 tables / 304 FKs / 117 FKs to `user_account` |

Preconditions:
1. Q44 on every live database; export any rows.
2. A verified backup.
3. Confirm no deployed API build reads these objects. The EF model has not mapped them since `20261016161547`; the older build observed on the shared
   database is from 2026-11-17.

## 4. PROPOSED — targeted normalization (Scenario 2 additions)

| Change | Before | After | Replacement read path |
|---|---|---|---|
| N1 | `contract_collection_case.contract_id` FK | dropped | `installment_id → contract_installment.contract_id` |
| N2 | `contract_collection_case.customer_user_id` FK | dropped | `… → customer_contract.customer_user_id` |
| N3 | `contract_signed_page.contract_id` FK | dropped | `signature_set_id → contract_signature_set.contract_id` |
| N4 | `installation_equipment_substitution.contract_id` FK | dropped | `project_id → installation_project.contract_id` |
| N5 | `installation_equipment_substitution.quotation_id` FK | dropped | `… → customer_contract.quotation_id` |
| N6 | `installation_schedule_proposal.project_id` FK | dropped | `contract_id → installation_project` (1:1) |
| N7 | `contract_service_package.subscription_id` (no FK) | dropped | `service_subscription.contract_service_package_id` (unique FK) |
| N8 | `user_account.avatar_file_id` (no FK) | dropped (or FK when used) | — |

The API fields `contractId`, `customerUserId`, `quotationId` and `projectId` stay in the DTOs, computed from the join. H6, H7, H8, H15, H16 and H21 become
unnecessary.

**After S2 (calculated):** L1 + N1–N8 + the 20 remaining hardening constraints. FKs 332 − 28 − 6 + 20 = **318**; FKs to `user_account` 128 − 11 − 1 =
**116**; tables **108**.

## 5. PROPOSED — comprehensive refactoring (Scenario 3, NOT recommended)

S2 plus:

| Change | Detail |
|---|---|
| R1 | Drop 12 intentionally denormalized FK columns: `installation_project.customer_user_id`, `.property_site_id`; `service_request.customer_user_id`, `.property_site_id`; `service_subscription.customer_user_id`; `installation_schedule_proposal.customer_user_id`, `.property_site_id`; `dispatch_request.customer_user_id`, `.property_site_id`; `technician_appointment.property_site_id`; `cash_receipt_submission.contract_id`, `.service_request_id` |
| R2 | Re-point the 11 live technician FKs from `user_account` to `technician_profile(user_id)` |

H2, H4, H9, H11, H12, H14, H17, H22 and H23 become unnecessary (H17 because the project no longer stores the owner, so the IoT snapshot can no longer be pinned); H1 and H13 shrink to `(contract_id, survey_request_id)`.

**After S3 (calculated):** FKs 318 − 12 − 9 = **297**; FKs to `user_account` 116 − 5 − 11 = **100**; tables **108**.

Why S3 is not recommended:
- Every customer authorization query becomes a 1–3-table join.
- About 150 code references and several API DTOs change.
- The rolling-deploy compatibility window with the older API breaks for these columns.
- It gains no correctness beyond S1.

## 6. What stays exactly as it is

- **All 75 audit-actor FKs and all notification-recipient, identity, role, token and KB-ownership FKs.**
- **Historical and version links:**
  - `customer_contract.quotation_id` (the signed version);
  - `quotation.onsite_survey_report_id` (pricing basis);
  - `iot_device_binding.customer_user_id` (documented snapshot);
  - legacy `customer_contract.sales_user_id`, `quotation.sales_user_id`, `installation_equipment_substitution.customer_user_id`;
  - every self-reference (`previous_*`, `replaces_*`, `supersedes_*`, `renews_*`, `origin_request_id`, `duplicate_of_request_id`,
    `warranty_source_request_id`).
- **Existing integrity machinery:**
  - the composite `payment_attempt_item → payment_attempt (id, contract_id)`;
  - the exclusion constraints on technician appointments, installation assignments and service subscriptions (the fourth, on the legacy
    `installation_shift_assignment`, goes with L1);
  - the payment-plan triggers.
- **`installation_project.contract_id` (1:1)** and its unique index.
- **`service_subscription.project_id`** (`NULL` = not active).
