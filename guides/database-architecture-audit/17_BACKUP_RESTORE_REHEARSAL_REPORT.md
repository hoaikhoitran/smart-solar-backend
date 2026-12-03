# 17 — Backup, restore and production-data rehearsal: `20261203164330_DatabaseIntegrityHardening`

**Audience:** the database owner (production approval decision).
**Date:** 2026-12-04.
**Authorization:** the owner approved a backup of the database named by `ConnectionStrings__DefaultConnection` in the backend `.env`, a restore into an
isolated environment, and the rehearsal on that copy. No migration, rollback, write, grant or RLS change was executed on the live database.

**Final status: BLOCKED**

The rehearsal passed every check: backup, restore, Up/Down/Up on production data, and business regression. The status is BLOCKED only by the
deployment conditions the owner set (§9), of which one remains open and needs the owner: the deployed API builds have not been identified
(blocker 1). Two more are deployment-time steps: the repeated live preflight and the production approval.

---

## 1. Source database identity (redacted)

| Item | Value |
|---|---|
| Host | `aws-0-ap-northeast-2.****.pooler.supabase.com`, port 5432 (Supavisor session mode), TLS required |
| Database / server | `postgres`, PostgreSQL 17.6, primary |
| API login role | `postgres`: **not superuser, `BYPASSRLS`**, `CREATEDB`, `CREATEROLE`; role-level `search_path = "$user", public, extensions` |
| Application schema | `public`, 17 MB in a 32 MB database, all 121 tables and 555 indexes owned by `postgres`; UTF8, `en_US.UTF-8` |
| Migration history | 40 rows, last `20261130175622_InstallationMaterialUsageAndRequestKeys` (identical to the repository) |
| Extensions | `vector` 0.8.2 (`extensions`), `btree_gist` 1.7 (`public`), `pgcrypto` 1.3, `uuid-ossp` 1.1, `pg_stat_statements` 1.11, `supabase_vault` 0.3.1 |

**How the source was accessed:**
- Every source access was read-only: catalog reads, `count(*)` with checksums, and `pg_dump`.
- Credentials were passed to the client container by variable name only; output was redacted before reading.
- No query or log printed customer data.

## 2. Backup

| Item | Result |
|---|---|
| Tool | `pg_dump` **17.12** (client image `pgvector/pgvector:pg17`) against server 17.6 |
| Consistency | one `REPEATABLE READ, READ ONLY` snapshot (pg_dump default); `--lock-wait-timeout=5000` (only `ACCESS SHARE` locks) |
| Scope | `--schema=public`, custom format, compression 6, no subscriptions/publications; owners and ACLs kept in the archive |
| Created | 2026-12-03 18:06:46 UTC, in **29 s**, 0 errors |
| File | `smartsolar_public.dump`, **2,339,646 bytes** |
| SHA-256 | `6dd14035145ad1794beddc08937d021522c38bcc2fdbc7ebebf344ad78a2b4b2` |
| Location | owner-only directory (mode 700, files mode 600) **outside the repository**, on the operator workstation; not uploaded anywhere |
| Readability | `pg_restore --list` reads the whole TOC: 121 tables + 121 table-data entries, 336 FK constraints, 132 PK/unique/exclusion constraints, 423 indexes (555 indexes in total), 4 functions, 4 triggers, 103 row-security entries, 125 + 6 ACL / default-ACL entries |
| RAG tables | `knowledge_chunk` (155 rows, `vector(1024)`) and `knowledge_chunk_openai_1536` (0 rows, `vector(1536)`): structure, data and both **HNSW** indexes included |
| Restoration | verified (§3) |

**Not in this backup, by design:**
- **Supabase-managed schemas:** `auth` (140 relations, 1.2 MB), `storage` (336 kB), `realtime` (56 kB), `vault` (24 kB), `graphql`,
  `graphql_public`, `pgbouncer`. They are not restorable outside Supabase, and the application does not use them:
  - no public object depends on them;
  - no column default references them;
  - no publication includes a public table;
  - the backend code never queries them.

  They remain covered only by Supabase's own platform backups.
- **Cluster-level objects** (`pg_dump` never includes them): the roles (`postgres`, `anon`, `authenticated`, `service_role`, `supabase_admin`,
  `authenticator`) and their settings, and the 6 Supabase event triggers. For the restore, the roles and the `postgres` `search_path` were recreated
  by hand.
- **Extension objects:** `vector`, `btree_gist`, `pgcrypto` and `uuid-ossp` were created before the restore. `pg_stat_statements` and
  `supabase_vault` are Supabase-specific and were not installed. The application uses neither.
- **Uploaded files (S3 objects):** only their `file_reference` rows are in the database; the objects themselves are not.

**Conclusion.** The `public` schema (all application schema and data, RAG tables included) is **fully restorable** on PostgreSQL 17, once the four
extensions and the roles are created. This is not a full-cluster backup of the Supabase project.

## 3. Restore into an isolated environment

| Item | Value |
|---|---|
| Server | disposable `pgvector/pgvector:pg17` (17.12), bound to **127.0.0.1:55499** only, `cluster_name = smartsolar_rehearsal` |
| Database | `smartsolar_restore_rehearsal` (owner `postgres`) |
| Roles | `postgres` recreated as in production (non-superuser, `BYPASSRLS`, same `search_path`); `anon`, `authenticated`, `service_role` (BYPASSRLS), `supabase_admin`; superuser `rehearsal_admin` for setup only |
| Isolation | separate restore variables and passwords (never shared with production). Every write first ran a guard that aborts unless `cluster_name = 'smartsolar_rehearsal'` **and** the database name is the rehearsal one. The rehearsal API was started with an **empty environment** (`env -i`) pointing only at 127.0.0.1:55499 |
| Restore | `pg_restore` as superuser with owners and ACLs, **1 s**; 1 expected error (`schema "public" already exists`) |

**Restored copy compared with the source:**

| Aspect | Result |
|---|---|
| Rows | **identical**: exact `count(*)` of all 121 tables (11,907 rows) |
| Content | **identical**: per-table checksum (md5 of the sorted row md5s) of all 121 tables, including `embedding` vectors |
| Migration history | identical (40 rows; checksum identical) |
| Constraints, indexes, triggers, functions | identical in name, type and table. 145 definitions are printed differently but mean the same: PostgreSQL re-prints `varchar = ANY (ARRAY[...])` with explicit casts after a dump round trip (129 CHECK constraints, 15 partial-index predicates, 1 exclusion constraint). Proven by comparison after removing only casts, parentheses and spaces: 0 real differences |
| RLS | identical: 103 tables on, 18 off, 0 forced, 0 policies |
| Grants and default privileges | identical (P07, P11, P12, P12b) |
| RAG tables and HNSW indexes | identical definitions and data |
| Read-only preflight (55 queries) | the same results as live, block by block. Exceptions: P13 (no clients locally) and P03 (same two rows in another order) |
| Differences caused by the platform | `pg_stat_statements` and `supabase_vault` absent; pgvector **0.8.7** locally against 0.8.2 live (same 0.8 series, identical text representation of the vectors); table owner `postgres` is a plain role locally, as in Supabase |

## 4. Migration rehearsal on the restored copy

Scripts were generated outside the repository with `dotnet ef migrations script`:

| Script | SHA-256 |
|---|---|
| Up | `2c6902574c7eafc129053af15a5f08a808edec3ef8bf2e210ab827dcf69b7a21` |
| Down | `676456d8fe9724d04609893de05cd0ea7a90ff89042c346a786868b42ea9f0b8` (byte-identical to the body of `15b_guarded_rollback.sql`) |

How each step ran:
- applied with `psql -v ON_ERROR_STOP=1`, as role **`postgres`** (non-superuser, as in production), behind the guard;
- `\timing` on for every statement;
- a concurrent `pgbench` probe ran throughout: 2 clients doing reads plus `UPDATE`s on `customer_contract` and `contract_installment` that are rolled
  back.

### 4.1 Steps and results

| # | Step | Result |
|---|---|---|
| 1 | Full read-only preflight | 0 errors; every integrity, authorization and payment-ownership query empty (as live) |
| 2 | Baseline catalog | 2,241 entries (constraints, indexes, triggers, RLS, policies, ACLs, comments, functions, history) |
| 3 | Up | exit 0 |
| 4 | 26 FKs + 16 keys | present. P04 lists the 42 objects; 31 composite FKs |
| 5 | All objects valid | 0 invalid indexes, 0 NOT VALID constraints; 5 deferrable (2 existing triggers + H20, H21a, H21b), all validated |
| 6 | History | 41 rows, last `20261203164330_DatabaseIntegrityHardening` |
| 7 | Ownership markers | 26 constraints + 16 keys marked, 0 build indexes left |
| 8 | Data preserved | all 120 application tables: rows **and checksums identical** before and after Up; the history gained exactly 1 row |
| 9 | Business smoke tests | §5: 69 + 5 checks, all passed except 2 endpoints retired by design |
| 10 | Ownership-safe Down (`15b`) | exit 0, with the API still running |
| 11 | Catalog and data after Down | catalog **identical** to the baseline (all 2,241 entries). Data identical to just before Down (the smoke-test records are kept). History identical to the original (40 rows, same checksum) |
| 12 | Up again | exit 0 |
| 13 | Re-verification | statistics identical to the first Up. Catalog delta from the baseline is exactly +26 FKs, +16 `ak_` indexes, +42 marker comments, +1 history row, 0 removed. Data identical. All integrity queries empty. The running API still serves the restored data |

RLS, policies, grants, effective privileges and default privileges were unchanged after every step (P06, P07, P10, P11, P12, P12b compared).

### 4.2 Schema statistics

| State | Tables | FKs | FKs → `user_account` | Composite FKs | Indexes | Invalid indexes | NOT VALID | Deferrable | Marked FKs / keys | Last migration |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---|
| Source (live) | 120 | 336 | 128 | 5 | 555 | 0 | 0 | 2 | — | `…20261130175622` |
| Restored baseline | **120** | **336** | **128** | 5 | **555** | 0 | 0 | 2 | 0 / 0 | `…20261130175622` |
| After Up | **120** | **362** | **128** | 31 | **571** | 0 | 0 | 5 | 26 / 16 | `…20261203164330` |
| After Down | 120 | 336 | 128 | 5 | 555 | 0 | 0 | 2 | 0 / 0 | `…20261130175622` |
| After Up again | 120 | 362 | 128 | 31 | 571 | 0 | 0 | 5 | 26 / 16 | `…20261203164330` |

These match the expected reference statistics exactly: 120 / 336 / 555 before and 120 / 362 / 571 after, with FKs to `user_account` at 128.

### 4.3 Durations (measured on production data, 17 MB)

| Phase | Up | Down | Up again |
|---|---:|---:|---:|
| Wall-clock, whole script | 0.19 s | 0.15 s | 0.17 s |
| Server time, all statements | 95.1 ms (216 statements) | 68.5 ms (81 statements) | 93.8 ms (216 statements) |
| Index builds (16 × `CREATE UNIQUE INDEX CONCURRENTLY`) | 21.1 ms | — | — |
| FK creation (26 × `ADD CONSTRAINT … NOT VALID` + marker) | 15.4 ms | — | — |
| **Validation** (26 × `VALIDATE CONSTRAINT`) | **12.1 ms** | — | — |
| Key preparation / finalize / checks | 23.5 ms | — | — |
| Down guard (42-name check before any drop) | — | 23.8 ms | — |
| Drop owned FKs / release + drop keys | — | 17.4 ms / 21.0 ms | — |
| Final verification (same transaction as the history row) | 18.7 ms | 5.6 ms | — |

**Concurrent probe** (2 clients, 0.4–0.7 ms per transaction):

| Window | Probe transactions | Failed | Worst latency |
|---|---:|---:|---:|
| ±1 s around Up | 14,948 | 0 | **2.2 ms** |
| ±1 s around Down | 13,356 | 0 | **1.5 ms** |
| ±1 s around Up again | 14,684 | 0 | **2.9 ms** |

Over the whole runs, outside the windows, the worst latency was 204 ms, unrelated to the migration. No lock wait reached the 5 s `lock_timeout`.

**Caveats:**
- These are local timings without network latency or production concurrency.
- Through the Supavisor pooler, every statement adds one round trip, about 216 × RTT for Up.
- On production the data volume is the same, so build and validation times stay in the millisecond range. Lock waits depend on concurrent
  transactions at that moment, which is why live P14 must be re-checked immediately before deployment.

## 5. Business regression verification on the restored production data

**API setup.** The API ran from the current build against the migrated copy (`127.0.0.1:5099`):
- feature flags `InstallationWorkflow` and `KnowledgeBase` on;
- **every background worker disabled** (payment reconciliation, installation schedule, RAG ingestion, password-reset dispatch, appointment
  escalation, dispatch, after-sales);
- PayOS, e-mail, S3, RAG generation, Redis, RabbitMQ, realtime and the external climate warm-up all disabled.

**Tokens.** They were minted with the rehearsal's own local signing key for real users of the copy. The API still validated each one against the
copy (account status and auth version).

**External effects.** No external call, transaction, e-mail or notification could leave the machine. File uploads were mocked by registering a
VERIFIED file row in the copy, as the test suite's fake storage does. The API log shows 0 exceptions, 0 FK/unique violations and 0 server errors.

| Area | Verified on real records (status) | Result |
|---|---|---|
| Authentication & authorization | no token → 401; forged signature → 401; customer on admin API → 403; technician on the Sales desk → 403; technician accepting a receipt → 403; admin user list 200 | PASS |
| Customer data isolation | another customer reading the contract / project / installment payment → 404; unassigned technician reading the project → 404 | PASS |
| Survey & scheduling | customer survey requests and sites; technician appointments and schedule; Sales pending survey requests (200) | PASS |
| Quotations & contracts | customer contracts and contract detail; technician quotations of the survey (200). `GET /api/customers/me/quotations` and `GET /api/manager/quotations/pricing-approvals` answer **410 `ENDPOINT_RETIRED`** by design, not a regression | PASS (2 N/A: retired endpoints) |
| Paper signatures | customer signature sets of a 30/70 contract (200) | PASS (read). Signing a new set: UNVERIFIED on production data; covered by the PostgreSQL suite |
| **30/70 installments (write)** | on a real SIGNED 30/70 contract with a **DUE balance**: the technician started CASH collection (200) and submitted a receipt with evidence (200); Sales accepted it (200). Result: installment **DUE → PAID**, contract **SIGNED → PAID**, attempt PAID with exactly **1** item for that installment; the customer sees it settled (200). This exercises H11, H19, H20 (deferred, checked at COMMIT), the 30/70 triggers and the collection case | **PASS** |
| Legacy full-payment contracts | customer contract and payments, Sales contract payments of a PAID legacy contract (200) | PASS |
| PayOS settlement | webhook with an invalid signature refused (400 `PAYMENT_WEBHOOK_INVALID_SIGNATURE`), nothing settled, no outbound call | PASS (rejection path). **Settlement by a valid sandbox webhook: UNVERIFIED** on production data (no sandbox credentials used); covered by the suite with a fake gateway |
| Technician cash receipts & Sales/Admin approval | as above, plus the Sales desk list and receipt detail (200) | PASS |
| Installation, materials, assets | customer and technician projects, project detail, evidence, schedules, contracted equipment (200) | PASS (read). New asset/material writes: covered by the suite |
| Customer acceptance & handover | handover of a completed project (200) | PASS (read) |
| **Warranty, repair, maintenance (write)** | customer reported a fault on their handed-over installation naming one of its assets (**201**). The new `service_request` carries the project's customer and property and an asset of the same project (H4, H5). An asset of **another** project was refused (400, business validation). The customer read (200) and cancelled (200) the request. Also warranty, after-sales requests, notifications, technician visits, Sales open tasks, admin dashboard (200) | **PASS** |
| Subscription provisioning | customer subscriptions and packages, active-subscription owner, technician packages, admin packages (200) | PASS (read). New provisioning: covered by the suite (H21a/b) |
| IoT & historical ownership | the owner reads energy monitoring, device, latest reading, readings (200); admin devices (200). The binding's historical owner snapshot is untouched (H17 excluded; Q30 empty) | PASS |
| Knowledge base & RAG persistence | admin documents, a published document, RAG configuration, usage, budget (200); 155 chunk vectors restored with identical checksums | PASS (persistence). Live generation/embedding: UNVERIFIED (external AI disabled) |

**Totals:**
- First suite: **69 checks, 67 passed, 2 retired endpoints (410, by design)**.
- Fault-request suite: **5 of 5 passed**.
- After the smoke writes, the full preflight still returned **0 rows** for every integrity, authorization and payment-ownership query. Both the
  existing records and the newly created ones satisfy all 26 constraints.

## 6. RLS experiment (separate disposable copy; not combined with the hardening; nothing permanent)

**Setup:** a second copy, `smartsolar_restore_rls`, restored from the same backup. The hardening was applied, then `ENABLE ROW LEVEL SECURITY`
(no FORCE, no policy) on the 18 tables of document 16 S1. All 121 tables then had RLS on, none forced.

| Check | Result |
|---|---|
| Same business smoke suite against an API on that copy | **identical results**: 67/69 (the same 2 retired endpoints) and 5/5, including the DUE → PAID cash-receipt flow and the fault request; 0 errors in the API log |
| API role `postgres` (table owner, `BYPASSRLS`) | reads every row (32 installments, 1 IoT binding) |
| A role with `SELECT` granted but without `BYPASSRLS` | reads **0 rows** (RLS without policies denies by default) |
| `anon` | `permission denied` (no grant) before RLS applies |

**Conclusion.** Enabling RLS on the 18 tables is **compatible** with the API role and every tested workflow. The API is unaffected for two separate
reasons: it owns the tables and has no FORCE, and its role has `BYPASSRLS`. Enabling RLS only adds a deny-by-default layer for any role that might
be granted access later.

It remains a **separate change** for the owner. Production RLS, grants and default privileges were not touched, and the experiment database is
disposable.

## 7. Regression test results

Full backend suite on a separate disposable PostgreSQL 17 (`SMARTSOLAR_TEST_POSTGRES`, 127.0.0.1); no test touched the rehearsal cluster or
the live database.

| Run | Total | Passed | Failed | Skipped |
|---|---:|---:|---:|---:|
| **Full suite** (2026-12-04, current working tree) | **2215** | **2205** | **0** | **10** |
| Tests in `Postgres*` classes (within it) | 176 | 176 | 0 | 0 |
| `PostgresIntegrityHardeningTests` (within it) | 10 | 10 | 0 | 0 |

**The 10 skips** need live external services, and are therefore UNVERIFIED here: S3 (3), Redis distributed rate limiting (2), live RAG (2), live
realtime container (1), performance measurement (2).

**Investigation: the flaky `CatalogRateLimitTests.Read_and_write_budgets_are_separate`.**
- **History.** It failed in the original baseline and in the previous full run. It passed in this run (20 s), and 3 times out of 3 alone (about 2 s).
- **Failing assertion.** Line 88: the **second** `GET /api/products` must be 429 with `CatalogRead:PermitLimit = 1`, but returned 200.
- **Cause.** The policy is a **fixed 1-minute window**, started by the first request. In the failing run the test took **85 s**: under full-suite CPU
  load, the cold start of the in-process host delayed the second request beyond the 60 s window, which then renewed and allowed it. With a 20 s run
  (this one) or a 2 s run (alone), both requests share one window and the test passes.
- **Classification.** A timing assumption in the test, not a product defect. It is unrelated to the database and to this migration.
- **Fix (proposed, not applied; outside the approved scope).** Set `["RateLimiting:CatalogRead:WindowMinutes"] = "60"` in that test's configuration,
  so the window cannot expire between the two requests. The assertions stay the same and remain as strict.
- No test was weakened, removed or modified for this run.

## 8. Findings that matter for deployment

1. **Build and migration order (schema readiness).** The API refuses every request with **503 `SCHEMA_NOT_READY`** while the database lacks any
   migration that the build contains (`SchemaReadinessMiddleware`).
   - A build from this branch must therefore be deployed **only after** `DatabaseIntegrityHardening` is applied.
   - Older builds do not contain this migration and keep working before and after it.
   - After a rollback (Down), a running instance of this branch's build stays ready. A **restarted** one would answer 503 until Up is re-applied, so
     roll back to an older build together with the Down.
2. **Feature flags.** The installation workflow and the knowledge base answer **503 `FEATURE_PENDING_MIGRATION`** unless
   `Features:InstallationWorkflowEnabled` and `Features:KnowledgeBaseEnabled` are true. The deployed configuration must keep them true; the
   rehearsal's first smoke run failed exactly because of this setting.
3. **Ownership-safe Down works on production data**, through `psql` with the API running, and restores the exact catalog. Live P04 was empty, so all
   42 objects are owned and marked.
4. **No business impact observed.** No legitimate write path was refused, and no existing row violates any constraint.

## 9. Remaining blockers (production)

| # | Blocker | Status |
|---|---|---|
| 1 | Every deployed API build identified and verified compatible | **OPEN, UNVERIFIED.** Requires the owner to run the read-only VPS commands of runbook 15 §2. The live database shows 7 API sessions through Supavisor, whose build is unknown |
| 2 | Backup restoration verified | **DONE** (§2–§3) |
| 3 | Production-data rehearsal passes | **DONE** (§4) |
| 4 | Up/Down/Up succeeds | **DONE** (§4.1) |
| 5 | No business regression | **DONE** on the restored data (§5) and in the regression suite (§7). Live sandbox PayOS settlement, browser/mobile E2E and live RAG generation remain UNVERIFIED |
| 6 | Live preflight repeated immediately before deployment | **PENDING** (deployment-time step) |
| 7 | Explicit owner approval of the production migration | **PENDING** |
| — | RLS on the 18 tables | separate owner decision; not a blocker for this migration (§6) |

## 10. Deployment recommendation (for the owner's decision; nothing is authorized by this report)

1. **Owner:** run the read-only VPS commands (runbook 15 §2) and confirm:
   - the image digest and commit of every API container;
   - that each container uses this database;
   - that `Features:*Enabled` are true.

   The write paths were reviewed at commit `23b54a7` (report 14 §5), and this rehearsal ran the current branch build. A deployed build at
   `23b54a7`, or this branch, is covered. Any other build is **not** covered until its write paths are reviewed against the 26 constraints.
2. In a low-traffic window:
   - take a fresh `pg_dump` (same command) and record its SHA-256;
   - re-run `16a_preflight_readonly.sql`: P04, P14, Q47 and every blocking query must be empty;
   - apply the rehearsed `hardening_up.sql` (SHA-256 above) with `psql -v ON_ERROR_STOP=1` as `postgres` over the **session** pooler.

   Expected duration: well under a minute including network round trips. Lock waits are bounded at 5 s per statement.
3. Post-check (runbook 15 §6):
   - statistics 120 / 362 / 571, 128 FKs to `user_account`;
   - 26 + 16 objects marked, 0 invalid, 0 NOT VALID;
   - RLS and grants unchanged.

   The running API needs **no restart**.
4. Monitor for `23503` for 7 days.

   Rollback: `15b_guarded_rollback.sql` (rehearsed), together with keeping or returning to a build older than this branch.
5. Deploy a build from this branch only after step 2 succeeded (finding 8.1).
