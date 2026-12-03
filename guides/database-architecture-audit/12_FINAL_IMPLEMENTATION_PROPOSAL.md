# 12 — Final pre-implementation review: integrity hardening and legacy cleanup

**Audience:** the project owner, who must approve before anything is implemented. **Date:** 2026-12-03. **Baseline:** branch
`feat/sales-payment-confirmation`, HEAD `23b54a7`, migration `20261130175622_InstallationMaterialUsageAndRequestKeys`. The working tree is unchanged
except for this documentation folder.

**Scope of this review:** documentation plus disposable PostgreSQL verification only. Nothing was implemented, no EF migration was generated and no shared
database was touched.

The verification used two temporary aids:
- a hook in `tests/SmartSolar.Tests/TestSupport/PostgresTestDatabase.cs`, restored byte-for-byte afterwards (SHA-1 `8ba41699…` before and after);
- one probe test, deleted afterwards.

## A. Corrected integrity hardening design

The exact DDL is in `10_INTEGRITY_HARDENING_DDL.md`, and that file is what the verification executed. Changes after reassessing H1–H26 / K1–K14:

| Item | Finding of the reassessment | Correction |
|---|---|---|
| H20 | The existence of an attempt is not enough: the probe "pointer → attempt of the other installment" must fail. Semantics verified in code: the pointer is set when an attempt is reserved (`InstallmentPaymentHandlers.cs:92`) and cleared only at settlement (`PaymentPlanLedger.cs:174`). A cancelled or expired attempt stays pointed and still has its item | FK `(current_payment_attempt_id, id) → payment_attempt_item(payment_attempt_id, contract_installment_id)`, new key K14, `DEFERRABLE INITIALLY DEFERRED` (the installment update and the attempt/item insert happen in one `SaveChanges`) |
| H21 | The existence of a subscription is not enough: both directions must name the same pair. Provisioning writes both in one `SaveChanges` (`PanelCoverage.cs:163-185`); retail subscriptions have no commitment (NULL, not checked) | H21a `(subscription_id, id) → service_subscription(id, contract_service_package_id)` and H21b `(contract_service_package_id, id) → contract_service_package(id, subscription_id)`, keys K15/K16, both deferred |
| H17 | `iot_device_binding.customer_user_id` is documented as the owner *frozen at binding time* (`IotEntities.cs:48`); a constraint would turn history into a live rule | **Removed** from the migration; monitored by Q30 |
| H25 | `technician_appointment.survey_request_id` is NULL for non-survey appointment types (`SchedulingEntities.cs:51`); a report of such an appointment would be refused | Kept, but **live preflight Q29 must be 0** first. Q29 now uses `IS DISTINCT FROM` (the old query missed NULLs) |
| H22, H23 | Historical rows written before `survey_request.property_site_id` existed were backfilled by a compatibility trigger (`20261117101818`); equality is unverified live | Kept, gated by Q28 / Q29 |
| K-set | K7 of 07 dropped with H17; K14–K16 added | **16 keys, 26 FKs** |
| Delete/update | Parents are never deleted and their key columns never change after creation (every write path reviewed); `NO ACTION` for all, deferrable where a cycle exists | — |
| EF mapping | An EF alternate key makes its columns read-only to EF, but `contract_service_package.subscription_id` (in K16) is *updated* at provisioning; EF also cannot declare `DEFERRABLE` | **Raw SQL migration** (like the existing `fk_payment_attempt_item_attempt_contract`); no entity or model change; `has-pending-model-changes` unaffected |
| Cycles | `contract_installment ↔ payment_attempt_item` (H20), `contract_service_package ↔ service_subscription` (H21a/b) | Deferred constraints; verified with real `SaveChanges` |

### Single-column FKs that become logically redundant (not removed)

44 existing single-column FKs share a column with a composite. **41 are always covered** (6 of them to `user_account`): a composite checks the same parent
row, or guarantees it through the parent's own FK, in every case where the single FK checks. Three are covered only partly because of MATCH SIMPLE
(`installed_asset.project_id`, `payment_attempt.customer_user_id`, `technician_appointment.property_site_id`).

**Recommendation: keep all 44 (DEFER any removal).** Reasons:
- EF navigations and the model snapshot rely on them.
- Their names are asserted by catalog tests.
- Removing them saves no correctness and only ~41 FK checks per write.

Future removal is reasonable only if the relationships are re-expressed in the EF model. Full list:

| Single-column FK | Column | Target | Subsumed by | Kind | Always covered |
|---|---|---|---|---|---|
| `fk_cash_receipt_submission_contract` | `cash_receipt_submission.contract_id` | `customer_contract` | `fk_cash_receipt_submission_installment_contract` | transitive | yes (co-present by ck_cash_receipt_submission_context) |
| `fk_cash_receipt_submission_installment` | `cash_receipt_submission.contract_installment_id` | `contract_installment` | `fk_cash_receipt_submission_installment_contract` | same parent | yes (co-present by ck_cash_receipt_submission_context) |
| `fk_cash_receipt_submission_service_quotation` | `cash_receipt_submission.service_quotation_id` | `service_quotation` | `fk_cash_receipt_submission_quotation_request` | same parent | yes (co-present by ck_cash_receipt_submission_context) |
| `fk_cash_receipt_submission_service_request` | `cash_receipt_submission.service_request_id` | `service_request` | `fk_cash_receipt_submission_quotation_request` | transitive | yes (co-present by ck_cash_receipt_submission_context) |
| `fk_contract_collection_case_contract` | `contract_collection_case.contract_id` | `customer_contract` | `fk_contract_collection_case_contract_owner`, `fk_contract_collection_case_installment_contract` | same parent/transitive | yes |
| `fk_contract_collection_case_customer` | `contract_collection_case.customer_user_id` | `user_account` | `fk_contract_collection_case_contract_owner` | transitive | yes |
| `fk_contract_collection_case_installment` | `contract_collection_case.installment_id` | `contract_installment` | `fk_contract_collection_case_installment_contract` | same parent | yes |
| `fk_contract_signed_page_contract` | `contract_signed_page.contract_id` | `customer_contract` | `fk_contract_signed_page_set_contract` | transitive | yes |
| `fk_contract_signed_page_set` | `contract_signed_page.signature_set_id` | `contract_signature_set` | `fk_contract_signed_page_set_contract` | same parent | yes |
| `FK_customer_contract_user_account_customer_user_id` | `customer_contract.customer_user_id` | `user_account` | `fk_customer_contract_quotation_owner` | transitive | yes |
| `FK_customer_contract_quotation_quotation_id` | `customer_contract.quotation_id` | `quotation` | `fk_customer_contract_quotation_owner` | same parent | yes |
| `FK_customer_contract_survey_request_survey_request_id` | `customer_contract.survey_request_id` | `survey_request` | `fk_customer_contract_quotation_owner` | transitive | yes |
| `FK_dispatch_request_property_site_property_site_id` | `dispatch_request.property_site_id` | `property_site` | `fk_dispatch_request_survey_site` | transitive | yes |
| `FK_dispatch_request_survey_request_survey_request_id` | `dispatch_request.survey_request_id` | `survey_request` | `fk_dispatch_request_survey_site` | same parent | yes |
| `fk_installation_equipment_substitution_contract` | `installation_equipment_substitution.contract_id` | `customer_contract` | `fk_installation_equipment_substitution_project_contract` | transitive | yes |
| `FK_installation_equipment_substitution_installation_project_pr~` | `installation_equipment_substitution.project_id` | `installation_project` | `fk_installation_equipment_substitution_project_contract` | same parent | yes |
| `FK_installation_project_customer_contract_contract_id` | `installation_project.contract_id` | `customer_contract` | `fk_installation_project_contract_owner` | same parent | yes |
| `FK_installation_project_user_account_customer_user_id` | `installation_project.customer_user_id` | `user_account` | `fk_installation_project_contract_owner` | transitive | yes |
| `FK_installation_project_property_site_property_site_id` | `installation_project.property_site_id` | `property_site` | `fk_installation_project_survey_site` | transitive | yes |
| `FK_installation_project_survey_request_survey_request_id` | `installation_project.survey_request_id` | `survey_request` | `fk_installation_project_contract_owner`, `fk_installation_project_survey_site` | same parent/transitive | yes |
| `fk_installation_schedule_proposal_contract` | `installation_schedule_proposal.contract_id` | `customer_contract` | `fk_installation_schedule_proposal_contract_owner`, `fk_installation_schedule_proposal_project_contract` | same parent/transitive | yes |
| `fk_installation_schedule_proposal_customer` | `installation_schedule_proposal.customer_user_id` | `user_account` | `fk_installation_schedule_proposal_contract_owner` | transitive | yes |
| `fk_installation_schedule_proposal_project` | `installation_schedule_proposal.project_id` | `installation_project` | `fk_installation_schedule_proposal_project_contract` | same parent | yes |
| `fk_installation_schedule_proposal_property_site` | `installation_schedule_proposal.property_site_id` | `property_site` | `fk_installation_schedule_proposal_survey_site` | transitive | yes |
| `fk_installation_schedule_proposal_survey_request` | `installation_schedule_proposal.survey_request_id` | `survey_request` | `fk_installation_schedule_proposal_contract_owner`, `fk_installation_schedule_proposal_survey_site` | same parent/transitive | yes |
| `FK_installed_asset_installation_project_project_id` | `installed_asset.project_id` | `installation_project` | `fk_installed_asset_replaces_project`, `fk_installed_asset_service_request_project` | transitive | no (MATCH SIMPLE gap) |
| `fk_installed_asset_replaces` | `installed_asset.replaces_asset_id` | `installed_asset` | `fk_installed_asset_replaces_project` | same parent | yes |
| `fk_installed_asset_service_request` | `installed_asset.service_request_id` | `service_request` | `fk_installed_asset_service_request_project` | same parent | yes |
| `FK_onsite_survey_report_technician_appointment_appointment_id` | `onsite_survey_report.appointment_id` | `technician_appointment` | `fk_onsite_survey_report_appointment_survey` | same parent | yes |
| `FK_onsite_survey_report_survey_request_survey_request_id` | `onsite_survey_report.survey_request_id` | `survey_request` | `fk_onsite_survey_report_appointment_survey` | transitive | yes |
| `FK_payment_attempt_customer_contract_contract_id` | `payment_attempt.contract_id` | `customer_contract` | `fk_payment_attempt_contract_owner` | same parent | yes |
| `FK_payment_attempt_user_account_customer_user_id` | `payment_attempt.customer_user_id` | `user_account` | `fk_payment_attempt_contract_owner` | transitive | no (MATCH SIMPLE gap) |
| `FK_quotation_onsite_survey_report_onsite_survey_report_id` | `quotation.onsite_survey_report_id` | `onsite_survey_report` | `fk_quotation_survey_report` | same parent | yes |
| `FK_quotation_survey_request_survey_request_id` | `quotation.survey_request_id` | `survey_request` | `fk_quotation_survey_report` | transitive | yes |
| `fk_service_request_customer` | `service_request.customer_user_id` | `user_account` | `fk_service_request_project_owner` | transitive | yes |
| `fk_service_request_project` | `service_request.project_id` | `installation_project` | `fk_service_request_project_owner`, `fk_service_request_suspected_asset_project` | same parent/transitive | yes |
| `fk_service_request_property_site` | `service_request.property_site_id` | `property_site` | `fk_service_request_project_owner` | transitive | yes |
| `fk_service_request_suspected_asset` | `service_request.suspected_asset_id` | `installed_asset` | `fk_service_request_suspected_asset_project` | same parent | yes |
| `fk_service_subscription_contract` | `service_subscription.contract_id` | `customer_contract` | `fk_service_subscription_contract_owner`, `fk_service_subscription_project_contract` | same parent/transitive | yes |
| `fk_service_subscription_contract_service_package` | `service_subscription.contract_service_package_id` | `contract_service_package` | `fk_service_subscription_package_pair` | same parent | yes |
| `fk_service_subscription_customer` | `service_subscription.customer_user_id` | `user_account` | `fk_service_subscription_contract_owner` | transitive | yes |
| `fk_service_subscription_project` | `service_subscription.project_id` | `installation_project` | `fk_service_subscription_project_contract` | same parent | yes |
| `FK_technician_appointment_property_site_property_site_id` | `technician_appointment.property_site_id` | `property_site` | `fk_technician_appointment_survey_site` | transitive | no (MATCH SIMPLE gap) |
| `FK_technician_appointment_survey_request_survey_request_id` | `technician_appointment.survey_request_id` | `survey_request` | `fk_technician_appointment_survey_site` | same parent | yes |

## B. Corrected read-only verification queries

The consolidated preflight is `11_LIVE_READ_ONLY_PREFLIGHT.md`. It supersedes 08 for live use.

| Query | Fix |
|---|---|
| Q20 | Now flags missing, unexpected and mismatched attempt items |
| Q21 | Respects the 30/70 model (installment attempts have `contract_id = NULL`) and checks the attempt carries an item for *this* installment |
| Q22 | Now also checks the settled attempt is PAID with exactly one item |
| Q24 / Q25 | Check both directions of the commitment ⇄ subscription pair |
| Q29 | `IS DISTINCT FROM` (NULL false negative fixed) |
| Q33 | All 11 technician columns |

New queries:
- P01–P07: schema, migrations, counts, unvalidated/deferrable constraints, hardening names already present, dependencies on legacy objects, RLS and
  policies, grants;
- Q46: everything attached to the legacy objects.

**Nullable composite semantics** were verified in the probe:
- a NULL optional reference (`project_id` of an unconfirmed proposal, `suspected_asset_id`, retail subscriptions without a commitment, an installment
  without an open attempt) was accepted;
- every non-NULL mismatch was rejected.

**False positives:** on the legitimate fixture below every integrity query returned **0 rows**. The fixture covers:
- legacy and current data shapes: a legacy full-payment contract, 30/70 contracts, cancelled/expired-attempt semantics, replaced pages, rejected
  receipts;
- after-sales payments and the retail-versus-bundled subscription distinction.

## C. Verified before / after schema statistics (disposable PostgreSQL 17, migrated to HEAD)

| State | Tables | FKs | FKs → `user_account` | Composite FKs | Exclusion | Indexes | Not validated |
|---|---:|---:|---:|---:|---:|---:|---:|
| Baseline (HEAD) | 118 | 332 | 128 | 5 | 4 | 549 | 0 |
| + hardening (phases 1–3) | 118 | **358** | 128 | **31** | 4 | **565** | 0 |
| + hardening, then rollback | 118 | 332 | 128 | 5 | 4 | 549 | 0 (catalog **identical** to baseline, `diff` of every constraint and index definition) |
| + hardening + legacy cleanup | **108** | **330** | **117** | 31 | **3** | **521** | 0 |
| Legacy cleanup alone (calculated: 330 − 26) | 108 | 304 | 117 | 5 | 3 | 505 | 0 |

## D. Proposed migrations and compatibility strategy

**Migration 1 — integrity hardening (after approval, after a clean live preflight).** One EF migration with no model change:
- **Up:**
  - phase 1 runs with `suppressTransaction: true`, one `CREATE UNIQUE INDEX CONCURRENTLY` per statement;
  - phases 2 and 3 (`ADD CONSTRAINT … NOT VALID`, then `VALIDATE CONSTRAINT`) run in normal transactions.
- **Down:** the rollback block of 10. Verified to restore the catalog exactly.
- **Tests to update:** the PostgreSQL catalog test (`PostgresPendingSchemaConstraintTests`) lists the 26 FKs and 16 unique indexes as manual keys, as it
  already does for `fk_payment_attempt_item_attempt_contract`; the migration-list tests append the new name.

**Compatibility:**
- **Current API:** every legitimate workflow passes with the constraints active (E).
- **Older API builds on the same database:** the constraints only refuse rows that the shown write paths never produce. Since 2026-11-17 the write paths
  of every hardened column were *introduced* in their current copy-from-parent form (git history of `src/`); none was changed in a way that writes a
  different parent.
  - **Precondition (BLOCKED until done):** identify the image and commit of every API instance using the target database. An instance older than
    `20261118` predates 30/70 and receipts and does not write those tables, but must still be identified.
- **Rollout order:**
  1. Live preflight (read-only) shows 0 rows.
  2. Deploy migration 1 in a low-traffic window. Phase 1 is non-blocking (`CONCURRENTLY`); phase 2 takes brief `SHARE ROW EXCLUSIVE` locks; phase 3
     validates without blocking writes.
  3. Watch API logs for `23503` for one week. Any occurrence is a real bug, surfaced as HTTP 500 because only `23505`/`23P01` are mapped today. An
     optional follow-up maps `23503` to a stable 409 code.
- **Rollback:** the migration's Down. Instant, no data change.

**Migration 2 — legacy cleanup.** A separate plan (`13_LEGACY_CLEANUP_PLAN.md`), separately approved, never in the same release.

## E. Regression tests and results (all on disposable PostgreSQL 17, `pgvector/pgvector:pg17`, localhost only)

| Run | What | Result |
|---|---|---|
| E1 Composite fixture, constraints active from the start | Production handlers built in one database (details below) | **All steps succeeded**; no constraint fired on legitimate writes, including the deferred cycles saved by EF |
| E2 Preflight on the E1 data | 34 integrity queries + P01–P07, Q44–Q46 | **0 rows** for every integrity query; schema/grant queries executed |
| E3 Negative probes (savepoint each, `SET CONSTRAINTS ALL IMMEDIATE`, rolled back) | 30 deliberately invalid writes, ≥1 per constraint; H20 with three variants (another installment's attempt, an after-sales attempt, a random id); H21 with three variants | **29 rejected (`23503`) by the intended constraint; H17 accepted as designed** (no constraint) |
| E4 Whole PostgreSQL suite with the hardening applied to every test database | 167 existing `[PostgresFact]` tests + E1 | **151 passed, 17 failed.** All 17 are artifacts of applying the DDL *outside* the migration chain (see below) |
| E5 Same suite with hardening **and** legacy cleanup | as E4 | **151 passed; the same 17 failures** (identical set), so the cleanup breaks no current workflow |
| E6 Control: same suite without the hook (after restoring the test support file) | 167 tests | **167 passed, 0 failed**, so the 17 failures of E4/E5 come only from the out-of-chain DDL |
| E7 Hardening → rollback catalog round trip | constraints and indexes `diff` | **identical** |
| E8 Cleanup script on the hardened schema, no `CASCADE`, `ON_ERROR_STOP` | counts §C | **succeeded**; P05 found no dependent views, functions or triggers |
| E9 Cleanup guard | one legacy `service_area` row present | **refused** (`cleanup refused: a legacy table still holds rows`); nothing dropped (118 tables remain) |

**E1 fixture contents:**
- **Legacy full-payment contract:**
  - PayOS checkout and webhook, handover;
  - an after-sales request and its service quotation, with one cash receipt **rejected** then a second **accepted** (SERVICE_QUOTATION);
  - a fault request with a suspected asset;
  - an IoT device binding.
- **30/70 contract with provisioning:**
  - cash installments, paper signature, installation schedule, project and assets, acceptance;
  - **package provisioning** (commitment ⇄ subscription, 10 coverage allocations).
- **30/70 contract with the edge cases:**
  - installment cash receipts **rejected then accepted**;
  - a signature set with a **replaced page**;
  - a 9/10-panel **equipment substitution** approved by a Manager;
  - an idempotent asset registration;
  - a **pending PayOS** balance attempt (installment pointer set);
  - an **overdue collection case** opened by the ledger sweep.
- **Dispatch:** a request for an uncovered commune.

Resulting rows include:
- 4 cash receipts (INSTALLMENT and SERVICE_QUOTATION, each ACCEPTED and REJECTED);
- 6 attempts (CASH and PAYOS, PAID and PENDING);
- 4 installments (PAID with settled pointer, DUE with current pointer);
- 6 signed pages (1 replaced);
- 1 collection case, 1 substitution, 1 IoT binding, 1 dispatch request, 2 schedule proposals.

**The 17 artifacts in E4/E5:**
- **16 migration Down/Up tests** (`2BP01 cannot drop table contract_service_package because other objects depend on it`). They create the full schema,
  then migrate *down*, but the hook-added constraints are not part of any migration's Down. In the real implementation the hardening is the newest
  migration, so its Down (verified exact, E7) runs first. One of the 16 surfaces as "Sub-string not found" because it expects its own guard message
  and receives `2BP01`.
- **1 catalog test** that asserts the database contains exactly the model's constraints. The implementation updates its manual-key list.

**Not run:** the full non-PostgreSQL suite (no code changed), browser/mobile E2E, performance measurement, and anything against a live database.

## F. Separate legacy cleanup plan

See `13_LEGACY_CLEANUP_PLAN.md`:
- **Scope:** 10 tables and 9 columns, 28 FKs (11 to `user_account`). It extends the existing reviewed draft `guides/sql/business-rules-cleanup-draft.sql`
  with the objects retired by the zones migration.
- **Execution:** guarded (refuses while any data exists); no `CASCADE`; one transaction.
- **Verified** on disposable databases (E5, E8, E9).
- **Blocked by:** live Q44, an archive decision, a verified backup and the confirmation of deployed builds.

`user_account.avatar_file_id` is **excluded**: it is still mapped by EF, so a SQL drop would break every user query.

## G. Remaining risks and unresolved decisions

1. **Live data unknown.** Q01–Q34 and Q44 have not run on any live database. Any non-empty result blocks the constraint concerned until the owner decides
   how to treat the row; nothing is repaired automatically.
2. **Deployed builds unidentified.** The commit of each API instance on the shared database must be confirmed before migration 1 or 2.
3. **Unmapped FK error (`23503`).** It surfaces as HTTP 500 rather than a business code. Acceptable because it signals a bug, but it should be monitored;
   an optional 409 mapping is deferred.
4. **2-hop rules remain application-level:**
   - quotation/dispatch customer vs survey owner (Q06, Q28);
   - installment payer vs contract customer (Q17);
   - disaster claim subscription vs request contract (Q26).

   A trigger (T1) is possible later.
5. **EF does not know the constraints** (raw SQL). Developers must read 10 before writing a path that changes a parent key column. Mitigated by the
   catalog test and the probe pattern, which become permanent tests in the implementation.
6. **Decisions for the owner:** approve migration 1; run the preflight; approve the cleanup separately; H17 stays deferred; T1 now or later.

## H. Final decision matrix

| ID | Change | Decision | Evidence |
|---|---|---|---|
| H1, H2 | Project ↔ contract owner/survey, project ↔ survey property | **APPROVE** | E1–E4; P01–P03 accepted before; write path `InstallationHandlers.cs:140`; probes rejected by the intended FK |
| H3 | Contract ↔ quotation owner/survey | **APPROVE** | `ContractHandlers.cs:96,389-390`; E3 |
| H4, H5 | Service request ↔ project owner/property; suspected asset in the same project | **APPROVE** | `ServiceCustomerHandlers.cs:67-68,94,462,591`; E3 |
| H6 | Signed page ↔ its set's contract | **APPROVE** | `PaperSignatureHandlers.cs:112`; replaced page in E1; E3 |
| H7, H8 | Collection case ↔ installment's contract and owner | **APPROVE** | `PaymentPlanLedger.cs:268`; sweep in E1; E3 |
| H9, H10 | Subscription ↔ contract owner; project ↔ contract | **APPROVE** | `PanelCoverage.cs:165`, `ServicePackageHandlers.cs:63,354`; E3 |
| H11, H12 | Cash receipt context consistency | **APPROVE** | `PaymentService.cs:862-866`; rejected + accepted receipts in E1; E3 |
| H13–H15 | Schedule proposal ↔ contract owner/survey/property/project | **APPROVE** | `InstallationScheduleHandlers.cs:217,512`; E3 |
| H16 | Substitution ↔ project's contract | **APPROVE** | `InstallationEquipmentHandlers.cs:72`; substitution in E1; E3 |
| H18, H26 | Replacement asset ↔ request/replaced asset in the same project | **APPROVE** | catalog; E3 (no replacement flow in E1; covered by the after-sales PostgreSQL tests in E4) |
| H19 | Contract-bound attempt payer = contract customer | **APPROVE** | `PaymentService.cs:140,218,336,539`, `ContractHandlers.cs:85`; E1 legacy PayOS; E3 |
| H20 | Current installment attempt must pay this installment | **APPROVE** | deferred; pending PayOS pointer in E1; 3 probe variants rejected |
| H21a/b | Commitment ⇄ subscription pair | **APPROVE** | deferred; provisioning in E1; 3 probe variants rejected |
| H24 | Quotation's report belongs to its survey | **APPROVE** | quotation sources reviewed; E3; gated by Q07 |
| H22, H23 | Dispatch / survey-appointment property = survey property | **BLOCKED** (until live Q28/Q29 = 0) | historical rows backfilled by the 2026-11-17 compatibility trigger; unverified live |
| H25 | On-site report appointment of the same survey | **BLOCKED** (until live Q29 = 0) | non-survey appointments have NULL survey; unverified live |
| Migration 1 as a whole | Integrity hardening (26 FKs, 16 keys) | **APPROVE design; deployment BLOCKED** by the live preflight and deployed-build identification | §C, §E |
| H17 | IoT binding owner = project owner | **DEFER** | documented historical snapshot; Q30 monitoring |
| T1 | Trigger for 2-hop owner rules | **DEFER** | monitoring first (Q06, Q17, Q26, Q28) |
| 41 subsumed single FKs | Removal | **DEFER** | §A list; EF model and catalog tests depend on them |
| `23503` → 409 mapping | Error mapping | **DEFER** (optional) | `TransactionalUnitOfWork.SaveChangesAsync` maps only `23505`/`23P01` |
| L1a + L1b | Legacy cleanup (10 tables, 9 columns, 28 FKs) | **BLOCKED** (live Q44, archive decision, backup, deployed builds) | 13; E5, E8, E9 |
| N8 | Drop `user_account.avatar_file_id` | **DEFER** | still mapped by EF (`UserAccount.cs:17`); needs code + expand/contract |
| N1–N7 | Targeted normalization | **DEFER** | hardening makes the copies safe; API fields would have to be computed |
| R2 | Technician FKs → `technician_profile` | **DEFER** | needs live Q33 = 0; profiles are never deleted (lock-only usage) |
| F-08 | FKs on FK-less actor columns | **DEFER** | live Q45 first; intent undocumented |
| R1 | Drop intentional ownership copies | **REJECT** | ~150 authorization references, no correctness gain over hardening |

**Owner approval requested** for:
1. implementing migration 1 as specified in 10;
2. running the read-only preflight 11 on each live database;
3. separately, the cleanup plan 13.

**Nothing will be implemented before that approval.**
