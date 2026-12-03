# 05 — Normalization and integrity findings

**Audience:** the database owner and backend leads. **Baseline:**
- **Code:** branch `feat/sales-payment-confirmation`, HEAD `23b54a7` (clean working tree before this audit), latest migration
  `20261130175622_InstallationMaterialUsageAndRequestKeys`.
- **Schema:** physical facts come from a disposable PostgreSQL 17 (`pgvector/pgvector:pg17`) migrated with `dotnet ef database update`. No shared or
  production database was touched.

**Evidence status legend:**
- `CONFIRMED`: shown by catalog, code and/or reproduction.
- `INCONCLUSIVE`: evidence points both ways.
- `UNVERIFIED`: not checked.

**Severity** combines consequence and likelihood.

> **Update 2026-12-03 (final pre-implementation review):** superseded where it conflicts with `10_INTEGRITY_HARDENING_DDL.md`, `11_LIVE_READ_ONLY_PREFLIGHT.md`, `12_FINAL_IMPLEMENTATION_PROPOSAL.md` and `13_LEGACY_CLEANUP_PLAN.md`. Corrections:
> - F-04: the cleanup draft exists at `guides/sql/business-rules-cleanup-draft.sql`.
> - F-07: `avatar_file_id` is still mapped by EF, so it is not removable by SQL alone.

## Reproduction

A temporary xUnit probe (created, run once, then deleted; the working tree is unchanged) built two real installations with the production handlers on a
disposable database:
- a legacy paid contract with a handed-over project, assets and an after-sales fault request;
- a 30/70 contract with paper signatures, cash installments, a provisioned per-panel package (subscription + 10 coverage allocations) and an
  installation schedule.

It then ran every query of `08_READ_ONLY_VERIFICATION_QUERIES.md`:
- **On the consistent data:** all integrity queries Q01–Q34 returned **0 rows** (after correcting Q17; see the note in 08).

Each probe below wrote one deliberately inconsistent value inside its own savepoint and was rolled back.

| Probe | Write | PostgreSQL | Detected by |
|---|---|---|---|
| P01 | `installation_project.customer_user_id` := another customer | **accepted** | Q01 (1 row) |
| P02 | `installation_project.survey_request_id` := another survey | **accepted** | Q02 |
| P03 | `installation_project.property_site_id` := another site | **accepted** | Q03 |
| P04 | `customer_contract.survey_request_id` := another survey | **accepted** | Q04 |
| P05 | `customer_contract.customer_user_id` := another customer | **accepted** | Q05 |
| P06 | `quotation.customer_user_id` := another customer | **accepted** | Q06 |
| P07 | `service_request.customer_user_id` := another customer | **accepted** | Q08 |
| P08 | `service_request.suspected_asset_id` := asset of another project | **accepted** | Q10 |
| P09 | `contract_signed_page.contract_id` := another contract | **accepted** (3 rows) | Q15 |
| P10 | legacy `payment_attempt.customer_user_id` := another customer | **accepted** | Q16 |
| P11 | `service_subscription.customer_user_id` := another customer | **accepted** | Q23 |
| P12 | `service_subscription.project_id` := another project | **accepted** | Q23 |
| P13 | `contract_installment.current_payment_attempt_id` := random UUID | **accepted** | Q21 |
| P14 | `contract_service_package.subscription_id` := random UUID | **accepted** | Q24 |
| P15 | `installation_project.responsible_technician_user_id` := a customer | **accepted** | Q33 |
| P16 | `user_account.avatar_file_id` := random UUID | **accepted** | Q34 |
| P17 | `installation_project.contract_id` := another contract | **rejected** `23505 ux_installation_project_contract` | — |
| P18 | `installed_asset.project_id` := another project | **accepted** | Q10 |
| P19 | installment `payment_attempt.customer_user_id` := another customer | **accepted** | Q17 (2 rows) |
| P20 | `installation_schedule_proposal.customer_user_id` := another customer | **accepted** | Q27 |

The fixture contained no `contract_collection_case`, `cash_receipt_submission`, `iot_device_binding` or `dispatch_request` rows. For those tables the
absence of a constraint is confirmed from the catalog (no FK, check or trigger relates the columns), not by a probe.

**Application paths.** Every write path of the copied columns was read:
- `InstallationHandlers.cs:140`, `ServiceCustomerHandlers.cs:94,462,591`, `ContractHandlers.cs:96,389-390`, `QuotationTechnicianCart.cs:282-284`,
  `QuotationHandlers.cs:108-109,287-292`, `ServicePackageHandlers.cs:354`, `PanelCoverage.cs:165`, `InstallationScheduleHandlers.cs:217`,
  `PaymentPlanLedger.cs:268`, `PaperSignatureHandlers.cs:112`, `IotBindingHandlers.cs:56`, `DispatchService.cs:903-905`.
- **Each copies the value from the parent loaded in the same transaction.** No handler reassigns a copied ownership column or its source: there is no
  write path for `property_site.customer_id` after creation, `survey_request.property_site_id`, or the customer/survey of a contract or quotation.
- **The only late binds** (`payment_attempt.contract_id`, `service_subscription.project_id`, `installation_schedule_proposal.project_id`) are set
  once, when the parent first exists.

**No application defect producing inconsistent data was found.** Every finding below is a *database-level* gap or design debt.

---

## F-01 — Denormalized ownership and location are not enforced by the database (HIGH)

- **Evidence status:** `CONFIRMED` (catalog + P01–P07, P10–P12, P19, P20).
- **Entities:**
  - `installation_project` (`customer_user_id`, `survey_request_id`, `property_site_id`)
  - `customer_contract` (`customer_user_id`, `survey_request_id`)
  - `quotation` (`customer_user_id`)
  - `service_request` (`customer_user_id`, `property_site_id`)
  - `service_subscription` (`customer_user_id`, `project_id`)
  - `installation_schedule_proposal` (`customer_user_id`, `survey_request_id`, `property_site_id`, `project_id`)
  - `payment_attempt.customer_user_id`
  - `dispatch_request` / `technician_appointment` / `onsite_survey_report` location and survey copies
- **Why it matters:** these copies **are** the authorization data. For example:
  - `InstallationHandlers.cs:828,837`, `IotTelemetryHandlers.cs:139` and `ServiceCustomerHandlers.cs:33,648` decide what a customer can see by the
    copied `customer_user_id`.
  - A single bad row, from a manual SQL fix, a data repair script or a future handler bug, would show one customer's installation, after-sales request
    or package to another customer.
  - Nothing in PostgreSQL would stop it.
- **Normal form:** the copies are transitive dependencies (e.g. `service_request.project_id → customer_user_id`), i.e. intentional 3NF denormalization.
  `installation_project` itself is in BCNF because `contract_id` is a candidate key (unique).
- **Likelihood:** low today (all write paths are correct). **Consequence:** data exposure across customers.
- **Alternatives:**
  - **A — Keep as is:** relies on code review alone.
  - **B — Integrity hardening (recommended):** composite FKs that pin each copy to its parent, as already done for
    `payment_attempt_item(payment_attempt_id, contract_id) → payment_attempt(id, contract_id)`. This is hardenings H1–H4, H9, H10, H13, H14, H19 and
    H22–H25 (see 07). Columns and APIs do not change, and the parents' values are immutable, so no `ON UPDATE CASCADE` is needed.
  - **C — Normalize away the copies:** every customer query becomes a join; ~150 references and several DTOs change; no extra correctness over B.
  - **D — Restructure ownership** (e.g. an ownership table): not justified.
- **Not enforceable by a composite FK:** `quotation.customer_user_id` and `dispatch_request.customer_user_id` against the survey owner (2 hops through
  `property_site → customer`). Options: a `BEFORE INSERT` trigger (T1), or keep application-level and monitor with Q06/Q28.

## F-02 — Cross-record references are not constrained to the same parent (MEDIUM)

- **Evidence status:** `CONFIRMED` (P08, P09, P18; catalog for the rest).
- **Cases and existing application guard:**

  | Reference | Must stay within | Application guard |
  |---|---|---|
  | `service_request.suspected_asset_id` | the request's project | `ServiceCustomerHandlers.cs:67-68` |
  | `installed_asset.service_request_id` / `replaces_asset_id` | the asset's project | replacement handler |
  | `contract_signed_page.contract_id` | the signature set's contract | `PaperSignatureHandlers.cs:112` |
  | `contract_collection_case.installment_id` | `contract_id` | `PaymentPlanLedger.cs:268` |
  | `cash_receipt_submission` installment / service quotation | its contract / request | `PaymentService.cs:862-865` (`ContextMismatch`) |
  | `quotation.onsite_survey_report_id` | the quotation's survey | — (Q07) |
  | `onsite_survey_report.appointment_id` | the same survey | — (Q29) |
  | `disaster_claim.subscription_id` | the contract of the request's project | — (2 hops, Q26) |
  | `payment_attempt_item` installment | payer = contract customer | — (2 hops, Q17) |

- **Consequence:**
  - A wrong-project asset in a warranty claim.
  - A receipt that settles an installment of another contract (the settlement trigger checks amount and attempt, not ownership).
- **Alternatives:**
  - **B:** composite FKs H5–H8, H11, H12, H18, H24–H26 (07).
  - **C:** drop the copied side where it is pure duplication (`contract_signed_page.contract_id`, `contract_collection_case.contract_id`; see F-05).
  - **2-hop cases:** trigger or monitoring.

## F-03 — Payment and package pointers without a physical FK (MEDIUM)

- **Evidence status:** `CONFIRMED`.
- **`contract_installment.current_payment_attempt_id`:**
  - No FK, no trigger. P13 accepted a random UUID; nothing prevents it pointing at an attempt of another contract (Q21).
  - `settled_payment_attempt_id` is **safe**: the deferred constraint trigger `trg_contract_installment_settled`
    (`20261118202100_PaymentPlan3070PaperSignatureCollection.cs:65`) requires a PAID attempt with exactly one item for that installment.
- **`contract_service_package.subscription_id`:**
  - A back-pointer with no FK (P14 accepted a random UUID).
  - It duplicates the authoritative link `service_subscription.contract_service_package_id` (FK + unique index): **two sources of truth** (Q25).
  - The check `ck_contract_service_package_provisioned` ties it to the status.
- **`contract_service_package.quotation_id` / `package_id`:**
  - Snapshot copies of `quotation_service_package` with no FK. They are consistent today (Q24 = 0) and intentionally frozen at agreement time.
  - `package_id` is the catalog package identity.
- **Likely reason the FKs are missing:** each would close a reference cycle (`payment_attempt ↔ contract_installment`, `service_subscription ↔
  contract_service_package`). Cycles with a nullable side are supported by PostgreSQL and EF Core (two-phase save), so this is not a hard blocker.
- **Alternatives:**
  - **B:** add FK H20 (current attempt) and H21 (back-pointer), each with an index.
  - **C (preferred for the back-pointer):** drop `contract_service_package.subscription_id` and derive it through
    `service_subscription.contract_service_package_id`. This changes the `ck_contract_service_package_provisioned` check and the reconciliation code.
  - **A** for `quotation_id` / `package_id` (snapshot), monitored by Q24.

## F-04 — Retained legacy schema outside the EF model (MEDIUM, maintenance)

- **Evidence status:** `CONFIRMED` (catalog diff against `AppDbContextModelSnapshot.cs`; zero non-migration code references).
- **Scope:**
  - **10 physical tables:** `installation_milestone`, `installation_milestone_evidence`, `installation_shift`, `installation_shift_assignment`,
    `installation_team_member`, `service_area`, `solar_simulation`, `technician_schedule_recalculation`, `technician_service_area`,
    `technician_travel_estimate`.
  - **9 physical columns on live tables:** `installation_project.service_area_id`, `technician_appointment.service_area_id`, `product.image_url`,
    `property_site.district_code` / `ward_code`, `technician_profile.base_label` / `base_latitude` / `base_longitude` / `earliest_base_departure`.
  - **Together they carry 28 FKs** (11 to `user_account`).
- **Intent:**
  - Documented: `InstallationConfigurations.cs:50` and `SchedulingConfigurations.cs:82` say "stays in the database (nullable, unused) until the cleanup
    draft".
  - `guides/database-migration-business-rules-redesign.md` §5 and §8 refer to a cleanup draft listing "8 tables, 5 columns". **That draft is not in the
    repository**, and today's legacy set is larger (10 tables, 9 columns).
- **Effects:**
  - It inflates every ERD and FK count: 28 of 332 FKs, 10 of 118 tables.
  - It keeps `RESTRICT` FKs into live tables (`user_account`, `installation_project`, `technician_appointment`, `pre_survey`, `product`).
  - `has-pending-model-changes` cannot see it.
- **Live data:** `UNVERIFIED`. Q44 must be run read-only on each live database before deciding.
- **Alternatives:**
  - **A:** keep and document.
  - **L1 (recommended, separate approval):** export or archive the rows found by Q44, then one migration that drops the 10 tables and 9 columns. `Down`
    can only re-create them empty, which is an explicit rollback limitation.

## F-05 — Six FK columns that only repeat a parent's fact (LOW–MEDIUM)

- **Evidence status:** `CONFIRMED` (derivation and immutability); removal impact assessed in 06.

| FK column | Derivable through | Read/API use |
|---|---|---|
| `contract_collection_case.contract_id` | `installment_id → contract_installment.contract_id` | `ContractUnitOfWork.PaymentPlan.cs:59`, `FinanceOverviewQueries.cs:47`, `CollectionCaseView.contractId` |
| `contract_collection_case.customer_user_id` | `contract_id → customer_contract.customer_user_id` | staff filter `ContractUnitOfWork.PaymentPlan.cs:70`, `CollectionCaseView.customerUserId` |
| `contract_signed_page.contract_id` | `signature_set_id → contract_signature_set.contract_id` | `ContractUnitOfWork.PaymentPlan.cs:40` filter |
| `installation_equipment_substitution.contract_id` | `project_id → installation_project.contract_id` (1:1) | none beyond the entity |
| `installation_equipment_substitution.quotation_id` | `project → contract → customer_contract.quotation_id` (immutable) | `SubstitutionRecordView.quotationId` (staff) |
| `installation_schedule_proposal.project_id` | `contract_id → installation_project` (1:1) | `InstallationScheduleView.projectId` (customer API, used by FE) |

**Examined but kept** (they are load-bearing):
- `installation_project.survey_request_id` and `installation_schedule_proposal.survey_request_id` anchor the property check (H2/H14).
- `service_subscription.project_id`: `NULL` means "not active" (`ServiceCustomerHandlers.cs:450`).
- `customer_contract.survey_request_id` is joined by ~24 queries.

**Alternatives:**
- **B:** harden H6, H7, H8, H15, H16 and keep the columns. Zero API change.
- **C:** drop the six columns (−6 FKs, −1 to `user_account`). This needs:
  - query and view rewrites;
  - DTO fields kept by computing them, so FE compatibility is preserved;
  - an expand/contract deployment, because the live older API still writes the columns (see 06).

## F-06 — "Technician" columns target `user_account`, not `technician_profile` (LOW–MEDIUM)

- **Evidence status:** `CONFIRMED` (catalog + P15).
- **The inconsistency:**
  - 11 live columns reference `user_account`: `installation_project.responsible_technician_user_id`, `installation_schedule_proposal`,
    `installation_slot_offer`, `onsite_survey_report`, `service_visit`, `technician_appointment` (assigned / reserved), `dispatch_proposal`,
    `cross_zone_authorization`, `technician_schedule_conflict`, `technician_unavailable_period`.
  - `installation_assignment`, `technician_working_period` and `technician_zone_membership` reference `technician_profile(user_id)`.
- **Mitigation today:** eligibility is validated by the scheduling/installation handlers before any write.
- **Alternatives:**
  - **A:** keep.
  - **B/C:** re-point the 11 FKs to `technician_profile(user_id)`. Same column and type, no API change; it requires every referenced user to have a
    profile (Q33 = 0 in the fixture; run Q33 live first).

## F-07 — `user_account.avatar_file_id` is unused and unconstrained (LOW)

- **Evidence status:** `CONFIRMED`. The only references are the entity and its configuration (`UserAccountConfiguration.cs:64`). There is no FK, and
  P16 accepted a random UUID.
- **Alternatives:**
  - **A:** keep for a planned feature, and add the FK when it is used.
  - **C:** drop the column (no FK count change).

## F-08 — Actor and identifier columns without an FK, with mixed intent (LOW)

- **Evidence status:** `INCONCLUSIVE` (intent).
- **Intentional:**
  - `contract_access_audit` (append-only read audit; "rows are never updated or deleted").
  - `after_sales_event.subject_id` (polymorphic subject with `subject_type`).
  - `selected_simulation.simulation_id`: the summary "survives cache expiry", and expired `solar_simulation` rows are deleted.
  - `technician_schedule_conflict.affected_id` / `overrun_id` (polymorphic).
- **Undocumented:**
  - `dispatch_event.actor_user_id`;
  - `technician_appointment_event.actor_user_id`, `previous_technician_user_id`, `new_technician_user_id`, `survey_request_id`;
  - `technician_unavailable_period.created_by_user_id`;
  - `user_role.assigned_by`;
  - `rag_usage_daily.user_id`.

  Every other event table *does* reference its actor (e.g. `contract_event`, `installation_event`, `quotation_event`).
- **Alternatives:**
  - **A:** document the intent.
  - **B:** add the actor FKs after Q45 returns 0 live.

## F-09 — JSON arrays of file ids (INFO, 1NF note)

`installation_acceptance.evidence_file_ids` and `contract_collection_activity.evidence_file_ids` store JSON arrays of verified file ids:
- Referential integrity is application-only (the files are verified when attached).
- The arrays are immutable evidence lists read as a whole, so this is a deliberate trade-off. **Keep (A).**

## F-10 — `user_account` concentration (INFO, not a defect)

128 of 332 FKs reference `user_account`, from 82 tables:
- **75** record an actor;
- **15** a responsibility;
- **17** ownership, identity or recipient;
- **13** belong to legacy tables or legacy semantics.

A single identity table for every role is the intended design of this modular monolith: roles live in `user_role`, and `customer` / `technician_profile`
are 1:1 extensions. The count reflects auditability, not coupling. Only 12 are removable (11 legacy + 1 candidate); see 04.

---

## Summary

| ID | Finding | Severity | Status | Confirmed DB-level defect |
|---|---|---|---|---|
| F-01 | Ownership/location copies not enforced | HIGH | CONFIRMED | yes |
| F-02 | Cross-record references not pinned to the same parent | MEDIUM | CONFIRMED | yes |
| F-03 | Payment / package pointers without FK; duplicated back-pointer | MEDIUM | CONFIRMED | yes |
| F-04 | Retained legacy schema outside the EF model | MEDIUM | CONFIRMED (live data UNVERIFIED) | yes |
| F-05 | Six FK columns repeating a parent fact | LOW–MEDIUM | CONFIRMED | design debt |
| F-06 | Technician FKs target `user_account` | LOW–MEDIUM | CONFIRMED | design inconsistency |
| F-07 | Unused `avatar_file_id` | LOW | CONFIRMED | yes (dead column) |
| F-08 | FK-less actor columns, mixed intent | LOW | INCONCLUSIVE | — |
| F-09 | JSON file-id arrays | INFO | CONFIRMED | no (intentional) |
| F-10 | `user_account` concentration | INFO | CONFIRMED | no |

- **Confirmed database design defects: 5** (F-01, F-02, F-03, F-04, F-07).
- **Confirmed application defects: 0.**
- **Confirmed redundant FKs: 0.**
- **Removal candidates:** 6 (F-05) plus 28 legacy FKs (F-04) that need a live data check.

**Verification limitations:**
- No live database was queried.
- No fixture rows existed for collection cases, cash receipts, IoT bindings or dispatch requests (the catalog evidence stands).
- Read-dependency counts come from source search, not runtime tracing.
- No performance measurement was taken.
