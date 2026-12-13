# SmartSolar — Final destructive schema & business cleanup

Baseline **`eaea35b`**. Evidence and inventory: [`SMARTSOLAR_FINAL_SCHEMA_AUDIT.md`](SMARTSOLAR_FINAL_SCHEMA_AUDIT.md).
Client handoffs: [Web](SMARTSOLAR_FINAL_CLEANUP_WEB_HANDOFF.md), [Mobile](SMARTSOLAR_FINAL_CLEANUP_MOBILE_HANDOFF.md).

**Status (2026-12-13):** implemented in the working tree and verified locally only. Nothing committed, pushed, built into an image, deployed, or run
against Supabase. Production counts are **NOT VERIFIED** (run the preflight, §6). Applying step 2 in production needs the owner's final approval.

## 1. Removed from the schema

**Tables (9):**

| Table | Business purpose | Rows before the drop are… |
|---|---|---|
| `contract_collection_activity` | Contact / negotiation / promise / escalation log of collection cases | summarised into `contract_event` (`COLLECTION_CASE_ARCHIVED`: activity count, evidence file ids) |
| `contract_collection_case` | Collection case per overdue installment (and the overdue-notice guard) | copied to `contract_installment.overdue_notified_at` (earliest `opened_at`) and summarised into `contract_event` |
| `installation_checklist_item` | Retired legal-document checklist | decided items (status ≠ PENDING, or evidence / note) copied into `installation_event` (`CHECKLIST_ITEM_ARCHIVED`) |
| `role_permission`, `permission` | Unused permission catalog | not copied (seeded rows only; authorization is role-based) |
| `refund_record` | Historical refunds (written by nothing since 2026-12-12) | every row copied into `after_sales_event` (`REFUND_RECORD_ARCHIVED`, full JSON ≤ 2,000 chars, reason ≤ 600) |
| `installation_slot_offer` | Retired customer slot selection | not copied (offers held no capacity; counts in the preflight) |
| `maintenance_entitlement` | Visits of periodic maintenance terms | every row copied into `after_sales_event` of its subscription (`MAINTENANCE_VISIT_ARCHIVED`, JSON) |
| `cash_receipt_submission` | Technician cash receipts and their Sales / Admin review | every row copied into `payment_event` of its attempt (`CASH_RECEIPT_ARCHIVED`: number, amount, collector, time, photo id, reviewer, reason ≤ 300 chars) |

**Columns of kept tables (17):**

| Table | Columns | Why |
|---|---|---|
| `installation_project` | `readiness_status`, `readiness_decided_at`, `readiness_decided_by_user_id`, `readiness_reason`, `readiness_round` | Manager readiness approval retired 2026-12-12 |
| `installation_project` | `safety_check_status`, `safety_check_note`, `safety_checked_at`, `safety_checked_by_user_id`, `safety_check_assignment_id` | Technician site-safety confirmation retired 2026-12-12 |
| `onsite_survey_report` | `conditions_confirmed_at`, `conditions_confirmed_by_user_id`, `conditions_confirmed_version`, `conditions_confirmation_note` | Conditional survey conclusions retired 2026-12-12 |
| `onsite_survey_report` | `required_permits` | Permit checklist retired |
| `service_request` | `maintenance_entitlement_id` | Link to a dropped table (periodic maintenance) |
| `sales_task` | `entitlement_id` | Link to a dropped table (maintenance follow-ups) |

With them: checks `ck_installation_project_readiness_*` (3), `ck_installation_project_safety_check`, `ck_onsite_survey_report_conditions_confirmation`,
`ck_service_request_maintenance_link`; FKs `fk_installation_project_safety_check_assignment`, `fk_installation_project_safety_checked_by`,
`fk_onsite_survey_report_conditions_confirmed_by`, `fk_service_request_entitlement`, `fk_sales_task_entitlement`; indexes on those columns,
`ux_service_request_live_entitlement`, `ux_sales_task_open_entitlement`, and the prefix-redundant `ix_knowledge_document_status`.

**Added:** `contract_installment.overdue_notified_at timestamptz NULL`.

**Kept on purpose (history / shared tables):** `service_package`, `service_subscription`, `service_request`, `sales_task`, `service_visit`,
`service_quotation`, quotation / contract package snapshots (including `visit_months` and the `MAINTENANCE` kind values), `payment_attempt`,
`payment_attempt_item`, `payment_event`, `payment_webhook_event`, `unapplied_payment` (with `legacy_refund_record_id`), `equipment_pickup_receipt` /
`equipment_pickup_item`, paper / official signature tables, every snapshot, signature, hash, warranty schedule and asset lineage. Historical status
values (`REFUND_REQUIRED`, `MAINTENANCE`, `MAINTENANCE_FOLLOW_UP`, `COLLECTION_EVIDENCE`, `CASH_RECEIPT_URL`) stay valid. `role`, `user_role` unchanged.

## 2. Removed business functionality

- **Collection management:** cases, contacts, negotiations, promised dates, escalation, legal review, resolution, collection evidence uploads, the
  finance-overview case buckets. Overdue balances are followed up outside the application.
- **Refund workflow remnants:** the history table and the 3 retired refund routes.
- **Cash receipt submissions:** submission, review, history views, photo URLs, and every "receipt under review" block (installment cancel, after-sales
  quotation replace / reject / cash cancel, request cancel / duplicate / stop / not-fulfilled, quotation expiry hold).
- **Installation slot offers:** technician offer list, the withdrawal on scheduling, the admin open-offer count.
- **Periodic maintenance:** package creation and sale (customer, technician order, quotation cart), entitlement generation, booking, reschedule of
  package visits, visit notices (`MAINTENANCE_DUE`), Sales follow-ups and their timeout, visit expiry, delay extension, settings
  `afterSales.followUpMaxDays` and `afterSales.delayedMaintenanceExtensionDays`, metric `active_maintenance_subscriptions`, subscription `entitlements` /
  `remainingVisits`.
- **Retired installation / survey steps:** checklist, readiness, safety check, conditions confirmation, permits.
- **Permission catalog.**
- **All 44 retired 410 routes** with their helpers, the `retired-endpoint` rate-limit policy and 2 dead error mappings.

**Kept:** overdue detection, the 72 h balance deadline, one overdue notice, `paid_late`, outstanding / overdue statistics, 30/70 installments, PayOS,
reconciliation, idempotency, direct technician cash, legacy Admin cash for 100 % contracts, unapplied money, ownership transfer, **one-time paid
maintenance** (`ONE_TIME_MAINTENANCE`, a separate paid job, not periodic — owner may still decide otherwise), disaster protection, warranty extension,
manufacturer warranty, paid repair, equipment pickup / return / replacement, installation scheduling and proposals, assignment, acceptance and rework.

## 3. Business rules after the cleanup

- **Overdue:** an installment is overdue when DUE and past `due_at` (balance: 72 h after acceptance). The worker notifies once
  (`CONTRACT_BALANCE_OVERDUE` + contract event `INSTALLMENT_OVERDUE`) in the transaction that claims `overdue_notified_at` with a conditional UPDATE
  (only while null, still DUE and past due): concurrent sweeps or API instances never notify twice. A late payment is accepted and flagged `paid_late`.
  Nothing is repossessed, forfeited or refunded. **Wording (owner to confirm):** "Khoản thanh toán đợt N (… VND) của hợp đồng … đã quá hạn thanh toán.
  Vui lòng thanh toán sớm."
- **Cash:** confirmed only by the assigned technician (installment, after-sales quotation, package order); legacy 100 % contracts by an Admin.
- **Periodic maintenance:** not sold; historical terms are read-only (no visits); historical requests / tasks stay readable and an open follow-up can
  still be closed.
- **Installation start:** signed contract with verified deposit + FEASIBLE survey.

## 4. API: 443 operations (was 501)

Removed (58; every one now answers 404, or 405 where the path still serves another method):

| Group | Operations |
|---|---|
| Collections (6) | `GET /api/collections`<br>`GET /api/collections/{caseId}`<br>`POST /api/collections/{caseId}/activities`<br>`POST /api/collections/{caseId}/escalate`<br>`POST /api/collections/{caseId}/legal-review`<br>`POST /api/collections/{caseId}/resolve` |
| Cash receipts (11) | `GET /api/manager/payments/cash-receipts`<br>`GET /api/manager/payments/cash-receipts/{receiptId}`<br>`POST /api/manager/payments/cash-receipts/{receiptId}/accept`<br>`GET /api/manager/payments/cash-receipts/{receiptId}/evidence/url`<br>`POST /api/manager/payments/cash-receipts/{receiptId}/reject`<br>`POST /api/technician/contracts/{contractId}/installments/{sequence}/payment/cash-receipt`<br>`GET /api/technician/contracts/{contractId}/installments/{sequence}/payment/cash-receipts/{receiptId}/evidence/url`<br>`POST /api/technicians/me/after-sales/projects/{projectId}/package-payments/{attemptId}/cash-receipt`<br>`GET /api/technicians/me/after-sales/projects/{projectId}/package-payments/{attemptId}/cash-receipts/{receiptId}/evidence/url`<br>`POST /api/technicians/me/after-sales/quotations/{quotationId}/payment/cash-receipt`<br>`GET /api/technicians/me/after-sales/quotations/{quotationId}/payment/cash-receipts/{receiptId}/evidence/url` |
| Periodic maintenance (1) | `POST /api/customers/me/after-sales/maintenance/{entitlementId}/book` |
| Slot offers (4) | `GET /api/customers/me/contracts/{contractId}/installation-slot-offers`<br>`POST /api/customers/me/installation-slot-offers/{offerId}/select`<br>`GET /api/technicians/me/contracts/{contractId}/installation-slot-offers`<br>`POST /api/technicians/me/contracts/{contractId}/installation-slot-offers` |
| Refunds (3) | `POST /api/sales/after-sales/pickup-items/{pickupItemId}/financial-review`<br>`GET /api/sales/after-sales/refunds`<br>`POST /api/sales/after-sales/refunds/{refundId}/settle` |
| Retired installation / survey steps (6) | `PUT /api/installation-projects/{projectId}/checklist/{itemId}`<br>`GET /api/manager/installation-projects/{projectId}/readiness`<br>`POST /api/manager/installation-projects/{projectId}/readiness`<br>`GET /api/staff/installation-projects/{projectId}/readiness`<br>`POST /api/technicians/me/appointments/{appointmentId}/onsite-survey/conditions/confirm`<br>`POST /api/technicians/me/installation-projects/{projectId}/safety-check` |
| Retired quotation flows (20) | `GET /api/customers/me/quotations`<br>`GET /api/customers/me/quotations/{quotationId}`<br>`POST /api/customers/me/quotations/{quotationId}/accept`<br>`POST /api/customers/me/quotations/{quotationId}/reject`<br>`POST /api/customers/me/quotations/{quotationId}/revision-request`<br>`GET /api/manager/quotations/pricing-approvals`<br>`POST /api/manager/quotations/{quotationId}/pricing-approval`<br>`GET /api/quotations/pending-review`<br>`PUT /api/quotations/{quotationId}`<br>`POST /api/quotations/{quotationId}/confirm-survey-version`<br>`PUT /api/quotations/{quotationId}/document`<br>`POST /api/quotations/{quotationId}/issue`<br>`POST /api/quotations/{quotationId}/lines`<br>`DELETE /api/quotations/{quotationId}/lines/{lineId}`<br>`PUT /api/quotations/{quotationId}/lines/{lineId}`<br>`POST /api/quotations/{quotationId}/pricing-approval-request`<br>`POST /api/quotations/{quotationId}/revisions`<br>`POST /api/survey-requests/{surveyRequestId}/quotations`<br>`POST /api/survey-requests/{surveyRequestId}/quotations/generate`<br>`POST /api/technician/quotations/{quotationId}/payment` |
| Other retired steps (7) | `PUT /api/admin/knowledge-documents/{documentId}/audience`<br>`POST /api/customers/me/contracts/{contractId}/signed-document`<br>`POST /api/customers/me/installation-projects/{projectId}/equipment-substitution/approve`<br>`POST /api/installation-projects/{projectId}/acceptance`<br>`POST /api/manager/after-sales/pickup-items/{pickupItemId}/chargeable-replacement`<br>`POST /api/manager/contracts/{contractId}/technical-review/approve`<br>`POST /api/manager/contracts/{contractId}/technical-review/return` |

Removed / changed response and request fields: see the [Web handoff](SMARTSOLAR_FINAL_CLEANUP_WEB_HANDOFF.md) §2–3 (same for Mobile).

## 5. Data-loss inventory (irreversible after step 2)

| Object | Information that no longer exists anywhere after the drop | Preserved where |
|---|---|---|
| Collection cases / activities | Status history, channel, summaries, promised dates per activity, actor roles | Per case: status, amounts, dates, promised date, resolution, activity count, evidence file ids in `contract_event`; earliest notice in `overdue_notified_at`. Files stay in storage (`COLLECTION_EVIDENCE`) |
| Cash receipts | Full review reason / note beyond 300 chars | Number, amount, collector, collection time, photo id, reviewer, review time, start of the reason in `payment_event`; accepted receipts already on `payment_attempt`. Photos stay in storage |
| Refund records | Text beyond 600 (reason) / 300 (decision note) chars | Everything else as JSON in `after_sales_event`; PENDING "received but not applied" amounts already in `unapplied_payment` |
| Maintenance entitlements | Nothing of the row (all fields copied); **customer rights to unused visits** if any exist (guarded) | `after_sales_event` JSON per visit |
| Checklist items | PENDING untouched rows (defaults) | Decided rows in `installation_event`; evidence files stay |
| Readiness / safety / conditions / permits columns | The stored decisions and notes | Not copied (the decisions were recorded as installation / survey events when made); preflight §8 gives the counts |
| Slot offers | Offered intervals and their status | Not copied (preflight §6 counts; OPEN offers hold no capacity) |
| Permission catalog | Seeded codes | Not needed |

**Export before step 2 (owner, kept under the retention policy):** `pg_dump -Fc` of the whole database, plus a CSV per dropped table, e.g.
`\copy (SELECT * FROM refund_record) TO 'refund_record.csv' CSV HEADER`, and of the 17 columns with their keys, e.g.
`\copy (SELECT id, readiness_status, readiness_decided_at, readiness_decided_by_user_id, readiness_reason, readiness_round, safety_check_status, safety_check_note, safety_checked_at, safety_checked_by_user_id, safety_check_assignment_id FROM installation_project) TO 'installation_project_retired_columns.csv' CSV HEADER`.
Record each file's SHA-256.

## 6. Migrations and SQL

| Step | Migration | SQL (idempotent, generated with `dotnet ef migrations script … --idempotent`) | Old API compatible |
|---|---|---|---|
| Preflight | – | `guides/sql/final-schema-cleanup-preflight-readonly.sql` (READ ONLY, rolled back) | yes |
| 1 | `20261212192454_OverdueNotificationTracking` | `guides/sql/final-schema-cleanup-step1-overdue-notification.idempotent.sql` | **yes** (adds a nullable column + back-fill) |
| 2 | `20261212194100_FinalSchemaCleanup` | `guides/sql/final-schema-cleanup-step2-destructive.idempotent.sql` | **no** (drops what the old API maps) |
| Verify | – | `guides/sql/final-schema-cleanup-postmigration-verify-readonly.sql` (READ ONLY; every check `ok = true`) | – |

Step 2, in one transaction, never `CASCADE`:
1. **Guard** — raises and changes nothing while any of these is > 0: open periodic-maintenance requests; unused visits (AVAILABLE / BOOKED /
   NOT_COMPLETED) of PAID / ACTIVE / CANCELLATION_REQUESTED terms; MAINTENANCE terms AWAITING_PAYMENT / PAID / CANCELLATION_REQUESTED; COMMITTED /
   RECONCILIATION_REQUIRED bundled maintenance packages; ISSUED / REVISION_REQUESTED quotations with a maintenance package; PENDING_APPROVAL / APPROVED
   refund records not carried to `unapplied_payment`; SUBMITTED cash receipts. If the owner accepts the listed loss **in writing**:
   `SET smartsolar.final_cleanup_ack = 'ACCEPT_LISTED_LOSSES';` in the same session first.
2. Overdue back-fill again (cases opened by the old API after step 1).
3. Copies into the audit tables (§1), idempotent per source row.
4. `UPDATE service_package SET is_active = false … WHERE kind = 'MAINTENANCE'`.
5. Drops: FKs → tables (dependants first) → indexes / checks → columns.

Down: recreates the empty objects only (schema rollback); dropped rows return only from the backup / exports.

## 7. Deployment order (rehearsed locally) and rollback limits

1. Web and Mobile releases from the handoffs (they must stop calling the removed routes; until then those screens fail with 404).
2. **Step 1** while the current API (`eaea35b`) keeps running — rehearsed: the old API stayed healthy and all its reads returned 200.
3. Preflight; resolve or acknowledge every guard count; full backup + CSV exports + SHA-256.
4. **Maintenance window:** stop / scale to zero every instance of the old API (rehearsed: on the cleaned schema it still reports ready but its reads fail
   with "column … does not exist", so it must not run after step 2). Then **step 2** (the new API cannot serve before it: it answers 503 SCHEMA_NOT_READY
   until `FinalSchemaCleanup` is applied — rehearsed).
5. Start the new API → `/health/ready` 200 → post-migration verification → smoke tests.

Rollback: before step 2, roll the API back freely. After step 2 the old API works only after a restore from the backup (schema-only Down would bring
back empty tables and null columns, i.e. silent data loss for the old code).

## 8. Verification results

All local, on 2026-12-13, against disposable databases in a local PostgreSQL 17 container. Nothing ran against Supabase or production.

| Check | Result |
|---|---|
| Release build (solution, full rebuild) | 0 errors; 30 warnings, the same count as the baseline `eaea35b` (the earlier "0 warnings" came from incremental builds) |
| `dotnet ef migrations has-pending-model-changes` | no pending changes (the model matches `FinalSchemaCleanup`) |
| `git diff --check` (CRLF allowed at EOL) | clean; CRLF files kept CRLF |
| Inventory (measured with catalog queries, baseline → head) | tables 121 → 112, columns 1,757 → 1,631, indexes 593 → 537, FKs 339 → 303, checks 371 → 345, migrations 55 → 57 |
| Swagger | 501 → 443 operations (the 58 in §4) |
| Runtime references to dropped objects | `grep` over `src/` (migrations and the historical FK catalogs excluded): no table, column, DbSet or raw SQL refers to a dropped object; the only hit is the kept `unapplied_payment.legacy_refund_record_id` |

**Rehearsal** (`fsc_rehearsal`: the baseline schema seeded with collection cases and activities, refunds (1 APPROVED), SUBMITTED / ACCEPTED / REJECTED
receipts, OPEN / WITHDRAWN slot offers, a periodic-maintenance term with visits, decided checklist items, readiness / safety / conditions values):

1. Baseline API (`eaea35b`) healthy; every probe 200.
2. Step 1 applied while it ran: still healthy, all probes 200; `overdue_notified_at` back-filled from the earliest case.
3. New API on the step-1 schema: `/health/ready` and the APIs answer 503 `SCHEMA_NOT_READY` (it cannot serve before step 2).
4. Step 2 without acknowledgement: refused by the guard (1 APPROVED refund) and changed nothing. With `ACCEPT_LISTED_LOSSES`: applied; a second run is a no-op.
5. Verification script: all 9 checks `ok = true`; archives: 2 receipts, 2 refunds, 2 visits, 2 cases, 1 checklist item; kept-table counts equal to the
   preflight baseline.
6. Baseline API on the cleaned schema: still reports ready but its reads fail with 500 ("column i.readiness_decided_at does not exist") → it must be
   stopped before step 2 (§7).
7. New API: live / ready 200; every probe 200; every removed route 404 (405 where the path keeps another method); responses carry no collection /
   checklist / entitlement fields; `overdueNotifiedAt` and the finance `overdueInstallments` / `overdueCustomersNotified` present.
8. Overdue sweep: a newly overdue installment is notified exactly once over two ticks; back-filled installments are not notified again.

**Automated tests:** full suite (Release, local PostgreSQL / Redis / S3 / realtime fixtures):
**2,297 tests: 2,264 passed, 29 failed, 4 skipped. None of the 29 is caused by this cleanup:**

- 24 (one theory counts twice) also fail on the baseline `eaea35b`, with the same errors: off-site repair and equipment lifecycle (unit, endpoint, E2E, one Postgres
  concurrency test), feasibility / survey amendment / Sales terminal state, PerPanel TC21 / TC24, the two V4 migration continuation tests, and
  `PostgresCustomerToInstallationTests`. For the V4 tests, the baseline copy's stale `LatestMigration` constant was corrected so they reach the same
  point.
- 1, `LiveRealtimeContainerTests`, fails identically on the baseline: the local realtime container runs an image built on 2026-12-11. A current
  image was not built (the brief forbids image builds).
- 4 failed under load in the 72-minute run (Npgsql timeouts, JWTs expired after 3–5-minute tests) and pass when rerun on their own:
  - `OptInPagingEndpointsTests` (knowledge documents);
  - `SchedulingEndpointsTests.Role_boundaries…`;
  - `PostgresBundledCashTests.E2E_09`;
  - `PostgresSystemSettingsTests.Concurrent_updates…`.

The PostgreSQL integration subset (194 tests) was also run on its own: after the fixes listed below, only the 4 baseline failures above remain.
Tests changed by this cleanup:
- deleted with their removed features: collections, cash receipts, slot offers, maintenance booking / notices / delay, legacy checklist / receipt rows,
  the per-panel maintenance race;
- rewritten to the new rules: overdue notice dedup, bundles refused, per-panel disaster instead of maintenance, migration-history tests stopping
  before `FinalSchemaCleanup` or skipping the dropped tables, and head counts (303 FKs, 22 hardening FKs, 34 normalised FKs);
- new: the guard refuses and then archives with acknowledgement (`PostgresSimplifiedInstallationMigrationTests`), and periodic maintenance can no
  longer be sold.

**Workflows covered** (by the tests above and the rehearsal): customer request → survey → automatic quotation → contract signing (in-app) → 30/70
installments (PayOS, direct technician cash, legacy Admin cash) → installation scheduling, assignment, start, completion, acceptance, rework →
overdue detection / notice / late payment → handover → warranty, warranty replacement and off-site return → per-panel disaster protection (purchase,
claims) → paid repair and one-time maintenance quotations with technician cash → unapplied money and reconciliation → dashboards, finance overview and
reports → knowledge base → realtime notifications → JWT role authorization (no permission catalog).

## 9. Owner decisions and blockers

**Must be decided or done before step 2 in production (owner):**

1. **Run the preflight on production** (`final-schema-cleanup-preflight-readonly.sql`). Every count in this plan comes from local data; production
   counts are **NOT VERIFIED**.
2. **Guard counts.** Resolve each one (finish or cancel the open maintenance requests and terms, settle or carry the open refunds, decide the SUBMITTED
   receipts), or accept the listed loss **in writing** and run step 2 with `ACCEPT_LISTED_LOSSES`. **Unused periodic-maintenance visits of paid terms
   are customer rights:** if the preflight shows any, the owner decides how they are honoured (for example as one-time maintenance jobs, or a
   goodwill credit) before they are archived.
3. **Backup and exports** (§5) with SHA-256, kept under the retention policy. After step 2 these are the only copy of the dropped rows.
4. **Web and Mobile releases** from the handoffs. Web `b3e1902` still calls the collection, cash-receipt and maintenance-booking routes and reads
   removed fields; Mobile `ee783f6` calls no removed route but reads the receipt fields and offers the MAINTENANCE kind in its package cart.
5. **Maintenance window:** stop every instance of the old API before step 2 (rehearsed: it fails on the cleaned schema).
6. **Owner confirmations:**
   - the overdue notice wording (§3);
   - whether `ONE_TIME_MAINTENANCE` stays (kept as a separate paid job, not periodic maintenance).
7. **Final approval to apply step 2 in production**, then to commit, push, build the image and deploy. None of these was done.

**Known, not caused by this cleanup:**

- Tests that already fail on the baseline `eaea35b`, identically: off-site repair and equipment lifecycle (unit, endpoint, E2E and one Postgres
  concurrency test), the feasibility / survey-amendment / Sales terminal-state tests, PerPanel TC21 / TC24, the two V4 migration continuation tests
  (`CONTRACT_NOT_FINALIZED` / `CONTRACT_SIGNING_NOT_READY` after the migration), and `PostgresCustomerToInstallationTests` (it writes today's
  `survey_request.origin_pickup_item_id` into an old schema).
- Customer reschedule of a one-time maintenance moves the request from SCHEDULED to READY_FOR_WORK even at the inspection stage (pre-existing).
- The older operator scripts in `guides/sql/` (Business V4, simplified installation, simplified survey) read tables this cleanup drops: they are
  historical and work only on a database before step 2.

**Follow-ups (not blocking):**

- The combined contract + package checkout is now unreachable (no package can be bundled with the contract any more); the code path can be removed in a
  later simplification.
- The retired Sales-quotation handler methods are no longer reachable over HTTP and are kept only for existing test fixtures. Remove them with those
  fixtures later.
- No test covers warranty-extension purchases yet. That branch is still in progress.

## 10. Release checkpoint (2026-12-13): the 29 failures of the full run

The full suite was **not** rerun; full regression is deferred until the owner approves it. Each row uses the TRX of the full run plus targeted reruns.

| Failures | Baseline `eaea35b` | Now (targeted) | Root cause | Action |
|---|---|---|---|---|
| Feasibility ×6:<br>• `AutomaticQuotationTests` (2 cases)<br>• `QuotationIntegrityTests.Conditions…`<br>• `SalesTerminalStateTests.Sales_closes…`<br>• `ApprovedQuotationPolicyTests.A_not_feasible…` | fail | pass | Tests were outdated against `59ee16b`: the conclusion is derived from the criteria, and FEASIBLE_WITH_CONDITIONS is refused | Fixture sends a NOT_SUITABLE criterion. The conditional case became a refusal test plus a historical-draft review-note test |
| `OnSiteSurveyTests.Completed_surveys…` | fail | pass | **Defect:** `Merge` passed the amendment's null conclusion through, so an empty amendment created a new survey version | Fixed `OnSiteSurveyHandlers.Merge` |
| Off-site return ×7:<br>• `OffSiteRepairTests` ×5<br>• `OffSiteWarrantyE2ETests.E2E2` / `E2E3`<br>• `OffSiteRepairEndpointsTests` | fail | pass | Tests were outdated against `45e0452`: the customer books the return before the visit. One test also cleared the item's device, which a newer rule rejects first | Helper books the return; test premises corrected |
| Equipment lifecycle ×4:<br>• `EquipmentLifecycleTests` ×2<br>• `EquipmentVisibilityEndpointsTests`<br>• `OffSiteWarrantyE2ETests.E2E_E` | fail | pass | Tests encoded the automatic replacement that `45e0452` removed, and the test context omitted the diagnosis service that production DI always injects | Context injects `WarrantyDiagnosisService`; tests rewritten to the new policy (free replacement only when eligible, otherwise `RESOLUTION_REQUIRED`) |
| `PostgresOffSiteRepairTests.Concurrent_not_repaired…` | fail | pass | Same as above: it counted the retired `REPLACEMENT_INITIATED` event | Counts `OFF_SITE_REPAIR_FAILED` once |
| `PerPanelServicePackageTests` TC21 / TC24 | fail (same messages) | fail (not rerun after the first check) | Tests outdated against `2026-12-10`: disaster protection covers the full contract only, and these tests also buy per-panel maintenance | **Open:** test rewrite needed; no product defect found |
| `PostgresContractSigningAndCashV4Tests` ×2 | fail (same, after fixing the baseline copy's stale constant) | fail | Pre-existing: the stored technical fingerprint includes the warranty-schedule fingerprint, whose format changed after V4, so contracts finalized before that now report `CONTRACT_NOT_FINALIZED` | **Owner decision:** re-finalize in-flight drafts, or accept the older fingerprint format |
| `PostgresCustomerToInstallationTests` | fail | fail | Test fixture: it writes today's `survey_request.origin_pickup_item_id` into an old schema | **Open:** fixture rewrite (seed at head, then rewind) |
| `LiveRealtimeContainerTests` | fail | fail | Environment: the local container image is from 2026-12-11; building a new image is out of scope | Needs a current image |
| Load ×4:<br>• `OptInPaging`<br>• `SchedulingEndpoints.Role_boundaries…`<br>• `PostgresBundledCash.E2E_09`<br>• `PostgresSystemSettings.Concurrent…` | — | pass when run alone | Timing under load: Npgsql timeouts, and 15-minute JWTs that expire inside slow tests | None (not caused by this cleanup) |

**Fixes found in this checkpoint:**
- **Warranty extension:**
  - Multi-panel orders were accepted and then failed at checkout or payment. The purchase step now enforces one panel per order.
  - A renewal was restarted at the original warranty end. It now continues the renewed term.
  - A term whose original warranty had already ended threw at settlement. It now starts once the extension is paid.
- **Survey:** the amendment merge (above).

New tests: `WarrantyExtensionPurchaseTests`, 5 tests covering package rules, purchase alone, one panel per order and unit price, payment and term start, overlap, and ineligible panels.

