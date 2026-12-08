# 16 — Live read-only preflight report: `20261203164330_DatabaseIntegrityHardening`

**Audience:** the database owner and the release approver.
**Date:** 2026-12-04 (revision 2, after the owner's approval of the read-only preflight on the `.env` database).

**Final status: READY FOR BACKUP AND RESTORE REHEARSAL**

This status covers only the next step: dump, restore and rehearse on a copy. Deployment stays blocked (§5.2).

**Authorization and scope.** The owner approved read-only verification against the database named by `ConnectionStrings__DefaultConnection` in the
backend `.env`, treated as live production. No other database was contacted.

On that database:
- every statement ran in a `READ ONLY` transaction that was rolled back;
- no migration was applied and no rollback was run;
- no `INSERT`, `UPDATE`, `DELETE`, `TRUNCATE`, `ALTER` or `DROP` was executed;
- nothing was repaired.

Nothing was committed, pushed, built, restarted or deployed.

---

## 1. Target database identity (redacted)

| Item | Value |
|---|---|
| Source | backend `.env`, `ConnectionStrings__DefaultConnection` (Npgsql format; converted in memory to libpq variables, never printed or written) |
| Host | `aws-0-ap-northeast-2.****.pooler.supabase.com`, port 5432 (Supavisor **session** mode), TLS `sslmode=require` |
| Database / role | `postgres` / `postgres` (login user redacted) |
| Server | PostgreSQL **17.6**, primary (`pg_is_in_recovery = false`), postmaster started 2026-09-18 |
| Session safety | `transaction_read_only = on`, `default_transaction_read_only = on` (checked first, P00, before the full run) |
| Migration history | **40** rows. They are identical, in order, to the repository's 40 migrations before the hardening. Last: `20261130175622_InstallationMaterialUsageAndRequestKeys`. ProductVersion 8.0.31 to 8.0.34 |
| Hardening migration | **not applied** (as expected) |

**How it was run:**
- Client: `pgvector/pgvector:pg17` container.
- Credentials: passed by variable name only, never on a command line.
- Output: host, login and password masked in the captured output before anything was read.
- Order: identity check (P00) first, then the full `16a_preflight_readonly.sql`.
- Session settings: `statement_timeout 60s`, `lock_timeout 1s`, `idle_in_transaction_session_timeout 120s`.
- Isolation: each query in its own `BEGIN READ ONLY … ROLLBACK`.
- Load: 55 queries in **21 s** in total, all catalog reads or small joins on tables of at most a few hundred kB.

A catalog-only inventory (table/constraint/index/trigger/function/extension names and definitions, no row data) was then read the same way and
compared with a local database migrated to the same migration (§4).

## 2. Executed queries and actual results

**55 of 55 queries completed, 0 failed, 0 skipped.**
- Every block printed `BEGIN`, a result with its row count, and `ROLLBACK`.
- The output contains no `ERROR` line.
- An empty result below therefore means the query ran and found nothing.

| Query | Result | Meaning |
|---|---|---|
| P00 | 1 row | identity above |
| P01 | 40 rows | history identical to the repository |
| P02 | 1 row | §4 |
| P03 | 2 rows | only the two expected deferrable constraint triggers (`trg_customer_contract_payment_plan_transition`, `trg_contract_installment_settled`); **no NOT VALID constraint, no invalid index** |
| P04 | **0 rows** | none of the 42 hardening names exists (pre-deployment ownership evidence) |
| P05 | **0 rows** | no view, function or trigger depends on a legacy table or column |
| P06 | 121 rows | 103 tables with RLS enabled, **18 without** (§8); 0 policies on any table |
| P07 | 121 rows | only `service_role` holds table privileges (all 121 tables) |
| P08 | **0 rows** | every column the hardening needs exists and is `uuid` |
| P09 | 1 row | §4 |
| P10 | 0 rows | no RLS policy exists |
| P11 | **0 rows** | `anon` and `authenticated` have **no** effective privilege on any public table, view or sequence |
| P12 | 3 rows | `anon`, `authenticated`, `service_role`: schema `USAGE` only, no `CREATE` |
| P12b | 6 rows | §8 |
| P13 | 6 rows | §6 |
| P14 | **0 rows** | no transaction open longer than 1 minute at the time of the run |
| P15 | 21 rows | the 21 affected tables are 56 kB to 352 kB each (at most about 60 estimated rows) |
| Q01–Q05, Q07–Q16, Q19–Q21, Q23–Q25, Q27, Q29, Q32 | **0 rows each** | no integrity violation of any new constraint |
| Q28 | **0 rows** | no dispatch property mismatch (H22) and no dispatch owner mismatch |
| Q29 | **0 rows** | no appointment/report survey mismatch (H23, H25) |
| **Q47** (new) | **0 rows** | no duplicate non-null `(payment_attempt_id, contract_installment_id)` pair; `ak_payment_attempt_item_attempt_installment` can be built |
| Q06, Q17, Q18, Q22, Q26, Q31 | **0 rows each** | no authorization or payment-ownership inconsistency |
| Q30 | 0 rows | no IoT owner snapshot differs from the current owner (historical semantics unchanged; H17 stays excluded) |
| Q33 | 0 rows | every technician reference has a `technician_profile` |
| Q34 | 0 rows | no `avatar_file_id` set |
| Q45 | 7 rows (counts) | 0 everywhere except `rag_usage_daily.user_id`: **10 rows** point at no user (informational; FK-less RAG usage counters) |
| Q44 | 20 rows (counts) | §7 |
| Q46 | 109 rows | constraints and indexes attached to the legacy objects (input to plan 13) |

**Business constraint on Q47.** The key on `payment_attempt_item(payment_attempt_id, contract_installment_id)` is the only one of the 16 that does not
contain the primary key, so it adds a rule: one item per installment per attempt.
- The code never creates two such items:
  - the installment checkout builds exactly one `CheckoutItem` per installment (`InstallmentPaymentHandlers.cs:82`);
  - the cash-receipt path requires every line to target the receipt's installment (`PaymentService.cs:862`).
- The live data has none (Q47).

## 3. H22 / H23 / H25 prerequisites

| Constraint | Prerequisite | Live |
|---|---|---|
| H22 `fk_dispatch_request_survey_site` | Q28 property part = 0; P08 columns present | **met** |
| H23 `fk_technician_appointment_survey_site` | Q29 appointment part = 0; P08 | **met** |
| H25 `fk_onsite_survey_report_appointment_survey` | Q29 report part = 0; P08 | **met** |

## 4. Schema statistics (live, exact)

| Measure | Live | EF reference at `20261130175622` | Difference explained | Expected after the hardening (live) |
|---|---|---|---|---|
| Tables (excl. history) | **120** | 118 | +2 non-EF tables: `knowledge_chunk`, `knowledge_chunk_openai_1536` (RAG vector store) | 120 |
| Foreign keys | **336** | 332 | +4 on the two RAG tables | 362 |
| FKs to `user_account` | 128 | 128 | — | 128 |
| Composite FKs | 5 | 5 | — | 31 |
| Exclusion constraints | 4 | 4 | — | 4 |
| Primary keys | 121 | 119 | +2 RAG tables | 121 |
| Unique constraints | 7 | 5 | +2 RAG tables | 7 |
| Check constraints | 335 | 327 | +8 RAG tables | 335 |
| Indexes (total / unique) | **555 / 241** | 549 / 237 | +6 / +4 RAG tables (2 HNSW) | 571 / 257 |
| Invalid / not-ready indexes | **0 / 0** | 0 / 0 | — | 0 / 0 |
| NOT VALID constraints | **0** | 0 | — | 0 |
| Deferrable constraints | 2 | 2 | — | 5 |
| Triggers (non-internal) | 4 | 4 | — | 4 |

**Object-level comparison.** Apart from the two RAG tables and their 8 constraints and 6 indexes, every constraint and index definition on the live
database is **identical** to the EF reference. The only other difference is the RLS flag (§8). Extensions present live: `pg_stat_statements`,
`pgcrypto`, `uuid-ossp`, `vector` (schema `extensions`), `supabase_vault`. The hardening references none of the RAG tables.

## 5. Deployment blockers

### 5.1 Integrity, authorization and payment-ownership findings
**None.** Every deployment-blocking and release-blocking query returned 0 rows (§2).

### 5.2 Outstanding blockers

| # | Blocker | Blocks |
|---|---|---|
| B1 | **Deployed builds UNVERIFIED.** The VPS container image, its digest and commit, and every instance connected through Supavisor are not identified (§6) | deployment (runbook 15 step 5) |
| B2 | Backup + restore verification and rehearsal on the restored copy not yet done | deployment |
| B3 | Owner decision on the 18 tables without RLS (§8): pre-existing, not exposed to `anon`/`authenticated`, not changed by the hardening | owner's security decision; not the rehearsal |
| B4 | Production migration and deployment require a separate explicit owner approval | deployment |

B4 from revision 1 (EF Down dropped objects by name) is **resolved** by the ownership-safe Down (§9).

## 6. Deployed API compatibility

| Instance | Evidence | Status |
|---|---|---|
| API sessions | P13: 7 idle sessions as role `postgres` through **Supavisor** (pooler address redacted). The pooler hides the client host | **UNVERIFIED**: which container or build opened them is unknown |
| Supabase services | PostgREST 14.5 (`authenticator`, 2 sessions), `postgres_exporter`, `pgbouncer`/Supavisor auth, `supabase_admin` | platform services, not API builds |
| VPS container `smartsolar-api` | no access from here | **UNVERIFIED** |

**No compatibility claim is made.** What is known:
- The schema the live API uses is exactly the EF schema at `20261130175622`.
- The hardening changes no table, column, API contract or code path.
- It rejects only rows that no reviewed write path produces (report 14 §5).
- A build older than the reviewed code is **not covered** by that review.

**Commands for the owner on the VPS** (read-only, print no secret): runbook 15 §2 lists the exact commands. They return:
1. every running container with its image reference;
2. the image id, digest, creation time and labels of the API container;
3. the database host and name that container uses (user and password cut off before printing);
4. the compose project;
5. any embedded `InformationalVersion`.

The digest is then matched to the registry and to the build log that pushed it.

## 7. Legacy data counts (Q44; nothing deleted)

| Legacy table | Rows | Legacy column | Non-null |
|---|---|---|---|
| `installation_milestone` | 0 | `installation_project.service_area_id` | 0 |
| `installation_milestone_evidence` | 0 | `technician_appointment.service_area_id` | 0 |
| `installation_shift` | 0 | `product.image_url` | **7** |
| `installation_shift_assignment` | 0 | `property_site.district_code` | 0 |
| `installation_team_member` | 0 | `property_site.ward_code` | 0 |
| `service_area` | 0 | `technician_profile.base_label` | 0 |
| `solar_simulation` | **20** | `technician_profile.base_latitude` | **2** |
| `technician_schedule_recalculation` | 0 | `technician_profile.base_longitude` | **2** |
| `technician_service_area` | 0 | `technician_profile.earliest_base_departure` | 0 |
| `technician_travel_estimate` | **3** | `user_account.avatar_file_id` | 0 |

P05: no dependent views, functions or triggers. Q46: 109 attached constraints and indexes. These feed plan 13, which stays deferred and separately
gated.

## 8. Security findings

| # | Finding | Severity | Status |
|---|---|---|---|
| S1 | **18 tables have RLS disabled**: `ai_budget_period`, `ai_usage_ledger`, `contract_access_audit`, `contract_collection_activity`, `contract_collection_case`, `contract_installment`, `contract_signature_set`, `contract_signed_page`, `installation_equipment_substitution`, `installation_equipment_substitution_item`, `installation_schedule_proposal`, `iot_device`, `iot_device_binding`, `iot_telemetry_reading`, `knowledge_chunk`, `knowledge_document_audience_change`, `knowledge_publication_approval`, `password_reset_dispatch`. The other 103 have RLS enabled and no policy: 39 through migrations and 64 outside the migration history. The 17 EF tables without RLS have it disabled in the EF reference too: their migrations never enabled it, so any new table created by a future migration starts without RLS | **High (defence in depth)**; no current exposure: `anon`/`authenticated` hold **no** privilege on any of them (P11 empty) | pre-existing; not changed by the hardening; owner decision (B3) |
| S2 | Default privileges of `supabase_admin` grant `anon`/`authenticated` full rights on future tables, sequences and functions that **`supabase_admin`** creates. Objects created by `postgres` (the migrations) grant only `service_role` | Medium | Supabase platform default. Any table created through the Supabase dashboard or SQL editor as `supabase_admin` would be exposed to the Data API |
| S3 | `service_role` holds all privileges on all 121 tables (P07) | expected | Supabase design; the key must stay server-side |
| S4 | No RLS policy exists (P10). With RLS enabled and no policy, access is denied to non-owner, non-bypass roles | informational | consistent with P11 |
| S5 | `.env` with live credentials on the workstation | process | mode 600; credentials never printed, logged or written to any document or temporary file |

**Classification note (transparent).** Runbook revision 2 classified "a table without RLS" (P06) as a security blocker. Revision 3 narrows that rule
to "without RLS **and** accessible to `anon`/`authenticated`", because the risk P06 targets is exposure through the Data API, and P11 proves there is
none. This change was made **after** seeing the data. The 18 tables therefore remain an open owner decision (B3), not a silent pass.

**Recommendation (separate change, needs approval):** enable RLS on the 18 tables.
- The API connects as the table owner `postgres` without `FORCE ROW LEVEL SECURITY`, so its access does not change.
- Confirm this in the restored copy first.

## 9. Ownership-safe Down (implemented locally, owner-approved)

Summary (details in report 14 §3 and runbook 15 §8):
- **Ownership markers.** Every object the migration creates gets a comment marker in the same transaction as its creation. Keys are built
  `CONCURRENTLY` under a reserved build name, then renamed and marked in one transaction.
- **Pre-existing objects are left alone.** An object that already existed under one of these names is reused without the marker and kept by Down,
  even when its definition is identical.
- **Check before drop.** Down checks all 42 names (definitions and dependencies) before dropping anything. It refuses the whole rollback on a
  conflict, drops only marked objects with `RESTRICT`, and removes the history row in the same transaction as a final check that nothing of the
  migration is left.
- **Pre-deployment evidence.** Live P04 = 0 rows (this report) is the evidence that none of the 42 names existed before the deployment.
- **Safety correction to Up:**
  - the earlier Up dropped any INVALID index found under a final name;
  - Up now refuses one without the marker, because the migration never builds under the final name;
  - leftovers under the reserved build name are dropped and rebuilt.

## 10. Regression results

Disposable local PostgreSQL 17 (`pgvector/pgvector:pg17`); no shared database used for tests.

| Run | Total | Passed | Failed | Skipped |
|---|---:|---:|---:|---:|
| `PostgresIntegrityHardeningTests` (10, rev. 2) | 10 | **10** | 0 | 0 |
| Full backend suite, PostgreSQL included | 2215 | **2204** | 1 | 10 |
| PostgreSQL tests within the full run | 176 | **176** | 0 | 0 |
| `CatalogRateLimitTests` re-run alone (×3) | 6 | **6** each time | 0 | 0 |

**The single failure:**
- It is `CatalogRateLimitTests.Read_and_write_budgets_are_separate`, a timing-dependent HTTP rate-limit test.
- It also failed in the original baseline before any hardening change, and passed 3 times out of 3 when run alone.
- It touches no object of this migration.

**The 10 skips** need live external services: S3 (3), Redis (2), live RAG (2), realtime container (1), performance (2).

**Other local checks:**
- the EF-generated Up and Down scripts were rehearsed through `psql`: Up → Down → Up, with an identical catalog including comments;
- `15b_guarded_rollback.sql` is that Down script.

**Business code:** no handler, endpoint, DTO, JSON contract, role permission, payment workflow, entity, model snapshot, frontend or mobile file
changed. Only the migration, the catalog class, the hardening tests and the documents changed.

## 11. Unverified items

- **Deployed builds and their commits**, and the identity of the 7 Supavisor sessions (B1).
- **Backup restorability**, and the migration duration on a copy of the live data (B2). The live tables are tiny (P15), but no rehearsal has been
  measured yet.
- **How the API behaves with RLS enabled on the 18 tables** (only relevant if the owner chooses to fix S1).
- **Browser and mobile E2E**, and live RAG and realtime behaviour (environment).

## 12. Recommended next action

1. **Owner (VPS):** run the read-only commands of runbook 15 §2 and return the image digest and commit of every API container, and the database each
   one uses (B1).
2. **Owner:** decide on the 18 tables without RLS (S1). A fix is a separate approved change, to be tried first on the restored copy.
3. **With approval:** runbook 15 §3–§4: dump the approved database, verify the SHA-256, restore into the guarded rehearsal database, then run:
   - Up;
   - post-migration checks, including the ownership query;
   - Down with `15b_guarded_rollback.sql`;
   - Up again;
   - an API smoke test;
   - measure the durations.
4. **Just before any deployment:** re-run `16a_preflight_readonly.sql`. P04, P14, Q47 and every blocking query must still be empty.

Production migration and deployment require a **separate explicit owner approval**. This report authorizes neither.
