# 01 — Executive summary: database normalization and FK architecture audit

**Audience:** the project owner. **Date:** 2026-12-03. **Scope:** audit only; no code, schema or data was changed.

> **Update 2026-12-03 (final pre-implementation review):** superseded where it conflicts with `10_INTEGRITY_HARDENING_DDL.md`, `11_LIVE_READ_ONLY_PREFLIGHT.md`, `12_FINAL_IMPLEMENTATION_PROPOSAL.md` and `13_LEGACY_CLEANUP_PLAN.md`. Corrections:
> - The cleanup draft **does exist** (`guides/sql/business-rules-cleanup-draft.sql`); this document wrongly called it missing.
> - H17 is deferred; H20 and H21 are redefined.
> - The design now has **16** parent keys.
> - `avatar_file_id` cannot be dropped by SQL alone.

## Baseline (verified)

| Item | Value |
|---|---|
| Branch / HEAD | `feat/sales-payment-confirmation` / `23b54a7` (working tree clean before the audit) |
| Latest migration | `20261130175622_InstallationMaterialUsageAndRequestKeys` (40 migrations) |
| EF entity types / DbSets | 108 / 98 |
| Physical tables | **118** (10 are no longer in the EF model) |
| Foreign keys | **332**:<br>• 303 in the EF model<br>• 1 raw-SQL composite<br>• 28 on legacy schema outside the model |
| FKs → `user_account` | **128**, from **82** tables (all indexed) |
| Other constraints | 5 composite FKs, 4 exclusion constraints, 4 triggers, 327 check constraints, 118 non-PK unique indexes, RLS on 39 tables |

Method:
- **Catalog:** a disposable PostgreSQL 17 migrated to HEAD (catalog queries), and a diff against `AppDbContextModelSnapshot.cs`.
- **Code:** source review of every write path of the candidate columns.
- **Probes:** a temporary probe (since deleted) that built two real installations with the production handlers, then wrote 20 deliberately inconsistent
  rows inside rolled-back savepoints.

## Assessment

The relational design is **sound and deliberate**:
- Aggregates are clear (survey → quotation → contract → installation → after-sales).
- Copied columns are written once from an immutable parent.
- Audit actors are recorded consistently.
- Integrity is already enforced in several hard places: exclusion constraints for technician capacity, payment-plan triggers, and a composite FK for
  payment items.

The concentration of FKs on `user_account` reflects one identity table for every role and heavy auditability: 75 of the 128 are actor columns. That is
**not a defect**.

The confirmed problems are **enforcement gaps and dead schema**, not a wrong normalization:

1. **F-01 (HIGH)** — Ownership and location copies are not tied to their parent by the database.
   - Affected: the `customer_user_id`, `survey_request_id` and `property_site_id` copies on project, contract, quotation, service request, subscription,
     schedule proposal and payment attempt.
   - These copies **are** the customer authorization data. PostgreSQL accepted every inconsistent probe.
   - No application path writes such a row today; the risk is manual SQL, repair scripts or a future bug.
2. **F-02 (MEDIUM)** — Cross-record references are not pinned to the same parent: a suspected asset or replacement from another project, a signed page
   of another contract's signature set, a cash receipt of another installment/request, and others.
3. **F-03 (MEDIUM)** — Pointers without an FK:
   - `contract_installment.current_payment_attempt_id` (a random UUID was accepted);
   - the `contract_service_package.subscription_id` back-pointer, which duplicates the authoritative FK in the other direction.
4. **F-04 (MEDIUM)** — Retained legacy schema:
   - 10 tables, 9 columns and 28 FKs (11 to `user_account`) are physically present, unused by code and outside the EF model.
   - The "cleanup draft" that `guides/database-migration-business-rules-redesign.md` refers to is not in the repository.
5. **F-07 (LOW)** — `user_account.avatar_file_id` is unused and unconstrained.

Also noted:
- **F-05:** six FK columns that merely repeat a parent fact.
- **F-06:** 11 "technician" columns point to `user_account` while three others point to `technician_profile`.
- **F-08:** actor columns without an FK, intent undocumented.
- **F-09:** JSON file-id arrays.
- **F-10:** the `user_account` concentration, analysed and judged not a defect.

**Confirmed database design defects: 5. Confirmed application defects: 0. Confirmed redundant FKs: 0.** Removal candidates: 6 normalization candidates and
28 legacy FKs, the latter pending a live data check.

## Does the database need structural refactoring?

**No.** The evidence supports **INTEGRITY HARDENING ONLY**, plus a separately approved legacy cleanup:

| Scenario | Tables | FKs | FKs → user_account | Change to APIs | Recommendation |
|---|---:|---:|---:|---|---|
| Baseline | 118 | 332 | 128 | — | — |
| 1. Integrity hardening (26 composite/simple FKs, 14 parent keys) | 118 | 358 | 128 | none | **Do first** |
| 1 + legacy cleanup | 108 | 330 | 117 | none | **Recommended end state** |
| 2. Targeted normalization | 108 | 318 | 116 | computed DTO fields, expand/contract | Optional, later |
| 3. Comprehensive refactoring | 108 | 297 | 100 | broad | Not recommended |

## Fix now

1. Run Q01–Q34 (read-only) on each live database. All must return 0 rows.
2. One additive migration with H1–H26 / K1–K14:
   - composite FKs created `NOT VALID`, then `VALIDATE`;
   - unique keys created `CONCURRENTLY`;
   - zero API change; compatible with the older API build still using the shared database.
3. Run Q44 on each live database, archive any legacy rows, then drop the legacy schema (L1) and `avatar_file_id` (N8) with a verified backup.

## Defer

- **Targeted normalization (N1–N7):** low benefit once hardened; it needs expand/contract and computed DTO fields.
- **Technician FK retargeting (R2):** after Q33 on live data.
- **Trigger T1:** quotation/dispatch customer vs survey owner; monitor with Q06/Q28 first.
- **F-08:** documentation, or FKs on the FK-less actor columns.
- **Comprehensive refactoring:** not justified.

## Recommended next decision

Approve **Scenario 1** (integrity hardening) for implementation as one additive migration with PostgreSQL integrity tests. Approve the **legacy
cleanup** separately once Q44 has been run on the live databases. Nothing has been implemented.

## Verification limitations

- No shared or production database was queried. Live data counts (Q01–Q34, Q44, Q45) are **UNVERIFIED** until run read-only with approval.
- The fixture had no collection cases, cash receipts, IoT bindings or dispatch requests. Those gaps rest on catalog evidence (no constraint exists), not on
  a probe.
- Read dependencies come from source search, not runtime tracing.
- No performance was measured.
- FK-category assignment for generic columns (mainly audit actors) uses naming conventions confirmed by sampling; deep-dive columns were each verified in
  code.

## Documents

`02_ENTITY_AUDIT.csv` · `03_FOREIGN_KEY_AUDIT.csv` · `04_USER_ACCOUNT_DEPENDENCY_AUDIT.md` · `05_NORMALIZATION_AND_INTEGRITY_FINDINGS.md` ·
`06_REFACTOR_IMPACT_ANALYSIS.md` · `07_PROPOSED_DATABASE_DESIGN.md` · `08_READ_ONLY_VERIFICATION_QUERIES.md` · `09_DECISION_MATRIX.md` ·
`10_INTEGRITY_HARDENING_DDL.md` · `11_LIVE_READ_ONLY_PREFLIGHT.md` · `12_FINAL_IMPLEMENTATION_PROPOSAL.md` · `13_LEGACY_CLEANUP_PLAN.md`
