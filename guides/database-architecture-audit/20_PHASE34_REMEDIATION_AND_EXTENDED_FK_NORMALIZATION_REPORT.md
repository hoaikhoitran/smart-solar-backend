# 20 — Phase 3/4 remediation and extended semantic FK normalization

**For:** the project owner, deciding on approval. **Date:** 2026-12-04. **Baseline:** branch `feat/domain-fk-normalization`, HEAD `406624e`.

All work is uncommitted in the working tree. Nothing was applied to production, committed, pushed or deployed. The production database was only
read, through SELECT-only READ ONLY transactions.

This report supersedes the production-state statements of report 18 and replaces its manifest `18c` with `20a` and `20b`.

**Final status: PARTIAL.**
- **Implemented:** every candidate proven safe.
- **Blocked:** one extended customer candidate, `iot_device_binding`, because existing behaviour depends on it. The 3 technician FKs blocked in Phase 4 stay
  blocked, as instructed.
- **Result:** 87 FKs reference `user_account`, against the optional target of 86.
- **Findings:** no business regression, no weakened assertion, and an identical API contract.

## 1. Production baseline (verified read-only, 2026-12-04)

| Fact | Production |
|---|---|
| Migrations | last = `20261203185505_LegacySchemaCleanup`, preceded by `20261203164330_DatabaseIntegrityHardening` (both applied, as the owner stated) |
| Phase 3/4 and extended migrations | not applied (0 of 4) |
| Tables / FKs / FKs → `user_account` / tables referencing `user_account` | **110 / 334 / 117 / 73** |
| Hardening composites carrying the ownership marker | 26 |
| Unvalidated constraints, invalid indexes, indexes | 0, 0, 527 |
| `technician_profile` rows / TECHNICIAN-role users | 44 / 45 |
| `customer` rows / CUSTOMER-role users | 3 / 17 (customer-role users without a customer row exist, so rows can't be assumed) |
| Values of the 16 implemented candidates without the target row | 0 in every column (`19a` X02 and X03) |
| Lock risk on affected tables | 0 sessions |

Report 18's statement that hardening and legacy cleanup were not deployed is stale.

## 2. Before / after statistics (verified)

| Database | Tables | FKs | → `user_account` | → `technician_profile` | → `customer` | Indexes | Unvalidated |
|---|---|---|---|---|---|---|---|
| Production / prod copy, today | 110 | 334 | 117 | 3 | 1 | 527 | 0 |
| Prod copy after Phase 3/4 (report 18) | 110 | 293 | 103 | 11 | 1 | 527 | 0 |
| **Prod copy after the extended migrations** | **110** | **293** | **87** | **20** | **8** | **527** | **0** |
| Empty database migrated to head | 108 | 289 | 87 | 20 | 8 | 521 | 0 |

- The optional target was 86. The difference is `iot_device_binding.customer_user_id`, which is BLOCKED (§4).
- The 2 extra tables in the production copy are the RAG tables.

## 3. Extended technician normalization: 9 of 9 retargeted to `technician_profile(user_id)`

Every writer is a technician tied to a row whose FK already requires `technician_profile`. No new prerequisite is introduced.

| Column | Writers (code) | Guarantee |
|---|---|---|
| cash_receipt_submission.collected_by_user_id | `PaymentService.SubmitCashReceiptAsync`, called for the assigned technician of the installment (`InstallmentPaymentHandlers`) or of the service visit (`ServiceQuotationOnSite`) | responsible technician or visit technician → profile FK |
| installation_material_usage.recorded_by / updated_by | `InstallationMaterialHandlers` via the current-assignment guard | `installation_assignment` → `fk_installation_assignment_technician_profile` |
| installation_evidence.added_by_user_id | `InstallationHandlers.AddEvidenceAsync` (`VisibleAssignmentAsync`) | same |
| installed_asset.registered_by_user_id | `InstallationHandlers` (assignment); after sales: `TechnicianServiceHandlers` (visit technician); substitution copies the original value | assignment, visit, or an already valid value |
| installation_acceptance.requested_by_user_id | `InstallationHandlers.ReportCompletionAsync` (assignment) | assignment |
| service_item.reported_by_user_id | `TechnicianServiceHandlers` (visit technician) | `service_visit` → profile (Phase 4) |
| onsite_survey_attachment.added_by / onsite_survey_amendment.author | `OnSiteSurveyHandlers`: the appointment's assigned technician, with the report already existing | assignment needs `TechnicianEligibility`, whose days load from `technician_profile` (none → TechnicianInactive); the report's technician FK requires a profile |

- `technician_profile` rows are never deleted, so role removal and account disabling keep working.
- **Empirical check:** with all candidates retargeted, the 2038 non-PostgreSQL tests showed 0 failures attributable to these 9.

## 4. Extended customer normalization: 7 of 8 retargeted to `customer(user_id)`

**Root guarantee, enforced by the database:**
- `property_site` has no user column. It references `customer(id)` by FK, and survey requests take their owner from the property site.
- `CreatePreSurvey` and `CreatePropertySite` refuse without a customer row.
- Customer rows are never deleted.

Every implemented column derives its value from that owner:

| Column | Source of the value | Decision |
|---|---|---|
| dispatch_request.customer_user_id | survey-request owner (`DispatchService` checks `context.CustomerUserId`) | RETARGETED |
| quotation.customer_user_id | `source.CustomerUserId` (survey request / original quotation) | RETARGETED |
| payment_attempt.customer_user_id | contract owner (every `PaymentService` path checks `contract.CustomerUserId`); retail packages require an owned contract | RETARGETED |
| refund_record.customer_user_id | `attempt.CustomerUserId` | RETARGETED (0 rows in production) |
| sales_task.customer_user_id | the request or entitlement customer (project owner) | RETARGETED |
| installation_equipment_substitution.customer_user_id | project owner (nullable, unchanged) | RETARGETED |
| selected_simulation.selected_by_user_id | `[Authorize(Roles = Customer)]`, and the selector must own the pre-survey | RETARGETED |
| iot_device_binding.customer_user_id | the owner frozen at binding time (H17). 19 existing IoT tests (`IotBindingTests`, `IotTelemetryTests`, `IotEndpointsTests`, `ProductionHardeningTests` ingest) bind devices for customers without a customer row | **BLOCKED**; relationship kept on `user_account` |

**The principal key.** EF needs a key on `customer.user_id` to use it as a principal.
- The existing unique index `IX_customer_user_id` becomes the unique constraint **of the same name, backed by the same index**, using `ADD CONSTRAINT … UNIQUE USING INDEX`.
- No index is added or removed, and a 23505 still names `IX_customer_user_id`.
- EF maps it as `HasAlternateKey(...).HasName("IX_customer_user_id")`. No code changes `Customer.UserId`, so its read-only-after-insert status is harmless.

**Chains ending at `quotation.customer_user_id`.** The 6 Phase 3 coverage chains for `customer_user_id` now end at `customer(user_id)`, which continues to
`user_account(id)` through `FK_customer_user_account_user_id`.
- The guarantee is stronger: a customer row must exist, and that row's user must exist.
- The migration verifies the continuation, and the strengthened catalog test asserts it.

## 5. Migrations (additive; no existing migration edited)

| Migration | Content |
|---|---|
| `20261204044736_TechnicianActorForeignKeyNormalization` | 9 retargets |
| `20261204044819_CustomerDomainForeignKeyNormalization` | 7 retargets, plus the `IX_customer_user_id` index → constraint conversion |

**Shared mechanism.** Both run on `ForeignKeyRetargetSql`, the reviewed pattern of `TechnicianDomainForeignKeyNormalization` parameterized by principal:
1. **Guard:** refuses before any DDL, and counts values without the target row.
2. **Build:** adds the constraint `NOT VALID` under `fkrt_*` and marks it.
3. **Validate:** without ACCESS EXCLUSIVE.
4. **Swap:** in one short transaction, with `lock_timeout` set to 2 s when `user_account` is locked and 5 s otherwise.
5. **Verify:** in the same transaction as the `__EFMigrationsHistory` row.

**Down** reverts only objects carrying the migration's marker:
- each constraint returns to its exact previous definition;
- the key returns to the identical plain unique index.

**Constraints on both migrations:**
- names, columns, nullability, RESTRICT / NO ACTION, indexes and data are all unchanged;
- no CASCADE, no DROP TABLE or COLUMN, no RLS or grant change;
- both directions are re-runnable after an interruption.

**Model and drift.**
- EF generated both migrations, so the Designer files and snapshot are EF's.
- `has-pending-model-changes` reports no changes.
- Seven EF convention names are pinned with `HasConstraintName`.
- Removed FKs cannot reappear: the create script excludes them (asserted by a test).

**Rollback order.** Roll back these two migrations first, then Phase 4, then Phase 3, and only then `15b` (hardening). `LegacySchemaCleanup` is irreversible.

## 6. The 28 pre-existing PostgreSQL failures: exact inventory and resolution

All 28 came from the committed `LegacySchemaCleanup`. Report 18's categories covered only 26. The exact inventory:

| Category | Tests | Resolution |
|---|---|---|
| A. A Down crossing `LegacySchemaCleanup` threw `NotSupportedException` | 16 | the database is created by migrating **forward** to `LastReversibleMigration` (`DatabaseIntegrityHardening`), and Downs start there. Forward Ups to head are kept, so the irreversible migration is still exercised in the forward direction |
| B. An expected Down-refusal message was masked by that exception | 4 | same; each migration's own refusal is asserted again, unchanged |
| C. Expected `DatabaseIntegrityHardening` as the last migration | 4 | Up to the migration under test only |
| D. Pending-migration lists lacked `LegacySchemaCleanup` | 2 | list completed |
| E. 358 FKs asserted at head | 1 | 358 is still asserted, on a database migrated forward to hardening; head is asserted separately: 289 = 358 − 28 (legacy cleanup) − 41 (Phase 3) |
| F. Retained `service_area` FKs, shift exclusion constraint and retained obsolete tables expected | 1 | now asserted **absent** (columns, tables and constraint dropped by the cleanup) |

**Shared helpers:**
- `PostgresTestDatabase.LastReversibleMigration` / `IrreversibleMigration` constants;
- optional `upToMigration` on the `WorldAsync` helper, which still checks the pending schema.

**Integrity:**
- No business or negative assertion was removed or loosened.
- The migration-history lists were completed with the new migrations.
- **New:** `The_irreversible_legacy_cleanup_refuses_rollback_before_any_change` checks that `NotSupportedException` is thrown, the catalog is unchanged, and the history still ends at `LegacySchemaCleanup`.

## 7. Strengthened coverage test (PostgresPendingSchemaConstraintTests)

**Catalog test.** Every hop of every Phase 3 coverage chain is checked against `pg_constraint`:
- it is the named FK on its own table, validated and NOT DEFERRABLE;
- the hop column's **ordinal position** in `conkey` maps to the expected principal column in `confkey`, on the expected principal table;
- a hop retargeted later must point at the new principal's `user_id`, which must continue to `user_account(id)`.

**Enforcement test.** The orphan value must be rejected by **exactly** the first hop, not by "any composite over the column".
- Nine columns are pinned to the named composite that PostgreSQL checks first. In 8 of them the column belongs to a key referenced by another table's composite, for example `service_request(id, project_id)` ← `installed_asset`; in 1 (`installation_project.survey_request_id`), another composite on the same table includes the column.
- Each pinned constraint is asserted to be a validated, immediate composite over that column.
- All mismatches are reported together.
- The threshold (≥ 90) and the 128 FKs exercised are unchanged.

## 8. Rate-limit failure (investigated separately)

- **Root cause:** ASP.NET's fixed-window limiter replenishes on a timer, not relative to the first request. When a replenishment tick falls between a test's two requests, the second request gets a fresh permit and reaches validation, returning 400 instead of 429. Under full-suite load the gap between the requests grows to seconds, which makes this likely.
- **Fix (test configuration only):** `WindowMinutes = 60` for that test's own limiter in three tests:
  - `CatalogRateLimitTests` × 2;
  - `EndpointRateLimitCoverageTests.An_exhausted_portal_budget…`.

  Their assertions are unchanged.
- **Left unchanged:** `Portal_read_limit_is_per_user_with_an_enveloped_429_and_retry_after`, because it asserts a 1–60 s `Retry-After`, which depends on the 1-minute window. An attempted change was caught by the full run and reverted. A small residual timing risk remains for that one test under heavy load.

## 9. Verification results

| Check | Result |
|---|---|
| Final full Release run (PostgreSQL + Redis) | 2221 tests: 2212 passed, 1 failed, 8 skipped. The failure was caused by the window change of §8, since reverted; the rerun of all rate-limit tests gave 47 passed, 2 skipped (Redis-only) |
| Baseline (HEAD) | 2215 tests: 2178 passed, 29 failed, 8 skipped |
| PostgreSQL subset | **183 / 183 passed** (baseline 149 / 177); the 6 new tests pass |
| New tests | `PostgresExtendedForeignKeyNormalizationTests` (3): Up/Down/Up exact catalog, guards, ownership refusals, retry after interruption, key conversion, chain continuation, Legacy rollback refusal. Plus 3 in `PostgresForeignKeyNormalizationTests` |
| Empty database → head | clean, twice (`dotnet ef database update`; OpenAPI capture) |
| Production copy, isolated: Legacy → head → Legacy → head | 334 → 293 → 334 → 293 FKs. Catalog after Down identical to before Up, and Up again identical to the first Up. Row counts identical in every table. 527 indexes throughout. `19a` / `19b`: 0 errors, every expected value met |
| Model drift | none (`has-pending-model-changes`) |
| Recreation of removed FKs | none (create-script assertions; annotation-aware generator) |
| API contract | OpenAPI **byte-identical** to the baseline: SHA-256 `d045f52627c27f05230860eb443036562f94ecb6ff3feb2f8331577f63e843ea` (366 paths, 407 operations) |
| Business code | no handler, controller, DTO, validator, policy, module or entity changed (`git diff --name-only`); line endings preserved |

## 10. ERD and data dictionary (not edited in Lucidchart or Google Docs)

- `20a_physical_fk_manifest.csv`: the **293 actual PostgreSQL FK constraints**, exported from the migrated production copy. Each row gives columns, nullability, principal, rules, deferrability, validation, and the creating migration where a migration marked it. The physical ERD must draw exactly these and nothing else.
- `20b_logical_only_relationships.csv`: the 41 relationships without a constraint. Each row gives the physical chain that enforces it at head, and every hop is verified to be a physical constraint. These must **not** be drawn as physical FK connectors; document them separately, for example in a logical view or the data dictionary.

## 11. Deployment and rollback (owner approval required)

1. **Before the window:**
   - take a backup (doc 17);
   - identify the deployed builds (runbook 15 §2);
   - run `18a` and `19a` read-only. Expected: every count 0, the key in the expected state (`19a` X04), and no blocking sessions.
2. **Apply in order:** `RedundantForeignKeyReduction` → `TechnicianDomainForeignKeyNormalization` → `TechnicianActorForeignKeyNormalization` → `CustomerDomainForeignKeyNormalization`.
3. **Verify:** run `18b` and `19b`. Expected: 293 / 87 / 20 / 8, everything validated, no `fkrt_*` left.
4. **Deploy the matching build**, then confirm `/health/ready` on HTTP and HTTPS.
5. **Rollback:** `dotnet ef database update 20261203185505_LegacySchemaCleanup` with the same build. It reverts the four migrations in reverse order, using their ownership-safe Downs.

**Compatibility.** Older builds stay compatible: no module or API code changed, and every write they make satisfies the new constraints by the same code paths.

## 12. Remaining blockers and owner decisions

1. Approve or reject the four migrations. Nothing is applied.
2. **Blocked, needing a business change you have not authorized:**
   - `iot_device_binding.customer_user_id`;
   - `technician_unavailable_period.technician_user_id`;
   - `technician_appointment.assigned_technician_user_id` / `reserved_technician_user_id`.
3. Deployed-build identification (runbook 15 §2) is still open.
4. RLS hardening (Phase 5) has not been started, as instructed.
