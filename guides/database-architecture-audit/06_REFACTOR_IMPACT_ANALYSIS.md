# 06 — Refactor impact analysis

**Audience:** backend, FE/Mobile and deployment owners. Every change below is a **proposal**; nothing is implemented. Identifiers H\*, K\*, L1, N\*, R\*
and T1 refer to `07_PROPOSED_DATABASE_DESIGN.md`.

## 1. Deployment context that constrains every option

- **Older API build on the shared database.** An API build older than HEAD has been observed running against the shared database. Any change must keep
  that build working until it is retired.
  - **Additive constraints (S1)** are compatible: the older build already writes consistent values.
  - **Column drops (N\*, R\*)** are not compatible until the older build is gone, so they need an expand → contract sequence.
- **Migration approval.** Migrations are applied only with explicit approval, after a verified backup and a rehearsal on a restored copy.
- **Raw SQL is invisible to EF.** Composite FKs created by raw SQL are not tracked by `has-pending-model-changes`; the existing
  `fk_payment_attempt_item_attempt_contract` is an example. Prefer EF alternate keys where the relationship is already modelled.

## 2. Scenario 1 — integrity hardening (H1–H26, K1–K14; optional T1)

| Area | Impact |
|---|---|
| Database | +14 unique indexes, +26 FKs (+1 optional trigger). Created `CONCURRENTLY` / `NOT VALID` then `VALIDATE`: no long write lock. Storage: one extra B-tree per key, each containing 2–3 UUIDs |
| Backend source | `InstallationConfigurations.cs`, `ContractConfigurations.cs`, `QuotationConfigurations.cs`, `AfterSalesConfigurations.cs`, `PaymentConfigurations.cs`, `PaymentPlanConfigurations.cs`, `SchedulingConfigurations.cs`, `OnSiteSurveyConfigurations.cs`, `IotMonitoringConfigurations.cs`, `DispatchConfigurations.cs` (alternate keys + composite FKs), plus one migration. **No handler, DTO or controller change** |
| Error mapping | A violation raises `23503`. `TransactionalUnitOfWork.SaveChangesAsync` maps only unique (`23505`) and exclusion (`23P01`) violations today. Because all write paths already write consistent values, `23503` would surface as a 500 only for a genuine bug. Optional: map `23503` on these constraints to a stable 409 code |
| Business workflows | None change. All write paths (05, "Application paths") already satisfy the constraints |
| API / DTO | None |
| FE / Mobile | None |
| Existing data | Must satisfy the constraints. Run Q01–Q34 read-only first; repair any row before `VALIDATE` |
| Performance | Each insert/update of a child row does one extra index lookup on the parent key; no measurement taken. Reads unchanged |
| Rollback | `ALTER TABLE … DROP CONSTRAINT` / `DROP INDEX` (instant, no data loss) |
| Regression tests | One PostgreSQL test per H that writes an inconsistent row and expects `23503`, reusing the probe pattern in 05; full suite with PostgreSQL; migration tests that hard-code migration names |
| Risk / effort | Low risk; ~2–3 days including the PostgreSQL tests and a rehearsal on a restored copy |

## 3. L1 — legacy cleanup (10 tables, 9 columns, 28 FKs)

| Area | Impact |
|---|---|
| Database | Drop the 10 tables and 9 columns of F-04. −28 FKs (−11 to `user_account`), −10 tables, −1 exclusion constraint (`ex_installation_shift_assignment_no_overlap`) |
| Backend source | Delete the two "stays until the cleanup draft" comments; one migration. No entity, handler or DTO references them |
| Older API | The older build observed on the shared database (2026-11-17) is later than the model removal (`20261016161547`), so it does not use these objects. **Verify the exact deployed image before applying** |
| Existing data | Run Q44 on every live database. Export rows (e.g. historical simulations, travel estimates) if the owner wants them archived |
| Rollback | `Down` can re-create empty tables and columns only. Restoring data requires the backup or export: **irreversible without it** |
| Tests | Migration tests that list migrations; a catalog test asserting the legacy tables are gone |
| Risk / effort | Low technical risk, irreversible data loss if not exported; ~1 day + rehearsal |

## 4. Scenario 2 — targeted normalization (L1 + N1–N8 + remaining hardening)

| Change | Affected source | Affected API | FE / Mobile |
|---|---|---|---|
| N1, N2 `contract_collection_case.contract_id` / `customer_user_id` | `PaymentPlanEntities.cs` (`ContractCollectionCase`), `PaymentPlanLedger.cs:268`, `ContractUnitOfWork.PaymentPlan.cs:59,70`, `FinanceOverviewQueries.cs:47`, `CollectionHandlers.cs:185` | `GET /api/collections…` (`CollectionCaseView.contractId`, `customerUserId`), `/api/admin/finance` overview | No change if the view keeps both fields (computed through the installment) |
| N3 `contract_signed_page.contract_id` | `PaymentPlanEntities.cs`, `PaperSignatureHandlers.cs:101,112,133,150,196`, `ContractUnitOfWork.PaymentPlan.cs:39-40` | `GET /api/contracts/{contractId}/signature-sets`, `…/signed-pages/{fileId}/url` | None (route keeps `contractId`) |
| N4, N5 `installation_equipment_substitution.contract_id` / `quotation_id` | `InstallationEntities.cs`, `InstallationEquipmentHandlers.cs:72,157` | `GET /api/installation-projects/{id}` (`equipment.history[].quotationId`) | None if computed |
| N6 `installation_schedule_proposal.project_id` | `InstallationScheduleEntities.cs`, `InstallationScheduleHandlers.cs:512,535` | `GET /api/customers/me/contracts/{contractId}/installation-schedule`, technician / manager schedule lists (`projectId`) | **FE reads `projectId`** (tests use it too): it must stay in the DTO, computed via the 1:1 project |
| N7 `contract_service_package.subscription_id` | `ContractConfigurations.cs` (`ck_contract_service_package_provisioned` must change to a join-free status rule), `PanelCoverage.cs` provisioning/reconciliation | `BundledPackageView.subscriptionId` (staff) | None if computed |
| N8 `user_account.avatar_file_id` | `UserAccount.cs`, `UserAccountConfiguration.cs:64` | none | none |

| Area | Impact |
|---|---|
| Migration | **Expand/contract:** (1) deploy code that stops reading the columns while still writing them; (2) retire the older API build; (3) migration that drops the columns. Data: none to migrate (derivable) |
| Performance | Collection list and signed-page reads gain one join on an indexed FK; schedule views gain one lookup by the unique `installation_project.contract_id`. Not measured |
| Rollback | Re-adding the columns needs a backfill from the derivation paths: possible, because the values are derivable |
| Tests | Collection, signature, substitution, schedule and package suites; HTTP contract tests for the computed fields; PostgreSQL migration tests |
| Risk / effort | Medium; ~4–6 days. **Benefit:** −6 FKs and 6 fewer copies to keep consistent, versus hardening them in S1 at near-zero cost |

## 5. Scenario 3 — comprehensive refactoring (S2 + R1 + R2), not recommended

| Area | Impact |
|---|---|
| R1 (drop 12 denormalized columns) | Every customer authorization path changes:<br>• `InstallationHandlers.cs:828,837`<br>• `ServiceCustomerHandlers.cs:33,448,648`<br>• `AfterSalesUnitOfWork.cs:74`<br>• `IotTelemetryHandlers.cs:139`<br>• `InstallationUnitOfWork.ListForCustomerAsync`<br>• schedule, dispatch and appointment queries<br><br>~150 references; DTOs `InstallationStaffView`, `InstallationScheduleView`, service-request views and receipts lose stored fields (computed instead). The exclusion and travel logic that read `technician_appointment.property_site_id` needs a join |
| R2 (technician FKs → `technician_profile`) | Configuration-only change for 11 FKs; requires Q33 = 0 live. Any staff/admin user ever stored in those columns without a profile blocks the migration |
| FE / Mobile | None if every DTO field is preserved; otherwise breaking |
| Migration | Expand/contract across several releases; heavy rehearsal |
| Performance | Customer list endpoints add 1–3 joins per row set (project → contract, request → project). Not measured; the 50-VU p95 budget would need re-measurement |
| Rollback | Backfill possible, but multi-release |
| Risk / effort | High; 2–3 weeks. Correctness gain over S1: none |

## 6. Business behaviour preserved in all scenarios

None of the changes above alter any workflow listed in the request:
- authorization by role;
- pre-survey and on-site survey; scheduling and dispatch;
- technician quotation, contract and paper signature;
- 30/70 payments, PayOS, cash receipts with Sales/Admin approval;
- installation, substitution, materials and assets; acceptance and handover;
- warranty, repair, maintenance and disaster packages; refunds and collections;
- IoT, KB/RAG, SignalR, audit history.

S1 only refuses rows that are already impossible through the application. S2 and S3 change storage, not behaviour, provided the computed DTO fields are
kept.
