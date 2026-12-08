# 18 — Phase 3 & 4: Redundant FK reduction and technician FK normalization

> **Superseded in part by report 20 (2026-12-04).**
> - Production already has DatabaseIntegrityHardening and LegacySchemaCleanup (verified read-only), so the deployment prerequisites in §7 are stale.
> - The 28 pre-existing test failures are resolved.
> - The manifest `18c` is replaced by `20a` (physical constraints only) and `20b` (logical-only relationships).
> - Two additive migrations extend the normalization.


**For:** the project owner, deciding whether to approve these two migrations. **Date:** 2026-12-04.
**Baseline:** branch `feat/domain-fk-normalization`, HEAD `406624e` (LegacySchemaCleanup). All changes are uncommitted in the working tree.
Nothing was applied to production, committed, pushed or deployed.

**Final status: PARTIAL.**
- Every change judged safe is implemented, tested and rehearsed on a copy of production data, with zero business regression found.
- Some candidates were deliberately kept or blocked, so the owner's estimates are not fully reached:
  - 5 of the 46 redundant-FK candidates are kept;
  - 3 of the 11 technician FKs are blocked, because retargeting them would change existing behaviour or existing tests.

## 1. Results versus the estimated targets

Measured on the restored production copy (backup of 2026-12-04, migrated to head in an isolated local container). Table counts exclude
`__EFMigrationsHistory`.

| Metric | Owner estimate | Before (verified) | After (verified) |
|---|---|---|---|
| Application tables | 110 | 110 | 110 (unchanged) |
| Foreign keys | 334 → ~293 | 334 | **293** |
| FKs referencing `user_account` | 117 → ~100 | 117 | **103** |
| FKs referencing `technician_profile` | — | 3 | 11 |
| Indexes | must not drop | 527 | 527 |
| Unvalidated constraints | 0 | 0 | 0 |

- **FK count:** the estimate of 293 is met. The count of 46 candidates differs from doc 12's 44 because two extra candidates come from the older composite `fk_payment_attempt_item_attempt_contract`; 41 were removed.
- **`user_account` count:** the estimate of ~100 is **not** met. 103 = 117 − 6 removed redundant FKs − 8 retargets. The 3 blocked technician FKs remain on `user_account`.
- **Empty database migrated to head:** 108 tables, 330 → 289 FKs, 117 → 103 to `user_account`. The two RAG tables, which exist only in production, explain the difference.

## 2. How it works (no drift, nothing recreated)

- **The 41 removed constraints stay in the EF model.** Each keeps its relationship and delete behaviour, marked with the annotation
  `SmartSolar:NoDatabaseConstraint` whose value is the covering constraint, applied by `ForeignKeyNormalizationCatalog.ApplyDatabaseConstraintPolicy`.
  - EF insert, delete and fix-up ordering is therefore unchanged.
  - SQLite test databases keep every FK.
- **`SmartSolarNpgsqlMigrationsSqlGenerator`** is registered in `AppDbContext.OnConfiguring` for Npgsql only. It never emits ADD or DROP for an
  annotated FK, so future migrations and create scripts cannot recreate the removed constraints.
- **Model drift:** `has-pending-model-changes` reports none, and a probe `migrations add` produced an empty migration.
- **The 8 retargets** change the EF principal from `HasOne<UserAccount>()` to `HasOne<TechnicianProfile>()`. `technician_profile.user_id` is the profile's primary key, so no alternate key is needed. Constraint names are unchanged.

## 3. FK reduction decision matrix (Phase 3)

Every REMOVED row was proven by the Database Architect and re-verified by the Independent Reviewer:
- **Coverage:** the listed chain ends at an FK that is kept and references the original target.
- **Every chain constraint** is validated and NOT DEFERRABLE, with no CASCADE or SET NULL.
- **No MATCH SIMPLE bypass:** the other columns are NOT NULL, or tied to the column by `ck_cash_receipt_submission_context`.
- **Orphan probes:** after removal, 46 of 46 orphan probes were still rejected with 23503, and 587 before/after probes gave identical results.
- **Production copy:** 0 orphans and 0 composite violations.

The migration's guard re-checks every chain before dropping anything.

**ON DELETE.** The removed FKs were `RESTRICT`, while the covering composites are `NO ACTION`.
- They differ only inside a single statement that deletes or re-keys a parent and restores it within that same statement.
- The application issues only single-row EF deletes, the only parent delete being `InstallationAssetCorrectionHandlers.cs:254`, and no bulk delete on these parents. So the results are identical.

**Error names.** An orphan error now names the covering composite. No code maps 23503 or FK names: only 23505 and 23P01 are classified, and FK violations remain a generic 500.

| # | Single-column FK | Column | Decision | Enforced after removal by (chain) | Prod rows / orphans |
|---|---|---|---|---|---|
| 1 | `fk_cash_receipt_submission_contract` | cash_receipt_submission.contract_id | **REMOVED** | fk_cash_receipt_submission_installment_contract -> fk_contract_installment_contract | 3 / 0 |
| 2 | `fk_cash_receipt_submission_installment` | cash_receipt_submission.contract_installment_id | **REMOVED** | fk_cash_receipt_submission_installment_contract | 3 / 0 |
| 3 | `fk_cash_receipt_submission_service_quotation` | cash_receipt_submission.service_quotation_id | **REMOVED** | fk_cash_receipt_submission_quotation_request | 4 / 0 |
| 4 | `fk_cash_receipt_submission_service_request` | cash_receipt_submission.service_request_id | **REMOVED** | fk_cash_receipt_submission_quotation_request -> fk_service_quotation_request | 4 / 0 |
| 5 | `fk_contract_collection_case_contract` | contract_collection_case.contract_id | **REMOVED** | fk_contract_collection_case_contract_owner | 1 / 0 |
| 6 | `fk_contract_collection_case_customer` | contract_collection_case.customer_user_id | **REMOVED** | fk_contract_collection_case_contract_owner -> fk_customer_contract_quotation_owner -> FK_quotation_user_account_customer_user_id | 1 / 0 |
| 7 | `fk_contract_collection_case_installment` | contract_collection_case.installment_id | **REMOVED** | fk_contract_collection_case_installment_contract | 1 / 0 |
| 8 | `fk_contract_signed_page_contract` | contract_signed_page.contract_id | **REMOVED** | fk_contract_signed_page_set_contract -> fk_contract_signature_set_contract | 18 / 0 |
| 9 | `fk_contract_signed_page_set` | contract_signed_page.signature_set_id | **REMOVED** | fk_contract_signed_page_set_contract | 18 / 0 |
| 10 | `FK_customer_contract_quotation_quotation_id` | customer_contract.quotation_id | **REMOVED** | fk_customer_contract_quotation_owner | 26 / 0 |
| 11 | `FK_customer_contract_survey_request_survey_request_id` | customer_contract.survey_request_id | **REMOVED** | fk_customer_contract_quotation_owner -> fk_quotation_survey_report -> fk_onsite_survey_report_appointment_survey -> fk_technician_appointment_survey_site | 26 / 0 |
| 12 | `FK_customer_contract_user_account_customer_user_id` | customer_contract.customer_user_id | **REMOVED** | fk_customer_contract_quotation_owner -> FK_quotation_user_account_customer_user_id | 26 / 0 |
| 13 | `FK_dispatch_request_property_site_property_site_id` | dispatch_request.property_site_id | **REMOVED** | fk_dispatch_request_survey_site -> fk_survey_request_property_site | 6 / 0 |
| 14 | `FK_dispatch_request_survey_request_survey_request_id` | dispatch_request.survey_request_id | **REMOVED** | fk_dispatch_request_survey_site | 6 / 0 |
| 15 | `FK_installation_equipment_substitution_installation_project_pr~` | installation_equipment_substitution.project_id | **REMOVED** | fk_installation_equipment_substitution_project_contract | 4 / 0 |
| 16 | `fk_installation_equipment_substitution_contract` | installation_equipment_substitution.contract_id | **REMOVED** | fk_installation_equipment_substitution_project_contract -> fk_installation_project_contract_owner | 4 / 0 |
| 17 | `FK_installation_project_customer_contract_contract_id` | installation_project.contract_id | **REMOVED** | fk_installation_project_contract_owner | 17 / 0 |
| 18 | `FK_installation_project_property_site_property_site_id` | installation_project.property_site_id | **REMOVED** | fk_installation_project_survey_site -> fk_survey_request_property_site | 17 / 0 |
| 19 | `FK_installation_project_survey_request_survey_request_id` | installation_project.survey_request_id | **REMOVED** | fk_installation_project_survey_site | 17 / 0 |
| 20 | `FK_installation_project_user_account_customer_user_id` | installation_project.customer_user_id | **REMOVED** | fk_installation_project_contract_owner -> fk_customer_contract_quotation_owner -> FK_quotation_user_account_customer_user_id | 17 / 0 |
| 21 | `fk_installation_schedule_proposal_contract` | installation_schedule_proposal.contract_id | **REMOVED** | fk_installation_schedule_proposal_contract_owner | 14 / 0 |
| 22 | `fk_installation_schedule_proposal_customer` | installation_schedule_proposal.customer_user_id | **REMOVED** | fk_installation_schedule_proposal_contract_owner -> fk_customer_contract_quotation_owner -> FK_quotation_user_account_customer_user_id | 14 / 0 |
| 23 | `fk_installation_schedule_proposal_project` | installation_schedule_proposal.project_id | **REMOVED** | fk_installation_schedule_proposal_project_contract | 13 / 0 |
| 24 | `fk_installation_schedule_proposal_property_site` | installation_schedule_proposal.property_site_id | **REMOVED** | fk_installation_schedule_proposal_survey_site -> fk_survey_request_property_site | 14 / 0 |
| 25 | `fk_installation_schedule_proposal_survey_request` | installation_schedule_proposal.survey_request_id | **REMOVED** | fk_installation_schedule_proposal_survey_site | 14 / 0 |
| 26 | `FK_installed_asset_installation_project_project_id` | installed_asset.project_id | **KEEP** | MATCH SIMPLE gap: the covering composites have nullable partner columns; 42/42 prod rows unchecked by them | 42 / 0 |
| 27 | `fk_installed_asset_replaces` | installed_asset.replaces_asset_id | **REMOVED** | fk_installed_asset_replaces_project | 0 / 0 |
| 28 | `fk_installed_asset_service_request` | installed_asset.service_request_id | **REMOVED** | fk_installed_asset_service_request_project | 0 / 0 |
| 29 | `FK_onsite_survey_report_survey_request_survey_request_id` | onsite_survey_report.survey_request_id | **REMOVED** | fk_onsite_survey_report_appointment_survey -> fk_technician_appointment_survey_site | 32 / 0 |
| 30 | `FK_onsite_survey_report_technician_appointment_appointment_id` | onsite_survey_report.appointment_id | **REMOVED** | fk_onsite_survey_report_appointment_survey | 32 / 0 |
| 31 | `FK_payment_attempt_customer_contract_contract_id` | payment_attempt.contract_id | **REMOVED** | fk_payment_attempt_contract_owner | 10 / 0 |
| 32 | `FK_payment_attempt_user_account_customer_user_id` | payment_attempt.customer_user_id | **KEEP** | MATCH SIMPLE gap: contract_id is NULL for 30/70 installment attempts; 55/65 prod rows unchecked | 65 / 0 |
| 33 | `fk_payment_attempt_item_attempt` | payment_attempt_item.payment_attempt_id | **KEEP** | MATCH SIMPLE gap: the covering composite fk_payment_attempt_item_attempt_contract has a nullable partner column; 57/57 prod rows unchecked | 57 / 0 |
| 34 | `fk_payment_attempt_item_contract` | payment_attempt_item.contract_id | **REMOVED** | fk_payment_attempt_item_attempt_contract -> fk_payment_attempt_contract_owner | 0 / 0 |
| 35 | `FK_quotation_onsite_survey_report_onsite_survey_report_id` | quotation.onsite_survey_report_id | **REMOVED** | fk_quotation_survey_report | 36 / 0 |
| 36 | `FK_quotation_survey_request_survey_request_id` | quotation.survey_request_id | **REMOVED** | fk_quotation_survey_report -> fk_onsite_survey_report_appointment_survey -> fk_technician_appointment_survey_site | 36 / 0 |
| 37 | `fk_service_request_customer` | service_request.customer_user_id | **REMOVED** | fk_service_request_project_owner -> fk_installation_project_contract_owner -> fk_customer_contract_quotation_owner -> FK_quotation_user_account_customer_user_id | 28 / 0 |
| 38 | `fk_service_request_project` | service_request.project_id | **REMOVED** | fk_service_request_project_owner | 28 / 0 |
| 39 | `fk_service_request_property_site` | service_request.property_site_id | **REMOVED** | fk_service_request_project_owner -> fk_installation_project_survey_site -> fk_survey_request_property_site | 28 / 0 |
| 40 | `fk_service_request_suspected_asset` | service_request.suspected_asset_id | **REMOVED** | fk_service_request_suspected_asset_project | 15 / 0 |
| 41 | `fk_service_subscription_contract` | service_subscription.contract_id | **REMOVED** | fk_service_subscription_contract_owner | 10 / 0 |
| 42 | `fk_service_subscription_contract_service_package` | service_subscription.contract_service_package_id | **KEEP** | only cover is DEFERRABLE INITIALLY DEFERRED H21b: statement-time rejection would become commit-time | 2 / 0 |
| 43 | `fk_service_subscription_customer` | service_subscription.customer_user_id | **REMOVED** | fk_service_subscription_contract_owner -> fk_customer_contract_quotation_owner -> FK_quotation_user_account_customer_user_id | 10 / 0 |
| 44 | `fk_service_subscription_project` | service_subscription.project_id | **REMOVED** | fk_service_subscription_project_contract | 10 / 0 |
| 45 | `FK_technician_appointment_property_site_property_site_id` | technician_appointment.property_site_id | **KEEP** | covered today only via two CHECKs (single PRE_SURVEY type); cover breaks if a new appointment type is added | 57 / 0 |
| 46 | `FK_technician_appointment_survey_request_survey_request_id` | technician_appointment.survey_request_id | **REMOVED** | fk_technician_appointment_survey_site | 57 / 0 |

## 4. Technician relationship impact analysis (Phase 4)

What is true of `technician_profile` today:
- **Creation:** it is created only by `PUT /api/admin/technicians/{id}/profile` (`AdminTechnicianHandlers.cs:121-157`).
- **Lifecycle:** it is never deleted, and it has no status or soft-delete column.
- **Role changes and disabled accounts:** removing the TECHNICIAN role or disabling the account leaves the profile in place. So disabled
  accounts, role changes and historical rows all remain valid.
- **Eligibility:** scheduling eligibility already requires a profile (`SchedulingUnitOfWork.cs:259`).
- **Insert order:** no flow inserts a profile and a referencing row in the same save, so there is no insertion-order problem and no cycle.

| Column (constraint name kept) | Decision | Evidence |
|---|---|---|
| cross_zone_authorization.technician_user_id | RETARGETED | write path validates an eligible technician; prod 4 rows, 0 without profile |
| dispatch_proposal.technician_user_id | RETARGETED | eligibility requires a profile; prod 0 rows |
| installation_project.responsible_technician_user_id | RETARGETED | same save inserts an `installation_assignment` that already references the profile; prod 17 / 0 |
| installation_schedule_proposal.technician_user_id | RETARGETED | prod 14 / 0 |
| installation_slot_offer.technician_user_id | RETARGETED | no current write path; prod 0 rows |
| onsite_survey_report.technician_user_id | RETARGETED | copied from the appointment's assigned technician (guarded, see below); prod 32 / 0 |
| service_visit.technician_user_id | RETARGETED | prod 35 / 0 |
| technician_schedule_conflict.technician_user_id | RETARGETED | written by the overtime worker for reserved holders (guarded); prod 2 / 0 |
| technician_unavailable_period.technician_user_id | **BLOCKED** | `AddUnavailablePeriodAsync` (`AdminTechnicianHandlers.cs:304-330`) accepts a TECHNICIAN-role user without a profile; the retarget would turn that into a 500 |
| technician_appointment.assigned_technician_user_id | **BLOCKED** | the existing test `SimulationEndpointsTests.Technicians_read_simulations_only_once_confirmed_on_the_survey_appointment` (line 450) seeds an appointment holder without a profile; the retarget breaks it, and existing tests may not be modified |
| technician_appointment.reserved_technician_user_id | **BLOCKED** | same test |

- **Prod-copy counts:** 44 profiles. 45 TECHNICIAN-role users, of whom 1 has no profile and is referenced nowhere. 0 rows in any of the 11 columns
  point to a user without a profile, without the TECHNICIAN role, or with an inactive account.
- **Audit relationships unchanged:** actor columns such as `assigned_by_*`, `booked_by_user_id`, `created_by_user_id` and `reviewed_by_user_id` stay on `user_account`.
- **Out of scope:** `technician_appointment_event.new_technician_user_id` and `previous_technician_user_id` have no FK at all. Adding one would be new scope.

**Reviewer finding, now addressed.** `onsite_survey_report.technician_user_id` (retargeted) is copied from
`technician_appointment.assigned_technician_user_id` (still on `user_account`). The overtime worker likewise copies reserved holders into
`technician_schedule_conflict`.
- **Risk:** a legacy non-cancelled appointment held by a user without a profile would later fail with a 500.
- **Guard:** the migration now refuses, before any change, if such an appointment exists.
- **Preflight:** read-only block N99 in 18a checks the same condition.
- **Current data:** current code cannot create one, and the production copy has 0.

## 5. Migration implementation

| Migration | Up | Down |
|---|---|---|
| `20261204032225_RedundantForeignKeyReduction` | Guard verifies every chain constraint (and that no chain constraint is itself removed) and the exact previous definition; then one `ALTER TABLE … DROP CONSTRAINT … RESTRICT` per autocommit step with `lock_timeout` (2 s when `user_account` is the principal, 5 s otherwise); final verification shares the transaction that writes the history row | Guard refuses on any same-name object with another definition; re-adds each FK with its exact previous definition `NOT VALID`, then `VALIDATE`; verification shares the transaction that removes the history row |
| `20261204035417_TechnicianDomainForeignKeyNormalization` | Guard refuses if a retargeted column, or a non-cancelled appointment holder, references a user without a profile (counts only); adds `fkrt_*` `NOT VALID` with an ownership comment, validates, then swaps under the original name in one short transaction | Reverts only constraints carrying this migration's marker, using the same build, validate and swap pattern |

**Constraints on both migrations:**
- no data change, no DROP TABLE or COLUMN, no CASCADE, no index change, no RLS or grant change;
- re-runnable after an interruption in both directions;
- not atomic overall, by design (like DatabaseIntegrityHardening).

**Lock caveat:** dropping or swapping an FK takes ACCESS EXCLUSIVE on both the child and the principal table, which includes `user_account` and `technician_profile`.
- Each step is milliseconds, but behind a long transaction it queues new queries for up to `lock_timeout`.
- Run preflight block L01 just before the window.

**Files:**
- **New:**
  - `ForeignKeyNormalizationCatalog.cs`, `SmartSolarNpgsqlMigrationsSqlGenerator.cs`;
  - the two migrations and their Designer files.
- **Modified:**
  - `AppDbContext.cs`: two calls added;
  - six configuration files, one line per retarget;
  - the model snapshot.

No handler, entity, DTO, controller, permission or API file changed.

## 6. Regression results

| Run | Total | Passed | Failed | Skipped |
|---|---|---|---|---|
| Baseline, HEAD 406624e (full Release, PostgreSQL + Redis) | 2215 | 2178 | 29 | 8 |
| After (full Release, PostgreSQL + Redis) | 2217 | 2180 | 29 | 8 |

**Failure comparison:**
- 28 of the 29 failures after the change are exactly the baseline's 28 pre-existing PostgreSQL failures.
- The remaining failure in each run is a load-only rate-limit flake. Baseline: `PostgresPaymentPlanVolumeTests.NFR…`. After: `EndpointRateLimitCoverageTests`, which passes in isolation.
- **No test that passed at baseline fails after the change.**

**The 28 pre-existing failures** are not caused by this work. All are consequences of the committed `LegacySchemaCleanup`:
- its Down throws (irreversible), which breaks 19 tests that migrate below head;
- 5 tests expect `DatabaseIntegrityHardening` to be the last migration;
- 1 test asserts 358 FKs;
- 1 test expects the retained `service_area` FKs.

They are listed in `preexisting_failures.md` in the evidence folder and were left untouched as out of scope. They need their own owner decision.

**Targeted reruns after the final guard change:** 69 tests (FK normalization, schema catalog, customer-to-installation, simulation, on-site survey, overtime). 67 passed, and the 2 failures are baseline failures.

**Existing tests edited:**
- **Mechanical:** the two new migration names appended to the migration-list tests.
- **`PostgresPendingSchemaConstraintTests`:**
  - the model-versus-database FK equality now expects the 41 annotated FKs to be absent and their chains present;
  - the enforcement test keeps its ≥ 90 threshold and still exercises 128 FKs, 20 of them now rejected by the covering composites. It is slightly less specific, accepting any validated immediate composite over the column.
- Details are in `test_edits.md`. No existing 23503 assertion was removed.

**New tests** in `PostgresForeignKeyNormalizationTests` (3):
- Up/Down/Up on the exact catalog;
- guards, interruption and retry, and ownership refusals;
- the appointment-holder guard plus the presence of every chain constraint at head.

**Business workflows covered:** the existing suite covers the 15 workflows listed in the task, all on the unchanged pass set:
- authentication and the five roles;
- pre-survey and simulation;
- dispatch and scheduling;
- quotations and contracts;
- PayOS and 30/70 installments, plus the legacy 100% payment;
- technician cash receipts, Sales/Admin confirmation and Manager read-only payments;
- installation scheduling and material usage;
- asset registration and substitution;
- acceptance and handover;
- warranty, maintenance, disaster and paid repair;
- IoT, RAG and SignalR.

**Integrity checks:**
- Valid operations still succeed: 587 before/after probes are identical.
- Invalid ones are still rejected with 23503: all 46 orphan probes, and the 128-FK enforcement test.

**API contract:** OpenAPI captured from the running API, before and after. 366 paths, 407 operations, **byte-identical**, SHA-256
`d045f52627c27f05230860eb443036562f94ecb6ff3feb2f8331577f63e843ea`.

**Production-copy rehearsal** (isolated local container, never the live database):
- Restore, then migrate to LegacySchemaCleanup → Up → Down → Up.
- 334 → 293 → 334 → 293 FKs.
- The catalog after Down is identical to before Up, and Up again is identical to the first Up.
- Row counts are identical in every table at every step.
- Each `dotnet ef` step took about 5.5 s wall time, including tool start-up.
- 18a and 18b ran with 0 errors.

**Independent review:** APPROVE WITH NOTES. The one medium finding (§4) is fixed. The low findings are documented here: the hidden composites, now covered by a passing test; RESTRICT versus NO ACTION; and fail-fast on renames.

## 7. Deployment and rollback instructions

**Prerequisite, and still open.** Production does not yet have `DatabaseIntegrityHardening` or `LegacySchemaCleanup`. In the live preflight (doc 16), its history ended at `20261130175622`. The order is:
1. Hardening, per runbook 15.
2. LegacySchemaCleanup, per doc 13.
3. These two migrations.

Each step needs its own owner approval. The deployed-build identification from runbook 15 §2 is still open.

**Deployment steps** (after approval only):
1. Take a backup, as in doc 17.
2. Run `18a_fk_normalization_preflight_readonly.sql` against production. It is read-only. Expected:
   - N00: last migration = LegacySchemaCleanup, new migrations applied = 0;
   - orphan and unchecked-row blocks: 0;
   - N99: 0;
   - L01: no long transactions.

   Anything else means NO-GO.
3. Apply with the build of this branch: `dotnet ef database update 20261204035417_TechnicianDomainForeignKeyNormalization`, or the generated script. Order: reduction, then retarget.
4. Run `18b_fk_normalization_verify_readonly.sql`. Expected: 293 FKs, 103 to `user_account`, 11 to `technician_profile`, no `fkrt_*` left, every chain constraint validated.
5. Deploy the API build. Older builds are compatible either way: no module or API code changed since `23b54a7`, and the schema accepts every write they make.

**Rollback:** `dotnet ef database update 20261203185505_LegacySchemaCleanup`, with the same build.
- The retarget Down runs first, then the reduction Down. The previous constraints come back with identical definitions, validated.
- Both Downs refuse before changing anything if they find an object they did not create.
- **Order matters:** never run the DatabaseIntegrityHardening rollback (15b) while the reduction is applied. The composites are then the only enforcement for the 41 columns, so roll back these two migrations first.

## 8. Canonical schema manifest (ERD and data dictionary)

`18c_canonical_fk_manifest.csv` lists all 334 FK relationships of the production copy, with a status per row:
- **PHYSICAL** (285): unchanged constraints.
- **PHYSICAL (RETARGETED from user_account.id)** (8): now reference `technician_profile.user_id`.
- **LOGICAL_ONLY** (41): the relationship still exists in the EF model and in the data, enforced by the named composite. The ERD should keep drawing it.

The data dictionary should note "enforced by composite <name>" for these 41.

The Google Docs and Lucidchart diagrams were not modified; synchronise them from this manifest.

## 9. Verified results versus estimates and remaining items

- **Verified:**
  - all figures in §1 and §6;
  - the coverage proofs;
  - the production-copy rehearsal;
  - the API contract;
  - the failure-set comparison.
- **Estimates not reached, by design:**
  - ~100 FKs to `user_account` (actual 103);
  - 11 technician retargets (actual 8).
- **Still to do, owner decisions:**
  1. Approve or reject these migrations.
  2. Fix the 28 tests broken by LegacySchemaCleanup.
  3. Optionally unblock the 3 technician FKs. The leave handler would need to require a profile, and the simulation test fixture would need one; both are business and test changes, not made here.
  4. Re-run 18a on live just before the window.

**Evidence** (outside the repository, in the session scratchpad `p34/`):
- `architect/`: catalog, candidates, probes and counts;
- `backend/`: EF and handler analysis;
- `migration/`: proofs, test edits, pre-existing failures;
- `qa/`: baselines and OpenAPI captures;
- `review/`;
- `final/`: TRX files, failure diff, production-copy rehearsal logs.
